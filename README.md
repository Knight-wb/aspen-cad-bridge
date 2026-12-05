# aspen-cad-bridge

Agent tool bridges and MCP servers connecting AI coding and reasoning agents to **Aspen Plus** (Windows COM / Persistent STA Daemon) and **AutoCAD** (ObjectARX .NET / Headless Console / Standalone Engine & Clean DXF).

![aspen-cad-bridge Demo](docs/images/aspen_cad_bridge_demo.gif)

> **Full 1080p @ 60fps Promo Film & Release Assets:** [GitHub Releases `v1.0.0`](https://github.com/Knight-wb/aspen-cad-bridge/releases/tag/v1.0.0) · [Download `aspen_cad_bridge_v1.0.0_promo_1080p60.mp4`](https://github.com/Knight-wb/aspen-cad-bridge/releases/download/v1.0.0/aspen_cad_bridge_v1.0.0_promo_1080p60.mp4)

---

## Problem Statement

Chemical process design and engineering drafting rely heavily on desktop applications whose live state lives inside proprietary runtime environments:

- **Aspen Plus** exposes flowsheet topology, stream tables, convergence controls, and equipment models through late-bound Windows STA COM trees (`IHapp`), which hang on cold startups, block multi-threaded callers, and fail silently without explicit version and diagnostic handling.
- **AutoCAD** stores drawings inside in-memory `AcDbDatabase` object graphs via `.NET` ObjectARX APIs. Writing one-off AutoLISP scripts or external DXF parsers loses access to real entity bounding boxes, standard SHX typography, block imports, and automated overlap auditing.

This repository packages the **open-source tool layers** (`aspen-bridge` and `autocad-bridge`) that expose deterministic read/write/run/audit/render primitives over MCP (`stdio`), CLI, and loopback HTTP.

---

## Open-Source Bridges vs. Private Orchestration Layer

This repository contains strictly the reusable tool-layer adapters and local runtime bridges. End-to-end process synthesis, domain-specific competition rules, and cross-stage intermediate representations remain in a private orchestration repository:

```mermaid
flowchart LR
    U["Engineering Intent / Agent Prompt"] --> P["Private End-to-End Orchestrator (Closed Source)"]
    P -->|"Process Synthesis & Closed-Loop Specs"| A["packages/aspen-bridge (MIT Open Source)"]
    P -->|"Structured CAD Blueprints"| C["packages/autocad-bridge (MIT Open Source)"]

    subgraph OSS["aspen-cad-bridge (This Public Repository)"]
        A <-->|"Persistent Windows STA COM Daemon (15 MCP Tools / 17 CLI)"| AP["Aspen Plus / EDR / Dynamics"]
        C <-->|"4-Tier Router: ObjectARX HTTP / CoreConsole / Standalone / DXF (8 MCP Tools / 11 CLI)"| AC["AutoCAD / Clean DXF & PNG"]
    end

    A -.->|"Converged Streams, Hydraulics & Equipment Duty"| P
    AC -.->|"Audited -2004.dwg / .dxf / Previews"| P
```

In the private workflow, an upstream agent drives `aspen-bridge` to converge chemical flowsheets, synchronize packed/tray column hydraulics (`DP_COL`), extract equipment and stream data, and pass structured blueprints into `autocad-bridge` to generate multi-sheet engineering drawings (`0` geometry overlap errors / `0` audit warnings).

---

## Capabilities Matrix

| Package | Stack & Runtime | Interfaces | Core Capabilities Verified |
| :--- | :--- | :--- | :--- |
| [`packages/aspen-bridge`](packages/aspen-bridge/README.md) | Python `>=3.10`, `pywin32`, `mcp`, `click`, `pymoo`, `numpy` | **15 MCP tools** (`stdio`)<br>**17 `aspen-ctl` CLI commands**<br>Persistent STA COM daemon | Registry detection for V8.8–V15+ (**verified live on Aspen Plus V14.0**), BKP/APWZ attach/open, GUI show/hide, `IHapp` tree inspection & variable search, bulk read/set, step/run + `TOL` / `Reinit` convergence diagnostics, `DP_COL` sync, sensitivity sweeps, NSGA-II multi-objective optimization, Dynamics COM bridge, EDR connect/open/close |
| [`packages/autocad-bridge`](packages/autocad-bridge/README.md) | C# (`.NET 4.5` x64, zero NuGet)<br>Node.js CommonJS (zero npm) | **8 MCP tools** (`stdio`)<br>**11 `cadpilot-ctl` CLI commands**<br>**9 local HTTP routes**<br>**11 AutoCAD commands** | 4-tier execution router (live ObjectARX `127.0.0.1:18620..18624` -> `accoreconsole.exe` -> `CadPilot.Standalone.exe` -> `dxf-fallback.js`), declarative JSON blueprint execution, handle/layer surgical edits, scene-graph spatial inspection, geometry overlap auditing, `ANSI_936` DXF export, `2600x1840` PNG & raster-JPEG PDF rendering, `CPSTUDIO` DPAPI-encrypted multi-protocol LLM palette (including xAI Grok) |

---

## Typical End-to-End Agent Workflow

1. **Attach or open flowsheet (`aspen-bridge`)**: `aspen_connect_or_open` launches or attaches to the persistent Windows STA COM worker holding Aspen Plus (`V14.0` tested) without paying COM startup overhead on every tool call.
2. **Inspect, diagnose, and optimize (`aspen-bridge`)**: `aspen_search_variables` and `aspen_inspect_tree` locate block/stream nodes; `aspen_run_simulation` executes and runs diagnostic classification on convergence errors/warnings; `aspen_sync_column_pressure_drop` aligns RadFrac hydraulics; `aspen_nsga2_optimize` explores process trade-offs; `aspen_extract_flowsheet_data` returns structured stream and unit metrics.
3. **Draft and inspect in CAD (`autocad-bridge`)**: An agent maps process equipment and piping coordinates into a declarative blueprint JSON and invokes `cad_execute_blueprint`, routing automatically to a live AutoCAD ObjectARX session (`127.0.0.1:18620`) or the standalone headless engine (`CadPilot.Standalone.exe`).
4. **Audit, surgically patch, and visually verify (`autocad-bridge`)**: `cad_audit_and_render` checks frame bounds, text overlaps, zero-length entities, and routing collisions against equipment envelopes, outputting a crisp `2600x1840` PNG preview; `cad_inspect_drawing` and `cad_surgical_edit` fix targeted entity handles without regenerating the whole sheet.

---

## Rendered Benchmark Outputs (`autocad-bridge`)

All three domain blueprints below were executed and audited cleanly with `CadPilot.Standalone.exe` (`auditErrors: 0`, `auditWarnings: 0`) via `packages/autocad-bridge/scripts/run-benchmarks.js`:

| Chemical Process P&ID & Column Sheet | Mechanical Gear Shaft Assembly | Architectural Lab Floorplan |
| :---: | :---: | :---: |
| ![Chemical P&ID](docs/images/01_chemical_distillation_pid_and_column.png) | ![Mechanical Shaft](docs/images/02_mechanical_gear_shaft_assembly.png) | ![Architectural Floorplan](docs/images/03_architectural_lab_floorplan.png) |

---

## Quick Start

### 1. Run Verification Tests (Works Without Aspen Plus or AutoCAD Installed)

```powershell
# aspen-bridge offline unit tests (6 tests)
cd packages\aspen-bridge
python -m pip install -e .
python -m unittest discover -s tests -v

# autocad-bridge standalone MSBuild + benchmark suite (8 MCP tools + 3 domain blueprints)
cd ..\autocad-bridge
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe src\CadPilot.Standalone\CadPilot.Standalone.csproj /p:Configuration=Release /p:Platform=x64
node scripts\run-benchmarks.js
```

> To build the full AutoCAD ObjectARX plugin (`CadPilot.UI.dll`), pass your local SDK directory:
> `MSBuild.exe src\CADPilot.sln /p:Configuration=Release /p:Platform=x64 /p:AcadSdkDir="C:\Autodesk\ObjectARX_2024"`

### 2. MCP Client Configuration

```json
{
  "mcpServers": {
    "aspen-bridge": {
      "command": "python",
      "args": ["-m", "aspen_bridge.mcp_server"]
    },
    "autocad-bridge": {
      "command": "node",
      "args": ["C:/path/to/aspen-cad-bridge/packages/autocad-bridge/mcp-server/index.js"]
    }
  }
}
```

### 3. Configuring xAI Grok Inside AutoCAD (`CPSTUDIO`)

Run `NETLOAD` on `CadPilot.UI.dll` inside AutoCAD and open the dockable palette via `CPSTUDIO`. API keys are encrypted locally using Windows DPAPI (`ProtectedData` for `DataProtectionScope.CurrentUser`):

- **Provider Protocol**: `OpenAI Compatible`
- **Base URL**: `https://api.x.ai/v1`
- **Model**: e.g. `grok-3` or `grok-code-fast-1`

---

## License & Trademarks

- Licensed under the [MIT License](LICENSE).
- **Third-Party Software Notice**: *Aspen Plus*, *Aspen Exchanger Design & Rating (EDR)*, and *Aspen Plus Dynamics* are trademarks of Aspen Technology, Inc. *AutoCAD* and *ObjectARX* are trademarks of Autodesk, Inc. Users require valid local commercial licenses to run live COM or ObjectARX integrations; the standalone DXF/PNG engine (`CadPilot.Standalone`) and offline tests operate without commercial SDKs or installations.
