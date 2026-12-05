"""Isolated runtime paths and transient solver scratch cleanup for aspen-bridge.

Temporary staging files, rollback `.bkp` checkpoints, and daemon IPC state are
isolated under `%LOCALAPPDATA%\\aspen-bridge` so working directories stay clean.
"""
from __future__ import annotations

import os
import shutil
import time
from pathlib import Path


def get_appdata_root() -> Path:
    """Return isolated runtime root outside any user workspace."""
    base = os.environ.get("LOCALAPPDATA")
    if not base:
        home = os.environ.get("USERPROFILE") or os.path.expanduser("~")
        base = str(Path(home) / "AppData" / "Local")
    root = Path(base) / "aspen-bridge"
    for sub in ("snapshots", "runtime", "logs"):
        (root / sub).mkdir(parents=True, exist_ok=True)
    return root


APPDATA_ROOT = get_appdata_root()
SNAPSHOT_DIR = APPDATA_ROOT / "snapshots"
RUNTIME_DIR = APPDATA_ROOT / "runtime"
LOG_DIR = APPDATA_ROOT / "logs"
DAEMON_STATE_FILE = APPDATA_ROOT / "daemon_state.json"

DEFAULT_MAX_TOLERANCE = 1e-4

ASPEN_SCRATCH_SUFFIXES = {".his", ".appdf", ".def", ".inm", ".sav", ".ads", ".dmp", ".tmp", ".log"}
ASPEN_ALWAYS_SCRATCH_SUFFIXES = {".dmp"}


def is_aspen_scratch_file(path: Path) -> bool:
    if not path.is_file():
        return False
    name_low = path.name.lower()
    suf = path.suffix.lower()
    if suf in ASPEN_ALWAYS_SCRATCH_SUFFIXES or name_low.startswith("aspenplus_exceptiondump"):
        return True
    return name_low.startswith("_") and suf in ASPEN_SCRATCH_SUFFIXES


def clean_aspen_scratch_files(folder: Path, recursive: bool = False) -> list[str]:
    """Move transient `_xxxx.*` solver scratch files and crash `.dmp` dumps into `RUNTIME_DIR`."""
    if not folder.exists():
        return []
    resolved = folder.resolve()
    runtime_resolved = RUNTIME_DIR.resolve()
    if resolved == runtime_resolved or resolved.is_relative_to(runtime_resolved):
        return []
    removed: list[str] = []
    iterator = folder.rglob("*") if recursive else folder.iterdir()
    for f in list(iterator):
        if is_aspen_scratch_file(f):
            try:
                dst = RUNTIME_DIR / f.name
                if dst.exists():
                    dst = RUNTIME_DIR / f"{f.stem}_{time.time_ns()}{f.suffix}"
                shutil.copy2(f, dst)
                f.unlink()
                removed.append(f.name)
            except Exception:
                pass
    return removed
