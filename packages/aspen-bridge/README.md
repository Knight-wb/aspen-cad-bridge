# aspen-bridge

Persistent Windows STA COM bridge, Model Context Protocol (`stdio`) server, CLI (`aspen-ctl`), convergence doctor, and NSGA-II optimizer for **Aspen Plus**, **Aspen EDR**, and **Aspen Plus Dynamics**.

---

## Key Features

- **Persistent Single-Threaded STA COM Daemon (`session_daemon.py`)**: Keeps live `Apwn.Document` COM objects warm in a dedicated Windows STA thread across tool calls, eliminating multi-second COM cold starts while allowing interactive GUI show/hide toggling (`aspen_set_gui_visibility`).
- **Auto-Detection Across Aspen Versions (`com_utils.py`)**: Scans Windows Registry keys covering **Aspen Plus V8.8 through V15+** (`V11+` full protocol tier, `V9–V10` partial compatibility). Verified live against **Aspen Plus V14.0 (`40.0`)**.
- **Convergence Doctor (`convergence_doctor.py`)**: Reads Aspen `Data\Results Summary\Run-Status` diagnostics and applies progressive convergence recovery strategies (block reset/reinitialization, tear-stream Wegstein bounds, RadFrac damping/algorithm tuning) without altering user convergence tolerances.
- **Process Optimization (`optimization.py`)**: Sensitivity sweeps and `pymoo`-backed NSGA-II multi-objective flowsheet optimization over arbitrary Aspen tree variable paths.
- **Downstream COM Adapters (`com_adapters.py`)**:
  - `AspenDynamicsAdapter`: Attaches to open Aspen Plus Dynamics sessions, runs/pauses/steps dynamic integration, extracts controller faceplates, and runs step-response sweeps.
  - `AspenEDRAdapter`: Connects to, opens, and closes local `.edr` documents via COM (`connect` / `open` / `close` only — automated COM-driven EDR sizing/rating is not part of this open-source bridge).

---

## MCP Tools (15 Tools)

Exposed over `stdio` by `python -m aspen_bridge.mcp_server`:

| Category | Tool Name | Purpose |
| :--- | :--- | :--- |
| Session | `aspen_session_status` | Detect installed Aspen versions, check daemon state, or inspect loaded flowsheet status |
| Session | `aspen_connect_or_open` | Connect to a running Aspen instance or open a `.bkp` / `.apwz` file |
| Session | `aspen_set_gui_visibility` | Toggle live Aspen Plus window visibility |
| Session | `aspen_save_model` | Save `.bkp` / `.apwz` and clean run state |
| Session | `aspen_close_sessions` | Shutdown persistent COM daemon sessions |
| Tree & Variables | `aspen_inspect_tree` | Traverse Aspen variable tree (`\Data\...`) |
| Tree & Variables | `aspen_search_variables` | Search block, stream, and reaction nodes by pattern |
| Tree & Variables | `aspen_get_set_nodes` | Batch read and write Aspen tree node values |
| Simulation | `aspen_run_simulation` | Run simulation with optional reinit and convergence recovery |
| Simulation | `aspen_sync_column_pressure_drop` | Sync RadFrac hydraulic stage pressure drops (`DP_COL`) |
| Extraction | `aspen_extract_flowsheet_data` | Extract structured block duties, column profiles, and stream properties |
| Optimization | `aspen_sensitivity_sweep` | 1D/ND parametric sensitivity sweep over Aspen nodes |
| Optimization | `aspen_nsga2_optimize` | Multi-objective NSGA-II Pareto optimization via `pymoo` |
| Downstream | `aspen_edr_connect` | Attach to or open an `.edr` file via COM |
| Downstream | `aspen_dynamics_connect` | Attach to, step, inspect, or sweep Aspen Plus Dynamics |

---

## CLI (`aspen-ctl` — 17 Subcommands)

```text
aspen-ctl detect
aspen-ctl status
aspen-ctl open <file.bkp> [--visible]
aspen-ctl gui <show|hide>
aspen-ctl tree <path> [--depth 2]
aspen-ctl search <query>
aspen-ctl get <node_path>
aspen-ctl set <node_path> <value>
aspen-ctl run [--reinit]
aspen-ctl sync-dp <column_block_id>
aspen-ctl extract
aspen-ctl sensitivity ...
aspen-ctl nsga2 ...
aspen-ctl edr-connect <file.edr>
aspen-ctl dynamics-connect ...
aspen-ctl save <out_path>
aspen-ctl close
```

---

## Installation & Testing

```powershell
cd packages\aspen-bridge
python -m pip install -e .

# Run offline unit tests (6 tests verifying COM utils, config, convergence rules, and mocked COM sessions)
python -m unittest discover -s tests -v
```
