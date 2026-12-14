import csv
import tempfile
import unittest
from pathlib import Path
from summarize_hat import summarize


class HatStatisticsTests(unittest.TestCase):
    def report(self, rows):
        columns = ["mode", "display_index", "coordinate_space", "screen", "event", "elapsed_s",
                   "path_distance_px", "direction_corrections", "handled"]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "interactions.csv"
            with path.open("w", encoding="utf-8", newline="") as stream:
                writer = csv.writer(stream)
                writer.writerow(columns)
                writer.writerows(rows)
            return summarize(path)["groups"]

    def test_context_reset_preserves_total_when_new_segment_is_longer(self):
        rows = [
            ["hat", 0, "screen_bottom_left", "Home", "sample", 1, 8, 1, 0],
            ["hat", 0, "screen_bottom_left", "Home", "context_end", 2, 16, 2, 0],
            ["hat", 0, "screen_bottom_left", "Home", "context", 3, 0, 0, 0],
            ["hat", 0, "screen_bottom_left", "Home", "sample", 4, 24, 3, 0],
        ]
        result = self.report(rows)[0]
        self.assertEqual(result["path_distance_px"], 40)
        self.assertEqual(result["direction_corrections"], 5)
        self.assertIsNone(result["unhandled_confirmation_rate"])

    def test_confirmations_exclude_samples_and_separate_input_modes(self):
        rows = [
            ["hat", 1, "mfd", "Flying", "sample", 1, 8, 0, 0],
            ["hat", 1, "mfd", "Flying", "confirm", 2, 8, 0, 1],
            ["hat", 1, "mfd", "Flying", "confirm", 3, 8, 0, 0],
            ["touch", 1, "mfd", "Flying", "confirm", 4, 0, 0, 1],
        ]
        hat, touch = self.report(rows)
        self.assertEqual(hat["confirmations"], 2)
        self.assertEqual(hat["unhandled_confirmation_rate"], .5)
        self.assertEqual(hat["path_distance_px"], 8)
        self.assertEqual(touch["confirmations"], 1)
        self.assertEqual(touch["unhandled_confirmation_rate"], 0)

    def test_distances_from_different_coordinate_spaces_are_not_added(self):
        rows = [
            ["hat", 0, "screen_bottom_left", "Home", "sample", 1, 80, 0, 0],
            ["hat", 1, "mfd", "Flying", "sample", 2, 160, 0, 0],
        ]
        result = self.report(rows)
        self.assertEqual(len(result), 2)
        self.assertEqual([item["path_distance_px"] for item in result], [80, 160])

    def test_focus_steps_remain_separate_from_pointer_samples(self):
        columns=["mode","display_index","coordinate_space","screen","event","elapsed_s",
                 "path_distance_px","direction_corrections","handled","focus_step_count"]
        with tempfile.TemporaryDirectory() as directory:
            path=Path(directory)/"interactions.csv"
            with path.open("w",encoding="utf-8",newline="") as stream:
                writer=csv.writer(stream);writer.writerow(columns)
                writer.writerows([
                    ["hat_focus",0,"screen_bottom_left","Home","navigate",1,160,0,1,1],
                    ["hat_focus",0,"screen_bottom_left","Home","confirm",2,160,0,1,1],
                    ["hat_focus",0,"screen_bottom_left","Home","context",3,0,0,0,0],
                    ["hat_focus",0,"screen_bottom_left","Home","navigate",4,320,0,1,2],
                    ["touch",0,"screen_bottom_left","Home","confirm",5,0,0,1,0]])
            focus,touch=summarize(path)["groups"]
            self.assertEqual(focus["focus_steps"],3)
            self.assertEqual(focus["path_distance_px"],480)
            self.assertEqual(touch["focus_steps"],0)


if __name__ == "__main__":
    unittest.main()
