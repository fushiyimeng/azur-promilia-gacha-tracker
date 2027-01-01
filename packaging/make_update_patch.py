#!/usr/bin/env python3
"""生成 GachaDesktop 更新清单（manifest）与累计增量包（delta）。

客户端在安装目录根保存 update-manifest.json（当前版本完整文件清单）。发布时生成：
  1. GachaDesktop-manifest-{edition}-v{to}.json：目标版本完整文件清单，并可选携带
     相对 base 的累计增量包信息（delta）；
  2. 仅当传入 --old 且相对 base 有新增/内容变更文件时，生成
     GachaDesktop-delta-{edition}-from-{base}-to-{to}.zip，
     zip 根目录直接是 files/<相对路径>，不包含删除文件与清单。

只使用 Python 标准库；大文件采用流式 SHA-256 与流式压缩，不整体读入内存。
"""
from __future__ import annotations

import argparse
import contextlib
import hashlib
import json
import os
import re
import shutil
import stat
import sys
import tempfile
import zipfile
from dataclasses import dataclass
from pathlib import Path

EXE_NAME = "GachaDesktop.exe"
EDITIONS = ("full", "lite", "netonly")
MANIFEST_FORMAT = 1
DEFAULT_REVISION = 1
MANIFEST_NAME_TEMPLATE = "GachaDesktop-manifest-{edition}-v{to_version}.json"
DELTA_NAME_TEMPLATE = "GachaDesktop-delta-{edition}-from-{base_version}-to-{to_version}.zip"
DELTA_REVISION_NAME_TEMPLATE = "GachaDesktop-delta-{edition}-from-{base_version}-to-{to_version}-r{revision}.zip"
PACKAGE_MANIFEST_NAME = "update-manifest.json"
MANIFEST_KEYS = ("format", "version", "edition", "base", "revision", "fixes", "features", "files", "delta")
MANIFEST_FILE_KEYS = ("path", "sha256", "size")
DELTA_KEYS = ("asset", "files")
CHANGES_KEYS = ("fixes", "features")
DELTA_FILES_PREFIX = "files/"
EXCLUDED_COMPONENT_NAMES = frozenset({"local-state", "__pycache__", PACKAGE_MANIFEST_NAME})
# local_mitm_error.log 是网关运行期日志；旧安装/脏构建目录可能残留 collector/local_mitm_error.log。
# 按文件名忽略大小写、任意层级排除，避免进入清单或增量包后导致客户端回退完整包。
EXCLUDED_FILE_NAMES = frozenset({"thumbs.db", ".ds_store", PACKAGE_MANIFEST_NAME, "local_mitm_error.log"})
EXCLUDED_FILE_SUFFIXES = (".pyc",)
VERSION_PATTERN = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+")
SHA256_PATTERN = re.compile(r"[0-9a-f]{64}")
CHUNK_SIZE = 1024 * 1024
# Older clients apply delta files with robocopy, which skips a file when both its size and
# timestamp match the installed copy. A fixed 1980 timestamp made same-size updates invisible
# to those clients, so delta entries use a timestamp distinct from previously installed deltas.
FIXED_ZIP_TIME = (2027, 1, 2, 0, 0, 0)
MAX_ROOT_SEARCH_DEPTH = 4


class PatchError(Exception):
    """可预期的参数、打包或校验失败。"""


@dataclass
class PreparedPackage:
    root: Path
    source: Path
    is_zip: bool


@dataclass(frozen=True)
class ManifestResult:
    manifest_path: Path
    manifest_sha256: str
    manifest: dict
    delta_path: Path | None
    delta_sha256: str | None
    package_manifest_path: Path | None
    checksum_path: Path | None


def validate_edition(edition: str | None, label: str = "--edition ") -> str:
    if not isinstance(edition, str) or edition not in EDITIONS:
        raise PatchError(f"{label}必须是 {'、'.join(EDITIONS)} 之一: {edition!r}")
    return edition


def validate_version(value: str | None, label: str) -> str:
    """版本号必须是规范的三段数字（如 1.5.0），不能带 v 前缀。"""
    if not isinstance(value, str) or not VERSION_PATTERN.fullmatch(value):
        raise PatchError(f"{label}必须为三段数字版本号（如 1.5.0，不带 v 前缀）: {value!r}")
    if any(len(part) > 1 and part.startswith("0") for part in value.split(".")):
        raise PatchError(f"{label}不能包含前导零: {value!r}")
    return value


def manifest_filename(edition: str, to_version: str) -> str:
    validate_edition(edition)
    validate_version(to_version, "--to-version ")
    return MANIFEST_NAME_TEMPLATE.format(edition=edition, to_version=to_version)


def parse_revision(value: object) -> int:
    """解析 revision：缺省为 1；必须是 >= 1 的整数（拒绝 bool、非数字、0 与负数）。"""
    if value is None:
        return DEFAULT_REVISION
    if isinstance(value, bool):
        raise PatchError(f"--revision 必须是 >= 1 的整数: {value!r}")
    if isinstance(value, int):
        revision = value
    elif isinstance(value, str):
        text = value.strip()
        if not re.fullmatch(r"[0-9]+", text):
            raise PatchError(f"--revision 必须是 >= 1 的整数: {value!r}")
        revision = int(text)
    else:
        raise PatchError(f"--revision 必须是 >= 1 的整数: {value!r}")
    if revision < 1:
        raise PatchError(f"--revision 必须是 >= 1 的整数: {value!r}")
    return revision


def delta_filename(
    edition: str,
    base_version: str,
    to_version: str,
    revision: int = DEFAULT_REVISION,
) -> str:
    validate_edition(edition)
    validate_version(base_version, "--from-version ")
    validate_version(to_version, "--to-version ")
    revision = parse_revision(revision)
    if revision == DEFAULT_REVISION:
        return DELTA_NAME_TEMPLATE.format(
            edition=edition, base_version=base_version, to_version=to_version
        )
    return DELTA_REVISION_NAME_TEMPLATE.format(
        edition=edition,
        base_version=base_version,
        to_version=to_version,
        revision=revision,
    )


