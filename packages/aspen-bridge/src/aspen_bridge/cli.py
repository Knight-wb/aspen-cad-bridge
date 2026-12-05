"""Command-Line Interface (`aspen-ctl`) backed by the persistent STA COM daemon."""
from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any

import click

from .client import daemon_call
from .com_utils import detect_aspen_environment


def _echo(data: Any) -> None:
    click.echo(json.dumps(data, ensure_ascii=False, indent=2))


def _load_json_arg(raw: str) -> Any:
    p = Path(raw)
    if p.exists() and p.is_file():
        return json.loads(p.read_text(encoding="utf-8-sig"))
    return json.loads(raw)


@click.group(help="CLI controller for Aspen Plus / EDR / Dynamics via persistent STA COM daemon")
def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")


@main.command("detect", help="Detect installed AspenTech versions and COM ProgIDs from Windows Registry")
def cmd_detect() -> None:
    _echo(detect_aspen_environment())


@main.command("status", help="Show persistent daemon and connected Aspen session status")
def cmd_status() -> None:
    _echo(daemon_call("status", timeout=15.0))


@main.command("open", help="Attach to open Aspen Plus GUI or open a .bkp/.apwz file")
@click.argument("filepath", required=False, default="")
@click.option("--visible/--headless", default=False, help="Show Aspen Plus GUI window")
@click.option("--attach/--no-attach", default=True, help="Prefer attaching via Windows ROT")
def cmd_open(filepath: str, visible: bool, attach: bool) -> None:
    _echo(daemon_call("connect_or_open", {"filepath": filepath or None, "visible": visible, "prefer_attach": attach}))


@main.command("gui", help="Show or hide the active Aspen Plus GUI window")
@click.argument("state", type=click.Choice(["show", "hide"], case_sensitive=False))
def cmd_gui(state: str) -> None:
    _echo(daemon_call("set_gui_visibility", {"visible": state.lower() == "show"}))


@main.command("tree", help="Inspect an Aspen Plus variable tree path")
@click.argument("path", default=r"\Data\Blocks")
@click.option("--depth", default=2, type=int)
@click.option("--compact/--full", default=True)
def cmd_tree(path: str, depth: int, compact: bool) -> None:
    _echo(daemon_call("inspect_tree", {"path": path, "max_depth": depth, "compact": compact}))


@main.command("search", help="Search tree nodes by keyword")
@click.argument("keyword")
@click.option("--root", default=r"\Data\Blocks")
@click.option("--depth", default=4, type=int)
def cmd_search(keyword: str, root: str, depth: int) -> None:
    _echo(daemon_call("search_variables", {"keyword": keyword, "root_path": root, "max_depth": depth}))


@main.command("get", help="Read one or more Aspen tree nodes")
@click.argument("paths", nargs=-1, required=True)
def cmd_get(paths: tuple[str, ...]) -> None:
    _echo(daemon_call("get_set_nodes", {"reads": list(paths), "writes": []}))


@main.command("set", help="Set Aspen tree nodes (PATH=VALUE)")
@click.argument("assignments", nargs=-1, required=True)
@click.option("--max-tol", default=None, type=float, help="Optional max TOL guard")
def cmd_set(assignments: tuple[str, ...], max_tol: float | None) -> None:
    writes = []
    for item in assignments:
        if "=" not in item:
            raise click.BadParameter(f"Expected PATH=VALUE, got: {item}")
        k, v_raw = item.split("=", 1)
        try:
            v: Any = json.loads(v_raw)
        except Exception:
            v = v_raw
        writes.append({"path": k, "value": v})
    _echo(daemon_call("get_set_nodes", {"reads": [], "writes": writes, "max_tolerance": max_tol}))


@main.command("run", help="Run simulation with optional convergence rescue")
@click.option("--reinit/--no-reinit", default=False)
@click.option("--rescue/--no-rescue", default=True)
@click.option("--max-tol", default=None, type=float)
def cmd_run(reinit: bool, rescue: bool, max_tol: float | None) -> None:
    _echo(daemon_call("run_simulation", {"reinit": reinit, "auto_rescue": rescue, "max_tolerance": max_tol}))


@main.command("sync-dp", help="Sync Column Internals hydraulic delta-P back into DP_COL")
@click.argument("block_id")
def cmd_sync_dp(block_id: str) -> None:
    _echo(daemon_call("sync_column_dp", {"block_id": block_id}))


@main.command("extract", help="Extract normalized streams, blocks, internals, and utility summary")
def cmd_extract() -> None:
    _echo(daemon_call("extract_flowsheet_data", {}, timeout=90.0))


@main.command("sensitivity", help="Run parameter sensitivity sweep from JSON config")
@click.option("--config", "cfg_arg", required=True)
def cmd_sensitivity(cfg_arg: str) -> None:
    _echo(daemon_call("sensitivity_sweep", _load_json_arg(cfg_arg), timeout=900.0))


@main.command("nsga2", help="Run constrained NSGA-II multi-objective optimization from JSON config")
@click.option("--config", "cfg_arg", required=True)
def cmd_nsga2(cfg_arg: str) -> None:
    _echo(daemon_call("nsga2_optimize", _load_json_arg(cfg_arg), timeout=1800.0))


@main.command("edr-connect", help="Connect to Aspen EDR COM (`BJACWIN.BJACApp`)")
@click.argument("filepath", required=False, default="")
@click.option("--visible/--headless", default=False)
def cmd_edr_connect(filepath: str, visible: bool) -> None:
    _echo(daemon_call("connect_edr", {"filepath": filepath or None, "visible": visible}, timeout=120.0))


@main.command("dynamics-connect", help="Connect to Aspen Plus Dynamics COM (`AD Application`)")
@click.argument("dynf_path", required=False, default="")
@click.option("--visible/--headless", default=False)
def cmd_dynamics_connect(dynf_path: str, visible: bool) -> None:
    _echo(daemon_call("connect_dynamics", {"dynf_path": dynf_path or None, "visible": visible}, timeout=180.0))


@main.command("save", help="Save .bkp/.apwz and clean transient scratch files")
@click.argument("output_path")
@click.option("--apwz/--bkp-only", default=True)
def cmd_save(output_path: str, apwz: bool) -> None:
    _echo(daemon_call("save_model", {"output_path": output_path, "also_save_apwz": apwz}))


@main.command("close", help="Close Aspen sessions and optionally shut down the daemon")
@click.option("--shutdown/--keep-daemon", default=False)
def cmd_close(shutdown: bool) -> None:
    _echo(daemon_call("shutdown_daemon" if shutdown else "close_sessions"))


if __name__ == "__main__":
    main()
