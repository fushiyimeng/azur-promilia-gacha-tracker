import sys
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
COLLECTOR = ROOT / "collector"
if str(COLLECTOR) not in sys.path:
    sys.path.insert(0, str(COLLECTOR))

import net_import


class NetworkCompletenessTests(unittest.TestCase):
    def test_partial_account_with_empty_pools_is_complete(self):
        counts = {"弦定观测": 30, "羁点观测": 0, "新手观测": 30, "角色常驻": 1, "灵子常驻": 0}
        expected = {1: 30, 2: 0, 8: 30, 9: 1, 10: 0}
        self.assertTrue(net_import.is_complete(counts, expected, {1, 2, 8, 9, 10}))

    def test_missing_empty_pool_response_is_incomplete(self):
        counts = {"弦定观测": 30, "羁点观测": 0, "新手观测": 30, "角色常驻": 1, "灵子常驻": 0}
        expected = {1: 30, 2: 0, 8: 30, 9: 1, 10: 0}
        self.assertFalse(net_import.is_complete(counts, expected, {1, 8, 9}))

    def test_unfinished_pages_is_incomplete(self):
        counts = {"弦定观测": 25, "羁点观测": 0, "新手观测": 30, "角色常驻": 1, "灵子常驻": 0}
        expected = {1: 30, 2: 0, 8: 30, 9: 1, 10: 0}
        self.assertFalse(net_import.is_complete(counts, expected, {1, 2, 8, 9, 10}))

    def test_empty_pools_may_omit_expected_key(self):
        counts = {"弦定观测": 30, "羁点观测": 0, "新手观测": 30, "角色常驻": 1, "灵子常驻": 0}
        expected = {1: 30, 8: 30, 9: 1}
        self.assertTrue(net_import.is_complete(counts, expected, {1, 2, 8, 9, 10}))

    def test_missing_records_when_total_reported_is_incomplete(self):
        counts = {"弦定观测": 0, "羁点观测": 0, "新手观测": 30, "角色常驻": 1, "灵子常驻": 0}
        expected = {1: 30, 2: 0, 8: 30, 9: 1, 10: 0}
        self.assertFalse(net_import.is_complete(counts, expected, {1, 2, 8, 9, 10}))


if __name__ == "__main__":
    unittest.main()
