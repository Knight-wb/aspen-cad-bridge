#!/usr/bin/env node
"use strict";

const fs = require("fs");
const os = require("os");
const path = require("path");
const { MCP_TOOLS } = require("./blueprint-schema");
const { getEnvironmentStatus, dispatchCadTask } = require("./cad-driver");
const { parseEngineeringDocument } = require("./doc-parser");

let useContentLengthFraming = false;
let readBuffer = Buffer.alloc(0);

function writeMessage(msgObj) {
  const json = JSON.stringify(msgObj);
  if (useContentLengthFraming) {
    const body = Buffer.from(json, "utf8");
    const header = Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, "ascii");
    process.stdout.write(Buffer.concat([header, body]));
  } else {
    process.stdout.write(json + "\n");
  }
}

function sendResult(id, result) {
  writeMessage({ jsonrpc: "2.0", id, result });
}

function sendError(id, code, message, data) {
  const err = { code, message };
  if (data !== undefined) err.data = data;
  writeMessage({ jsonrpc: "2.0", id, error: err });
}

async function handleToolCall(name, args = {}) {
  if (name === "cad_get_status") {
    const st = await getEnvironmentStatus();
    return {
      content: [{ type: "text", text: JSON.stringify(st, null, 2) }]
    };
  }

  if (name === "cad_extract_engineering_spec") {
    const res = parseEngineeringDocument(args.filePath, args.maxTextLength || 18000);
    return {
      content: [{ type: "text", text: JSON.stringify(res, null, 2) }],
      isError: !res.success
    };
  }

  const taskMap = {
    cad_inspect_drawing: "inspect_drawing",
    cad_execute_blueprint: "execute_blueprint",
    cad_surgical_edit: "surgical_edit",
    cad_audit_and_render: "audit_and_render",
    cad_import_block_library: "import_blocks",
    cad_cleanroom_sanitize: "cleanroom_sanitize"
  };

  const mappedTask = taskMap[name];
  if (!mappedTask) {
    return {
      content: [{ type: "text", text: `Unknown tool: ${name}` }],
      isError: true
    };
  }

  const wantImage =
    args.returnPreviewImage === true ||
    (name === "cad_audit_and_render" && args.returnPreviewImage !== false);

  let autoTempPng = null;
  const execParams = { ...args };
  if (wantImage && !execParams.outputPngPath) {
    autoTempPng = path.join(os.tmpdir(), `cadpilot_mcp_${Date.now()}.png`);
    execParams.outputPngPath = autoTempPng;
  }

  const res = await dispatchCadTask(mappedTask, execParams);
  const contentBlocks = [{ type: "text", text: JSON.stringify(res, null, 2) }];

  const pngFile = execParams.outputPngPath;
  if (wantImage && pngFile && fs.existsSync(pngFile)) {
    try {
      const b64 = fs.readFileSync(pngFile).toString("base64");
      contentBlocks.push({
        type: "image",
        data: b64,
        mimeType: "image/png"
      });
    } catch (_) {}
    if (autoTempPng) {
      try {
        fs.unlinkSync(autoTempPng);
      } catch (_) {}
    }
  }

  return {
    content: contentBlocks,
    isError: res.success === false
  };
}

async function dispatchRpc(req) {
  if (!req || typeof req !== "object") return;
  const { id, method, params } = req;

  if (method === "notifications/initialized" || method === "notifications/cancelled") {
    return;
  }

  if (id === undefined) return;

  try {
    if (method === "initialize") {
      const clientProto = (params && params.protocolVersion) || "2024-11-05";
      return sendResult(id, {
        protocolVersion: clientProto,
        capabilities: {
          tools: { listChanged: false }
        },
        serverInfo: {
          name: "cadpilot-mcp-server",
          version: "2.1.0"
        }
      });
    }

    if (method === "ping") {
      return sendResult(id, {});
    }

    if (method === "tools/list") {
      return sendResult(id, { tools: MCP_TOOLS });
    }

    if (method === "resources/list") {
      return sendResult(id, { resources: [] });
    }

    if (method === "prompts/list") {
      return sendResult(id, { prompts: [] });
    }

    if (method === "tools/call") {
      const toolName = params && params.name;
      const toolArgs = (params && params.arguments) || {};
      const toolRes = await handleToolCall(toolName, toolArgs);
      return sendResult(id, toolRes);
    }

    return sendError(id, -32601, `Method not found: ${method}`);
  } catch (err) {
    return sendError(id, -32603, err.message || String(err));
  }
}

process.stdin.on("data", (chunk) => {
  readBuffer = Buffer.concat([readBuffer, chunk]);

  while (readBuffer.length > 0) {
    const headerProbe = readBuffer.slice(0, Math.min(64, readBuffer.length)).toString("ascii");
    if (/^Content-Length:/i.test(headerProbe)) {
      useContentLengthFraming = true;
      const sepIdx = readBuffer.indexOf("\r\n\r\n");
      if (sepIdx < 0) break;
      const headerStr = readBuffer.slice(0, sepIdx).toString("ascii");
      const m = /Content-Length:\s*(\d+)/i.exec(headerStr);
      if (!m) {
        readBuffer = readBuffer.slice(sepIdx + 4);
        continue;
      }
      const len = parseInt(m[1], 10);
      const totalNeeded = sepIdx + 4 + len;
      if (readBuffer.length < totalNeeded) break;
      const bodyStr = readBuffer.slice(sepIdx + 4, totalNeeded).toString("utf8");
      readBuffer = readBuffer.slice(totalNeeded);
      try {
        dispatchRpc(JSON.parse(bodyStr));
      } catch (_) {}
    } else {
      const nlIdx = readBuffer.indexOf(0x0a);
      if (nlIdx < 0) break;
      const line = readBuffer.slice(0, nlIdx).toString("utf8").trim();
      readBuffer = readBuffer.slice(nlIdx + 1);
      if (!line) continue;
      try {
        dispatchRpc(JSON.parse(line));
      } catch (_) {}
    }
  }
});

process.on("uncaughtException", () => {});
process.on("unhandledRejection", () => {});