def _validate_change_entries(value: object, label: str) -> list[str]:
    if not isinstance(value, list):
        raise PatchError(f"{label}必须是字符串数组。")
    entries: list[str] = []
    for index, item in enumerate(value, start=1):
        if not isinstance(item, str) or not item.strip():
            raise PatchError(f"{label}第 {index} 项必须是非空字符串。")
        entries.append(item)
    return entries


def load_changes_file(changes_file) -> tuple[list[str], list[str]]:
    """读取 --changes-file：JSON 对象，可含 fixes/features 两个字符串数组；缺省均为空数组。"""
    if changes_file is None:
        return [], []
    if isinstance(changes_file, str) and changes_file == "":
        raise PatchError("--changes-file 路径不能为空。")
    source = Path(changes_file).expanduser()
    if not source.exists():
        raise PatchError(f"changes 文件不存在: {source}")
    if not source.is_file():
        raise PatchError(f"changes 文件不是普通文件: {source}")
    try:
        text = source.read_bytes().decode("utf-8-sig")
    except OSError as exc:
        raise PatchError(f"无法读取 changes 文件 {source}: {exc}") from exc
    except UnicodeDecodeError as exc:
        raise PatchError(f"changes 文件不是 UTF-8 文本: {source}") from exc
    try:
        data = json.loads(text)
    except json.JSONDecodeError as exc:
        raise PatchError(f"changes 文件不是有效的 JSON: {exc}") from exc
    if not isinstance(data, dict):
        raise PatchError('changes 文件顶层必须是 JSON 对象，格式为 {"fixes":[...],"features":[...]}。')
    unknown = [key for key in data if key not in CHANGES_KEYS]
    if unknown:
        listed = ", ".join(str(key) for key in unknown)
        raise PatchError(f"changes 文件包含未知字段: {listed}；只允许 fixes 与 features。")
    fixes = _validate_change_entries(data.get("fixes", []), "changes 文件的 fixes ")
    features = _validate_change_entries(data.get("features", []), "changes 文件的 features ")
    return fixes, features


def version_key(value: str) -> tuple[int, int, int]:
    """把 X.Y.Z 版本号转成可比较的三元组。"""
    parts = value.split(".")
    return int(parts[0]), int(parts[1]), int(parts[2])


def is_excluded(relative_path: str) -> bool:
    """按发布约定排除 local-state、update-manifest.json、__pycache__、*.pyc、运行期日志等。"""
    if not relative_path:
        return False
    parts = relative_path.split("/")
    if any(part.casefold() in EXCLUDED_COMPONENT_NAMES for part in parts):
        return True
    name = parts[-1].casefold()
    return name in EXCLUDED_FILE_NAMES or name.endswith(EXCLUDED_FILE_SUFFIXES)


def normalize_relative_path(path: str) -> str:
    """校验相对路径并统一为 / 分隔；拒绝绝对路径、盘符、.. 与空片段。"""
    if not isinstance(path, str) or not path:
        raise PatchError("路径为空。")
    if "\x00" in path:
        raise PatchError(f"路径包含 NUL 字符: {path!r}")
    if path.startswith(("/", "\\")) or re.match(r"^[A-Za-z]:", path):
        raise PatchError(f"路径必须是相对路径: {path!r}")
    parts = path.replace("\\", "/").split("/")
    for part in parts:
        if part in ("", ".", ".."):
            raise PatchError(f"路径包含不允许的片段: {path!r}")
        if ":" in part:
            raise PatchError(f"路径包含非法字符 ':'，已拒绝: {path!r}")
    return "/".join(parts)


def _validate_manifest_path(path: str, label: str = "清单 ") -> str:
    if not isinstance(path, str):
        raise PatchError(f"{label}路径必须是字符串。")
    if normalize_relative_path(path) != path:
        raise PatchError(f"{label}路径必须使用 / 且为规范相对路径: {path!r}")
    if len(path) > 512:
        raise PatchError(f"{label}路径超过 512 个字符: {path!r}")
    if any(ord(ch) < 32 or ch in '<>:"|?*' for ch in path):
        raise PatchError(f"{label}路径包含 Windows 不允许的字符: {path!r}")
    if is_excluded(path):
        raise PatchError(
            f"{label}路径属于排除项（local-state、update-manifest.json、__pycache__、*.pyc、Thumbs.db、.DS_Store、local_mitm_error.log）: {path!r}"
        )
    return path


def _is_link(path: Path) -> bool:
    if path.is_symlink():
        return True
    is_junction = getattr(path, "is_junction", None)
    return bool(is_junction is not None and is_junction())


def _is_within(root: Path, target: Path) -> bool:
    return target == root or root in target.parents


def hash_and_size(path: Path) -> tuple[str, int]:
    """流式计算 SHA-256，同时返回实际读取的字节数。"""
    digest = hashlib.sha256()
    total = 0
    with Path(path).open("rb") as source:
        while True:
            chunk = source.read(CHUNK_SIZE)
            if not chunk:
                break
            digest.update(chunk)
            total += len(chunk)
    return digest.hexdigest(), total


def sha256_file(path: Path) -> str:
    return hash_and_size(path)[0]


def scan_manifest_files(root: Path) -> tuple[dict[str, Path], list[dict]]:
    """扫描目标包，返回 {相对路径: 绝对路径} 与按路径排序的完整 files 清单。"""
    paths = collect_package_files(root)
    entries: list[dict] = []
    for relative in sorted(paths):
        digest, size = hash_and_size(paths[relative])
        entries.append({"path": relative, "sha256": digest, "size": size})
    return paths, entries


def hash_base_files(root: Path) -> dict[str, str]:
    """扫描基线包，返回 {相对路径: sha256}；排除项与目标包一致。"""
    paths = collect_package_files(root)
    return {relative: hash_and_size(paths[relative])[0] for relative in sorted(paths)}


