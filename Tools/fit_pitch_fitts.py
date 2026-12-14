#!/usr/bin/env python3
"""Fit candidate angular Fitts coefficients from human pitch acquisition reports.

Uses only the Python standard library. This command never edits runtime config.
"""

from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
from pathlib import Path
import statistics
import sys
from typing import Any


MIN_TRIALS = 6
MIN_DISTINCT_IDS = 3


def finite_number(value: Any, name: str) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError(f"invalid_{name}")
    try:
        result = float(value)
    except OverflowError as error:
        raise ValueError(f"nonfinite_{name}") from error
    if not math.isfinite(result):
        raise ValueError(f"nonfinite_{name}")
    return result


def required_text(trial: dict[str, Any], name: str) -> str:
    value = trial.get(name)
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"missing_{name}")
    return value.strip()


def canonical_profile(value: Any) -> str:
    if not isinstance(value, str):
        raise ValueError("missing_inputProfileJson")
    try:
        profile = json.loads(value)
        # allow_nan=False also checks nested profile properties.
        result = json.dumps(profile, ensure_ascii=False, sort_keys=True,
                            separators=(",", ":"), allow_nan=False)
    except (ValueError, TypeError) as error:
        raise ValueError("invalid_inputProfileJson") from error
    if not isinstance(profile, dict) or not profile:
        raise ValueError("missing_inputProfileJson")
    return result


def normalize_trial(trial: Any, report: str, row: int) -> dict[str, Any]:
    if not isinstance(trial, dict):
        raise ValueError("trial_not_object")
    if trial.get("status") != "completed":
        raise ValueError("not_completed")
    if trial.get("manualControl") is not True or trial.get("inputSource") != "human":
        raise ValueError("not_human_manual_control")
    if trial.get("validForCalibration") is not True:
        raise ValueError("not_valid_for_calibration")
    result = {name: required_text(trial, name)
              for name in ("trialId", "participantId", "conditionId", "direction")}
    # The runtime writes up/down. Accept the older labels only for imported data.
    direction = {"up": "up", "down": "down", "pitch-up": "up", "pitch-down": "down"}
    if result["direction"] not in direction:
        raise ValueError("invalid_direction")
    result["direction"] = direction[result["direction"]]
    for name in ("amplitudeDeg", "toleranceDeg", "indexOfDifficulty", "elapsedS",
                 "dwellTimeS", "rateToleranceDegPerS"):
        result[name] = finite_number(trial.get(name), name)
    if result["amplitudeDeg"] <= 0 or result["toleranceDeg"] <= 0:
        raise ValueError("nonpositive_amplitude_or_tolerance")
    if result["elapsedS"] <= 0:
        raise ValueError("nonpositive_elapsedS")
    if result["dwellTimeS"] <= 0 or result["rateToleranceDegPerS"] < 0:
        raise ValueError("invalid_completion_tolerances")
    if result["elapsedS"] + 1e-6 < result["dwellTimeS"]:
        raise ValueError("elapsed_shorter_than_dwell")
    expected_id = math.log2(1.0 + result["amplitudeDeg"] / (2.0 * result["toleranceDeg"]))
    if not math.isfinite(expected_id):
        raise ValueError("nonfinite_indexOfDifficulty")
    if not math.isclose(result["indexOfDifficulty"], expected_id, rel_tol=1e-5, abs_tol=1e-5):
        raise ValueError("inconsistent_indexOfDifficulty")
    # Recompute nominal ID from angles, avoiding accumulated float rounding.
    result["indexOfDifficulty"] = expected_id
    result["inputProfileJson"] = canonical_profile(trial.get("inputProfileJson"))
    result["inputSource"] = "human"
    result["report"] = report
    result["row"] = row
    return result


def read_reports(paths: list[str]) -> list[tuple[Any, str, int]]:
    rows = []
    seen_paths: set[Path] = set()
    for filename in paths:
        path = Path(filename).resolve()
        if path in seen_paths:
            raise ValueError(f"Report supplied more than once: {path}")
        seen_paths.add(path)
        try:
            with path.open(encoding="utf-8-sig") as stream:
                report = json.load(stream)
        except (OSError, ValueError) as error:
            raise ValueError(f"Cannot read report {path}: {error}") from error
        if not isinstance(report, dict) or not isinstance(report.get("pitchTrials"), list):
            raise ValueError(f"Report must contain a pitchTrials array: {path}")
        rows.extend((trial, str(path), index) for index, trial in enumerate(report["pitchTrials"]))
    return rows


def identity(trial: Any) -> tuple[str, str] | None:
    if isinstance(trial, dict):
        participant = trial.get("participantId")
        trial_id = trial.get("trialId")
        if isinstance(participant, str) and isinstance(trial_id, str) and participant.strip() and trial_id.strip():
            return participant.strip(), trial_id.strip()
    return None


