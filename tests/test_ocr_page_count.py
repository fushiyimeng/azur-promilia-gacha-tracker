import sys
import unittest
from pathlib import Path

import cv2
import numpy as np


ROOT = Path(__file__).resolve().parents[1]
COLLECTOR = ROOT / "collector"
if str(COLLECTOR) not in sys.path:
    sys.path.insert(0, str(COLLECTOR))

import ocr_check


class PageCountParsingTests(unittest.TestCase):
    def test_parse_single_page_and_leading_slash(self):
        for texts, expected in (
            (["1"], 1),
            (["/1"], 1),
            (["／1"], 1),
            (["|1"], 1),
            (["1/1"], 1),
            (["1/6"], 6),
            (["6"], 6),
            (["/6"], 6),
            (["0"], 0),
            (["0/0"], 0),
            ([], None),
            (["没有页码"], None),
        ):
            with self.subTest(texts=texts):
                self.assertEqual(ocr_check.parse_page_count(texts), expected)

    def test_high_confidence_reading_wins(self):
        attempts = [[("6", 1.0)], [("6", 0.99)]]
        self.assertEqual(ocr_check.choose_page_count(attempts), 6)

    def test_low_confidence_one_confirmed_twice(self):
        # 真实 1/1 截图的 OCR 分数约为 0.59、0.65、0.40。
        attempts = [[("1", 0.59)], [("1", 0.653)], [("1", 0.399)]]
        self.assertEqual(ocr_check.choose_page_count(attempts), 1)

    def test_single_page_one_with_latest_real_scores(self):
        # 2027-01-02 日服游戏更新后的 1/1 截图分数：0.671、0.362、0.283。
        attempts = [[("1", 0.671)], [("1", 0.362)], [("1", 0.283)]]
        self.assertEqual(ocr_check.choose_page_count(attempts), 1)

    def test_lone_one_above_point_six_is_accepted(self):
        attempts = [[("1", 0.67)], [("", 0.0)], [("", 0.0)]]
        self.assertEqual(ocr_check.choose_page_count(attempts), 1)

    def test_low_confidence_needs_agreement(self):
        self.assertIsNone(ocr_check.choose_page_count([[("1", 0.59)]]))
        self.assertIsNone(ocr_check.choose_page_count([[("1", 0.6)], [("2", 0.6)]]))
        self.assertIsNone(ocr_check.choose_page_count([[("", 0.0)], [("", 0.0)]]))

    def test_high_confidence_beats_low_confidence_consensus(self):
        attempts = [[("1", 0.6)], [("1", 0.65)], [("6", 0.95)]]
        self.assertEqual(ocr_check.choose_page_count(attempts), 6)


class BlankPoolTests(unittest.TestCase):
    def test_blank_crop_is_empty_pool(self):
        img = np.full((51, 66, 3), 211, dtype=np.uint8)
        self.assertEqual(ocr_check.ocr_page_count(img), 0)

    def test_nonblank_crop_without_digits_is_failure_not_empty(self):
        img = np.full((51, 66, 3), 211, dtype=np.uint8)
        img[0:8, 0:30] = 20  # 有墨迹但不在页码位置，不能当成空池
        self.assertIsNone(ocr_check.ocr_page_count(img))


if __name__ == "__main__":
    unittest.main()
