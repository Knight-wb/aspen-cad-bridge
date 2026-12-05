"use strict";

const fs = require("fs");
const os = require("os");
const path = require("path");
const http = require("http");
const { spawn } = require("child_process");
const { exportBlueprintToDxf } = require("./dxf-fallback");

const REPO_ROOT = path.resolve(__dirname, "..");
const BUILT_CORE_DLL = path.join(REPO_ROOT, "build", "Release", "CadPilot.Core.dll");
const BUILT_STANDALONE_EXE = path.join(REPO_ROOT, "build", "Release", "CadPilot.Standalone.exe");
const BUNDLE_WIN64_DIR = path.join(
  process.env.APPDATA || "",
  "Autodesk",
  "ApplicationPlugins",
  "CADPilot.bundle",
  "Contents",
  "Win64"
);

function findAcadGuiExecutable() {
  const candidates = [
    process.env.AUTOCAD_EXE,
    process.env.ACAD_EXE_PATH,
    "C:\\Program Files\\Autodesk\\AutoCAD 2026\\acad.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2025\\acad.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2024\\acad.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2022\\acad.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2020\\acad.exe"
  ].filter(Boolean);
  for (const p of candidates) {
    if (fs.existsSync(p)) return p;
  }
  return null;
}

function findCoreConsolePath() {
  const candidates = [
    process.env.ACCORECONSOLE_EXE,
    process.env.ACAD_CONSOLE_PATH,
    "C:\\Program Files\\Autodesk\\AutoCAD 2026\\accoreconsole.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2025\\accoreconsole.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2024\\accoreconsole.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2022\\accoreconsole.exe",
    "C:\\Program Files\\Autodesk\\AutoCAD 2020\\accoreconsole.exe"
  ].filter(Boolean);
  for (const p of candidates) {
    if (fs.existsSync(p)) return p;
  }
  return null;
}

function resolveCoreDllSource() {
  if (fs.existsSync(BUILT_CORE_DLL)) return BUILT_CORE_DLL;
  const b = path.join(BUNDLE_WIN64_DIR, "CadPilot.Core.dll");
  if (fs.existsSync(b)) return b;
  return null;
}

function resolveStandaloneExe() {
  if (fs.existsSync(BUILT_STANDALONE_EXE)) return BUILT_STANDALONE_EXE;
  const b = path.join(BUNDLE_WIN64_DIR, "CadPilot.Standalone.exe");
  if (fs.existsSync(b)) return b;
  return null;
}

function ensureStagedCoreDll() {
  const src = resolveCoreDllSource();
  if (!src) return null;
  const runtimeDir = path.join(os.tmpdir(), "cadpilot_runtime");
  if (!fs.existsSync(runtimeDir)) fs.mkdirSync(runtimeDir, { recursive: true });
  const dst = path.join(runtimeDir, "CadPilot.Core.dll");
  let needCopy = !fs.existsSync(dst);
  if (!needCopy) {
    const sStat = fs.statSync(src);
    const dStat = fs.statSync(dst);
    if (sStat.size !== dStat.size || sStat.mtimeMs > dStat.mtimeMs + 50) needCopy = true;
  }
  if (needCopy) fs.copyFileSync(src, dst);
  return dst;
}

function httpJsonRequest(port, routePath, method, bodyObj, timeoutMs = 60000) {
  return new Promise((resolve, reject) => {
    const payload = bodyObj ? Buffer.from(JSON.stringify(bodyObj), "utf8") : Buffer.alloc(0);
    const req = http.request(
      {
        hostname: "127.0.0.1",
        port,
        path: routePath,
        method,
        headers: {
          "Content-Type": "application/json; charset=utf-8",
          "Content-Length": payload.length
        },
        timeout: timeoutMs
      },
      (res) => {
        const chunks = [];
        res.on("data", (c) => chunks.push(c));
        res.on("end", () => {
          const text = Buffer.concat(chunks).toString("utf8");
          try {
            const parsed = JSON.parse(text);
            if (res.statusCode >= 500 && !parsed.ok && !parsed.success) {
              return reject(new Error(parsed.error || `HTTP ${res.statusCode}`));
            }
            resolve(parsed);
          } catch (_) {
            reject(new Error(`Invalid JSON from bridge (${res.statusCode})`));
          }
        });
      }
    );
    req.on("timeout", () => req.destroy(new Error("Bridge request timed out")));
    req.on("error", reject);
    if (payload.length > 0) req.write(payload);
    req.end();
  });
}

async function probeLiveBridge() {
  for (let p = 18620; p <= 18624; p++) {
    try {
      const status = await httpJsonRequest(p, "/health", "GET", null, 350);
      if (status && status.ok) return { active: true, port: p, ...status };
    } catch (_) {}
  }
  return { active: false };
}