def filter_trials(rows: list[tuple[Any, str, int]],
                  forbidden_ids: set[tuple[str, str]] | None = None) -> tuple[list[dict], list[dict]]:
    duplicates = Counter(identity(trial) for trial, _, _ in rows)
    accepted, rejected = [], []
    for trial, report, row in rows:
        key = identity(trial)
        try:
            if key and key in (forbidden_ids or set()):
                raise ValueError("training_validation_trial_overlap")
            if key and duplicates[key] > 1:
                raise ValueError("duplicate_trial_id")
            accepted.append(normalize_trial(trial, report, row))
        except ValueError as error:
            trial_id = trial.get("trialId") if isinstance(trial, dict) else None
            rejected.append({"report": report, "row": row,
                             "trialId": trial_id if isinstance(trial_id, str) else None,
                             "reason": str(error)})
    return accepted, rejected


def group_key(trial: dict) -> tuple:
    return tuple(trial[name] for name in (
        "participantId", "conditionId", "direction", "inputSource", "inputProfileJson",
        "dwellTimeS", "rateToleranceDegPerS"))


def group_description(key: tuple) -> dict:
    participant, condition, direction, source, profile, dwell, rate = key
    return {"participantId": participant, "conditionId": condition, "direction": direction,
            "inputSource": source, "inputProfile": json.loads(profile),
            "inputProfileFingerprint": hashlib.sha256(profile.encode("utf-8")).hexdigest()[:16],
            "dwellTimeS": dwell, "rateToleranceDegPerS": rate}


def data_summary(trials: list[dict]) -> dict:
    ids = [trial["indexOfDifficulty"] for trial in trials]
    return {"count": len(trials), "distinctIDs": len({round(value, 6) for value in ids}),
            "minIdBits": min(ids) if ids else None, "maxIdBits": max(ids) if ids else None,
            "meanElapsedS": statistics.fmean(t["elapsedS"] for t in trials) if trials else None}


def adequacy(trials: list[dict], min_id_span: float) -> list[str]:
    summary = data_summary(trials)
    reasons = []
    if summary["count"] < MIN_TRIALS:
        reasons.append(f"need_at_least_{MIN_TRIALS}_trials")
    if summary["distinctIDs"] < MIN_DISTINCT_IDS:
        reasons.append(f"need_at_least_{MIN_DISTINCT_IDS}_distinct_ids")
    if trials and summary["maxIdBits"] - summary["minIdBits"] < min_id_span:
        reasons.append("insufficient_id_span")
    if len(trials) > 1 and statistics.pvariance(t["indexOfDifficulty"] for t in trials) < 1e-12:
        reasons.append("zero_id_variance")
    if len(trials) > 1 and statistics.pvariance(t["elapsedS"] for t in trials) < 1e-12:
        reasons.append("zero_time_variance")
    return reasons


def metrics(trials: list[dict], a: float, b: float) -> dict:
    times = [trial["elapsedS"] for trial in trials]
    predictions = [a + b * trial["indexOfDifficulty"] for trial in trials]
    errors = [predicted - observed for predicted, observed in zip(predictions, times)]
    sse = math.fsum(error * error for error in errors)
    average = statistics.fmean(times)
    sst = math.fsum((observed - average) ** 2 for observed in times)
    return {"rmseSeconds": math.sqrt(sse / len(trials)),
            "rSquared": 1.0 - sse / sst if sst > 1e-12 else None,
            "meanErrorSeconds": statistics.fmean(errors),
            "nonpositivePredictionCount": sum(value <= 0 for value in predictions)}


def fit(trials: list[dict]) -> dict:
    mean_id = statistics.fmean(t["indexOfDifficulty"] for t in trials)
    mean_time = statistics.fmean(t["elapsedS"] for t in trials)
    ss_x = math.fsum((t["indexOfDifficulty"] - mean_id) ** 2 for t in trials)
    ss_xy = math.fsum((t["indexOfDifficulty"] - mean_id) * (t["elapsedS"] - mean_time) for t in trials)
    b = ss_xy / ss_x
    a = mean_time - b * mean_id
    return {"aSeconds": a, "bSecondsPerBit": b, **metrics(trials, a, b)}