def _path_ancestors(key: str) -> list[str]:
    parts = key.split("/")
    return ["/".join(parts[:index]) for index in range(1, len(parts))]


def find_package_root(base: Path) -> Path:
    """定位含 GachaDesktop.exe 的包根目录（允许外层多套几层目录）。"""
    base = Path(base).resolve()
    if not base.is_dir():
        raise PatchError(f"解压目录不存在: {base}")
    if (base / EXE_NAME).is_file():
        return base
    frontier = [base]
    for depth in range(1, MAX_ROOT_SEARCH_DEPTH + 1):
        candidates: list[Path] = []
        next_frontier: list[Path] = []
        for directory in frontier:
            try:
                children = sorted(
                    directory.iterdir(),
                    key=lambda item: (item.name.casefold(), item.name),
                )
            except OSError as exc:
                raise PatchError(f"无法读取目录 {directory}: {exc}") from exc
            for child in children:
                if not child.is_dir() or _is_link(child):
                    continue
                if child.name.casefold() in EXCLUDED_COMPONENT_NAMES:
                    continue
                if (child / EXE_NAME).is_file():
                    candidates.append(child)
                elif depth < MAX_ROOT_SEARCH_DEPTH:
                    next_frontier.append(child)
        if candidates:
            if len(candidates) > 1:
                listed = ", ".join(str(item) for item in candidates)
                raise PatchError(f"找到多个包含 {EXE_NAME} 的目录，无法确定包根目录: {listed}")
            return candidates[0].resolve()
        frontier = next_frontier
    raise PatchError(f"未找到 {EXE_NAME}，无法确定包根目录: {base}")


def collect_package_files(root: Path) -> dict[str, Path]:
    """遍历包根目录，返回 {相对路径: 绝对路径}，排除约定不参与清单的文件。"""
    root = Path(root).resolve()
    files: dict[str, Path] = {}
    for directory, dirnames, filenames in os.walk(root, topdown=True, followlinks=False):
        current = Path(directory)
        kept_dirs: list[str] = []
        for dirname in sorted(dirnames):
            child = current / dirname
            if dirname.casefold() in EXCLUDED_COMPONENT_NAMES:
                continue
            if _is_link(child):
                raise PatchError(f"包目录包含符号链接或联接点，已拒绝: {child}")
            kept_dirs.append(dirname)
        dirnames[:] = kept_dirs
        for filename in sorted(filenames):
            path = current / filename
            if _is_link(path):
                raise PatchError(f"包目录包含符号链接，已拒绝: {path}")
            if not path.is_file():
                raise PatchError(f"包目录包含非普通文件，已拒绝: {path}")
            relative = path.relative_to(root).as_posix()
            if is_excluded(relative):
                continue
            normalize_relative_path(relative)
            files[relative] = path
    return files


def _archive_entry_path(raw_name: str) -> tuple[str, bool]:
    if not isinstance(raw_name, str) or not raw_name:
        raise PatchError("压缩包包含空文件名。")
    if "\x00" in raw_name:
        raise PatchError("压缩包文件名包含 NUL 字符。")
    is_dir = raw_name.endswith(("/", "\\"))
    candidate = raw_name.rstrip("/\\") if is_dir else raw_name
    return normalize_relative_path(candidate), is_dir


def safe_extract_zip(zip_path: Path, destination: Path) -> None:
    """安全解压普通文件：拒绝路径穿越、绝对路径、加密条目、符号链接与冲突条目。"""
    zip_path = Path(zip_path)
    destination = Path(destination)
    destination.mkdir(parents=True, exist_ok=True)
    root = destination.resolve()
    try:
        with zipfile.ZipFile(zip_path) as archive:
            entries: list[tuple[zipfile.ZipInfo, str, bool]] = []
            file_keys: set[str] = set()
            dir_keys: set[str] = set()
            for info in archive.infolist():
                if info.flag_bits & 0x1:
                    raise PatchError(f"压缩包包含加密条目，不支持: {info.filename!r}")
                mode = (info.external_attr >> 16) & 0xFFFF
                if stat.S_ISLNK(mode):
                    raise PatchError(f"压缩包包含符号链接，已拒绝: {info.filename!r}")
                name, is_dir = _archive_entry_path(info.filename)
                key = name.casefold()
                ancestors = _path_ancestors(key)
                if is_dir:
                    if key in file_keys or any(part in file_keys for part in ancestors):
                        raise PatchError(f"压缩包中文件与目录冲突: {name!r}")
                    dir_keys.add(key)
                else:
                    descendant_conflict = any(
                        existing.startswith(key + "/") for existing in file_keys
                    )
                    if (
                        key in file_keys
                        or key in dir_keys
                        or descendant_conflict
                        or any(part in file_keys for part in ancestors)
                    ):
                        raise PatchError(f"压缩包中文件与目录冲突或路径重复: {name!r}")
                    file_keys.add(key)
                entries.append((info, name, is_dir))
            if not entries:
                raise PatchError(f"压缩包为空: {zip_path}")

            for info, name, is_dir in entries:
                target = (root / Path(*name.split("/"))).resolve()
                if not _is_within(root, target):
                    raise PatchError(f"压缩包条目越过目标目录: {info.filename!r}")
                if is_dir:
                    target.mkdir(parents=True, exist_ok=True)
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(info) as source, target.open("wb") as sink:
                    shutil.copyfileobj(source, sink, CHUNK_SIZE)
    except PatchError:
        raise
    except (zipfile.BadZipFile, RuntimeError, NotImplementedError, OSError, ValueError) as exc:
        raise PatchError(f"无法安全解压 {zip_path}: {exc}") from exc


