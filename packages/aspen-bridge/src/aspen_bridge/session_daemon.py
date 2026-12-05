"""Persistent STA-Thread COM Session Daemon for Aspen Plus, EDR, and Dynamics.

Executes every COM call inside a dedicated Single-Threaded Apartment (STA)
thread (`pythoncom.CoInitialize()`) while allowing concurrent localhost HTTP
health checks and watchdog timeout recovery.
"""
from __future__ import annotations

import concurrent.futures
import json
import os
import queue
import secrets
import shutil
import sys
import threading
import time
import traceback
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

import pythoncom

from .com_adapters import (
    AspenDynamicsAdapter,
    AspenEDRAdapter,
    extract_thermal_streams_from_aspen,
)
from .com_utils import (
    detect_aspen_environment,
    dispatch_aspen_plus,
    kill_pids,
    list_process_pids,
    resolve_node_with_diagnostics,
    safe_unit,
    safe_value,
    search_tree_nodes,
    tree_to_dict,
    try_attach_rot_document,
)
from .config import (
    DAEMON_STATE_FILE,
    RUNTIME_DIR,
    clean_aspen_scratch_files,
    is_aspen_scratch_file,
)
from .convergence_doctor import (
    check_run_healthy,
    enforce_tolerance,
    run_autonomous_convergence_rescue,
    save_clean_snapshot,
    sync_column_hydraulic_pressure_drop,
)
from .extractor import extract_full_stream_and_block_data, summarize_external_utilities_kw
from .optimization import run_nsga2_pareto_optimization, run_sensitivity_sweep