def calibrate(training_rows: list[tuple[Any, str, int]], validation_rows: list[tuple[Any, str, int]],
              *, min_id_span: float = 0.5, max_validation_rmse_seconds: float = 0.5,
              max_validation_relative_rmse: float = 0.25) -> dict:
    training, rejected_training = filter_trials(training_rows)
    training_ids = {key for trial, _, _ in training_rows if (key := identity(trial))}
    validation, rejected_validation = filter_trials(validation_rows, training_ids)
    training_groups: dict[tuple, list[dict]] = defaultdict(list)
    validation_groups: dict[tuple, list[dict]] = defaultdict(list)
    for trial in training:
        training_groups[group_key(trial)].append(trial)
    for trial in validation:
        validation_groups[group_key(trial)].append(trial)
    groups = []
    for key, trials in sorted(training_groups.items()):
        reasons = adequacy(trials, min_id_span)
        group = {**group_description(key), **data_summary(trials), "calibrated": False,
                 "requiresValidation": True, "eligibleForManualAdoption": False,
                 "status": "insufficient_data", "reasons": reasons, "fit": None,
                 "validation": None, "configSnippet": None}
        if not reasons:
            candidate = fit(trials)
            group["fit"] = candidate
            if not math.isfinite(candidate["aSeconds"]) or not math.isfinite(candidate["bSecondsPerBit"]):
                reasons.append("nonfinite_coefficients")
            if candidate["bSecondsPerBit"] <= 0:
                reasons.append("nonpositive_slope")
            if candidate["nonpositivePredictionCount"]:
                reasons.append("nonpositive_training_prediction")
            group["status"] = "invalid_fit" if reasons else "candidate"
            if not reasons:
                holdout = validation_groups.get(key, [])
                validation_reasons = adequacy(holdout, min_id_span)
                validation_result = {**data_summary(holdout), "passed": False,
                                     "reasons": validation_reasons}
                if holdout:
                    validation_result.update(metrics(holdout, candidate["aSeconds"], candidate["bSecondsPerBit"]))
                    threshold = max(max_validation_rmse_seconds,
                                    max_validation_relative_rmse * validation_result["meanElapsedS"])
                    validation_result["rmseThresholdSeconds"] = threshold
                    if validation_result["rmseSeconds"] > threshold:
                        validation_reasons.append("validation_rmse_exceeds_threshold")
                    if validation_result["rSquared"] is None or validation_result["rSquared"] < 0:
                        validation_reasons.append("validation_not_better_than_constant_mean")
                    if validation_result["nonpositivePredictionCount"]:
                        validation_reasons.append("nonpositive_validation_prediction")
                group["validation"] = validation_result
                if holdout and not validation_reasons:
                    validation_result["passed"] = True
                    group["requiresValidation"] = False
                    group["eligibleForManualAdoption"] = True
                    group["status"] = "validated_candidate"
                    group["configSnippet"] = {"pitchAcquisition": {
                        "fittsASeconds": candidate["aSeconds"],
                        "fittsBSecondsPerBit": candidate["bSecondsPerBit"],
                        "coefficientsCalibrated": True}}
                elif validation_rows:
                    group["status"] = "validation_failed"
        groups.append(group)
    unmatched = [group_description(key) for key in validation_groups if key not in training_groups]
    return {"schemaVersion": 1, "method": "OLS: elapsedS = aSeconds + bSecondsPerBit * indexOfDifficulty",
            "timingDefinition": "self-paced start to stable completion, including required dwell; no controlled surprise-cue reaction estimate",
            "calibrated": False,
            "requiresValidation": not groups or any(g["requiresValidation"] for g in groups),
            "configUpdated": False,
            "requirements": {"minTrialsPerGroup": MIN_TRIALS, "minDistinctIDs": MIN_DISTINCT_IDS,
                             "minIdSpanBits": min_id_span,
                             "maxValidationRmseSeconds": max_validation_rmse_seconds,
                             "maxValidationRelativeRmse": max_validation_relative_rmse,
                             "validationRmseRule": "RMSE <= max(absolute threshold, relative threshold * mean time), R2 >= 0"},
            "training": {"acceptedCount": len(training), "rejectedCount": len(rejected_training),
                         "rejected": rejected_training},
            "validation": {"acceptedCount": len(validation), "rejectedCount": len(rejected_validation),
                           "rejected": rejected_validation, "unmatchedGroups": unmatched},
            "groups": groups}


def positive_argument(value: str) -> float:
    number = float(value)
    if not math.isfinite(number) or number <= 0:
        raise argparse.ArgumentTypeError("must be a finite positive number")
    return number


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reports", nargs="+", help="training GOMS *-report.json files")
    parser.add_argument("--validation-report", action="append", default=[], metavar="REPORT",
                        help="independent human validation report; repeat for multiple files")
    parser.add_argument("--output", type=Path, help="also save JSON output to this file")
    parser.add_argument("--min-id-span", type=positive_argument, default=0.5, metavar="BITS")
    parser.add_argument("--max-validation-rmse-seconds", type=positive_argument, default=0.5)
    parser.add_argument("--max-validation-relative-rmse", type=positive_argument, default=0.25)
    args = parser.parse_args(argv)
    try:
        training_paths = {Path(path).resolve() for path in args.reports}
        validation_paths = {Path(path).resolve() for path in args.validation_report}
        if training_paths & validation_paths:
            raise ValueError("Training and validation report paths must not overlap")
        if args.output and args.output.resolve() in training_paths | validation_paths:
            raise ValueError("Output must not overwrite an input report")
        result = calibrate(read_reports(args.reports), read_reports(args.validation_report),
                           min_id_span=args.min_id_span,
                           max_validation_rmse_seconds=args.max_validation_rmse_seconds,
                           max_validation_relative_rmse=args.max_validation_relative_rmse)
        serialized = json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False)
        if args.output:
            with args.output.open("w", encoding="utf-8", newline="\n") as stream:
                stream.write(serialized + "\n")
        print(serialized)
        return 0 if any(g["fit"] and g["status"] != "invalid_fit" for g in result["groups"]) else 2
    except (ValueError, OSError) as error:
        parser.error(str(error))
    return 2


if __name__ == "__main__":
    sys.exit(main())
