"use strict";

const fs = require("fs");
const path = require("path");

const LAYER_MAP = {
  contour: { name: "粗实线", color: 7, ltype: "CONTINUOUS" },
  thin: { name: "细实线", color: 7, ltype: "CONTINUOUS" },
  hidden: { name: "虚线", color: 2, ltype: "DASHED" },
  center: { name: "细点画线", color: 1, ltype: "CENTER" },
  dim: { name: "尺寸标注", color: 3, ltype: "CONTINUOUS" },
  hatch: { name: "剖面线", color: 8, ltype: "CONTINUOUS" },
  text: { name: "文字说明", color: 7, ltype: "CONTINUOUS" },
  frame: { name: "图框标题栏", color: 7, ltype: "CONTINUOUS" },
  process_main: { name: "工艺主物料线", color: 5, ltype: "CONTINUOUS" },
  process_aux: { name: "辅物料管线", color: 4, ltype: "CONTINUOUS" },
  instrument: { name: "仪表控制线", color: 2, ltype: "DASHED" },
  wall: { name: "墙体线", color: 7, ltype: "CONTINUOUS" },
  opening: { name: "门窗构件", color: 4, ltype: "CONTINUOUS" },
  axis: { name: "定位轴线", color: 1, ltype: "CENTER" }
};

function resolveLayer(raw) {
  if (!raw) return "粗实线";
  const key = String(raw).trim().toLowerCase();
  if (LAYER_MAP[key]) return LAYER_MAP[key].name;
  return String(raw).trim();
}

function getSheetBounds(sheet) {
  const fmt = ((sheet && sheet.format) || "A3").toUpperCase();
  const orient = ((sheet && sheet.orientation) || "landscape").toLowerCase();
  const scale = Math.max(0.01, Number((sheet && sheet.scale) || 1.0));
  const ox = Number((sheet && sheet.originX) || 0);
  const oy = Number((sheet && sheet.originY) || 0);
  const sizes = {
    A0: [1189, 841],
    A1: [841, 594],
    A2: [594, 420],
    A3: [420, 297],
    A4: [297, 210]
  };
  let [w, h] = sizes[fmt] || [420, 297];
  if (orient === "portrait" && w > h) [w, h] = [h, w];
  if (orient === "landscape" && h > w) [w, h] = [h, w];
  const a = 25 * scale;
  const c = (fmt === "A0" || fmt === "A1" || fmt === "A2" ? 10 : 5) * scale;
  return {
    scale,
    outer: [ox, oy, ox + w * scale, oy + h * scale],
    inner: [ox + a, oy + c, ox + w * scale - c, oy + h * scale - c]
  };
}

/**
 * 离线无 CAD 环境兜底引擎：直接生成符合标准表结构的洁净 DXF 工程文件（不含任何第三方注释组码）。
 */