class STAComWorker:
    """Dedicated Single-Threaded Apartment worker owning all live AspenTech COM objects."""

    def __init__(self) -> None:
        self._task_q: queue.Queue[tuple[str, dict[str, Any], concurrent.futures.Future[Any]]] = queue.Queue()
        self.ap: Any = None
        self.active_file: str | None = None
        self.active_progid: str | None = None
        self.attach_mode: str = "disconnected"
        self.spawned_pids: set[int] = set()
        self.last_snapshot: str | None = None
        self._staged_dirs: list[Path] = []
        self.edr = AspenEDRAdapter()
        self.dynamics = AspenDynamicsAdapter()
        self._thread = threading.Thread(target=self._loop, name="AspenSTAComThread", daemon=True)
        self._thread.start()

    def _cleanup_staged_dirs(self) -> None:
        remaining: list[Path] = []
        for sdir in self._staged_dirs:
            shutil.rmtree(sdir, ignore_errors=True)
            if sdir.exists():
                remaining.append(sdir)
        self._staged_dirs = remaining

    def submit(self, action: str, params: dict[str, Any], timeout: float = 300.0) -> Any:
        fut: concurrent.futures.Future[Any] = concurrent.futures.Future()
        self._task_q.put((action, params, fut))
        try:
            return fut.result(timeout=timeout)
        except concurrent.futures.TimeoutError:
            killed = kill_pids(self.spawned_pids)
            self.spawned_pids.clear()
            self.ap = None
            self.active_file = None
            self.attach_mode = "disconnected"
            self._cleanup_staged_dirs()
            self._thread = threading.Thread(target=self._loop, name="AspenSTAComThreadRecovered", daemon=True)
            self._thread.start()
            raise TimeoutError(
                f"Aspen action '{action}' timed out after {timeout}s; terminated child PIDs {killed} and reset STA thread."
                + (f" Latest snapshot: {self.last_snapshot}" if self.last_snapshot else "")
            )

    def _loop(self) -> None:
        pythoncom.CoInitialize()
        while True:
            action, params, fut = self._task_q.get()
            if fut.cancelled():
                continue
            try:
                pythoncom.PumpWaitingMessages()
                res = self._dispatch(action, params)
                fut.set_result(res)
            except Exception as exc:
                fut.set_exception(exc)

    def _reload_snapshot_archive(self, snap_path: str) -> None:
        vis = False
        if self.ap is not None:
            try:
                vis = bool(self.ap.Visible)
                self.ap.Close()
            except Exception:
                pass
            self.ap = None
        before_pids = list_process_pids(("aspenplus.exe", "apwn.exe"))
        ap, env_info = dispatch_aspen_plus()
        self.active_progid = env_info.get("active_progid")
        ap.InitFromArchive2(snap_path)
        ap.SuppressDialogs = 1
        ap.Visible = vis
        self.ap = ap
        self.spawned_pids |= list_process_pids(("aspenplus.exe", "apwn.exe")) - before_pids

    def _open_document_safely(
        self,
        target: Path,
        visible: bool,
        stage: bool = True,
    ) -> tuple[Any, Path, str]:
        """Open `.bkp` via `InitFromArchive2` and `.apwz`/`.apw` via `InitFromFile2` in staging dir."""
        stage_dir: Path | None = None
        open_path = target
        if stage and target.suffix.lower() in {".bkp", ".apwz", ".apw"}:
            stage_dir = RUNTIME_DIR / f"open_{int(time.time() * 1000)}_{secrets.token_hex(3)}"
            stage_dir.mkdir(parents=True, exist_ok=True)
            open_path = stage_dir / target.name
            shutil.copy2(target, open_path)
            self._staged_dirs.append(stage_dir)

        before_pids = list_process_pids(("aspenplus.exe", "apwn.exe"))
        before_target_dmps = {
            p
            for p in target.parent.iterdir()
            if p.is_file() and (p.suffix.lower() == ".dmp" or p.name.lower().startswith("aspenplus_exceptiondump"))
        }

        ext = target.suffix.lower()
        ap: Any = None
        load_method = "InitFromArchive2"
        try:
            if ext in {".apwz", ".apw"}:
                try:
                    ap, env_info = dispatch_aspen_plus()
                    self.active_progid = env_info.get("active_progid")
                    try:
                        ap.SuppressDialogs = 1
                    except Exception:
                        pass
                    ap.InitFromFile2(str(open_path))
                    load_method = "InitFromFile2"
                except Exception:
                    if ap is not None:
                        try:
                            ap.Close()
                        except Exception:
                            pass
                        ap = None
                    kill_pids(list_process_pids(("aspenplus.exe", "apwn.exe")) - before_pids)
                    if ext == ".apwz" and zipfile.is_zipfile(open_path):
                        fb_dir = stage_dir or (RUNTIME_DIR / f"open_fb_{int(time.time() * 1000)}_{secrets.token_hex(3)}")
                        fb_dir.mkdir(parents=True, exist_ok=True)
                        if fb_dir not in self._staged_dirs:
                            self._staged_dirs.append(fb_dir)
                        extracted_bkp = _extract_bkp_from_apwz(open_path, fb_dir)
                        if extracted_bkp is None:
                            raise
                        ap, env_info = dispatch_aspen_plus()
                        self.active_progid = env_info.get("active_progid")
                        try:
                            ap.SuppressDialogs = 1
                        except Exception:
                            pass
                        ap.InitFromArchive2(str(extracted_bkp))
                        load_method = "apwz_zip_bkp_fallback"
                    else:
                        raise
            else:
                ap, env_info = dispatch_aspen_plus()
                self.active_progid = env_info.get("active_progid")
                try:
                    ap.SuppressDialogs = 1
                except Exception:
                    pass
                ap.InitFromArchive2(str(open_path))
                load_method = "InitFromArchive2"

            ap.SuppressDialogs = 1
            ap.Visible = visible
            after_pids = list_process_pids(("aspenplus.exe", "apwn.exe"))
            self.spawned_pids = after_pids - before_pids
            return ap, open_path, load_method
        except Exception:
            if ap is not None:
                try:
                    ap.Close()
                except Exception:
                    pass
            kill_pids(list_process_pids(("aspenplus.exe", "apwn.exe")) - before_pids)
            _quarantine_new_dumps(target.parent, before_target_dmps)
            if stage_dir is not None:
                _quarantine_new_dumps(stage_dir, set())
            self.ap = None
            self.active_file = None
            self.active_progid = None
            self.attach_mode = "disconnected"
            self.spawned_pids.clear()
            raise

    def _require_ap(self) -> Any:
        if self.ap is None:
            raise RuntimeError("No active Aspen Plus session. Call connect_or_open first.")
        return self.ap

    def _dispatch(self, action: str, p: dict[str, Any]) -> Any:
        if action == "status":
            live_pids = list_process_pids()
            self.spawned_pids &= live_pids
            alive = False
            if self.ap is not None:
                try:
                    _ = self.ap.Name
                    alive = True
                except Exception:
                    self.ap = None
                    self.attach_mode = "disconnected"
                    self.active_file = None
                    self.active_progid = None
            if not alive:
                self.active_file = None
                self.active_progid = None
                self.attach_mode = "disconnected"
            return {
                "daemon_pid": os.getpid(),
                "aspen_plus_connected": alive,
                "active_file": self.active_file,
                "active_progid": self.active_progid,
                "mode": self.attach_mode,
                "tracked_child_pids": sorted(self.spawned_pids),
                "last_snapshot": self.last_snapshot,
                "edr_connected": self.edr.app is not None,
                "dynamics_connected": self.dynamics.app is not None,
                "detected_aspen": detect_aspen_environment(),
            }

        if action == "connect_or_open":
            filepath = p.get("filepath")
            visible = bool(p.get("visible", False))
            prefer_attach = bool(p.get("prefer_attach", True))

            if self.ap is not None and filepath:
                norm_req = str(Path(filepath).resolve()).lower()
                if self.active_file and str(Path(self.active_file).resolve()).lower() == norm_req:
                    try:
                        _ = self.ap.Tree
                        if "visible" in p:
                            self.ap.Visible = visible
                        return {
                            "status": "reused_warm_session",
                            "active_file": self.active_file,
                            "mode": self.attach_mode,
                            "visible": bool(self.ap.Visible),
                        }
                    except Exception:
                        self.ap = None
                        self.active_file = None
                        self.attach_mode = "disconnected"

            if prefer_attach:
                rot_doc, rot_name = try_attach_rot_document(filepath)
                if rot_doc is not None:
                    self.ap = rot_doc
                    self.active_file = rot_name
                    self.attach_mode = "attached_live_gui"
                    self.ap.SuppressDialogs = 1
                    return {
                        "status": "attached_existing_gui",
                        "active_file": self.active_file,
                        "mode": self.attach_mode,
                        "visible": bool(self.ap.Visible),
                    }

            if not filepath:
                raise ValueError("No open desktop Aspen Plus window detected. Provide a `.bkp` or `.apwz` path.")
            target = Path(filepath).resolve()
            if not target.exists():
                raise FileNotFoundError(f"Simulation file not found: {target}")

            if self.ap is not None:
                try:
                    self.ap.Close()
                except Exception:
                    pass
                self.ap = None
            if self.spawned_pids:
                kill_pids(self.spawned_pids & list_process_pids(("aspenplus.exe", "apwn.exe")))
                self.spawned_pids.clear()
            self.active_file = None
            self.attach_mode = "disconnected"
            self._cleanup_staged_dirs()

            t0 = time.time()
            stage = bool(p.get("stage", True))
            ap, open_path, load_method = self._open_document_safely(target, visible=visible, stage=stage)
            self.ap = ap
            self.active_file = str(target)
            self.attach_mode = "daemon_gui" if visible else "daemon_headless"
            snap = save_clean_snapshot(ap, tag=target.stem)
            self.last_snapshot = str(snap)
            return {
                "status": "opened_in_daemon",
                "active_file": self.active_file,
                "mode": self.attach_mode,
                "visible": visible,
                "load_method": load_method,
                "staged_path": str(open_path),
                "elapsed_sec": round(time.time() - t0, 2),
                "initial_snapshot": self.last_snapshot,
            }

        if action == "set_gui_visibility":
            ap = self._require_ap()
            vis = bool(p.get("visible", True))
            ap.Visible = vis
            self.attach_mode = "daemon_gui" if vis else "daemon_headless"
            return {"visible": bool(ap.Visible), "mode": self.attach_mode}

        if action == "inspect_tree":
            ap = self._require_ap()
            path = str(p.get("path", r"\Data\Blocks"))
            depth = int(p.get("max_depth", 2))
            compact = bool(p.get("compact", True))
            node, diag = resolve_node_with_diagnostics(ap.Tree, path)
            if node is None:
                return {"found": False, "diagnostics": diag}
            return {"found": True, "path": path, "tree": tree_to_dict(node, max_depth=depth, compact=compact)}

        if action == "search_variables":
            ap = self._require_ap()
            root_path = str(p.get("root_path", r"\Data\Blocks"))
            keyword = str(p["keyword"])
            max_depth = int(p.get("max_depth", 4))
            limit = int(p.get("limit", 40))
            node, diag = resolve_node_with_diagnostics(ap.Tree, root_path)
            if node is None:
                return {"found": False, "diagnostics": diag}
            hits = search_tree_nodes(node, root_path, keyword=keyword, max_depth=max_depth, limit=limit)
            return {"root_path": root_path, "keyword": keyword, "count": len(hits), "matches": hits}

        if action == "get_set_nodes":
            ap = self._require_ap()
            reads: list[str] = p.get("reads", [])
            writes: list[dict[str, Any]] = p.get("writes", [])
            max_tol = p.get("max_tolerance")
            if writes:
                snap = save_clean_snapshot(ap, tag="pre_write")
                self.last_snapshot = str(snap)

            write_results = []
            for w in writes:
                wpath = str(w["path"])
                if max_tol is not None and wpath.upper().endswith("\\TOL") and float(w["value"]) > float(max_tol):
                    raise ValueError(
                        f"Refused setting {wpath} to {w['value']}: exceeds configured max_tolerance={max_tol}."
                    )
                node, diag = resolve_node_with_diagnostics(ap.Tree, wpath)
                if node is None:
                    raise KeyError(f"Write target node not found: {json.dumps(diag, ensure_ascii=False)}")
                old_v = safe_value(node)
                node.Value = w["value"]
                write_results.append({
                    "path": wpath,
                    "old_value": old_v,
                    "new_value": safe_value(node),
                    "unit": safe_unit(node),
                })

            read_results = []
            for rpath in reads:
                node, diag = resolve_node_with_diagnostics(ap.Tree, str(rpath))
                if node is None:
                    read_results.append({"path": rpath, "found": False, "diagnostics": diag})
                else:
                    read_results.append({
                        "path": rpath,
                        "found": True,
                        "value": safe_value(node),
                        "unit": safe_unit(node),
                    })
            return {"writes": write_results, "reads": read_results, "snapshot": self.last_snapshot}

        if action == "run_simulation":
            ap = self._require_ap()
            reinit = bool(p.get("reinit", False))
            auto_rescue = bool(p.get("auto_rescue", True))
            max_tol = p.get("max_tolerance")
            enforce_tolerance(ap, max_tolerance=float(max_tol) if max_tol is not None else None)
            t0 = time.time()
            if reinit:
                ap.Reinit()
            ap.Engine.Run2(False)
            ok, uos, per = check_run_healthy(ap)
            rescue_report = None
            if (not ok or uos == 9) and auto_rescue:
                rescue_report = run_autonomous_convergence_rescue(
                    ap,
                    homotopy_target=p.get("homotopy_target"),
                    max_tolerance=float(max_tol) if max_tol is not None else None,
                )
                if rescue_report.get("needs_rollback") and rescue_report.get("snapshot"):
                    self._reload_snapshot_archive(rescue_report["snapshot"])
                    ap = self.ap
                ok, uos, per = check_run_healthy(ap)
            return {
                "converged": ok,
                "zero_warnings": (uos == 8),
                "uosstat2": uos,
                "per_error": per,
                "elapsed_sec": round(time.time() - t0, 2),
                "rescue_report": rescue_report,
            }

        if action == "convergence_rescue":
            ap = self._require_ap()
            max_tol = p.get("max_tolerance")
            res = run_autonomous_convergence_rescue(
                ap,
                homotopy_target=p.get("homotopy_target"),
                max_tolerance=float(max_tol) if max_tol is not None else None,
            )
            if res.get("needs_rollback") and res.get("snapshot"):
                self._reload_snapshot_archive(res["snapshot"])
            return res

        if action == "sync_column_dp":
            ap = self._require_ap()
            return sync_column_hydraulic_pressure_drop(ap, block_id=str(p["block_id"]))

        if action == "extract_flowsheet_data":
            ap = self._require_ap()
            data = extract_full_stream_and_block_data(ap)
            heat_kw, cool_kw, elec_kw = summarize_external_utilities_kw(data["blocks"])
            thermal = [t.to_dict() for t in extract_thermal_streams_from_aspen(ap)]
            data["utility_summary_kw"] = {
                "heating_kw": heat_kw,
                "cooling_kw": cool_kw,
                "electricity_kw": elec_kw,
            }
            data["thermal_streams"] = thermal
            return data

        if action == "sensitivity_sweep":
            ap = self._require_ap()
            max_tol = p.get("max_tolerance")
            return run_sensitivity_sweep(
                ap,
                variables=p["variables"],
                responses=p["responses"],
                reinit_on_fail=bool(p.get("reinit_on_fail", True)),
                max_tolerance=float(max_tol) if max_tol is not None else None,
            )

        if action == "nsga2_optimize":
            ap = self._require_ap()
            max_tol = p.get("max_tolerance")
            return run_nsga2_pareto_optimization(
                ap,
                decision_vars=p["decision_vars"],
                objectives=p["objectives"],
                constraints=p.get("constraints"),
                pop_size=int(p.get("pop_size", 16)),
                n_generations=int(p.get("n_generations", 8)),
                seed=int(p.get("seed", 42)),
                max_tolerance=float(max_tol) if max_tol is not None else None,
            )

        if action == "connect_edr":
            return self.edr.connect(filepath=p.get("filepath"), visible=bool(p.get("visible", False)))

        if action == "connect_dynamics":
            return self.dynamics.connect(dynf_path=p.get("dynf_path"), visible=bool(p.get("visible", False)))

        if action == "save_model":
            ap = self._require_ap()
            out_path = Path(p["output_path"]).resolve()
            out_path.parent.mkdir(parents=True, exist_ok=True)
            bkp_out = out_path.with_suffix(".bkp")
            ap.SaveAs(str(bkp_out), True)
            saved = [str(bkp_out)]
            if bool(p.get("also_save_apwz", True)):
                apwz_out = out_path.with_suffix(".apwz")
                ap.SaveAs(str(apwz_out), True)
                saved.append(str(apwz_out))
            cleaned = clean_aspen_scratch_files(out_path.parent)
            return {"saved_files": saved, "cleaned_scratch_files": cleaned}

        if action == "close_sessions":
            prev_parent = Path(self.active_file).parent if self.active_file else None
            if self.ap is not None:
                try:
                    self.ap.Close()
                except Exception:
                    pass
                self.ap = None
            self.edr.close()
            self.dynamics.close()
            kill_pids(self.spawned_pids)
            self.spawned_pids.clear()
            self.active_file = None
            self.attach_mode = "disconnected"
            self._cleanup_staged_dirs()
            if prev_parent and prev_parent.exists():
                clean_aspen_scratch_files(prev_parent)
            return {"closed": True}

        raise ValueError(f"Unknown daemon action: {action}")


