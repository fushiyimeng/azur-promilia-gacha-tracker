"""Offline checks for packaging/make_update_patch.py.

Run: python -B tests/test_update_patch.py
"""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "packaging" / "make_update_patch.py"
sys.path.insert(0, str(SCRIPT.parent))
import make_update_patch  # noqa: E402

MANIFEST_NAME = "GachaDesktop-manifest-lite-v1.5.0.json"
DELTA_NAME = "GachaDesktop-delta-lite-from-1.4.1-to-1.5.0.zip"


def write_file(root: Path, relative: str, content: bytes | str) -> None:
    path = root / Path(*relative.split("/"))
    path.parent.mkdir(parents=True, exist_ok=True)
    data = content.encode("utf-8") if isinstance(content, str) else content
    path.write_bytes(data)


def make_package(base: Path, files: dict[str, bytes | str], wrapper: str | None = None) -> Path:
    root = base if wrapper is None else base / wrapper
    root.mkdir(parents=True, exist_ok=True)
    for relative, content in files.items():
        write_file(root, relative, content)
    return root


def zip_directory(source: Path, destination: Path) -> Path:
    destination.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(destination, "w", zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(source.rglob("*")):
            if path.is_file():
                archive.write(path, path.relative_to(source).as_posix())
    return destination


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def read_manifest(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def run_cli(*arguments: str | Path) -> subprocess.CompletedProcess[str]:
    env = dict(os.environ)
    env["PYTHONUTF8"] = "1"
    env["PYTHONIOENCODING"] = "utf-8"
    return subprocess.run(
        [sys.executable, "-B", str(SCRIPT), *[str(arg) for arg in arguments]],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        env=env,
    )


def base_fixture() -> dict[str, bytes]:
    return {
        "GachaDesktop.exe": b"exe-base-1.4.1",
        "Start.cmd": b"@echo off\r\necho start\r\n",
        "runtime/dotnet/keep.dll": b"keep-dll",
        "runtime/dotnet/old.dll": b"removed-dll",
        "docs/说明 文档.txt": "旧版说明\n".encode("utf-8"),
        "resources/立绘/角色一.png": b"old-png-bytes",
        "resources/立绘/未变.png": b"same-png-bytes",
        "local-state/settings.json": b'{"uid":"old"}',
        "local-state/net/snapshot.bin": b"old-net-snapshot",
        "collector/__pycache__/acme.cpython-313.pyc": b"old-pycache",
        "collector/legacy.pyc": b"old-pyc",
        "Thumbs.db": b"old-thumbs",
        "collector/local_mitm_error.log": b"old-runtime-log",
        "resources/.DS_Store": b"old-ds",
        "update-manifest.json": b'{"format":1,"stale":true}',
    }


def target_fixture() -> dict[str, bytes]:
    return {
        "GachaDesktop.exe": b"exe-target-1.5.0",
        "Start.cmd": b"@echo off\r\necho start\r\n",
        "runtime/dotnet/keep.dll": b"keep-dll",
        "runtime/dotnet/new.dll": b"new-dll",
        "docs/说明 文档.txt": "新版说明\n".encode("utf-8"),
        "resources/立绘/角色一.png": b"new-png-bytes",
        "resources/立绘/新角色.png": b"new-role-png",
        "resources/立绘/未变.png": b"same-png-bytes",
        "local-state/settings.json": b'{"uid":"new"}',
        "local-state/net/snapshot.bin": b"new-net-snapshot",
        "local-state/accounts.json": b"{}",
        "collector/__pycache__/acme.cpython-313.pyc": b"new-pycache",
        "collector/new.pyc": b"new-pyc",
        "Thumbs.db": b"new-thumbs",
        "collector/local_mitm_error.log": b"new-runtime-log",
        ".DS_Store": b"new-ds",
        "update-manifest.json": b'{"format":1,"stale":true}',
    }


def included(files: dict[str, bytes]) -> dict[str, bytes]:
    return {path: data for path, data in files.items() if not make_update_patch.is_excluded(path)}


class UpdatePackagingTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory(prefix="gacha-manifest-test-")
        self.addCleanup(self._temp.cleanup)
        self.tmp = Path(self._temp.name)

    def make(self, name: str, files: dict[str, bytes | str], wrapper: str | None = None) -> Path:
        return make_package(self.tmp / name, files, wrapper=wrapper)

    def cli(self, *arguments: str | Path) -> subprocess.CompletedProcess[str]:
        return run_cli(*arguments)

    def _write_zip(self, path: Path, entries: dict[str, bytes]) -> Path:
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
            for name, data in entries.items():
                archive.writestr(name, data)
        return path

    def _simple_packages(self) -> tuple[Path, Path]:
        old_root = self.make("old", {"GachaDesktop.exe": b"exe-old", "x.txt": b"same"})
        new_root = self.make("new", {"GachaDesktop.exe": b"exe-new", "x.txt": b"same"})
        return old_root, new_root

    def _write_changes(
        self,
        name: str,
        *,
        fixes: list[str] | None = None,
        features: list[str] | None = None,
    ) -> Path:
        payload: dict[str, object] = {}
        if fixes is not None:
            payload["fixes"] = fixes
        if features is not None:
            payload["features"] = features
        path = self.tmp / name
        path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
        return path

    def test_manifest_and_delta_content(self) -> None:
        base = base_fixture()
        target = target_fixture()
        base_included = included(base)
        target_included = included(target)
        expected_files = sorted(target_included)
        expected_delta = sorted(
            path for path, data in target_included.items() if base_included.get(path) != data
        )
        self.assertEqual(
            expected_delta,
            sorted([
                "GachaDesktop.exe",
                "docs/说明 文档.txt",
                "resources/立绘/新角色.png",
                "resources/立绘/角色一.png",
                "runtime/dotnet/new.dll",
            ]),
        )
        old_root = self.make("old", base, wrapper="GachaDesktop-win-x64-lite-1.4.1")
        new_root = self.make("new", target, wrapper="GachaDesktop-win-x64-lite-1.5.0")
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root.parent,
            "--new", new_root.parent,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / MANIFEST_NAME
        delta_path = out / DELTA_NAME
        self.assertEqual(sorted(path.name for path in out.iterdir()), sorted([MANIFEST_NAME, DELTA_NAME]))
        manifest = read_manifest(manifest_path)
        self.assertEqual(
            list(manifest),
            ["format", "version", "edition", "base", "revision", "fixes", "features", "files", "delta"],
        )
        self.assertEqual(manifest["format"], 1)
        self.assertEqual(manifest["version"], "1.5.0")
        self.assertEqual(manifest["edition"], "lite")
        self.assertEqual(manifest["base"], "1.4.1")
        self.assertEqual(manifest["revision"], 1)
        self.assertEqual(manifest["fixes"], [])
        self.assertEqual(manifest["features"], [])
        self.assertEqual([item["path"] for item in manifest["files"]], expected_files)
        for item in manifest["files"]:
            self.assertEqual(list(item), ["path", "sha256", "size"])
            data = target_included[item["path"]]
            self.assertEqual(item["sha256"], sha256_bytes(data))
            self.assertEqual(item["size"], len(data))
        delta = manifest["delta"]
        self.assertEqual(delta["asset"], DELTA_NAME)
        self.assertEqual(delta["files"], expected_delta)
        self.assertNotIn("runtime/dotnet/old.dll", delta["files"])
        for excluded in (
            "local-state/settings.json",
            "local-state/accounts.json",
            "update-manifest.json",
            "collector/new.pyc",
            "collector/__pycache__/acme.cpython-313.pyc",
            "Thumbs.db",
            ".DS_Store",
            "collector/local_mitm_error.log",
        ):
            self.assertNotIn(excluded, expected_files)
            self.assertNotIn(excluded, delta["files"])
        with zipfile.ZipFile(delta_path) as archive:
            self.assertEqual(archive.namelist(), [f"files/{path}" for path in expected_delta])
            for path in expected_delta:
                self.assertEqual(archive.read(f"files/{path}"), target_included[path])
            self.assertNotIn("files/runtime/dotnet/old.dll", archive.namelist())
            self.assertNotIn("files/update-manifest.json", archive.namelist())
            self.assertNotIn("files/collector/local_mitm_error.log", archive.namelist())
        # 未指定 --write-manifest 时，目标包内已有的旧 update-manifest.json 不会被改动。
        self.assertEqual((new_root / "update-manifest.json").read_bytes(), target["update-manifest.json"])
        self.assertEqual(make_update_patch.verify_outputs(manifest_path, manifest, delta_path), manifest)

    def test_write_manifest_into_directory_and_exclusion(self) -> None:
        old_root = self.make("old", base_fixture(), wrapper="GachaDesktop-win-x64-lite-1.4.1")
        new_root = self.make("new", target_fixture(), wrapper="GachaDesktop-win-x64-lite-1.5.0")
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root.parent,
            "--new", new_root.parent,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
            "--write-manifest",
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / MANIFEST_NAME
        package_manifest = new_root / "update-manifest.json"
        self.assertTrue(package_manifest.is_file())
        self.assertEqual(package_manifest.read_bytes(), manifest_path.read_bytes())
        manifest = read_manifest(package_manifest)
        paths = {item["path"] for item in manifest["files"]}
        self.assertNotIn("update-manifest.json", paths)
        self.assertNotIn("update-manifest.json", manifest["delta"]["files"])
        with zipfile.ZipFile(out / manifest["delta"]["asset"]) as archive:
            self.assertNotIn("files/update-manifest.json", archive.namelist())
        self.assertIn("已写入目标包清单", proc.stdout)
        # 再次运行（不带 --write-manifest）：新包里的 update-manifest.json 不进入清单或增量包。
        out2 = self.tmp / "dist2"
        proc2 = self.cli(
            "--old", old_root.parent,
            "--new", new_root.parent,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out2,
        )
        self.assertEqual(proc2.returncode, 0, proc2.stderr)
        manifest2 = read_manifest(out2 / MANIFEST_NAME)
        self.assertEqual(manifest2["files"], manifest["files"])
        self.assertEqual(manifest2["delta"], manifest["delta"])
        self.assertEqual((out2 / DELTA_NAME).read_bytes(), (out / DELTA_NAME).read_bytes())
        self.assertEqual(package_manifest.read_bytes(), manifest_path.read_bytes())

    def test_write_manifest_with_zip_input_is_not_modified(self) -> None:
        target = {
            "GachaDesktop.exe": b"exe-1.5.0",
            "Start.cmd": b"start",
            "update-manifest.json": b'{"format":1,"stale":true}',
        }
        new_root = self.make("new", target, wrapper="GachaDesktop-win-x64-lite-1.5.0")
        new_zip = zip_directory(new_root.parent, self.tmp / "new.zip")
        before = hashlib.sha256(new_zip.read_bytes()).hexdigest()
        with zipfile.ZipFile(new_zip) as archive:
            names_before = archive.namelist()
        out = self.tmp / "dist"
        proc = self.cli(
            "--new", new_zip,
            "--edition", "lite",
            "--to-version", "1.5.0",
            "--output-dir", out,
            "--write-manifest",
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(hashlib.sha256(new_zip.read_bytes()).hexdigest(), before)
        with zipfile.ZipFile(new_zip) as archive:
            self.assertEqual(archive.namelist(), names_before)
        self.assertIn("update-manifest.json", proc.stdout)
        self.assertIn("全量包", proc.stdout)
        self.assertIn("原 zip 未被修改", proc.stdout)
        manifest_path = out / "GachaDesktop-manifest-lite-v1.5.0.json"
        self.assertEqual(sorted(path.name for path in out.iterdir()), [manifest_path.name])
        manifest = read_manifest(manifest_path)
        self.assertEqual([item["path"] for item in manifest["files"]], ["GachaDesktop.exe", "Start.cmd"])
        self.assertIsNone(manifest["delta"])

    def test_first_release_without_old(self) -> None:
        target = {
            "GachaDesktop.exe": b"exe-1.5.0",
            "Start.cmd": b"start",
            "resources/立绘/新角色.png": b"png",
            "local-state/settings.json": b"state",
            "update-manifest.json": b"stale",
            "Thumbs.db": b"thumbs",
        }
        new_root = self.make("new", target, wrapper="GachaDesktop-win-x64-netonly-1.5.0")
        out = self.tmp / "dist"
        proc = self.cli(
            "--new", new_root.parent,
            "--edition", "netonly",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / "GachaDesktop-manifest-netonly-v1.5.0.json"
        self.assertEqual(sorted(path.name for path in out.iterdir()), [manifest_path.name])
        manifest = read_manifest(manifest_path)
        self.assertEqual(manifest["format"], 1)
        self.assertEqual(manifest["version"], "1.5.0")
        self.assertEqual(manifest["edition"], "netonly")
        self.assertEqual(manifest["base"], "1.5.0")
        self.assertIsNone(manifest["delta"])
        expected_paths = sorted(["GachaDesktop.exe", "Start.cmd", "resources/立绘/新角色.png"])
        self.assertEqual([item["path"] for item in manifest["files"]], expected_paths)
        for item in manifest["files"]:
            data = target[item["path"]]
            self.assertEqual(item["sha256"], sha256_bytes(data))
            self.assertEqual(item["size"], len(data))
        # 不传 --old 却传了 --from-version：base 仍取 --to-version，且不生成 delta。
        out2 = self.tmp / "dist2"
        proc2 = self.cli(
            "--new", new_root.parent,
            "--edition", "netonly",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out2,
        )
        self.assertEqual(proc2.returncode, 0, proc2.stderr)
        manifest2 = read_manifest(out2 / manifest_path.name)
        self.assertEqual(manifest2["base"], "1.5.0")
        self.assertIsNone(manifest2["delta"])
        self.assertFalse((out2 / "GachaDesktop-delta-netonly-from-1.4.1-to-1.5.0.zip").exists())
        self.assertIn("忽略 --from-version", proc2.stdout)

    def test_no_difference_and_deletion_only_produce_no_delta(self) -> None:
        target = {
            "GachaDesktop.exe": b"exe",
            "Start.cmd": b"start",
            "resources/立绘/角色一.png": b"png",
            "update-manifest.json": b"manifest-old",
        }
        old_with_deletion = {
            **target,
            "old-only.txt": b"bye",
            "runtime/old.dll": b"old",
            "local-state/old.json": b"old-state",
        }
        old_root = self.make("old", old_with_deletion)
        new_root = self.make("new", target)
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / MANIFEST_NAME
        self.assertEqual(sorted(path.name for path in out.iterdir()), [manifest_path.name])
        manifest = read_manifest(manifest_path)
        self.assertEqual(manifest["base"], "1.4.1")
        self.assertIsNone(manifest["delta"])
        self.assertEqual(
            [item["path"] for item in manifest["files"]],
            sorted(["GachaDesktop.exe", "Start.cmd", "resources/立绘/角色一.png"]),
        )
        self.assertFalse((out / DELTA_NAME).exists())
        # 完全相同的新旧目录：无差异，不生成增量包。
        same_old = self.make("same-old", target)
        out2 = self.tmp / "dist2"
        proc2 = self.cli(
            "--old", same_old,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out2,
        )
        self.assertEqual(proc2.returncode, 0, proc2.stderr)
        manifest2 = read_manifest(out2 / manifest_path.name)
        self.assertIsNone(manifest2["delta"])
        self.assertEqual(sorted(path.name for path in out2.iterdir()), [manifest_path.name])

    def test_runtime_error_log_is_excluded_from_manifest_and_delta(self) -> None:
        common = {
            "GachaDesktop.exe": b"exe",
            "Start.cmd": b"start",
        }
        base = {
            **common,
            "collector/local_mitm_error.log": b"old runtime log",
            "collector/sub/local_mitm_error.log": b"old nested log",
            "resources/日志/LOCAL_MITM_ERROR.LOG": b"old chinese nested log",
        }
        target = {
            **common,
            "collector/local_mitm_error.log": b"new runtime log",
            "collector/sub/local_mitm_error.log": b"new nested log",
            "resources/日志/LOCAL_MITM_ERROR.LOG": b"new chinese nested log",
            "collector/LOCAL_MITM_ERROR.LOG": b"new uppercase same-dir log",
            "nested/Local_Mitm_Error.log": b"new other nested log",
        }
        for path in (
            "collector/local_mitm_error.log",
            "collector/LOCAL_MITM_ERROR.LOG",
            "collector/sub/Local_Mitm_Error.log",
            "nested/Local_Mitm_Error.log",
        ):
            self.assertTrue(make_update_patch.is_excluded(path))
        self.assertFalse(make_update_patch.is_excluded("collector/other.log"))
        old_root = self.make("old", base)
        new_root = self.make("new", target)
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / MANIFEST_NAME
        self.assertEqual(sorted(path.name for path in out.iterdir()), [manifest_path.name])
        manifest = read_manifest(manifest_path)
        self.assertEqual(
            [item["path"] for item in manifest["files"]],
            ["GachaDesktop.exe", "Start.cmd"],
        )
        self.assertIsNone(manifest["delta"])
        self.assertFalse((out / DELTA_NAME).exists())

    def test_sha256sums_replaces_manifest_and_delta_lines_and_preserves_others(self) -> None:
        old_root, new_root = self._simple_packages()
        out = self.tmp / "dist"
        out.mkdir()
        other_full = "a" * 64 + "  GachaDesktop-win-x64-lite-1.5.0.zip"
        other_full2 = "b" * 64 + "  GachaDesktop-win-x64-full-1.5.0.zip"
        old_manifest_line = "c" * 64 + f"  {MANIFEST_NAME}"
        old_delta_line = "d" * 64 + f"  {DELTA_NAME}"
        comment = "# release checksums"
        sums = out / "SHA256SUMS.txt"
        initial = "\ufeff" + "\r\n".join([comment, other_full, "", old_manifest_line, old_delta_line, other_full2]) + "\r\n"
        sums.write_bytes(initial.encode("utf-8"))
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
            "--sha256sums", sums,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_digest = hashlib.sha256((out / MANIFEST_NAME).read_bytes()).hexdigest()
        delta_digest = hashlib.sha256((out / DELTA_NAME).read_bytes()).hexdigest()
        raw = sums.read_bytes()
        self.assertFalse(raw.startswith(b"\xef\xbb\xbf"))
        decoded = raw.decode("utf-8")
        self.assertIn("\r\n", decoded)
        lines = decoded.split("\r\n")
        self.assertEqual(lines[0], comment)
        self.assertEqual(lines[1], other_full)
        self.assertEqual(lines[2], "")
        self.assertEqual(lines[3], f"{manifest_digest}  {MANIFEST_NAME}")
        self.assertEqual(lines[4], f"{delta_digest}  {DELTA_NAME}")
        self.assertEqual(lines[5], other_full2)
        self.assertEqual(lines[6], "")
        self.assertEqual(decoded.count(MANIFEST_NAME), 1)
        self.assertEqual(decoded.count(DELTA_NAME), 1)
        parsed: dict[str, str] = {}
        for line in decoded.split("\n"):
            parts = line.strip().split()
            if len(parts) >= 2:
                parsed[" ".join(parts[1:]).lstrip("*")] = parts[0]
        self.assertEqual(parsed[MANIFEST_NAME], manifest_digest)
        self.assertEqual(parsed[DELTA_NAME], delta_digest)
        self.assertEqual(parsed["GachaDesktop-win-x64-lite-1.5.0.zip"], "a" * 64)

    def test_sha256sums_appends_missing_lines_and_creates_file(self) -> None:
        old_root, new_root = self._simple_packages()
        out = self.tmp / "dist"
        out.mkdir()
        sums = out / "SHA256SUMS.txt"
        existing = "# header\n" + "e" * 64 + "  GachaDesktop-win-x64-lite-1.5.0.zip"
        sums.write_bytes(existing.encode("utf-8"))
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
            "--sha256sums", sums,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_digest = hashlib.sha256((out / MANIFEST_NAME).read_bytes()).hexdigest()
        delta_digest = hashlib.sha256((out / DELTA_NAME).read_bytes()).hexdigest()
        expected = (
            existing
            + "\n"
            + f"{manifest_digest}  {MANIFEST_NAME}\n"
            + f"{delta_digest}  {DELTA_NAME}\n"
        )
        self.assertEqual(sums.read_text(encoding="utf-8"), expected)
        # 校验文件不存在时新建，只写本次产物；不传 --old 时只写 manifest 行。
        out2 = self.tmp / "dist2"
        out2.mkdir()
        sums2 = out2 / "SHA256SUMS.txt"
        proc2 = self.cli(
            "--new", new_root,
            "--edition", "lite",
            "--to-version", "1.5.0",
            "--output-dir", out2,
            "--sha256sums", sums2,
        )
        self.assertEqual(proc2.returncode, 0, proc2.stderr)
        manifest_path2 = out2 / MANIFEST_NAME
        manifest_digest2 = hashlib.sha256(manifest_path2.read_bytes()).hexdigest()
        self.assertEqual(sums2.read_text(encoding="utf-8"), f"{manifest_digest2}  {MANIFEST_NAME}\n")

    def test_zip_inputs_auto_locate_and_are_not_modified(self) -> None:
        base = {
            "GachaDesktop.exe": b"old-exe",
            "same.txt": b"same",
            "removed.txt": b"removed",
            "中文/旧.txt": "旧内容".encode("utf-8"),
        }
        target = {
            "GachaDesktop.exe": b"new-exe",
            "same.txt": b"same",
            "中文/旧.txt": "旧内容改".encode("utf-8"),
            "中文/新增 文件.txt": "新内容".encode("utf-8"),
        }
        old_root = self.make("old-src", base, wrapper="GachaDesktop-win-x64-lite-1.4.1")
        new_root = self.make("new-src", target, wrapper="GachaDesktop-win-x64-lite-1.5.0")
        old_zip = zip_directory(old_root.parent, self.tmp / "old.zip")
        new_zip = zip_directory(new_root.parent, self.tmp / "new.zip")
        old_hash = hashlib.sha256(old_zip.read_bytes()).hexdigest()
        new_hash = hashlib.sha256(new_zip.read_bytes()).hexdigest()
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_zip,
            "--new", new_zip,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(hashlib.sha256(old_zip.read_bytes()).hexdigest(), old_hash)
        self.assertEqual(hashlib.sha256(new_zip.read_bytes()).hexdigest(), new_hash)
        manifest = read_manifest(out / MANIFEST_NAME)
        self.assertEqual([item["path"] for item in manifest["files"]], sorted(target))
        expected_delta = sorted(["GachaDesktop.exe", "中文/新增 文件.txt", "中文/旧.txt"])
        self.assertEqual(manifest["delta"]["files"], expected_delta)
        with zipfile.ZipFile(out / manifest["delta"]["asset"]) as archive:
            self.assertEqual(archive.namelist(), [f"files/{path}" for path in expected_delta])
            self.assertEqual(archive.read("files/中文/新增 文件.txt"), target["中文/新增 文件.txt"])
            self.assertNotIn("files/removed.txt", archive.namelist())

    def test_zip_path_traversal_and_symlinks_are_rejected(self) -> None:
        malicious_names = [
            "../escape.txt",
            r"..\escape.txt",
            "sub/../../escape.txt",
            "/abs.txt",
            "C:/abs.txt",
            r"\\server\share\x.txt",
        ]
        for index, member in enumerate(malicious_names):
            with self.subTest(member=member):
                archive_path = self.tmp / f"evil-{index}.zip"
                with zipfile.ZipFile(archive_path, "w") as archive:
                    archive.writestr(member, b"evil")
                dest = self.tmp / f"extract-{index}"
                with self.assertRaises(make_update_patch.PatchError):
                    make_update_patch.safe_extract_zip(archive_path, dest)
                self.assertEqual([path for path in dest.rglob("*") if path.is_file()], [])
        symlink_zip = self.tmp / "symlink.zip"
        info = zipfile.ZipInfo("link")
        info.create_system = 3
        info.external_attr = (stat.S_IFLNK | 0o777) << 16
        with zipfile.ZipFile(symlink_zip, "w") as archive:
            archive.writestr(info, "../escape.txt")
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.safe_extract_zip(symlink_zip, self.tmp / "symlink-extract")
        bad_zip = self.tmp / "bad-package.zip"
        with zipfile.ZipFile(bad_zip, "w") as archive:
            archive.writestr("GachaDesktop.exe", b"exe")
            archive.writestr("../escape.txt", b"evil")
        good = self.make("good", {"GachaDesktop.exe": b"exe", "same.txt": b"same"})
        out = self.tmp / "out-bad"
        proc = self.cli(
            "--old", bad_zip,
            "--new", good,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertNotEqual(proc.returncode, 0)
        self.assertRegex(proc.stderr, "[\u4e00-\u9fff]")
        self.assertFalse(out.exists())

    def test_self_check_rejects_manifest_and_delta_mismatches(self) -> None:
        old_root = self.make("old", {"GachaDesktop.exe": b"old", "keep.txt": b"same"})
        new_root = self.make("new", {"GachaDesktop.exe": b"new", "keep.txt": b"same"})
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / MANIFEST_NAME
        delta_path = out / DELTA_NAME
        manifest = read_manifest(manifest_path)
        self.assertEqual(make_update_patch.verify_outputs(manifest_path, manifest, delta_path), manifest)
        tampered = dict(manifest)
        tampered["version"] = "1.4.1"
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.verify_manifest_file(manifest_path, expected_manifest=tampered)
        bad = json.loads(json.dumps(manifest))
        bad["extra"] = 1
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        for bad_path in (
            "../escape.txt",
            "local-state/settings.json",
            "update-manifest.json",
            "collector/a.pyc",
            "collector/local_mitm_error.log",
            "collector/LOCAL_MITM_ERROR.LOG",
            "Thumbs.db",
        ):
            bad = json.loads(json.dumps(manifest))
            bad["files"][0]["path"] = bad_path
            with self.assertRaises(make_update_patch.PatchError):
                make_update_patch.validate_manifest(bad)
        bad = json.loads(json.dumps(manifest))
        bad["delta"]["asset"] = "wrong.zip"
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        bad = json.loads(json.dumps(manifest))
        bad["base"] = "2.0.0"
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        with zipfile.ZipFile(delta_path) as archive:
            original_entries = {name: archive.read(name) for name in archive.namelist()}
        extra_zip = self._write_zip(self.tmp / "extra-delta.zip", {**original_entries, "files/extra.txt": b"extra"})
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.verify_delta_zip(extra_zip, manifest)
        tampered_entries = dict(original_entries)
        first_name = next(iter(tampered_entries))
        tampered_entries[first_name] = b"tampered"
        tampered_zip = self._write_zip(self.tmp / "tampered-delta.zip", tampered_entries)
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.verify_delta_zip(tampered_zip, manifest)

    def test_invalid_arguments_exit_nonzero_with_chinese_message(self) -> None:
        old_root = self.make("old", {"GachaDesktop.exe": b"old"})
        new_root = self.make("new", {"GachaDesktop.exe": b"new"})
        out = self.tmp / "out"
        cases = [
            ("invalid edition", ["--new", new_root, "--edition", "standard", "--to-version", "1.5.0", "--output-dir", out]),
            ("v prefix", ["--new", new_root, "--edition", "lite", "--to-version", "v1.5.0", "--output-dir", out]),
            ("path traversal version", ["--new", new_root, "--edition", "lite", "--to-version", "../1.5.0", "--output-dir", out]),
            ("old without from", ["--old", old_root, "--new", new_root, "--edition", "lite", "--to-version", "1.5.0", "--output-dir", out]),
            ("from greater than to", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.6.0", "--to-version", "1.5.0", "--output-dir", out]),
            ("missing new", ["--edition", "lite", "--to-version", "1.5.0", "--output-dir", out]),
            ("missing to", ["--new", new_root, "--edition", "lite", "--output-dir", out]),
        ]
        for label, args in cases:
            with self.subTest(label=label):
                proc = self.cli(*args)
                self.assertNotEqual(proc.returncode, 0, proc.stdout)
                self.assertRegex(proc.stderr, "[\u4e00-\u9fff]")
        self.assertFalse(out.exists())

    def test_outputs_are_deterministic_and_delta_entries_sorted(self) -> None:
        old_root = self.make("old", {
            "GachaDesktop.exe": b"old",
            "z.txt": b"z",
            "中文/文件.txt": b"old",
            "unchanged.txt": b"same",
        })
        new_root = self.make("new", {
            "GachaDesktop.exe": b"new",
            "z.txt": b"z2",
            "中文/文件.txt": b"new",
            "unchanged.txt": b"same",
            "a/新增.txt": b"added",
        })
        expected = sorted(["GachaDesktop.exe", "z.txt", "中文/文件.txt", "a/新增.txt"])
        results = []
        for out_name in ("dist1", "dist2"):
            out = self.tmp / out_name
            proc = self.cli(
                "--old", old_root,
                "--new", new_root,
                "--edition", "full",
                "--from-version", "1.4.1",
                "--to-version", "1.5.0",
                "--output-dir", out,
            )
            self.assertEqual(proc.returncode, 0, proc.stderr)
            manifest_path = out / "GachaDesktop-manifest-full-v1.5.0.json"
            delta_path = out / "GachaDesktop-delta-full-from-1.4.1-to-1.5.0.zip"
            manifest = read_manifest(manifest_path)
            self.assertEqual(manifest["delta"]["files"], expected)
            with zipfile.ZipFile(delta_path) as archive:
                self.assertEqual(archive.namelist(), [f"files/{path}" for path in expected])
            results.append((manifest_path.read_bytes(), delta_path.read_bytes()))
        self.assertEqual(results[0], results[1])

    def test_revision_1_embeds_changes_and_keeps_legacy_delta_name(self) -> None:
        old_root, new_root = self._simple_packages()
        changes = self._write_changes(
            "changes.json",
            fixes=["修复问题一", "修复问题二"],
            features=["新增功能甲"],
        )
        self.assertEqual(make_update_patch.delta_filename("lite", "1.4.1", "1.5.0"), DELTA_NAME)
        self.assertEqual(
            make_update_patch.delta_filename("lite", "1.4.1", "1.5.0", revision=2),
            "GachaDesktop-delta-lite-from-1.4.1-to-1.5.0-r2.zip",
        )
        outputs = []
        for out_name, extra in (("dist-default", []), ("dist-explicit", ["--revision", "1"])):
            out = self.tmp / out_name
            proc = self.cli(
                "--old", old_root,
                "--new", new_root,
                "--edition", "lite",
                "--from-version", "1.4.1",
                "--to-version", "1.5.0",
                "--changes-file", changes,
                "--output-dir", out,
                *extra,
            )
            self.assertEqual(proc.returncode, 0, proc.stderr)
            manifest_path = out / MANIFEST_NAME
            delta_path = out / DELTA_NAME
            self.assertEqual(sorted(path.name for path in out.iterdir()), sorted([MANIFEST_NAME, DELTA_NAME]))
            self.assertFalse((out / "GachaDesktop-delta-lite-from-1.4.1-to-1.5.0-r1.zip").exists())
            manifest = read_manifest(manifest_path)
            self.assertEqual(
                list(manifest),
                ["format", "version", "edition", "base", "revision", "fixes", "features", "files", "delta"],
            )
            self.assertEqual(manifest["revision"], 1)
            self.assertEqual(manifest["fixes"], ["修复问题一", "修复问题二"])
            self.assertEqual(manifest["features"], ["新增功能甲"])
            self.assertEqual(manifest["delta"]["asset"], DELTA_NAME)
            self.assertEqual(manifest["delta"]["files"], ["GachaDesktop.exe"])
            outputs.append((manifest_path.read_bytes(), delta_path.read_bytes()))
        self.assertEqual(outputs[0], outputs[1])

    def test_hotfix_revision_2_same_version_base_equals_to(self) -> None:
        base = {
            "GachaDesktop.exe": b"1.5.1-old-exe",
            "Start.cmd": b"start",
            "resources/立绘/修复.png": "旧修复".encode("utf-8"),
            "removed.txt": b"removed",
            "local-state/settings.json": b"state",
            "collector/local_mitm_error.log": b"old-log",
        }
        target = {
            "GachaDesktop.exe": b"1.5.1-hotfix-exe",
            "Start.cmd": b"start",
            "resources/立绘/修复.png": "新修复".encode("utf-8"),
            "new-file.txt": b"new-file",
            "local-state/settings.json": b"state",
            "collector/local_mitm_error.log": b"new-log",
        }
        old_root = self.make("old", base)
        new_root = self.make("new", target)
        changes = self._write_changes(
            "changes.json",
            fixes=["修复启动崩溃", "修复立绘显示"],
            features=["新增诊断信息"],
        )
        out = self.tmp / "dist"
        out.mkdir()
        manifest_name = "GachaDesktop-manifest-lite-v1.5.1.json"
        delta_name = "GachaDesktop-delta-lite-from-1.5.1-to-1.5.1-r2.zip"
        other_full = "a" * 64 + "  GachaDesktop-win-x64-lite-1.5.1.zip"
        old_delta_line = "b" * 64 + "  GachaDesktop-delta-lite-from-1.5.0-to-1.5.1.zip"
        comment = "# release checksums"
        sums = out / "SHA256SUMS.txt"
        sums.write_bytes(("\ufeff" + "\r\n".join([comment, other_full, old_delta_line]) + "\r\n").encode("utf-8"))
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.5.1",
            "--to-version", "1.5.1",
            "--revision", "2",
            "--changes-file", changes,
            "--output-dir", out,
            "--write-manifest",
            "--sha256sums", sums,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / manifest_name
        delta_path = out / delta_name
        self.assertEqual(sorted(path.name for path in out.iterdir()), sorted([manifest_name, delta_name, sums.name]))
        self.assertFalse((out / "GachaDesktop-delta-lite-from-1.5.1-to-1.5.1.zip").exists())
        manifest = read_manifest(manifest_path)
        self.assertEqual(
            list(manifest),
            ["format", "version", "edition", "base", "revision", "fixes", "features", "files", "delta"],
        )
        self.assertEqual(manifest["format"], 1)
        self.assertEqual(manifest["version"], "1.5.1")
        self.assertEqual(manifest["edition"], "lite")
        self.assertEqual(manifest["base"], "1.5.1")
        self.assertEqual(manifest["revision"], 2)
        self.assertEqual(manifest["fixes"], ["修复启动崩溃", "修复立绘显示"])
        self.assertEqual(manifest["features"], ["新增诊断信息"])
        expected_files = sorted(included(target))
        expected_delta = sorted(["GachaDesktop.exe", "new-file.txt", "resources/立绘/修复.png"])
        self.assertEqual([item["path"] for item in manifest["files"]], expected_files)
        self.assertEqual(manifest["delta"]["asset"], delta_name)
        self.assertEqual(manifest["delta"]["files"], expected_delta)
        self.assertNotIn("Start.cmd", manifest["delta"]["files"])
        self.assertNotIn("removed.txt", manifest["delta"]["files"])
        self.assertNotIn("removed.txt", expected_files)
        for excluded in ("local-state/settings.json", "collector/local_mitm_error.log", "update-manifest.json"):
            self.assertNotIn(excluded, expected_files)
            self.assertNotIn(excluded, manifest["delta"]["files"])
        with zipfile.ZipFile(delta_path) as archive:
            self.assertEqual(archive.namelist(), [f"files/{path}" for path in expected_delta])
            self.assertEqual(archive.read("files/GachaDesktop.exe"), target["GachaDesktop.exe"])
            self.assertEqual(archive.read("files/new-file.txt"), target["new-file.txt"])
        package_manifest = new_root / "update-manifest.json"
        self.assertTrue(package_manifest.is_file())
        self.assertEqual(package_manifest.read_bytes(), manifest_path.read_bytes())
        embedded = read_manifest(package_manifest)
        self.assertEqual(embedded["revision"], 2)
        self.assertEqual(embedded["fixes"], ["修复启动崩溃", "修复立绘显示"])
        self.assertEqual(embedded["features"], ["新增诊断信息"])
        self.assertEqual(embedded["files"], manifest["files"])
        self.assertEqual(embedded["delta"], manifest["delta"])
        self.assertEqual(make_update_patch.verify_outputs(manifest_path, manifest, delta_path), manifest)
        manifest_digest = hashlib.sha256(manifest_path.read_bytes()).hexdigest()
        delta_digest = hashlib.sha256(delta_path.read_bytes()).hexdigest()
        raw = sums.read_bytes()
        self.assertFalse(raw.startswith(b"\xef\xbb\xbf"))
        lines = raw.decode("utf-8").split("\r\n")
        self.assertEqual(lines[0], comment)
        self.assertEqual(lines[1], other_full)
        self.assertEqual(lines[2], old_delta_line)
        self.assertEqual(lines[3], f"{manifest_digest}  {manifest_name}")
        self.assertEqual(lines[4], f"{delta_digest}  {delta_name}")
        self.assertEqual(lines[5], "")
        self.assertEqual(raw.decode("utf-8").count(delta_name), 1)

    def test_revision_2_cumulative_delta_with_older_base(self) -> None:
        base = {
            "GachaDesktop.exe": b"1.5.0-exe",
            "a.txt": b"a",
            "resources/立绘/角色.png": b"old",
        }
        target = {
            "GachaDesktop.exe": b"1.5.1-exe",
            "a.txt": b"a",
            "resources/立绘/角色.png": b"new",
            "b.txt": b"b",
        }
        old_root = self.make("old", base)
        new_root = self.make("new", target)
        changes = self._write_changes("changes.json", fixes=["累计修复"])
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.5.0",
            "--to-version", "1.5.1",
            "--revision", "2",
            "--changes-file", changes,
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_path = out / "GachaDesktop-manifest-lite-v1.5.1.json"
        delta_path = out / "GachaDesktop-delta-lite-from-1.5.0-to-1.5.1-r2.zip"
        self.assertEqual(sorted(path.name for path in out.iterdir()), sorted([manifest_path.name, delta_path.name]))
        manifest = read_manifest(manifest_path)
        self.assertEqual(manifest["base"], "1.5.0")
        self.assertEqual(manifest["version"], "1.5.1")
        self.assertEqual(manifest["revision"], 2)
        self.assertEqual(manifest["fixes"], ["累计修复"])
        self.assertEqual(manifest["features"], [])
        expected_delta = sorted(["GachaDesktop.exe", "b.txt", "resources/立绘/角色.png"])
        self.assertEqual(manifest["delta"]["asset"], delta_path.name)
        self.assertEqual(manifest["delta"]["files"], expected_delta)
        self.assertNotIn("a.txt", manifest["delta"]["files"])
        with zipfile.ZipFile(delta_path) as archive:
            self.assertEqual(archive.namelist(), [f"files/{path}" for path in expected_delta])

    def test_revision_gt1_rejections_leave_no_artifacts(self) -> None:
        old_root = self.make("old", {"GachaDesktop.exe": b"old", "same.txt": b"same", "deleted.txt": b"bye"})
        new_root = self.make("new", {"GachaDesktop.exe": b"new", "same.txt": b"same"})
        same_old = self.make("same-old", {"GachaDesktop.exe": b"new", "same.txt": b"same"})
        deletion_old = self.make("deletion-old", {"GachaDesktop.exe": b"same", "same.txt": b"same", "deleted.txt": b"bye"})
        deletion_new = self.make("deletion-new", {"GachaDesktop.exe": b"same", "same.txt": b"same"})
        changes = self._write_changes("changes.json", fixes=["修复"])
        empty_changes = self._write_changes("empty-changes.json")
        cases = [
            ("no changes file", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "2"]),
            ("empty changes", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "2", "--changes-file", empty_changes]),
            ("no old", ["--new", new_root, "--edition", "lite", "--to-version", "1.5.0", "--revision", "2", "--changes-file", changes]),
            ("no changed files", ["--old", same_old, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "2", "--changes-file", changes]),
            ("deletion only", ["--old", deletion_old, "--new", deletion_new, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "2", "--changes-file", changes]),
            ("revision zero", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "0", "--changes-file", changes]),
            ("revision negative", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision=-1", "--changes-file", changes]),
            ("revision not integer", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "abc", "--changes-file", changes]),
            ("revision float", ["--old", old_root, "--new", new_root, "--edition", "lite", "--from-version", "1.4.1", "--to-version", "1.5.0", "--revision", "1.5", "--changes-file", changes]),
        ]
        for index, (label, args) in enumerate(cases):
            with self.subTest(label=label):
                out = self.tmp / f"out-reject-{index}"
                proc = self.cli(*args, "--output-dir", out)
                self.assertNotEqual(proc.returncode, 0, proc.stdout)
                self.assertRegex(proc.stderr, "[\u4e00-\u9fff]")
                self.assertFalse(out.exists())

    def test_changes_file_validation_and_partial_defaults(self) -> None:
        old_root, new_root = self._simple_packages()
        empty_valid = self._write_changes("empty-valid.json")
        out_empty = self.tmp / "dist-empty-changes"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--changes-file", empty_valid,
            "--output-dir", out_empty,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest_empty = read_manifest(out_empty / MANIFEST_NAME)
        self.assertEqual(manifest_empty["fixes"], [])
        self.assertEqual(manifest_empty["features"], [])
        partial = self._write_changes("partial.json", features=["仅功能说明"])
        out = self.tmp / "dist-partial"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--changes-file", partial,
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest = read_manifest(out / MANIFEST_NAME)
        self.assertEqual(manifest["fixes"], [])
        self.assertEqual(manifest["features"], ["仅功能说明"])
        self.assertEqual(manifest["delta"]["asset"], DELTA_NAME)
        bad_files = {
            "malformed.json": "{",
            "list.json": "[]",
            "unknown.json": json.dumps({"fixes": ["ok"], "other": ["x"]}),
            "not-list.json": json.dumps({"fixes": "not-list"}),
            "empty-item.json": json.dumps({"fixes": [""]}),
            "space-item.json": json.dumps({"features": ["   "]}),
            "non-string.json": json.dumps({"features": [123]}),
            "null-field.json": json.dumps({"fixes": None}),
        }
        for index, (filename, text) in enumerate(bad_files.items()):
            with self.subTest(filename=filename):
                path = self.tmp / filename
                path.write_text(text, encoding="utf-8")
                out_bad = self.tmp / f"out-changes-{index}"
                proc = self.cli(
                    "--old", old_root,
                    "--new", new_root,
                    "--edition", "lite",
                    "--from-version", "1.4.1",
                    "--to-version", "1.5.0",
                    "--changes-file", path,
                    "--output-dir", out_bad,
                )
                self.assertNotEqual(proc.returncode, 0, proc.stdout)
                self.assertRegex(proc.stderr, "[\u4e00-\u9fff]")
                self.assertFalse(out_bad.exists())
        missing_out = self.tmp / "out-changes-missing"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--changes-file", self.tmp / "missing-changes.json",
            "--output-dir", missing_out,
        )
        self.assertNotEqual(proc.returncode, 0, proc.stdout)
        self.assertRegex(proc.stderr, "[\u4e00-\u9fff]")
        self.assertFalse(missing_out.exists())

    def test_manifest_schema_revision_validation(self) -> None:
        old_root, new_root = self._simple_packages()
        out = self.tmp / "dist"
        proc = self.cli(
            "--old", old_root,
            "--new", new_root,
            "--edition", "lite",
            "--from-version", "1.4.1",
            "--to-version", "1.5.0",
            "--output-dir", out,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        manifest = read_manifest(out / MANIFEST_NAME)
        self.assertEqual(make_update_patch.validate_manifest(manifest), manifest)
        for bad_revision in (0, -1, True, "2", 1.0, None):
            with self.subTest(bad_revision=bad_revision):
                bad = json.loads(json.dumps(manifest))
                bad["revision"] = bad_revision
                with self.assertRaises(make_update_patch.PatchError):
                    make_update_patch.validate_manifest(bad)
        for key, value in (("fixes", "not-list"), ("fixes", [""]), ("fixes", ["  "]), ("features", [123]), ("features", [None])):
            with self.subTest(key=key, value=value):
                bad = json.loads(json.dumps(manifest))
                bad[key] = value
                with self.assertRaises(make_update_patch.PatchError):
                    make_update_patch.validate_manifest(bad)
        hotfix = json.loads(json.dumps(manifest))
        hotfix["revision"] = 2
        hotfix["fixes"] = ["热修说明"]
        hotfix["features"] = []
        hotfix["delta"]["asset"] = make_update_patch.delta_filename("lite", hotfix["base"], hotfix["version"], 2)
        self.assertEqual(make_update_patch.validate_manifest(hotfix), hotfix)
        bad = json.loads(json.dumps(hotfix))
        bad["fixes"] = []
        bad["features"] = []
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        bad = json.loads(json.dumps(hotfix))
        bad["delta"] = None
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        bad = json.loads(json.dumps(hotfix))
        bad["delta"]["asset"] = DELTA_NAME
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        bad = json.loads(json.dumps(manifest))
        bad["delta"]["asset"] = make_update_patch.delta_filename("lite", bad["base"], bad["version"], 2)
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.validate_manifest(bad)
        self.assertEqual(
            make_update_patch.delta_filename("lite", "1.5.1", "1.5.1", revision=2),
            "GachaDesktop-delta-lite-from-1.5.1-to-1.5.1-r2.zip",
        )
        self.assertEqual(
            make_update_patch.delta_filename("full", "1.4.1", "1.5.0", revision=10),
            "GachaDesktop-delta-full-from-1.4.1-to-1.5.0-r10.zip",
        )
        with self.assertRaises(make_update_patch.PatchError):
            make_update_patch.delta_filename("lite", "1.4.1", "1.5.0", revision=0)

    def test_help_lists_required_options(self) -> None:
        proc = self.cli("--help")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        for option in (
            "--old",
            "--new",
            "--edition",
            "--from-version",
            "--to-version",
            "--output-dir",
            "--sha256sums",
            "--write-manifest",
            "--revision",
            "--changes-file",
        ):
            self.assertIn(option, proc.stdout)
        self.assertRegex(proc.stdout, "[\u4e00-\u9fff]")


if __name__ == "__main__":
    unittest.main()