def _prepare_package(source, stack: contextlib.ExitStack, label: str) -> PreparedPackage:
    if source is None or str(source) == "":
        raise PatchError(f"缺少{label}路径。")
    path = Path(source).expanduser()
    if not path.exists():
        raise PatchError(f"{label}不存在: {path}")
    resolved = path.resolve()
    if resolved.is_dir():
        try:
            root = find_package_root(resolved)
        except PatchError as exc:
            raise PatchError(f"{label}（{resolved}）: {exc}") from exc
        return PreparedPackage(root=root, source=resolved, is_zip=False)
    if resolved.is_file():
        if not zipfile.is_zipfile(resolved):
            raise PatchError(f"{label}不是有效的 zip 文件或目录: {resolved}")
        temp_dir = stack.enter_context(tempfile.TemporaryDirectory(prefix="gacha-manifest-src-"))
        base = Path(temp_dir) / "extract"
        safe_extract_zip(resolved, base)
        try:
            root = find_package_root(base)
        except PatchError as exc:
            raise PatchError(f"{label}（{resolved}）: {exc}") from exc
        return PreparedPackage(root=root, source=resolved, is_zip=True)
    raise PatchError(f"{label}既不是目录也不是 zip 文件: {resolved}")


def build_manifest(
    edition: str,
    to_version: str,
    base_version: str,
    target_entries: list[dict],
    delta_file_paths: list[str],
    *,
    has_base: bool,
    revision: int = DEFAULT_REVISION,
    fixes: list[str] | None = None,
    features: list[str] | None = None,
) -> dict:
    revision = parse_revision(revision)
    fixes_list = _validate_change_entries([] if fixes is None else fixes, "fixes ")
    features_list = _validate_change_entries([] if features is None else features, "features ")
    delta = None
    if has_base and delta_file_paths:
        delta = {
            "asset": delta_filename(edition, base_version, to_version, revision),
            "files": list(delta_file_paths),
        }
    return {
        "format": MANIFEST_FORMAT,
        "version": to_version,
        "edition": edition,
        "base": base_version,
        "revision": revision,
        "fixes": fixes_list,
        "features": features_list,
        "files": target_entries,
        "delta": delta,
    }