def _extract_bkp_from_apwz(apwz_path: Path, dest_dir: Path) -> Path | None:
    """Extract the inner `.bkp` stream from a `.apwz` ZIP container."""
    with zipfile.ZipFile(apwz_path, "r") as zf:
        bkp_entries = [info for info in zf.infolist() if info.filename.lower().endswith(".bkp")]
        if not bkp_entries:
            return None
        entry = bkp_entries[0]
        out_bkp = dest_dir / f"{apwz_path.stem}_extracted.bkp"
        with zf.open(entry, "r") as src, out_bkp.open("wb") as dst:
            shutil.copyfileobj(src, dst)
        return out_bkp


def _quarantine_new_dumps(folder: Path, before_dmps: set[Path]) -> list[str]:
    """Move newly created Aspen crash dumps out of `folder` into isolated `RUNTIME_DIR`."""
    if not folder.exists() or folder.resolve() == RUNTIME_DIR.resolve():
        return []
    moved: list[str] = []
    for p in folder.iterdir():
        if p in before_dmps or not p.is_file():
            continue
        if is_aspen_scratch_file(p) or p.suffix.lower() == ".dmp" or p.name.lower().startswith("aspenplus_exceptiondump"):
            dst = RUNTIME_DIR / p.name
            if dst.exists():
                dst = RUNTIME_DIR / f"{p.stem}_{int(time.time() * 1000)}{p.suffix}"
            try:
                shutil.move(str(p), str(dst))
                moved.append(p.name)
            except Exception:
                try:
                    shutil.copy2(p, dst)
                    p.unlink()
                    moved.append(p.name)
                except Exception:
                    pass
    return moved


