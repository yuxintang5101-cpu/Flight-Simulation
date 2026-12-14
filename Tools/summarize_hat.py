"""Summarize real HAT/touch logs. Does not infer task success or Fitts parameters."""
import argparse
import csv
import json
from pathlib import Path


def summarize(path):
    groups = {}
    previous = {}
    with path.open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            key = (row["mode"], row["display_index"], row["coordinate_space"])
            if key not in groups:
                groups[key] = dict(mode=key[0], display_index=int(key[1]), coordinate_space=key[2],
                    records=0, confirmations=0, unhandled_confirmations=0,
                    path_distance_px=0.0, direction_corrections=0, focus_steps=0,
                    first_elapsed_s=float(row["elapsed_s"]), last_elapsed_s=0.0)
            item = groups[key]
            item["records"] += 1
            item["last_elapsed_s"] = float(row["elapsed_s"])
            if row["event"] == "confirm":
                item["confirmations"] += 1
                item["unhandled_confirmations"] += row["handled"] != "1"
            # Cumulative counters reset on every screen/display transition.
            counter_key = (key, row["screen"])
            distance, corrections = float(row["path_distance_px"]), int(row["direction_corrections"])
            steps = int(row.get("focus_step_count") or 0)
            old_distance, old_corrections, old_steps = previous.get(counter_key, (0, 0, 0))
            if row["event"] == "context":
                old_distance, old_corrections, old_steps = 0, 0, 0
            item["path_distance_px"] += distance - old_distance if distance >= old_distance else distance
            item["direction_corrections"] += corrections - old_corrections if corrections >= old_corrections else corrections
            item["focus_steps"] += steps - old_steps if steps >= old_steps else steps
            previous[counter_key] = distance, corrections, steps
    for item in groups.values():
        count = item["confirmations"]
        item["unhandled_confirmation_rate"] = item["unhandled_confirmations"] / count if count else None
        item["observed_span_s"] = item["last_elapsed_s"] - item["first_elapsed_s"]
        item["path_distance_px"] = round(item["path_distance_px"], 4)
    return {"source": str(path.resolve()), "groups": list(groups.values()),
            "definitions": {"unhandled_confirmation_rate": "Pointer did not hit an enabled control; not task error rate.",
                            "direction_corrections": "Changes of nonzero input direction; not validated overshoot count.",
                            "focus_steps": "Selection changes between usable controls. For hat_focus, path_distance_px sums jumps between control centers, not a freely moving cursor trajectory.",
                            "observed_span_s": "Span of logged events; not task completion or target acquisition time."}}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path, help="interactions.csv or its session directory")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    source = args.log / "interactions.csv" if args.log.is_dir() else args.log
    report = summarize(source)
    output = args.output or source.with_name("interaction-statistics.json")
    output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(output.resolve())


if __name__ == "__main__":
    main()
