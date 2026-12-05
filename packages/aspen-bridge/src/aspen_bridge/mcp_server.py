"""Standard Model Context Protocol (MCP) Server for AspenTech COM Automation.

Routes requests through the persistent STA COM Session Daemon so warm calls
execute without repeated Aspen cold-starts and multiple clients can share one
live session.
"""
from __future__ import annotations

import json
from typing import Any

try:
    from mcp.server import MCPServer as _ServerClass
except ImportError:
    from mcp.server.fastmcp import FastMCP as _ServerClass  # type: ignore[no-redef]

from .client import daemon_call

mcp = _ServerClass("aspen-bridge")


def _fmt(data: Any) -> str:
    return json.dumps(data, ensure_ascii=False, indent=2)


@mcp.tool()
def aspen_session_status() -> str:
    """Inspect persistent COM daemon health, detected Aspen versions, and active session status."""
    return _fmt(daemon_call("status", timeout=15.0))


@mcp.tool()
def aspen_connect_or_open(
    filepath: str = "",
    visible: bool = False,
    prefer_attach: bool = True,
) -> str:
    """Attach to an open desktop Aspen Plus window via ROT or load a `.bkp`/`.apwz` model in the daemon."""
    return _fmt(
        daemon_call(
            "connect_or_open",
            {"filepath": filepath or None, "visible": visible, "prefer_attach": prefer_attach},
            timeout=180.0,
        )
    )


@mcp.tool()
def aspen_set_gui_visibility(visible: bool = True) -> str:
    """Toggle foreground GUI visibility for the active Aspen Plus COM instance."""
    return _fmt(daemon_call("set_gui_visibility", {"visible": visible}, timeout=15.0))


@mcp.tool()
def aspen_inspect_tree(
    path: str = r"\Data\Blocks",
    max_depth: int = 2,
    compact: bool = True,
) -> str:
    """Browse an Aspen Plus variable tree branch (values, units, children, fuzzy ancestor hints)."""
    return _fmt(
        daemon_call(
            "inspect_tree",
            {"path": path, "max_depth": max_depth, "compact": compact},
            timeout=30.0,
        )
    )


@mcp.tool()
def aspen_search_variables(
    keyword: str,
    root_path: str = r"\Data\Blocks",
    max_depth: int = 4,
    limit: int = 40,
) -> str:
    """Search Aspen tree nodes recursively by keyword across names and string values."""
    return _fmt(
        daemon_call(
            "search_variables",
            {"keyword": keyword, "root_path": root_path, "max_depth": max_depth, "limit": limit},
            timeout=45.0,
        )
    )


@mcp.tool()
def aspen_get_set_nodes(
    reads: list[str] | None = None,
    writes: list[dict[str, Any]] | None = None,
    max_tolerance: float | None = None,
) -> str:
    """Batch-read and batch-write Aspen tree nodes with automatic `.bkp` pre-write snapshots."""
    return _fmt(
        daemon_call(
            "get_set_nodes",
            {"reads": reads or [], "writes": writes or [], "max_tolerance": max_tolerance},
            timeout=45.0,
        )
    )


@mcp.tool()
def aspen_run_simulation(
    reinit: bool = False,
    auto_rescue: bool = True,
    homotopy_target: dict[str, Any] | None = None,
    max_tolerance: float | None = None,
) -> str:
    """Run the active Aspen Plus flowsheet with optional staged convergence rescue and snapshot rollback."""
    return _fmt(
        daemon_call(
            "run_simulation",
            {
                "reinit": reinit,
                "auto_rescue": auto_rescue,
                "homotopy_target": homotopy_target,
                "max_tolerance": max_tolerance,
            },
            timeout=360.0,
        )
    )


@mcp.tool()
def aspen_sync_column_pressure_drop(block_id: str) -> str:
    """Read RadFrac Column Internals calculated delta-P, write back to `DP_COL`, and re-run."""
    return _fmt(daemon_call("sync_column_dp", {"block_id": block_id}, timeout=180.0))


@mcp.tool()
def aspen_extract_flowsheet_data() -> str:
    """Extract normalized streams, blocks, ports, internals, thermal streams, and utility duties."""
    return _fmt(daemon_call("extract_flowsheet_data", {}, timeout=90.0))


@mcp.tool()
def aspen_sensitivity_sweep(
    variables: list[dict[str, Any]],
    responses: list[dict[str, str]],
    reinit_on_fail: bool = True,
    max_tolerance: float | None = None,
) -> str:
    """Execute 1D or multi-dimensional parameter sweeps on a warm Aspen Plus session."""
    return _fmt(
        daemon_call(
            "sensitivity_sweep",
            {
                "variables": variables,
                "responses": responses,
                "reinit_on_fail": reinit_on_fail,
                "max_tolerance": max_tolerance,
            },
            timeout=900.0,
        )
    )


@mcp.tool()
def aspen_nsga2_optimize(
    decision_vars: list[dict[str, Any]],
    objectives: list[dict[str, Any]],
    constraints: list[dict[str, Any]] | None = None,
    pop_size: int = 16,
    n_generations: int = 8,
    seed: int = 42,
    max_tolerance: float | None = None,
) -> str:
    """Run constrained NSGA-II multi-objective optimization coupled to live Aspen Plus COM + TOPSIS knee selection."""
    return _fmt(
        daemon_call(
            "nsga2_optimize",
            {
                "decision_vars": decision_vars,
                "objectives": objectives,
                "constraints": constraints or [],
                "pop_size": pop_size,
                "n_generations": n_generations,
                "seed": seed,
                "max_tolerance": max_tolerance,
            },
            timeout=1800.0,
        )
    )


@mcp.tool()
def aspen_edr_connect(filepath: str = "", visible: bool = False) -> str:
    """Connect to Aspen EDR (`BJACWIN.BJACApp`) via COM and optionally open an `.edr` file."""
    return _fmt(
        daemon_call(
            "connect_edr",
            {"filepath": filepath or None, "visible": visible},
            timeout=120.0,
        )
    )


@mcp.tool()
def aspen_dynamics_connect(dynf_path: str = "", visible: bool = False) -> str:
    """Connect to Aspen Plus Dynamics (`AD Application`) via COM and optionally open a `.dynf` file."""
    return _fmt(
        daemon_call(
            "connect_dynamics",
            {"dynf_path": dynf_path or None, "visible": visible},
            timeout=180.0,
        )
    )


@mcp.tool()
def aspen_save_model(
    output_path: str,
    also_save_apwz: bool = True,
) -> str:
    """Save `.bkp` (and optionally `.apwz`) via native Aspen COM and quarantine transient scratch files."""
    return _fmt(
        daemon_call(
            "save_model",
            {"output_path": output_path, "also_save_apwz": also_save_apwz},
            timeout=90.0,
        )
    )


@mcp.tool()
def aspen_close_sessions(shutdown_daemon: bool = False) -> str:
    """Close active Aspen Plus / EDR / Dynamics sessions and optionally stop the daemon."""
    action = "shutdown_daemon" if shutdown_daemon else "close_sessions"
    return _fmt(daemon_call(action, {}, timeout=45.0))


def main() -> None:
    import threading
    from .client import _is_alive, _read_state
    from .session_daemon import serve_daemon

    if not _is_alive(_read_state()):
        t = threading.Thread(target=serve_daemon, name="EmbeddedAspenDaemon", daemon=True)
        t.start()
    mcp.run(transport="stdio")


if __name__ == "__main__":
    main()
