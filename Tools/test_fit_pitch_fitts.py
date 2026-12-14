"""Synthetic checks for the pitch fit tool; these do not calibrate human data."""

import contextlib
import copy
import io
import json
import math
from pathlib import Path
import tempfile
import unittest

import fit_pitch_fitts as fitter


def make_trial(number, *, amplitude=5.0, tolerance=1.0, a=0.7, b=0.8, **overrides):
    difficulty = math.log2(1 + amplitude / (2 * tolerance))
    result = {"trialId": f"trial-{number}", "participantId": "P01", "conditionId": "250kt-clean",
              "direction": "up", "status": "completed", "manualControl": True,
              "inputSource": "human", "validForCalibration": True,
              "amplitudeDeg": amplitude, "toleranceDeg": tolerance,
              "indexOfDifficulty": difficulty, "elapsedS": a + b * difficulty,
              "dwellTimeS": 0.75, "rateToleranceDegPerS": 1.0,
              "inputProfileJson": '{"stickConnected":true,"profile":{"deadZone":0.05}}'}
    result.update(overrides)
    return result


def make_trials(prefix="train", **overrides):
    return [make_trial(f"{prefix}-{i}", amplitude=amplitude, **overrides)
            for i, amplitude in enumerate([5, 10, 20, 5, 10, 20])]


def rows(trials, report="train-report.json"):
    return [(trial, report, i) for i, trial in enumerate(trials)]


