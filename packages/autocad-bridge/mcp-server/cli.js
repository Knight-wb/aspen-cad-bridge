#!/usr/bin/env node
"use strict";

const fs = require("fs");
const path = require("path");
const { getEnvironmentStatus, dispatchCadTask, convertDxfToDwgViaBridge, deliverAcadBatch } = require("./cad-driver");
const { parseEngineeringDocument } = require("./doc-parser");

function getOpt(args, flag, defVal) {
  const idx = args.indexOf(flag);
  if (idx >= 0 && idx + 1 < args.length) return args[idx + 1];
  return defVal;
}

function hasFlag(args, flag) {
  return args.indexOf(flag) >= 0;
}

async function main() {
  const args = process.argv.slice(2);
  const cmd = (args[0] || "help").toLowerCase();

  if (cmd === "status") {
    const st = await getEnvironmentStatus();
    console.log(JSON.stringify(st, null, 2));
    process.exit(0);
  }

  if (cmd === "execute") {
    const jsonPath = args[1];
    if (!jsonPath || !fs.existsSync(jsonPath)) {
      console.error("Blueprint JSON not found:", jsonPath);
      process.exit(2);
    }
    const raw = JSON.parse(fs.readFileSync(jsonPath, "utf8"));
    const bp = raw.blueprint || raw;
    const stem = path.basename(jsonPath, path.extname(jsonPath));
    const dir = path.dirname(jsonPath);
    const outDxf = getOpt(args, "--dxf", path.join(dir, stem + ".dxf"));
    const outDwg = getOpt(args, "--dwg", "");
    const outPng = getOpt(args, "--png", path.join(dir, stem + ".png"));
    const res = await dispatchCadTask("execute_blueprint", {
      blueprint: bp,
      outputDxfPath: outDxf,
      outputDwgPath: outDwg,
      outputPngPath: outPng,
      renderGrid: hasFlag(args, "--grid"),
      preferStandalone: hasFlag(args, "--standalone")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "audit") {
    const target = args[1];
    if (!target || !fs.existsSync(target)) {
      console.error("Target CAD file not found:", target);
      process.exit(2);
    }
    const outPng = getOpt(args, "--png", "");
    const res = await dispatchCadTask("audit_and_render", {
      inputDwgPath: target,
      outputPngPath: outPng,
      autoFix: hasFlag(args, "--autofix"),
      renderGrid: hasFlag(args, "--grid"),
      preferStandalone: hasFlag(args, "--standalone")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "parse-doc") {
    const docPath = args[1];
    const res = parseEngineeringDocument(docPath, Number(getOpt(args, "--max", "18000")));
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "inspect") {
    const target = args[1] && !args[1].startsWith("--") ? args[1] : "";
    const res = await dispatchCadTask("inspect_drawing", {
      inputDwgPath: target,
      mode: getOpt(args, "--mode", "overview"),
      limit: Number(getOpt(args, "--limit", "150")),
      preferStandalone: hasFlag(args, "--standalone")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "surgical-edit") {
    const target = args[1];
    const opsRaw = getOpt(args, "--ops", "[]");
    const ops = fs.existsSync(opsRaw) ? JSON.parse(fs.readFileSync(opsRaw, "utf8")) : JSON.parse(opsRaw);
    const res = await dispatchCadTask("surgical_edit", {
      inputDwgPath: target,
      outputDwgPath: getOpt(args, "--out", target),
      outputPngPath: getOpt(args, "--png", ""),
      operations: ops,
      preferStandalone: hasFlag(args, "--standalone")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "import-blocks") {
    const src = args[1];
    const res = await dispatchCadTask("import_blocks", {
      sourceBlockPath: src,
      blockName: getOpt(args, "--name", ""),
      inputDwgPath: getOpt(args, "--in", ""),
      outputDwgPath: getOpt(args, "--out", ""),
      preferStandalone: hasFlag(args, "--standalone")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "cleanroom-sanitize") {
    const target = args[1];
    const res = await dispatchCadTask("cleanroom_sanitize", {
      inputDwgPath: target,
      outputDwgPath: getOpt(args, "--out", target),
      author: getOpt(args, "--author", ""),
      title: getOpt(args, "--title", ""),
      preferStandalone: hasFlag(args, "--standalone")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "pick-point") {
    const res = await dispatchCadTask("pick_point", { prompt: getOpt(args, "--prompt", "\n请在绘图区点选基准坐标: ") });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "deliver-acad") {
    const target = args[1];
    const outDir = args[2] && !args[2].startsWith("--") ? args[2] : "";
    if (!target || !fs.existsSync(target)) {
      console.error("Path not found:", target);
      process.exit(2);
    }
    const stat = fs.statSync(target);
    const dxfFiles = stat.isDirectory()
      ? fs.readdirSync(target).filter((f) => /\.dxf$/i.test(f)).map((f) => path.join(target, f))
      : [target];
    const res = await deliverAcadBatch(dxfFiles, outDir, {
      autoLaunch: hasFlag(args, "--auto-launch"),
      timeoutMs: Number(getOpt(args, "--timeout", "45")) * 1000,
      dwgVersion: getOpt(args, "--dwg-version", "2004")
    });
    console.log(JSON.stringify(res, null, 2));
    process.exit(res.success === false ? 1 : 0);
  }

  if (cmd === "convert-dwg2004") {
    const target = args[1];
    const outDir = args[2] || "";
    if (!target || !fs.existsSync(target)) {
      console.error("Path not found:", target);
      process.exit(2);
    }
    const stat = fs.statSync(target);
    const dxfFiles = stat.isDirectory()
      ? fs.readdirSync(target).filter((f) => /\.dxf$/i.test(f)).map((f) => path.join(target, f))
      : [target];

    const results = [];
    for (const dxf of dxfFiles) {
      const destDwg = outDir
        ? path.join(outDir, path.basename(dxf, path.extname(dxf)) + "_2004.dwg")
        : path.join(path.dirname(dxf), path.basename(dxf, path.extname(dxf)) + "_2004.dwg");
      const r = await convertDxfToDwgViaBridge(dxf, destDwg, "2004");
      results.push({ sourceDxf: dxf, targetDwg: destDwg, ...r });
    }
    console.log(JSON.stringify({ success: results.every((x) => x.success !== false), converted: results }, null, 2));
    process.exit(results.every((x) => x.success !== false) ? 0 : 1);
  }

  console.log("CADPilot CLI v2.1.0");
  console.log("Usage:");
  console.log("  cadpilot-ctl status");
  console.log("  cadpilot-ctl execute <blueprint.json> [--dxf out.dxf] [--dwg out.dwg] [--png out.png] [--standalone] [--grid]");
  console.log("  cadpilot-ctl audit <file.dxf|file.dwg> [--png out.png] [--autofix] [--standalone]");
  console.log("  cadpilot-ctl inspect [file.dwg] [--mode overview|region|handles] [--limit 150] [--standalone]");
  console.log("  cadpilot-ctl surgical-edit <file.dxf|file.dwg> --ops <ops.json|json> [--out out] [--png out.png]");
  console.log("  cadpilot-ctl import-blocks <source.dxf|dwg|dir> [--name blockName] [--in file] [--out file]");
  console.log("  cadpilot-ctl parse-doc <spec.docx|xlsx|csv|md> [--max 18000]");
  console.log("  cadpilot-ctl cleanroom-sanitize <file.dxf|file.dwg> [--out out]");
  console.log("  cadpilot-ctl pick-point [--prompt text]");
  console.log("  cadpilot-ctl deliver-acad <fileOrDir> [outDir] [--auto-launch] [--timeout 45] [--dwg-version 2004]");
  console.log("  cadpilot-ctl convert-dwg2004 <fileOrDir> [outDir]");
}

main().catch((err) => {
  console.error(JSON.stringify({ success: false, error: err.message }));
  process.exit(1);
});