def manifest_bytes(manifest: dict) -> bytes:
    return (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def validate_manifest(meta: object) -> dict:
    """严格校验清单 schema、排序、路径安全与 delta 声明。"""
    if not isinstance(meta, dict):
        raise PatchError("清单顶层必须是 JSON 对象。")
    if list(meta.keys()) != list(MANIFEST_KEYS):
        raise PatchError(
            "清单字段必须严格为 format、version、edition、base、revision、fixes、features、files、delta，且不能有额外字段。"
        )
    if type(meta["format"]) is not int or meta["format"] != MANIFEST_FORMAT:
        raise PatchError("清单的 format 必须为整数 1。")
    edition = validate_edition(meta["edition"], "清单 edition ")
    version = validate_version(meta["version"], "清单 version ")
    base = validate_version(meta["base"], "清单 base ")
    if version_key(base) > version_key(version):
        raise PatchError(f"清单 base 不能高于 version（客户端要求 base <= version）: {base} > {version}")
    revision_value = meta["revision"]
    if type(revision_value) is not int or revision_value < 1:
        raise PatchError("清单的 revision 必须是 >= 1 的整数。")
    revision = revision_value
    fixes = _validate_change_entries(meta["fixes"], "清单的 fixes ")
    features = _validate_change_entries(meta["features"], "清单的 features ")
    if revision > DEFAULT_REVISION and not fixes and not features:
        raise PatchError("清单 revision > 1 时 fixes 与 features 不能同时为空。")
    files = meta["files"]
    if not isinstance(files, list):
        raise PatchError("清单的 files 必须是数组。")
    if not files:
        raise PatchError("清单的 files 不能为空。")
    file_paths: set[str] = set()
    previous: str | None = None
    for item in files:
        if not isinstance(item, dict) or list(item.keys()) != list(MANIFEST_FILE_KEYS):
            raise PatchError("清单的 files 条目必须严格为 {path, sha256, size}。")
        path = item["path"]
        digest = item["sha256"]
        size = item["size"]
        if not isinstance(path, str) or not isinstance(digest, str) or type(size) is not int:
            raise PatchError("清单的 files 条目 path/sha256 必须是字符串，size 必须是整数。")
        _validate_manifest_path(path, "清单 files ")
        if not SHA256_PATTERN.fullmatch(digest):
            raise PatchError(f"清单中 {path} 的 sha256 必须为 64 位小写十六进制。")
        if size < 0:
            raise PatchError(f"清单中 {path} 的 size 不能为负数。")
        if path in file_paths:
            raise PatchError(f"清单的 files 含重复路径: {path}")
        if previous is not None and path < previous:
            raise PatchError("清单的 files 未按路径排序。")
        previous = path
        file_paths.add(path)
    delta = meta["delta"]
    if revision > DEFAULT_REVISION and delta is None:
        raise PatchError("清单 revision > 1 时 delta 不能为 null（必须有至少 1 个变更文件）。")
    if delta is not None:
        if not isinstance(delta, dict) or list(delta.keys()) != list(DELTA_KEYS):
            raise PatchError("清单的 delta 必须为 null 或严格为 {asset, files} 的对象。")
        asset = delta["asset"]
        delta_files = delta["files"]
        if not isinstance(asset, str) or not isinstance(delta_files, list):
            raise PatchError("清单 delta 的 asset 必须是字符串，files 必须是数组。")
        expected_asset = delta_filename(edition, base, version, revision)
        if asset != expected_asset:
            raise PatchError(f"清单 delta.asset 必须为 {expected_asset}: {asset!r}")
        if not delta_files:
            raise PatchError("清单 delta 非空时 delta.files 不能为空。")
        previous = None
        delta_seen: set[str] = set()
        for path in delta_files:
            if not isinstance(path, str):
                raise PatchError("清单 delta.files 的条目必须是字符串。")
            _validate_manifest_path(path, "清单 delta.files ")
            if path not in file_paths:
                raise PatchError(f"清单 delta.files 中的路径不在 files 清单中: {path}")
            if path in delta_seen:
                raise PatchError(f"清单 delta.files 含重复路径: {path}")
            if previous is not None and path < previous:
                raise PatchError("清单 delta.files 未按路径排序。")
            previous = path
            delta_seen.add(path)
    return meta


def _zip_info(name: str, *, size: int) -> zipfile.ZipInfo:
    info = zipfile.ZipInfo(name, date_time=FIXED_ZIP_TIME)
    info.create_system = 3
    info.compress_type = zipfile.ZIP_DEFLATED
    info.external_attr = (stat.S_IFREG | 0o644) << 16
    info.file_size = size
    return info


def write_delta_zip(
    destination: Path, target_files: dict[str, Path], delta_paths: list[str]
) -> None:
    """流式写入增量 zip：条目固定为 files/<路径>，顺序按 delta_paths（已排序）。"""
    with zipfile.ZipFile(
        destination, "w", compression=zipfile.ZIP_DEFLATED, allowZip64=True
    ) as archive:
        for relative in delta_paths:
            source_path = target_files[relative]
            with source_path.open("rb") as source:
                size = os.fstat(source.fileno()).st_size
                info = _zip_info(f"{DELTA_FILES_PREFIX}{relative}", size=size)
                with archive.open(info, "w") as sink:
                    shutil.copyfileobj(source, sink, CHUNK_SIZE)


def verify_manifest_file(
    manifest_path: Path, expected_manifest: dict | None = None
) -> dict:
    manifest_path = Path(manifest_path)
    try:
        raw = manifest_path.read_bytes()
    except OSError as exc:
        raise PatchError(f"无法读取清单 {manifest_path}: {exc}") from exc
    try:
        meta = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise PatchError(f"清单无法解析: {exc}") from exc
    meta = validate_manifest(meta)
    if expected_manifest is not None and meta != expected_manifest:
        raise PatchError("清单内容与本次计算结果不一致。")
    return meta


def verify_delta_zip(zip_path: Path, manifest: dict) -> dict:
    """自检增量 zip 与清单一致：条目集合/顺序、每个文件的 SHA-256 和大小。"""
    meta = validate_manifest(manifest)
    delta = meta["delta"]
    if delta is None:
        raise PatchError("清单没有 delta，不应生成或校验增量包。")
    entries_by_path = {item["path"]: item for item in meta["files"]}
    expected_order = [f"{DELTA_FILES_PREFIX}{path}" for path in delta["files"]]
    expected_names = set(expected_order)
    try:
        with zipfile.ZipFile(zip_path) as archive:
            infos = archive.infolist()
            names = [info.filename for info in infos]
            if len(names) != len(set(names)):
                raise PatchError("增量包包含重复条目。")
            extra = sorted(set(names) - expected_names)
            if extra:
                raise PatchError(f"增量包包含清单之外的多余路径: {', '.join(extra)}")
            missing = sorted(expected_names - set(names))
            if missing:
                raise PatchError(f"增量包缺少清单声明的路径: {', '.join(missing)}")
            if names != expected_order:
                raise PatchError("增量包条目顺序与清单 delta.files 不一致。")
            for info in infos:
                if info.is_dir():
                    raise PatchError(f"增量包条目不是文件: {info.filename}")
                mode = (info.external_attr >> 16) & 0xFFFF
                if stat.S_ISLNK(mode):
                    raise PatchError(f"增量包包含符号链接，已拒绝: {info.filename}")
                relative = info.filename[len(DELTA_FILES_PREFIX):]
                expected = entries_by_path[relative]
                digest = hashlib.sha256()
                total = 0
                with archive.open(info) as source:
                    while True:
                        chunk = source.read(CHUNK_SIZE)
                        if not chunk:
                            break
                        digest.update(chunk)
                        total += len(chunk)
                if digest.hexdigest() != expected["sha256"]:
                    raise PatchError(f"增量包中 {info.filename} 的 SHA-256 与清单不一致。")
                if total != expected["size"]:
                    raise PatchError(f"增量包中 {info.filename} 的大小与清单不一致。")
            return meta
    except PatchError:
        raise
    except (zipfile.BadZipFile, RuntimeError, NotImplementedError, OSError, ValueError, KeyError) as exc:
        raise PatchError(f"增量包自检失败: {exc}") from exc


def verify_outputs(
    manifest_path: Path, expected_manifest: dict, delta_zip_path: Path | None = None
) -> dict:
    """重新读取最终输出：清单可解析且与预期一致，增量包与清单一致。"""
    meta = verify_manifest_file(manifest_path, expected_manifest=expected_manifest)
    if meta["delta"] is None:
        if delta_zip_path is not None:
            raise PatchError("清单 delta 为 null，但传入了增量包路径。")
        return meta
    if delta_zip_path is None:
        raise PatchError("清单包含 delta，但缺少增量包路径。")
    verify_delta_zip(delta_zip_path, meta)
    return meta


def _checksum_line_filename(content: str) -> str | None:
    stripped = content.strip()
    if not stripped or stripped.startswith("#"):
        return None
    parts = stripped.split(None, 1)
    if len(parts) != 2:
        return None
    name = parts[1].lstrip()
    if name.startswith("*"):
        name = name[1:]
    return name or None


def update_sha256sums(path: Path, entries: list[tuple[str, str]]) -> None:
    """添加或替换指定文件的校验行；保留其他行、注释、空行与换行风格。

    输出统一为 UTF-8 无 BOM，避免 C# 按行解析 SHA256SUMS 时把 BOM 当成哈希的一部分。
    """
    if not entries:
        raise PatchError("没有可写入 SHA256SUMS 的条目。")
    targets: dict[str, str] = {}
    for name, digest in entries:
        if not name or "/" in name or "\\" in name:
            raise PatchError(f"SHA256SUMS 文件名不合法: {name!r}")
        if not SHA256_PATTERN.fullmatch(digest):
            raise PatchError(f"SHA256SUMS 中 {name} 的哈希不合法。")
        targets[name] = digest
    path = Path(path)
    if path.exists() and not path.is_file():
        raise PatchError(f"SHA256SUMS 路径不是文件: {path}")
    parent = path.parent
    if not parent.is_dir():
        raise PatchError(f"SHA256SUMS 所在目录不存在: {parent}")
    original = path.read_bytes() if path.exists() else b""
    try:
        text = original.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise PatchError(f"SHA256SUMS 不是 UTF-8 文本，请另存为 UTF-8: {path}") from exc
    newline = "\r\n" if "\r\n" in text else "\n"
    output_lines: list[str] = []
    replaced: set[str] = set()
    for raw_line in text.splitlines(keepends=True):
        content = raw_line.rstrip("\r\n")
        filename = _checksum_line_filename(content)
        if filename in targets:
            if filename not in replaced:
                output_lines.append(
                    f"{targets[filename]}  {filename}" + raw_line[len(content):]
                )
                replaced.add(filename)
            continue
        output_lines.append(raw_line)
    missing = [name for name in targets if name not in replaced]
    if missing:
        if output_lines and not output_lines[-1].endswith(("\n", "\r")):
            output_lines[-1] += newline
        for name in missing:
            output_lines.append(f"{targets[name]}  {name}" + newline)
    result = "".join(output_lines).encode("utf-8")
    fd, temp_name = tempfile.mkstemp(prefix=f".{path.name}.", suffix=".tmp", dir=str(parent))
    temp_path = Path(temp_name)
    try:
        with os.fdopen(fd, "wb") as sink:
            sink.write(result)
        os.replace(temp_path, path)
    except BaseException:
        with contextlib.suppress(OSError):
            temp_path.unlink()
        raise


def _make_temp_file(directory: Path, prefix: str, temp_files: list[Path]) -> Path:
    fd, name = tempfile.mkstemp(prefix=prefix, suffix=".tmp", dir=str(directory))
    os.close(fd)
    path = Path(name)
    temp_files.append(path)
    return path


def _write_package_manifest(root: Path, payload: bytes) -> Path:
    target = root / PACKAGE_MANIFEST_NAME
    fd, temp_name = tempfile.mkstemp(
        prefix=f".{PACKAGE_MANIFEST_NAME}.", suffix=".tmp", dir=str(root)
    )
    temp_path = Path(temp_name)
    try:
        with os.fdopen(fd, "wb") as sink:
            sink.write(payload)
        os.replace(temp_path, target)
    except BaseException:
        with contextlib.suppress(OSError):
            temp_path.unlink()
        raise
    return target


def build_update_artifacts(
    *,
    old=None,
    new=None,
    edition: str | None = None,
    from_version: str | None = None,
    to_version: str | None = None,
    output_dir=None,
    sha256sums=None,
    write_manifest: bool = False,
    revision=None,
    changes_file=None,
) -> ManifestResult:
    """生成清单、可选增量包，自检后写入输出目录并可维护 SHA256SUMS。"""
    if new is None or str(new) == "":
        raise PatchError("缺少必填参数 --new（目标版本解压目录或 zip）。")
    if to_version is None:
        raise PatchError("缺少必填参数 --to-version（目标版本号，如 1.5.0）。")
    if output_dir is None or str(output_dir) == "":
        raise PatchError("缺少必填参数 --output-dir（输出目录）。")
    edition = validate_edition(edition)
    to_version = validate_version(to_version, "--to-version ")
    if from_version is not None:
        from_version = validate_version(from_version, "--from-version ")
    revision = parse_revision(revision)
    fixes, features = load_changes_file(changes_file)
    has_base = old is not None and str(old) != ""
    if revision > DEFAULT_REVISION:
        if not has_base:
            raise PatchError(
                "--revision > 1 时必须提供 --old（增量基线包）与 --from-version，以计算相对 base 的变更文件。"
            )
        if not fixes and not features:
            raise PatchError(
                "--revision > 1 时必须通过 --changes-file 提供至少一条非空的 fixes 或 features（更新说明不能为空）。"
            )
    if has_base:
        if from_version is None:
            raise PatchError(
                "指定 --old 时必须同时提供 --from-version（增量基线版本号，如 1.4.1）。"
            )
        base_version = from_version
    else:
        base_version = to_version
        if from_version is not None and from_version != to_version:
            print(
                f"提示: 未指定 --old，按约定 base 使用 --to-version={to_version}，忽略 --from-version={from_version}。"
            )
    manifest_name = manifest_filename(edition, to_version)
    if has_base and version_key(base_version) > version_key(to_version):
        raise PatchError(
            f"--from-version 不能高于 --to-version（客户端要求 manifest.base <= manifest.version）: {base_version} > {to_version}。"
        )
    expected_delta_name = (
        delta_filename(edition, base_version, to_version, revision) if has_base else None
    )
    output_path = Path(output_dir).expanduser().resolve()
    manifest_path = output_path / manifest_name
    delta_path = output_path / expected_delta_name if expected_delta_name is not None else None
    checksum_path = Path(sha256sums).expanduser().resolve() if sha256sums is not None else None
    if output_path.exists() and not output_path.is_dir():
        raise PatchError(f"输出路径不是目录: {output_path}")
    if checksum_path is not None:
        protected = {manifest_path}
        if delta_path is not None:
            protected.add(delta_path)
        if checksum_path in protected:
            raise PatchError("--sha256sums 不能指向本次生成的清单或增量包文件。")

    with contextlib.ExitStack() as stack:
        new_pkg = _prepare_package(new, stack, "目标包")
        old_pkg = _prepare_package(old, stack, "基线包") if has_base else None
        roots = [("目标包", new_pkg.root)]
        if old_pkg is not None:
            roots.insert(0, ("基线包", old_pkg.root))
        for label, root in roots:
            if output_path == root or root in output_path.parents:
                raise PatchError(f"输出目录不能放在{label}目录内部: {output_path}")
        if checksum_path is not None:
            for label, pkg in (("目标包", new_pkg), ("基线包", old_pkg)):
                if pkg is None:
                    continue
                if checksum_path == pkg.source:
                    raise PatchError(f"--sha256sums 不能指向{label}输入文件: {checksum_path}")
                if checksum_path == pkg.root / PACKAGE_MANIFEST_NAME:
                    raise PatchError(f"--sha256sums 不能指向{label}的 update-manifest.json: {checksum_path}")
        print(f"目标包根目录: {new_pkg.root}")
        if old_pkg is not None:
            print(f"基线包根目录: {old_pkg.root}")
        if has_base and version_key(base_version)[0] != version_key(to_version)[0]:
            print(
                f"提示: base {base_version} 与目标 {to_version} 主版本号不同；客户端不会使用小更新，将回退完整包。"
            )
        print("正在流式计算 SHA-256...")
        new_files, target_entries = scan_manifest_files(new_pkg.root)
        base_hashes: dict[str, str] | None = None
        if old_pkg is not None:
            base_hashes = hash_base_files(old_pkg.root)
        delta_file_paths: list[str] = []
        if base_hashes is not None:
            delta_file_paths = [
                item["path"]
                for item in target_entries
                if base_hashes.get(item["path"]) != item["sha256"]
            ]
        if revision > DEFAULT_REVISION and not delta_file_paths:
            raise PatchError(
                "--revision > 1 时相对 base 必须至少有 1 个新增或内容变更的文件（仅删除文件或仅排除项变化不能生成热修增量包）。"
            )
        manifest = build_manifest(
            edition,
            to_version,
            base_version,
            target_entries,
            delta_file_paths,
            has_base=has_base,
            revision=revision,
            fixes=fixes,
            features=features,
        )
        validate_manifest(manifest)
        if base_hashes is None:
            print(f"清单文件数: {len(target_entries)}（未提供 --old，不生成增量包）")
        else:
            print(
                f"清单文件数: {len(target_entries)}，基线文件数: {len(base_hashes)}，需下载的变更文件数: {len(delta_file_paths)}"
            )
        try:
            output_path.mkdir(parents=True, exist_ok=True)
        except OSError as exc:
            raise PatchError(f"无法创建输出目录 {output_path}: {exc}") from exc
        if manifest_path.exists() and manifest_path.is_dir():
            raise PatchError(f"输出路径与已有目录冲突: {manifest_path}")
        if delta_path is not None and delta_path.exists() and delta_path.is_dir():
            raise PatchError(f"输出路径与已有目录冲突: {delta_path}")
        if checksum_path is not None:
            if checksum_path.exists() and not checksum_path.is_file():
                raise PatchError(f"--sha256sums 不是文件: {checksum_path}")
            if not checksum_path.parent.is_dir():
                raise PatchError(f"--sha256sums 所在目录不存在: {checksum_path.parent}")
        payload = manifest_bytes(manifest)
        package_manifest_path: Path | None = None
        temp_files: list[Path] = []
        try:
            temp_manifest = _make_temp_file(output_path, f".{manifest_name}.", temp_files)
            temp_manifest.write_bytes(payload)
            temp_delta: Path | None = None
            if delta_file_paths:
                if delta_path is None:
                    raise PatchError("内部错误: 增量包路径缺失。")
                temp_delta = _make_temp_file(output_path, f".{expected_delta_name}.", temp_files)
                write_delta_zip(temp_delta, new_files, delta_file_paths)
                verify_delta_zip(temp_delta, manifest)
            verify_manifest_file(temp_manifest, expected_manifest=manifest)
            if temp_delta is not None and delta_path is not None:
                os.replace(temp_delta, delta_path)
            os.replace(temp_manifest, manifest_path)
            verify_outputs(
                manifest_path, manifest, delta_path if temp_delta is not None else None
            )
            if write_manifest and not new_pkg.is_zip:
                package_manifest_path = _write_package_manifest(new_pkg.root, payload)
                if package_manifest_path.read_bytes() != payload:
                    raise PatchError(f"目标包清单写入后校验失败: {package_manifest_path}")
        except PatchError:
            raise
        except (OSError, RuntimeError, zipfile.BadZipFile, ValueError) as exc:
            raise PatchError(f"生成清单或增量包失败: {exc}") from exc
        finally:
            for temp_file in temp_files:
                with contextlib.suppress(OSError):
                    temp_file.unlink()
        manifest_digest = sha256_file(manifest_path)
        delta_digest = (
            sha256_file(delta_path)
            if delta_path is not None and delta_file_paths
            else None
        )
        if (
            base_hashes is not None
            and not delta_file_paths
            and delta_path is not None
            and delta_path.exists()
        ):
            print(
                f"提示: 本次相对 base 没有新增/变更文件，未生成增量包；但输出目录存在旧的 {delta_path.name}，请确认不要上传。"
            )
        if write_manifest and new_pkg.is_zip:
            print(
                "注意: --new 是 zip，脚本不会修改输入 zip，也无法把 update-manifest.json 写入其中；"
                "请把本次生成的清单以 update-manifest.json 文件名加入全量包 zip 后再上传（原 zip 未被修改）。"
            )
        elif not write_manifest:
            if new_pkg.is_zip:
                print(
                    "提示: --new 是 zip，脚本不会修改输入 zip；全量包 zip 需自行包含与本次清单一致的 update-manifest.json。"
                )
            elif (new_pkg.root / PACKAGE_MANIFEST_NAME).exists():
                print(
                    "提示: 未指定 --write-manifest，目标包原有的 update-manifest.json 未更新；作为全量包发布前请同步更新。"
                )
            else:
                print(
                    "提示: 未指定 --write-manifest，目标包未写入 update-manifest.json；作为全量包发布前请加 --write-manifest 或手动放入。"
                )
        entries: list[tuple[str, str]] = [(manifest_name, manifest_digest)]
        if delta_digest is not None and expected_delta_name is not None:
            entries.append((expected_delta_name, delta_digest))
        if checksum_path is not None:
            try:
                update_sha256sums(checksum_path, entries)
            except OSError as exc:
                raise PatchError(f"清单已生成，但更新 SHA256SUMS 失败: {exc}") from exc
    return ManifestResult(
        manifest_path=manifest_path,
        manifest_sha256=manifest_digest,
        manifest=manifest,
        delta_path=delta_path if delta_digest is not None else None,
        delta_sha256=delta_digest,
        package_manifest_path=package_manifest_path,
        checksum_path=checksum_path,
    )


class _ChineseArgumentParser(argparse.ArgumentParser):
    def error(self, message: str) -> None:
        self.print_usage(sys.stderr)
        self.exit(2, f"{self.prog}: 参数错误: {message}\n")


def build_parser() -> argparse.ArgumentParser:
    parser = _ChineseArgumentParser(
        prog="make_update_patch.py",
        description="生成 GachaDesktop 更新清单（完整文件清单）和累计增量包。",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=(
            "示例（同一版本系列：完整清单 + 增量包）:\n"
            "  python -B packaging/make_update_patch.py --old dist/GachaDesktop-win-x64-lite-1.4.1 --new dist/GachaDesktop-win-x64-lite-1.5.0 --edition lite --from-version 1.4.1 --to-version 1.5.0 --output-dir dist --sha256sums dist/SHA256SUMS.txt --write-manifest\n\n"
            "示例（首次发布：不传 --old，只生成清单）:\n"
            "  python -B packaging/make_update_patch.py --new dist/GachaDesktop-win-x64-lite-1.5.0 --edition lite --to-version 1.5.0 --output-dir dist --write-manifest\n\n"
            "输出文件名固定：GachaDesktop-manifest-{edition}-v{to}.json 与 GachaDesktop-delta-{edition}-from-{base}-to-{to}[-r{revision}].zip（revision>1 时带 -rN，如 -r2）。\n"
            "同版本热修允许 --from-version == --to-version；--revision > 1 时必须有非空 fixes/features，且相对 base 至少有 1 个变更文件。\n"
            "旧包与新包可为解压目录或 zip，会自动定位含 GachaDesktop.exe 的包根目录。\n"
            "files 不含 local-state/**、update-manifest.json、__pycache__、*.pyc、Thumbs.db、.DS_Store、local_mitm_error.log（任意层级、大小写不敏感）。\n"
            "生成后会重新读取清单和增量包自检，再更新 SHA256SUMS。"
        ),
    )
    parser.add_argument(
        "--old", metavar="PATH", default=None,
        help="基线（base）版本包：解压目录或 zip；首次发布不传，此时 base 等于 --to-version 且不生成增量包",
    )
    parser.add_argument("--new", metavar="PATH", default=None, help="目标版本包：解压目录或 zip")
    parser.add_argument(
        "--edition", metavar="{full,lite,netonly}", default=None,
        help="版本类型：full（完整版）、lite（轻量版）、netonly（极简版）",
    )
    parser.add_argument(
        "--from-version", dest="from_version", metavar="X.Y.Z", default=None,
        help="增量基线版本号（如 1.4.1）；传 --old 时必填，不传 --old 时忽略并取 --to-version",
    )
    parser.add_argument(
        "--to-version", dest="to_version", metavar="X.Y.Z", default=None,
        help="目标版本号（三段数字，如 1.5.0；Release tag 为 v1.5.0 时填 1.5.0）",
    )
    parser.add_argument(
        "--revision", metavar="N", default=None,
        help="同版本热修修订号（整数 >=1，默认 1）；>1 时 delta 文件名追加 -r{N}，并要求非空 fixes/features 与至少 1 个新增/变更文件",
    )
    parser.add_argument(
        "--changes-file", dest="changes_file", metavar="JSON", default=None,
        help='更新说明文件（JSON：{"fixes":[...],"features":[...]}）；缺省时 fixes/features 均为空数组',
    )
    parser.add_argument(
        "--output-dir", dest="output_dir", metavar="DIR", default=None,
        help="输出目录（不存在会创建）：写入固定命名的清单与可选增量包",
    )
    parser.add_argument(
        "--sha256sums", metavar="FILE", default=None,
        help="已有 SHA256SUMS 路径：替换或追加清单与增量包的 sha256 行，保留其他行",
    )
    parser.add_argument(
        "--write-manifest", dest="write_manifest", action="store_true",
        help="若 --new 是目录，把清单写入目标包根目录 update-manifest.json；若 --new 是 zip 则只提示、不修改 zip",
    )
    return parser


def _configure_stdio() -> None:
    """Windows 管道/重定向时 Python 默认用本地代码页；统一用 UTF-8 输出中文提示。"""
    for stream in (sys.stdout, sys.stderr):
        reconfigure = getattr(stream, "reconfigure", None)
        if reconfigure is None:
            continue
        try:
            reconfigure(encoding="utf-8", errors="replace")
        except (OSError, ValueError):
            pass


def main(argv: list[str] | None = None) -> int:
    _configure_stdio()
    parser = build_parser()
    args = parser.parse_args(argv)
    try:
        result = build_update_artifacts(
            old=args.old,
            new=args.new,
            edition=args.edition,
            from_version=args.from_version,
            to_version=args.to_version,
            output_dir=args.output_dir,
            sha256sums=args.sha256sums,
            write_manifest=args.write_manifest,
            revision=args.revision,
            changes_file=args.changes_file,
        )
    except PatchError as exc:
        print(f"错误: {exc}", file=sys.stderr)
        return 2
    except OSError as exc:
        print(f"错误: 文件操作失败: {exc}", file=sys.stderr)
        return 2
    print(f"已生成清单: {result.manifest_path}")
    print(f"清单 SHA-256: {result.manifest_sha256}")
    if result.delta_path is not None:
        print(f"已生成增量包: {result.delta_path}")
        print(f"增量包 SHA-256: {result.delta_sha256}")
    else:
        print("未生成增量包（未提供 --old，或相对 base 没有新增/变更文件）。")
    if result.package_manifest_path is not None:
        print(f"已写入目标包清单: {result.package_manifest_path}")
    if result.checksum_path is not None:
        print(f"已更新校验文件: {result.checksum_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
