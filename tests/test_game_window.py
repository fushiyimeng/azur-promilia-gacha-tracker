import ast
import importlib
import sys
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
COLLECTOR = ROOT / "collector"
if str(COLLECTOR) not in sys.path:
    sys.path.insert(0, str(COLLECTOR))

import game_window


class GameWindowDetectionTests(unittest.TestCase):
    def test_required_exports_match_collector_imports(self):
        required = set()
        for name in ("collect.py", "main.py"):
            tree = ast.parse((COLLECTOR / name).read_text(encoding="utf-8"))
            for node in ast.walk(tree):
                if isinstance(node, ast.ImportFrom) and node.module == "game_window":
                    required.update(alias.name for alias in node.names)
        self.assertIn("enable_dpi_awareness", required)
        for name in sorted(required):
            self.assertTrue(callable(getattr(game_window, name, None)), name)

    def test_enable_dpi_awareness_runs(self):
        game_window.enable_dpi_awareness()

    def test_collect_module_can_be_imported(self):
        module = importlib.import_module("collect")
        self.assertTrue(callable(module.run))

    def test_regional_executable_names(self):
        for path in (
            r"D:\AzurPromilia\AzurPromilia_Game\AzurPromilia.exe",
            r"D:\YostarGames\AZUPRO_JP\AzurPromiliaJP.exe",
            r"D:\Games\AzurPromilia_TC_game\AzurPromiliaTC.exe",
            r"D:\Games\AzurPromilia_TC_game\AzurPromilia_TC.exe",
            r"D:\Games\AzurPromilia_TC_game\AzurPromiliaGlobal.exe",
            r"D:\Games\AZUPRO_KR\AzurPromiliaKR.exe",
            r"D:\YostarGames\AZUPRO_JP\SomeGame.exe",
        ):
            self.assertTrue(game_window.is_game_executable(path), path)

    def test_helpers_are_not_game(self):
        for path in (
            r"D:\YostarGames\AZUPRO_JP_Gamelauncher\AZUPRO_JP_Gamelauncher.exe",
            r"D:\Games\AzurPromilia_TC_game\AzurPromilia_TC_Gamelauncher.exe",
            r"D:\Games\AzurPromilia_Game\launcher.exe",
            r"D:\Tools\AzurPromiliaModManager\AzurPromiliaModManager.exe",
            r"D:\Games\AzurPromilia_Game\UnityCrashHandler64.exe",
            r"D:\Games\AzurPromilia_Game\ACE-Guard Client.exe",
            r"C:\Windows\System32\notepad.exe",
        ):
            self.assertFalse(game_window.is_game_executable(path), path)

    def test_localized_titles(self):
        for title in ("Azur Promilia", "アズールプロミリア", "蓝色星原：旅谣", "아주르 프로밀리아"):
            self.assertTrue(game_window.is_game_title(title, r"D:\Games\Unknown\game.exe"), title)
        self.assertFalse(game_window.is_game_title("Azur Promilia Wiki - Chrome", r"C:\Chrome\chrome.exe"))
        self.assertFalse(game_window.is_game_title("Azur Promilia Launcher", r"D:\Games\launcher.exe"))


if __name__ == "__main__":
    unittest.main()
