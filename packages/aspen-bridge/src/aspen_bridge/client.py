"""Auto-bootstrapping client for the local STA COM Session Daemon.

Explicitly bypasses system HTTP proxies (`ProxyHandler({})`) so localhost IPC on
`127.0.0.1` is never intercepted by local/corporate proxies.
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

from .config import DAEMON_STATE_FILE, LOG_DIR

_DIRECT_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def _read_state() -> dict[str, Any] | None:
    if not DAEMON_STATE_FILE.exists():
        return None
    try:
        return json.loads(DAEMON_STATE_FILE.read_text(encoding="utf-8"))
    except Exception:
        return None


def _is_alive(state: dict[str, Any] | None) -> bool:
    if not state:
        return False
    url = f"http://{state['host']}:{state['port']}/health"
    req = urllib.request.Request(url, headers={"X-Aspen-Token": state["token"]}, method="GET")
    try:
        with _DIRECT_OPENER.open(req, timeout=1.5) as resp:
            return resp.status == 200
    except Exception:
        return False


def _resolve_python_exe() -> str:
    """Locate `python.exe` cleanly even when invoked via console-script wrapper."""
    cand = Path(sys.executable)
    if cand.name.lower().startswith("python"):
        return str(cand)
    venv_py = cand.parent / "python.exe"
    if venv_py.exists():
        return str(venv_py)
    return sys.executable


def ensure_daemon_running() -> dict[str, Any]:
    """Return active daemon connection info, spawning the background daemon if needed."""
    state = _read_state()
    if _is_alive(state):
        return state  # type: ignore[return-value]

    log_file = LOG_DIR / "daemon.log"
    creation_flags = (
        getattr(subprocess, "CREATE_NO_WINDOW", 0)
        | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    )
    env = os.environ.copy()
    env["PYTHONIOENCODING"] = "utf-8"
    py_exe = _resolve_python_exe()

    with log_file.open("a", encoding="utf-8") as lf:
        subprocess.Popen(
            [py_exe, "-m", "aspen_bridge.session_daemon"],
            stdout=lf,
            stderr=lf,
            stdin=subprocess.DEVNULL,
            env=env,
            creationflags=creation_flags,
        )

    deadline = time.time() + 12.0
    while time.time() < deadline:
        time.sleep(0.25)
        state = _read_state()
        if _is_alive(state):
            return state  # type: ignore[return-value]

    tail = ""
    if log_file.exists():
        tail = log_file.read_text(encoding="utf-8", errors="ignore")[-800:]
    raise RuntimeError(f"Failed to start local Aspen COM daemon. Log ({log_file}): {tail}")


def daemon_call(action: str, params: dict[str, Any] | None = None, timeout: float = 600.0) -> Any:
    """Invoke `action` on the persistent STA COM daemon."""
    if action == "shutdown_daemon":
        state = _read_state()
        if not _is_alive(state):
            return {"shutdown": True, "already_stopped": True}
    else:
        state = ensure_daemon_running()

    assert state is not None
    url = f"http://{state['host']}:{state['port']}/rpc"
    payload = json.dumps(
        {"action": action, "params": params or {}, "timeout": timeout},
        ensure_ascii=False,
    ).encode("utf-8")
    req = urllib.request.Request(
        url,
        data=payload,
        headers={
            "Content-Type": "application/json; charset=utf-8",
            "X-Aspen-Token": state["token"],
        },
        method="POST",
    )
    try:
        with _DIRECT_OPENER.open(req, timeout=timeout + 10.0) as resp:
            data = json.loads(resp.read().decode("utf-8"))
            if not data.get("ok"):
                raise RuntimeError(data.get("error", "Unknown daemon error"))
            return data["result"]
    except urllib.error.HTTPError as he:
        err_body = he.read().decode("utf-8", errors="ignore")
        try:
            parsed = json.loads(err_body)
            raise RuntimeError(f"{parsed.get('error')}\n{parsed.get('traceback', '')}".strip()) from None
        except json.JSONDecodeError:
            raise RuntimeError(f"HTTP {he.code}: {err_body}") from None
