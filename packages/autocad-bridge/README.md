# autocad-bridge

Four-tier **AutoCAD** bridge (**ObjectARX HTTP Plugin + Headless `accoreconsole.exe` + Standalone C#/.NET Engine + Pure Node.js DXF Fallback**) with an **8-tool MCP server**, **11-command CLI**, spatial auditing, surgical entity editing, and an in-AutoCAD AI studio palette (`CPSTUDIO`).

---

## Architecture & 4-Tier Execution Router

All CAD operations run through `mcp-server/cad-driver.js`, automatically probing and selecting the highest-fidelity runtime available:

1. **Tier 1 — Live AutoCAD ObjectARX HTTP Bridge (`127.0.0.1:18620..18624`)**: `LocalBridgeServer.cs` (`CadPilot.UI.dll`) executes blueprints directly inside the active user `AcDbDatabase` or via off-screen side databases and saves target DWG versions (`2004`, `2010`, `2013`, `2018`).
2. **Tier 2 — AutoCAD Core Console (`accoreconsole.exe`)**: Invokes headless AutoCAD batch commands (`CP_JOB`, `CP_EXEC`, `CP_SURGICAL`, `CP_AUDIT`, `CP_IMPORT_BLOCKS`, `CP_CLEAN`).
3. **Tier 3 — Standalone C#/.NET 4.5 Engine (`CadPilot.Standalone.exe`)**: Zero-AutoCAD-dependency engine (`ICadPrimitiveSink`) implementing standard GB/T layers, clean `ANSI_936` DXF generation (`CleanDxfCodec.cs`), spatial auditing, `2600x1840` PNG rendering, and raster-JPEG PDF export (`%PDF-1.4` wrapper around rendered JPEG — vector PDF export is not implemented).
4. **Tier 4 — Pure Node.js DXF Fallback (`dxf-fallback.js`)**: Zero-dependency CommonJS DXF emitter when neither AutoCAD nor compiled `.NET` binaries are present.

> **Technology Stack**: Pure C# (`.NET Framework 4.5` x64, zero NuGet packages) + pure Node.js CommonJS (zero npm packages). Does not depend on Python, `ezdxf`, or external AutoCAD COM dispatch.

---

## Interfaces

### MCP Server (`mcp-server/index.js` — 8 Tools)

- `cad_get_status`: Probe live ObjectARX bridge ports (`18620..18624`), `accoreconsole.exe`, and `CadPilot.Standalone.exe` availability.
- `cad_inspect_drawing`: Extract overview layer counts, block references, handle lists, and spatial bounding regions from `.dwg` or blueprint scene graphs.
- `cad_execute_blueprint`: Build chemical, mechanical, architectural, or custom geometric entities from validated declarative blueprint JSON, optionally saving `.dwg`/`.dxf` and rendering PNG previews.
- `cad_surgical_edit`: Move, erase, re-layer, or re-text specific entities by handle or bounding box without re-creating the drawing.
- `cad_audit_and_render`: Run automated checks (frame overflow, equipment-envelope pipe collisions, text/geometry overlaps, zero-length entities) with optional `autoFix` and `2600x1840` PNG rendering.
- `cad_import_block_library`: Import external `.dwg`/`.dxf` block definitions into a target drawing database.
- `cad_extract_engineering_spec`: Parse `.txt`, `.md`, `.csv`, and `.json` engineering schedules into structured specs.
- `cad_cleanroom_sanitize`: Scrub generator comments, custom XData tags, and metadata from `DatabaseSummaryInfo` prior to clean delivery.

### CLI (`mcp-server/cli.js` — 11 Commands)

`status`, `execute`, `audit`, `parse-doc`, `inspect`, `surgical-edit`, `import-blocks`, `cleanroom-sanitize`, `pick-point`, `deliver-acad`, `convert-dwg2004`.

### AutoCAD Plugin & Local HTTP Bridge

- **Interactive AutoCAD Commands (`PluginEntry.cs`)**: `CPSTUDIO`, `CPAUDIT`, `CPCLEAN`, `CPBRIDGE`.
- **CoreConsole Commands (`CoreConsoleCommands.cs`)**: `CP_JOB`, `CP_EXEC`, `CP_SURGICAL`, `CP_SCENE`, `CP_AUDIT`, `CP_IMPORT_BLOCKS`, `CP_CLEAN`.
- **HTTP Bridge Routes (`LocalBridgeServer.cs`)**: `/health` (alias `/status`), `/scene`, `/execute-blueprint`, `/surgical-edit`, `/audit-render`, `/import-blocks`, `/clean-save`, `/convert-dxf-to-dwg`, `/pick-point`.
- **In-CAD LLM Palette (`StudioPaletteControl.cs` & `LlmGatewayClient.cs`)**: Dockable WinForms studio supporting Windows DPAPI (`CurrentUser`) encrypted API key storage and OpenAI-compatible (e.g. xAI Grok `https://api.x.ai/v1`), Anthropic Messages, and Google Gemini endpoints.

---

## Build & Benchmark Verification

```powershell
# 1. Build Standalone engine without AutoCAD SDK
cd packages\autocad-bridge
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe src\CadPilot.Standalone\CadPilot.Standalone.csproj /p:Configuration=Release /p:Platform=x64

# 2. (Optional) Build full AutoCAD ObjectARX plugin + Core + Standalone solution
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe src\CADPilot.sln /p:Configuration=Release /p:Platform=x64 /p:AcadSdkDir="C:\Autodesk\ObjectARX_2024"

# 3. Run benchmark suite (validates all 8 MCP tools, CSV parsing, surgical edits, block import, and 3 domain blueprints)
node scripts\run-benchmarks.js
```