class FitPitchFittsTests(unittest.TestCase):
    def test_exact_ols_and_unvalidated_candidate(self):
        result = fitter.calibrate(rows(make_trials()), [])
        group = result["groups"][0]
        self.assertEqual(group["count"], 6)
        self.assertEqual(group["distinctIDs"], 3)
        self.assertAlmostEqual(group["fit"]["aSeconds"], 0.7)
        self.assertAlmostEqual(group["fit"]["bSecondsPerBit"], 0.8)
        self.assertAlmostEqual(group["fit"]["rmseSeconds"], 0.0)
        self.assertAlmostEqual(group["fit"]["rSquared"], 1.0)
        self.assertEqual(group["status"], "candidate")
        self.assertTrue(group["requiresValidation"])
        self.assertFalse(group["calibrated"])
        self.assertIsNone(group["configSnippet"])

    def test_independent_validation_yields_manual_adoption_snippet(self):
        result = fitter.calibrate(rows(make_trials()), rows(make_trials("holdout"), "holdout.json"))
        group = result["groups"][0]
        self.assertTrue(group["validation"]["passed"])
        self.assertFalse(group["requiresValidation"])
        self.assertTrue(group["eligibleForManualAdoption"])
        self.assertTrue(group["configSnippet"]["pitchAcquisition"]["coefficientsCalibrated"])
        self.assertFalse(result["calibrated"])
        self.assertFalse(result["configUpdated"])

    def test_failed_validation_cannot_produce_snippet(self):
        holdout = make_trials("holdout", a=10.0)
        group = fitter.calibrate(rows(make_trials()), rows(holdout, "holdout.json"))["groups"][0]
        self.assertEqual(group["status"], "validation_failed")
        self.assertIn("validation_rmse_exceeds_threshold", group["validation"]["reasons"])
        self.assertIsNone(group["configSnippet"])

    def test_training_data_cannot_validate_itself_even_in_copied_report(self):
        result = fitter.calibrate(rows(make_trials()), rows(make_trials(), "copied-report.json"))
        self.assertEqual(result["validation"]["acceptedCount"], 0)
        self.assertEqual(result["validation"]["rejectedCount"], 6)
        self.assertTrue(all(t["reason"] == "training_validation_trial_overlap"
                            for t in result["validation"]["rejected"]))
        self.assertFalse(result["groups"][0]["eligibleForManualAdoption"])

    def test_insufficient_count_and_difficulty_levels(self):
        trials = make_trials()[:2]
        group = fitter.calibrate(rows(trials), [])["groups"][0]
        self.assertIn("need_at_least_6_trials", group["reasons"])
        self.assertIn("need_at_least_3_distinct_ids", group["reasons"])
        self.assertIsNone(group["fit"])

    def test_zero_variance_and_too_narrow_span_are_rejected(self):
        trials = [make_trial(i, amplitude=5) for i in range(6)]
        group = fitter.calibrate(rows(trials), [])["groups"][0]
        self.assertIn("zero_id_variance", group["reasons"])
        self.assertIn("zero_time_variance", group["reasons"])
        narrow = [make_trial(i, amplitude=5 + i * 0.001) for i in range(6)]
        group = fitter.calibrate(rows(narrow), [])["groups"][0]
        self.assertIn("insufficient_id_span", group["reasons"])

    def test_human_and_completion_guards(self):
        invalid = [make_trial("aborted", status="aborted"), make_trial("timeout", status="timeout"),
                   make_trial("auto", manualControl=False), make_trial("source", inputSource="autopilot"),
                   make_trial("flag", validForCalibration=False),
                   make_trial("boolean", manualControl=1), make_trial("empty-profile", inputProfileJson="{}")]
        result = fitter.calibrate(rows(invalid), [])
        self.assertEqual(result["training"]["acceptedCount"], 0)
        self.assertEqual(result["training"]["rejectedCount"], len(invalid))

    def test_nonfinite_wrong_id_negative_tolerance_and_missing_metadata_rejected(self):
        invalid = [make_trial("nan", elapsedS=float("nan")),
                   make_trial("inf", amplitudeDeg=float("inf")),
                   make_trial("wrong-id", indexOfDifficulty=99),
                   make_trial("negative-tolerance", toleranceDeg=-1),
                   make_trial("empty-participant", participantId=" "),
                   make_trial("short-dwell", elapsedS=0.1),
                   make_trial("bad-id-type", trialId=float("nan")),
                   make_trial("nonfinite-profile", inputProfileJson='{"gain":NaN}')]
        result = fitter.calibrate(rows(invalid), [])
        self.assertEqual(result["training"]["rejectedCount"], len(invalid))
        # JSON output must never contain non-standard NaN/Infinity values.
        json.dumps(result, allow_nan=False)

    def test_zero_rate_tolerance_is_valid_but_zero_dwell_is_not(self):
        result = fitter.calibrate(rows(make_trials(rateToleranceDegPerS=0)), [])
        self.assertEqual(result["training"]["acceptedCount"], 6)
        result = fitter.calibrate(rows(make_trials(dwellTimeS=0)), [])
        self.assertEqual(result["training"]["acceptedCount"], 0)

    def test_duplicate_trials_are_all_rejected(self):
        trials = make_trials()
        trials.append(copy.deepcopy(trials[0]))
        result = fitter.calibrate(rows(trials), [])
        self.assertEqual(result["training"]["acceptedCount"], 5)
        self.assertEqual(result["training"]["rejectedCount"], 2)

    def test_groups_do_not_mix_settings_or_people(self):
        variants = [{}, {"participantId": "P02"}, {"conditionId": "other-speed"},
                    {"direction": "down"}, {"dwellTimeS": 1.0}, {"rateToleranceDegPerS": 0.5},
                    {"inputProfileJson": '{"stickConnected":false}'}]
        trials = []
        for index, variant in enumerate(variants):
            trials.extend(make_trials(str(index), **variant))
        result = fitter.calibrate(rows(trials), [])
        self.assertEqual(len(result["groups"]), len(variants))
        self.assertTrue(all(group["count"] == 6 for group in result["groups"]))

    def test_profile_key_order_is_not_a_separate_condition(self):
        trials = make_trials()
        trials[0]["inputProfileJson"] = '{"profile":{"deadZone":0.05},"stickConnected":true}'
        self.assertEqual(len(fitter.calibrate(rows(trials), [])["groups"]), 1)

    def test_nonpositive_slope_rejected_but_negative_intercept_allowed(self):
        group = fitter.calibrate(rows(make_trials(a=10, b=-1)), [])["groups"][0]
        self.assertIn("nonpositive_slope", group["reasons"])
        self.assertEqual(group["status"], "invalid_fit")
        group = fitter.calibrate(rows(make_trials(a=-0.2, b=1)), [])["groups"][0]
        self.assertEqual(group["status"], "candidate")
        self.assertAlmostEqual(group["fit"]["aSeconds"], -0.2)

    def test_validation_group_mismatch_does_not_validate(self):
        result = fitter.calibrate(rows(make_trials()), rows(make_trials("holdout", direction="down")))
        self.assertEqual(len(result["validation"]["unmatchedGroups"]), 1)
        self.assertFalse(result["groups"][0]["eligibleForManualAdoption"])

    def test_cli_reads_bom_and_saves_json(self):
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "training.json"
            output = Path(directory) / "coefficients.json"
            report.write_text(json.dumps({"pitchTrials": make_trials()}), encoding="utf-8-sig")
            with contextlib.redirect_stdout(io.StringIO()) as stdout:
                code = fitter.main([str(report), "--output", str(output)])
            self.assertEqual(code, 0)
            self.assertEqual(json.loads(stdout.getvalue()), json.loads(output.read_text(encoding="utf-8")))
            self.assertEqual(len(json.loads(report.read_text(encoding="utf-8-sig"))["pitchTrials"]), 6)

    def test_cli_refuses_input_overwrite_and_same_validation_report(self):
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "training.json"
            content = json.dumps({"pitchTrials": make_trials()})
            report.write_text(content, encoding="utf-8")
            for options in (["--output", str(report)], ["--validation-report", str(report)]):
                with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as error:
                    fitter.main([str(report)] + options)
                self.assertEqual(error.exception.code, 2)
            self.assertEqual(report.read_text(encoding="utf-8"), content)

    def test_cli_empty_old_report_and_invalid_json_errors(self):
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "training.json"
            report.write_text("{}", encoding="utf-8")
            with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                fitter.main([str(report)])
            report.write_text('{"pitchTrials":[]}', encoding="utf-8")
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(fitter.main([str(report)]), 2)


if __name__ == "__main__":
    unittest.main()