function exportBlueprintToDxf(blueprint, outDxfPath) {
  const lines = [];
  const push = (code, val) => {
    lines.push(String(code));
    lines.push(String(val));
  };

  const sheetInfo = getSheetBounds(blueprint.sheet || {});
  const [minX, minY, maxX, maxY] = sheetInfo.outer;

  push(0, "SECTION");
  push(2, "HEADER");
  push(9, "$INSUNITS");
  push(70, 4);
  push(9, "$MEASUREMENT");
  push(70, 1);
  push(9, "$EXTMIN");
  push(10, minX.toFixed(3));
  push(20, minY.toFixed(3));
  push(30, "0.0");
  push(9, "$EXTMAX");
  push(10, maxX.toFixed(3));
  push(20, maxY.toFixed(3));
  push(30, "0.0");
  push(0, "ENDSEC");

  push(0, "SECTION");
  push(2, "TABLES");
  push(0, "TABLE");
  push(2, "LTYPE");
  push(70, 3);

  push(0, "LTYPE");
  push(2, "CONTINUOUS");
  push(70, 0);
  push(3, "Solid line");
  push(72, 65);
  push(73, 0);
  push(40, "0.0");

  push(0, "LTYPE");
  push(2, "DASHED");
  push(70, 0);
  push(3, "__ __ __");
  push(72, 65);
  push(73, 2);
  push(40, "9.0");
  push(49, "6.0");
  push(49, "-3.0");

  push(0, "LTYPE");
  push(2, "CENTER");
  push(70, 0);
  push(3, "____ _ ____");
  push(72, 65);
  push(73, 4);
  push(40, "21.5");
  push(49, "14.0");
  push(49, "-3.0");
  push(49, "1.5");
  push(49, "-3.0");
  push(0, "ENDTAB");

  push(0, "TABLE");
  push(2, "LAYER");
  const allLayers = Object.values(LAYER_MAP);
  push(70, allLayers.length + 1);
  push(0, "LAYER");
  push(2, "0");
  push(70, 0);
  push(62, 7);
  push(6, "CONTINUOUS");

  const seenLayers = new Set(["0"]);
  for (const lyr of allLayers) {
    if (seenLayers.has(lyr.name)) continue;
    seenLayers.add(lyr.name);
    push(0, "LAYER");
    push(2, lyr.name);
    push(70, 0);
    push(62, lyr.color);
    push(6, lyr.ltype);
  }
  push(0, "ENDTAB");
  push(0, "ENDSEC");

  push(0, "SECTION");
  push(2, "ENTITIES");

  let count = 0;
  const emitLine = (x1, y1, x2, y2, layer) => {
    push(0, "LINE");
    push(8, resolveLayer(layer));
    push(10, Number(x1).toFixed(4));
    push(20, Number(y1).toFixed(4));
    push(30, "0.0");
    push(11, Number(x2).toFixed(4));
    push(21, Number(y2).toFixed(4));
    push(31, "0.0");
    count++;
  };

  const emitRect = (x0, y0, x1, y1, layer) => {
    emitLine(x0, y0, x1, y0, layer);
    emitLine(x1, y0, x1, y1, layer);
    emitLine(x1, y1, x0, y1, layer);
    emitLine(x0, y1, x0, y0, layer);
  };

  const emitCircle = (cx, cy, r, layer) => {
    push(0, "CIRCLE");
    push(8, resolveLayer(layer));
    push(10, Number(cx).toFixed(4));
    push(20, Number(cy).toFixed(4));
    push(30, "0.0");
    push(40, Math.max(0.1, Number(r)).toFixed(4));
    count++;
  };

  const emitText = (x, y, h, content, layer) => {
    if (!content) return;
    push(0, "TEXT");
    push(8, resolveLayer(layer || "文字说明"));
    push(10, Number(x).toFixed(4));
    push(20, Number(y).toFixed(4));
    push(30, "0.0");
    push(40, Math.max(1.5, Number(h || 3.5)).toFixed(4));
    push(1, String(content));
    count++;
  };

  if (!blueprint.sheet || blueprint.sheet.includeFrame !== false) {
    emitRect(sheetInfo.outer[0], sheetInfo.outer[1], sheetInfo.outer[2], sheetInfo.outer[3], "细实线");
    emitRect(sheetInfo.inner[0], sheetInfo.inner[1], sheetInfo.inner[2], sheetInfo.inner[3], "图框标题栏");
    const tb = blueprint.titleBlock || {};
    const s = sheetInfo.scale;
    const tbW = 180 * s;
    const tbH = 56 * s;
    emitRect(sheetInfo.inner[2] - tbW, sheetInfo.inner[1], sheetInfo.inner[2], sheetInfo.inner[1] + tbH, "图框标题栏");
    emitText(sheetInfo.inner[2] - tbW * 0.45, sheetInfo.inner[1] + 20 * s, 4.5 * s, tb.drawingTitle || "工程图", "文字说明");
    emitText(sheetInfo.inner[2] - tbW * 0.45, sheetInfo.inner[1] + 6 * s, 3.2 * s, tb.drawingNumber || "JG-01", "文字说明");
  }

  for (const ent of blueprint.entities || []) {
    const t = String(ent.type || "line").toLowerCase();
    const lyr = ent.layer || "粗实线";
    if (t === "line" && ent.start && ent.end) {
      emitLine(ent.start[0], ent.start[1], ent.end[0], ent.end[1], lyr);
    } else if ((t === "rectangle" || t === "rect") && ent.min && ent.max) {
      emitRect(ent.min[0], ent.min[1], ent.max[0], ent.max[1], lyr);
    } else if (t === "polyline" && Array.isArray(ent.points) && ent.points.length >= 2) {
      for (let i = 0; i + 1 < ent.points.length; i++) {
        emitLine(ent.points[i][0], ent.points[i][1], ent.points[i + 1][0], ent.points[i + 1][1], lyr);
      }
      if (ent.closed) {
        const last = ent.points[ent.points.length - 1];
        emitLine(last[0], last[1], ent.points[0][0], ent.points[0][1], lyr);
      }
    } else if (t === "circle" && ent.center) {
      emitCircle(ent.center[0], ent.center[1], ent.radius || (ent.diameter || 10) * 0.5, lyr);
    } else if ((t === "text" || t === "mtext") && ent.position) {
      emitText(ent.position[0], ent.position[1], ent.height || 3.5 * sheetInfo.scale, ent.text, lyr);
    }
  }

  push(0, "ENDSEC");
  push(0, "EOF");

  const dir = path.dirname(outDxfPath);
  if (dir && !fs.existsSync(dir)) fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(outDxfPath, lines.join("\r\n") + "\r\n", "utf8");

  return {
    success: true,
    engine: "offline_dxf_cleanroom",
    savedDxfPath: outDxfPath,
    createdEntityCount: count
  };
}

module.exports = { exportBlueprintToDxf };