let _coreConsoleKnownBroken = false;

function runCoreConsoleJob(manifest, timeoutMs = 45000) {
  return new Promise((resolve, reject) => {
    if (_coreConsoleKnownBroken) {
      return reject(new Error("CoreConsole skipped (cached host incompatibility)."));
    }
    const consoleExe = findCoreConsolePath();
    const stagedDll = ensureStagedCoreDll();
    if (!consoleExe || !stagedDll) {
      return reject(new Error("CoreConsole or CadPilot.Core.dll missing."));
    }

    const jobsDir = path.join(os.tmpdir(), "cadpilot_jobs");
    if (!fs.existsSync(jobsDir)) fs.mkdirSync(jobsDir, { recursive: true });
    const jobId = `${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    const manifestPath = path.join(jobsDir, `job_${jobId}.json`);
    const resultPath = path.join(jobsDir, `res_${jobId}.json`);
    const scriptPath = path.join(jobsDir, `run_${jobId}.scr`);

    fs.writeFileSync(manifestPath, JSON.stringify({ ...manifest, resultJsonPath: resultPath }, null, 2), "utf8");
    const scrLines = [
      "SECURELOAD",
      "0",
      "FILEDIA",
      "0",
      "CMDDIA",
      "0",
      "NETLOAD",
      `"${stagedDll}"`,
      "CP_JOB",
      `"${manifestPath}"`,
      "QUIT",
      "Y",
      ""
    ];
    fs.writeFileSync(scriptPath, scrLines.join("\r\n"), "ascii");

    const child = spawn(consoleExe, ["/s", scriptPath], {
      cwd: path.dirname(consoleExe),
      windowsHide: true
    });

    const timer = setTimeout(() => {
      try { child.kill(); } catch (_) {}
      reject(new Error("accoreconsole timed out"));
    }, timeoutMs);

    child.on("error", (err) => {
      clearTimeout(timer);
      reject(err);
    });

    child.on("close", (code) => {
      clearTimeout(timer);
      const cleanup = () => {
        for (const f of [manifestPath, scriptPath, resultPath]) {
          try { if (fs.existsSync(f)) fs.unlinkSync(f); } catch (_) {}
        }
      };

      if (fs.existsSync(resultPath)) {
        try {
          const parsed = JSON.parse(fs.readFileSync(resultPath, "utf8"));
          cleanup();
          return resolve({ ...parsed, engine: "autocad_core_console" });
        } catch (err) {
          cleanup();
          return reject(err);
        }
      }

      if (code !== 0) _coreConsoleKnownBroken = true;
      cleanup();
      reject(new Error(`CoreConsole exited with code ${code}`));
    });
  });
}

function runStandaloneKernelJob(manifest, timeoutMs = 30000) {
  return new Promise((resolve, reject) => {
    const exe = resolveStandaloneExe();
    if (!exe) return reject(new Error("CadPilot.Standalone.exe not found."));

    const jobsDir = path.join(os.tmpdir(), "cadpilot_jobs");
    if (!fs.existsSync(jobsDir)) fs.mkdirSync(jobsDir, { recursive: true });
    const jobId = `${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    const manifestPath = path.join(jobsDir, `sjob_${jobId}.json`);
    const resultPath = path.join(jobsDir, `sres_${jobId}.json`);

    fs.writeFileSync(manifestPath, JSON.stringify({ ...manifest, resultJsonPath: resultPath }, null, 2), "utf8");

    const child = spawn(exe, ["--job", manifestPath], { windowsHide: true });
    const stderrChunks = [];
    child.stderr.on("data", (d) => stderrChunks.push(d));

    const timer = setTimeout(() => {
      try { child.kill(); } catch (_) {}
      reject(new Error("Standalone kernel timed out"));
    }, timeoutMs);

    child.on("error", (err) => {
      clearTimeout(timer);
      reject(err);
    });

    child.on("close", (code) => {
      clearTimeout(timer);
      const cleanup = () => {
        for (const f of [manifestPath, resultPath]) {
          try { if (fs.existsSync(f)) fs.unlinkSync(f); } catch (_) {}
        }
      };

      if (fs.existsSync(resultPath)) {
        try {
          const parsed = JSON.parse(fs.readFileSync(resultPath, "utf8"));
          cleanup();
          return resolve({ ...parsed, engine: "cadpilot_standalone_kernel" });
        } catch (err) {
          cleanup();
          return reject(err);
        }
      }

      const errMsg = Buffer.concat(stderrChunks).toString("utf8");
      cleanup();
      reject(new Error(`Standalone kernel exited (${code}): ${errMsg}`));
    });
  });
}

async function callBridgeTask(bridgePort, taskName, params) {
  if (taskName === "execute_blueprint") {
    const res = await httpJsonRequest(bridgePort, "/execute-blueprint", "POST", {
      blueprint: params.blueprint || params,
      inputDwgPath: params.inputDwgPath || "",
      saveDwgPath: params.outputDwgPath || "",
      renderOutputPath: params.outputPngPath || "",
      renderGrid: Boolean(params.renderGrid)
    });
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  if (taskName === "surgical_edit") {
    const res = await httpJsonRequest(bridgePort, "/surgical-edit", "POST", {
      inputDwgPath: params.inputDwgPath || "",
      saveDwgPath: params.outputDwgPath || "",
      operations: params.operations || [],
      renderOutputPath: params.outputPngPath || ""
    });
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  if (taskName === "inspect_drawing") {
    const res = await httpJsonRequest(bridgePort, "/scene", "POST", params);
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  if (taskName === "audit_and_render") {
    const res = await httpJsonRequest(bridgePort, "/audit-render", "POST", {
      inputDwgPath: params.inputDwgPath || "",
      saveDwgPath: params.outputDwgPath || "",
      scale: params.scale || 1.0,
      autoFix: Boolean(params.autoFix),
      drawGrid: params.renderGrid !== false,
      outputPngPath: params.outputPngPath || "",
      width: params.renderWidth || 2600,
      height: params.renderHeight || 1840
    });
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  if (taskName === "import_blocks") {
    const res = await httpJsonRequest(bridgePort, "/import-blocks", "POST", {
      inputDwgPath: params.inputDwgPath || "",
      saveDwgPath: params.outputDwgPath || "",
      sourcePath: params.sourceBlockPath,
      blockName: params.blockName || ""
    });
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  if (taskName === "cleanroom_sanitize") {
    const res = await httpJsonRequest(bridgePort, "/clean-save", "POST", {
      inputDwgPath: params.inputDwgPath || "",
      author: params.author || "",
      title: params.title || "",
      saveDwgPath: params.outputDwgPath || ""
    });
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  if (taskName === "pick_point") {
    const bridge = await probeLiveBridge();
    if (!bridge.active) throw new Error("Live AutoCAD bridge required for /pick-point.");
    const res = await httpJsonRequest(bridge.port, "/pick-point", "POST", {
      prompt: params.prompt || "\n请在绘图区点选基准坐标: "
    }, 125000);
    return { ...res, engine: "live_autocad_ipc_bridge" };
  }
  throw new Error(`Unsupported task: ${taskName}`);
}

async function getEnvironmentStatus() {
  const bridge = await probeLiveBridge();
  return {
    liveAutoCadGuiBridge: bridge,
    autoCadExecutablePath: findAcadGuiExecutable(),
    coreConsolePath: findCoreConsolePath(),
    coreKernelDllReady: Boolean(resolveCoreDllSource()),
    standaloneKernelExeReady: Boolean(resolveStandaloneExe()),
    bundleInstalled: fs.existsSync(path.join(BUNDLE_WIN64_DIR, "CadPilot.UI.dll"))
  };
}

/**
 * Multi-tier adaptive execution router:
 * 1) Live AutoCAD in-process ObjectARX HTTP bridge (127.0.0.1:18620..18624)
 * 2) Headless AutoCAD Core Console (`accoreconsole.exe`)
 * 3) Zero-CAD C# standalone kernel (`CadPilot.Standalone.exe`)
 * 4) Pure Node.js DXF fallback (`dxf-fallback.js`)
 */
function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function ensureAutoCadBridgeOnline({ autoLaunch = false, timeoutMs = 45000 } = {}) {
  let bridge = await probeLiveBridge();
  if (bridge.active) {
    return { active: true, port: bridge.port, version: bridge.version, launched: false, timedOut: false };
  }
  if (!autoLaunch) {
    return { active: false, launched: false, timedOut: false, error: "AutoCAD IPC bridge is offline." };
  }
  const acadExe = findAcadGuiExecutable();
  if (!acadExe) {
    return { active: false, launched: false, timedOut: false, error: "AutoCAD executable not found." };
  }

  try {
    const escapedExe = acadExe.replace(/'/g, "''");
    const child = spawn(
      "powershell.exe",
      ["-NoProfile", "-Command", `Start-Process -FilePath '${escapedExe}' -ArgumentList '/nologo' -WindowStyle Minimized`],
      {
        detached: true,
        stdio: "ignore",
        windowsHide: true
      }
    );
    child.unref();
  } catch (err) {
    return { active: false, launched: false, timedOut: false, error: err.message };
  }

  const deadline = Date.now() + Math.max(5000, timeoutMs);
  while (Date.now() < deadline) {
    await sleep(1500);
    bridge = await probeLiveBridge();
    if (bridge.active) {
      return { active: true, port: bridge.port, version: bridge.version, launched: true, timedOut: false };
    }
  }
  return {
    active: false,
    launched: true,
    timedOut: true,
    error: `AutoCAD bridge did not come online within ${timeoutMs}ms`
  };
}

async function convertDxfToDwgViaBridge(inputDxfPath, saveDwgPath, dwgVersion = "2004", savePdfPath = "") {
  const bridge = await probeLiveBridge();
  if (!bridge.active) {
    return { success: false, error: "AutoCAD IPC bridge is not active on 127.0.0.1:18620." };
  }
  return await httpJsonRequest(bridge.port, "/convert-dxf-to-dwg", "POST", {
    inputDxfPath,
    saveDwgPath,
    savePdfPath,
    dwgVersion
  });
}

async function deliverAcadBatch(dxfFiles, outDir = "", { autoLaunch = true, timeoutMs = 45000, dwgVersion = "2004" } = {}) {
  const bridgeState = await ensureAutoCadBridgeOnline({ autoLaunch, timeoutMs });
  const converted = [];

  for (const dxf of dxfFiles) {
    const destDir = outDir || path.dirname(dxf);
    if (!fs.existsSync(destDir)) fs.mkdirSync(destDir, { recursive: true });
    const stem = path.basename(dxf, path.extname(dxf));
    const destDwg = path.join(destDir, `${stem}_2004.dwg`);
    const destPdf = path.join(destDir, `${stem}.pdf`);

    if (bridgeState.active) {
      const r = await httpJsonRequest(bridgeState.port, "/convert-dxf-to-dwg", "POST", {
        inputDxfPath: dxf,
        saveDwgPath: destDwg,
        savePdfPath: destPdf,
        dwgVersion
      });
      converted.push({
        sourceDxf: dxf,
        targetDwg: r.savedDwgPath || (fs.existsSync(destDwg) ? destDwg : ""),
        targetPdf: r.savedPdfPath || (fs.existsSync(destPdf) ? destPdf : ""),
        dwg2004Pending: !fs.existsSync(destDwg),
        ...r
      });
    } else {
      // Cleanly generate high-res zero-trace PDF via Standalone kernel even if AutoCAD GUI timed out
      let pdfOk = false;
      try {
        if (resolveStandaloneExe()) {
          const r = await runStandaloneKernelJob({
            task: "audit_and_render",
            inputDwgPath: dxf,
            outputPdfPath: destPdf,
            renderGrid: false
          });
          pdfOk = Boolean(r && r.success !== false && fs.existsSync(destPdf));
        }
      } catch (_) {}
      converted.push({
        sourceDxf: dxf,
        targetDwg: "",
        targetPdf: pdfOk ? destPdf : "",
        dwg2004Pending: true,
        success: pdfOk,
        error: bridgeState.error || "AutoCAD bridge unavailable"
      });
    }
  }

  return {
    success: converted.length > 0 && converted.every((c) => !c.dwg2004Pending || Boolean(c.targetPdf)),
    bridgeStatus: bridgeState,
    converted
  };
}

async function dispatchCadTask(taskName, params = {}) {
  const preferStandalone = Boolean(params.preferStandalone);
  if (!preferStandalone) {
    const bridge = await probeLiveBridge();
    if (bridge.active) {
      return await callBridgeTask(bridge.port, taskName, params);
    }
  }

  if (!preferStandalone && findCoreConsolePath() && resolveCoreDllSource() && !_coreConsoleKnownBroken) {
    try {
      return await runCoreConsoleJob({ task: taskName, ...params });
    } catch (_) {}
  }

  if (resolveStandaloneExe()) {
    return await runStandaloneKernelJob({ task: taskName, ...params });
  }

  if (taskName === "execute_blueprint") {
    const fallbackOut =
      params.outputDxfPath ||
      (params.outputDwgPath
        ? params.outputDwgPath.replace(/\.dwg$/i, ".dxf")
        : path.join(os.tmpdir(), `drawing_${Date.now()}.dxf`));
    return exportBlueprintToDxf(params.blueprint || params, fallbackOut);
  }

  return { success: false, error: "No CAD execution engine available." };
}

module.exports = {
  getEnvironmentStatus,
  dispatchCadTask,
  probeLiveBridge,
  ensureAutoCadBridgeOnline,
  convertDxfToDwgViaBridge,
  deliverAcadBatch
};