def serve_daemon(host: str = "127.0.0.1", port: int = 0) -> None:
    """Start the local authenticated JSON-RPC HTTP daemon."""
    for stream in (sys.stdout, sys.stderr):
        if stream is not None and hasattr(stream, "reconfigure"):
            try:
                stream.reconfigure(encoding="utf-8", errors="replace")
            except Exception:
                pass

    worker = STAComWorker()
    token = secrets.token_hex(24)
    actual_port = port

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def _send_json(self, code: int, payload: dict[str, Any]) -> None:
            raw = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            try:
                self.send_response(code)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)
            except (ConnectionResetError, BrokenPipeError, ConnectionAbortedError, OSError):
                return

        def do_GET(self) -> None:
            if self.headers.get("X-Aspen-Token") != token:
                self._send_json(403, {"ok": False, "error": "Unauthorized"})
                return
            if self.path == "/health":
                self._send_json(200, {"ok": True, "pid": os.getpid(), "port": actual_port})
                return
            self._send_json(404, {"ok": False, "error": "Not found"})

        def do_POST(self) -> None:
            if self.headers.get("X-Aspen-Token") != token:
                self._send_json(403, {"ok": False, "error": "Unauthorized"})
                return
            length = int(self.headers.get("Content-Length", "0"))
            body = json.loads(self.rfile.read(length).decode("utf-8") or "{}")
            action = str(body.get("action", ""))
            params = body.get("params") or {}
            timeout = float(body.get("timeout", 600.0))

            if action == "shutdown_daemon":
                worker.submit("close_sessions", {}, timeout=30.0)
                self._send_json(200, {"ok": True, "result": {"shutdown": True}})
                threading.Thread(target=self.server.shutdown, daemon=True).start()
                return

            try:
                result = worker.submit(action, params, timeout=timeout)
                self._send_json(200, {"ok": True, "result": result})
            except Exception as exc:
                tb = traceback.format_exc(limit=8)
                ts = time.strftime("%Y-%m-%d %H:%M:%S")
                try:
                    sys.stderr.write(f"[{ts}] RPC error action={action!r}: {exc}\n{tb}\n")
                    sys.stderr.flush()
                except Exception:
                    pass
                self._send_json(
                    500,
                    {
                        "ok": False,
                        "error": str(exc),
                        "traceback": tb,
                    },
                )

    httpd = ThreadingHTTPServer((host, port), Handler)
    actual_port = httpd.server_port
    state = {
        "host": host,
        "port": actual_port,
        "token": token,
        "pid": os.getpid(),
        "started_at": time.strftime("%Y-%m-%dT%H:%M:%S"),
    }
    DAEMON_STATE_FILE.write_text(json.dumps(state, indent=2), encoding="utf-8")
    try:
        httpd.serve_forever()
    finally:
        try:
            DAEMON_STATE_FILE.unlink(missing_ok=True)
        except Exception:
            pass


if __name__ == "__main__":
    serve_daemon()
