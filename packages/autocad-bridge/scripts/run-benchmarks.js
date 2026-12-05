"use strict";

const assert = require("assert");
const fs = require("fs");
const path = require("path");
const { spawn } = require("child_process");
const { dispatchCadTask, getEnvironmentStatus } = require("../mcp-server/cad-driver");
const { parseEngineeringDocument } = require("../mcp-server/doc-parser");

const REPO_ROOT = path.resolve(__dirname, "..");
const BLUEPRINTS_DIR = path.join(REPO_ROOT, "samples", "blueprints");
const OUTPUTS_DIR = path.join(REPO_ROOT, "_verify");

async function verifyMcpProtocolHandshake() {
  return new Promise((resolve, reject) => {
    const serverScript = path.join(REPO_ROOT, "mcp-server", "index.js");
    const child = spawn(process.execPath, [serverScript], { stdio: ["pipe", "pipe", "pipe"] });
    const responses = [];
    let buf = "";

    child.stdout.on("data", (d) => {
      buf += d.toString("utf8");
      const lines = buf.split("\n");
      buf = lines.pop();
      for (const line of lines) {
        if (!line.trim()) continue;
        responses.push(JSON.parse(line));
        if (responses.length >= 2) {
          child.kill();
          resolve(responses);
        }
      }
    });

    child.on("error", reject);
    setTimeout(() => {
      child.kill();
      reject(new Error("MCP stdio handshake timed out"));
    }, 8000);

    child.stdin.write(
      JSON.stringify({
        jsonrpc: "2.0",
        id: 1,
        method: "initialize",
        params: { protocolVersion: "2024-11-05", capabilities: {}, clientInfo: { name: "bench", version: "1.0" } }
      }) + "\n"
    );
    child.stdin.write(JSON.stringify({ jsonrpc: "2.0", id: 2, method: "tools/list", params: {} }) + "\n");
  });
}

async function main() {
  if (!fs.existsSync(OUTPUTS_DIR)) fs.mkdirSync(OUTPUTS_DIR, { recursive: true });

  console.log("=== [1/5] Checking CAD Runtime & MCP Handshake ===");
  const envStatus = await getEnvironmentStatus();
  console.log("Environment:", JSON.stringify(envStatus));
  const mcpHandshake = await verifyMcpProtocolHandshake();
  const toolCount = mcpHandshake[1].result.tools.length;
  assert.strictEqual(toolCount, 8, `Expected 8 MCP tools, got ${toolCount}`);
  console.log(`MCP Server verified: ${toolCount} tools registered.`);

  console.log("\n=== [2/5] Testing Engineering Spec Extraction ===");
  const sampleCsv = path.join(OUTPUTS_DIR, "sample_spec.csv");
  fs.writeFileSync(
    sampleCsv,
    "Equipment,Diameter_mm,Design_Pressure_MPa,Material\nT-101,1200,0.4,S30408\nE-101,600,0.6,Q345R\n",
    "utf8"
  );
  const docRes = parseEngineeringDocument(sampleCsv, 4000);
  assert.strictEqual(docRes.success, true);
  assert.ok(docRes.tableCount >= 1);
  console.log(`Parsed CSV spec -> tables: ${docRes.tableCount}, metrics: ${docRes.extractedParameters.length}`);

  console.log("\n=== [3/5] Executing 3 Flagship Blueprints (Standalone C# Kernel) ===");
  const cases = [
    "01_chemical_distillation_pid_and_column",
    "02_mechanical_gear_shaft_assembly",
    "03_architectural_lab_floorplan"
  ];

  const summaryReport = [];

  for (const caseName of cases) {
    const bpPath = path.join(BLUEPRINTS_DIR, `${caseName}.json`);
    const outDxf = path.join(OUTPUTS_DIR, `${caseName}.dxf`);
    const outPng = path.join(OUTPUTS_DIR, `${caseName}.png`);
    const outAuditGridPng = path.join(OUTPUTS_DIR, `${caseName}_calibrated_grid.png`);

    const bpObj = JSON.parse(fs.readFileSync(bpPath, "utf8"));
    const t0 = Date.now();
    const res = await dispatchCadTask("execute_blueprint", {
      blueprint: bpObj,
      outputDxfPath: outDxf,
      outputPngPath: outPng,
      preferStandalone: true,
      renderGrid: false
    });
    const elapsedMs = Date.now() - t0;

    const auditRes = await dispatchCadTask("audit_and_render", {
      inputDwgPath: outDxf,
      outputPngPath: outAuditGridPng,
      scale: (bpObj.sheet && bpObj.sheet.scale) || 1.0,
      autoFix: false,
      preferStandalone: true,
      renderGrid: true
    });

    assert.strictEqual(res.success, true, `${caseName} execute failed`);
    assert.strictEqual(auditRes.errorCount, 0, `${caseName} has audit errors`);
    assert.strictEqual(auditRes.warningCount, 0, `${caseName} has audit warnings`);

    const record = {
      caseName,
      engine: res.engine,
      success: res.success,
      elapsedMs,
      cadFile: path.basename(outDxf),
      pngFileSizeBytes: fs.existsSync(outPng) ? fs.statSync(outPng).size : 0,
      createdEntityCount: res.createdEntityCount,
      autoFixedCollisions: res.autoFixedCollisions,
      auditErrors: auditRes.errorCount,
      auditWarnings: auditRes.warningCount
    };
    summaryReport.push(record);
    console.log(`[PASS] ${caseName}:`, JSON.stringify(record));
  }

  console.log("\n=== [4/5] Testing Scene Graph + Surgical Edit + Block Library Clone ===");
  const baseMechDxf = path.join(OUTPUTS_DIR, "02_mechanical_gear_shaft_assembly.dxf");
  const sceneRes = await dispatchCadTask("inspect_drawing", {
    inputDwgPath: baseMechDxf,
    mode: "overview",
    preferStandalone: true
  });
  assert.ok(sceneRes.totalEntities > 0);
  console.log(`SceneGraph extracted -> totalEntities: ${sceneRes.totalEntities}`);

  const modifiedMechDxf = path.join(OUTPUTS_DIR, "04_surgical_modified.dxf");
  const modifiedMechPng = path.join(OUTPUTS_DIR, "04_surgical_modified.png");
  const editRes = await dispatchCadTask("surgical_edit", {
    inputDwgPath: baseMechDxf,
    outputDwgPath: modifiedMechDxf,
    outputPngPath: modifiedMechPng,
    preferStandalone: true,
    operations: [
      {
        action: "modify_text",
        layerFilter: "文字说明",
        find: "JX-2026-GS-02",
        replaceWith: "JX-2026-GS-02-REV.B"
      }
    ]
  });
  assert.strictEqual(editRes.success, true);

  const blockImportRes = await dispatchCadTask("import_blocks", {
    inputDwgPath: modifiedMechDxf,
    sourceBlockPath: baseMechDxf,
    blockName: "STD_GEAR_SHAFT_UNIT",
    outputDwgPath: modifiedMechDxf,
    preferStandalone: true
  });
  assert.strictEqual(blockImportRes.success, true);

  console.log("\n=== [5/5] All benchmarks passed ===");
  console.log(JSON.stringify(summaryReport, null, 2));
}

main().catch((err) => {
  console.error("Benchmark failed:", err);
  process.exit(1);
});
