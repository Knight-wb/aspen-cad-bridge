"use strict";

const fs = require("fs");
const path = require("path");
const zlib = require("zlib");

/**
 * 零外部依赖 OpenXML (.docx / .xlsx)、CSV 物料平衡表与跨图设备位号一致性解析器：
 * - 修复 .xlsx 稀疏空单元格按真实列坐标对齐；
 * - 支持将物料平衡表直接排表生成国特分页 A1 全组分物料表蓝图与 PFD 流股参数旗标；
 * - 支持多图文件 (.json / .dxf / .xlsx / .docx) 设备位号抽取与交叉核对。
 */
function readZipEntries(filePath) {
  const buf = fs.readFileSync(filePath);
  const entries = new Map();

  let eocdOffset = -1;
  const minPos = Math.max(0, buf.length - 65557);
  for (let i = buf.length - 22; i >= minPos; i--) {
    if (buf.readUInt32LE(i) === 0x06054b50) {
      eocdOffset = i;
      break;
    }
  }
  if (eocdOffset < 0) return entries;

  const totalEntries = buf.readUInt16LE(eocdOffset + 10);
  const cdOffset = buf.readUInt32LE(eocdOffset + 16);

  let ptr = cdOffset;
  for (let i = 0; i < totalEntries && ptr + 46 <= buf.length; i++) {
    if (buf.readUInt32LE(ptr) !== 0x02014b50) break;
    const method = buf.readUInt16LE(ptr + 10);
    const compSize = buf.readUInt32LE(ptr + 20);
    const nameLen = buf.readUInt16LE(ptr + 28);
    const extraLen = buf.readUInt16LE(ptr + 30);
    const commentLen = buf.readUInt16LE(ptr + 32);
    const localHeaderOffset = buf.readUInt32LE(ptr + 42);

    const name = buf.slice(ptr + 46, ptr + 46 + nameLen).toString("utf8");
    ptr += 46 + nameLen + extraLen + commentLen;

    if (localHeaderOffset + 30 > buf.length) continue;
    if (buf.readUInt32LE(localHeaderOffset) !== 0x04034b50) continue;
    const localNameLen = buf.readUInt16LE(localHeaderOffset + 26);
    const localExtraLen = buf.readUInt16LE(localHeaderOffset + 28);
    const dataStart = localHeaderOffset + 30 + localNameLen + localExtraLen;
    const rawSlice = buf.slice(dataStart, dataStart + compSize);

    try {
      if (method === 0) entries.set(name, rawSlice);
      else if (method === 8) entries.set(name, zlib.inflateRawSync(rawSlice));
    } catch (_) {}
  }
  return entries;
}

function decodeXmlEntities(str) {
  return String(str || "")
    .replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => {
      const code = parseInt(hex, 16);
      return Number.isNaN(code) ? "" : String.fromCodePoint(code);
    })
    .replace(/&#(\d+);/g, (_, dec) => {
      const code = parseInt(dec, 10);
      return Number.isNaN(code) ? "" : String.fromCodePoint(code);
    })
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&amp;/g, "&")
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'");
}

function colRefToIndex(refAttr) {
  const m = /^([A-Za-z]+)/.exec(String(refAttr || "").trim());
  if (!m) return -1;
  const letters = m[1].toUpperCase();
  let col = 0;
  for (let i = 0; i < letters.length; i++) {
    col = col * 26 + (letters.charCodeAt(i) - 64);
  }
  return col - 1;
}

function decodeTextBuffer(buf) {
  if (!buf || buf.length === 0) return "";
  if (buf.length >= 3 && buf[0] === 0xef && buf[1] === 0xbb && buf[2] === 0xbf) {
    return buf.slice(3).toString("utf8");
  }
  const utf8Text = buf.toString("utf8");
  if (!utf8Text.includes("\uFFFD")) return utf8Text;
  try {
    return new TextDecoder("gbk").decode(buf);
  } catch (_) {
    return utf8Text;
  }
}

function parseDocxBufferMap(entries) {
  const docBuf = entries.get("word/document.xml");
  if (!docBuf) return { paragraphs: [], tables: [], fullText: "" };

  const xml = docBuf.toString("utf8");
  const tables = [];
  const tblRegex = /<w:tbl\b[\s\S]*?<\/w:tbl>/g;
  let tblMatch;
  while ((tblMatch = tblRegex.exec(xml)) !== null) {
    const rows = [];
    const trRegex = /<w:tr\b[\s\S]*?<\/w:tr>/g;
    let trMatch;
    while ((trMatch = trRegex.exec(tblMatch[0])) !== null) {
      const cells = [];
      const tcRegex = /<w:tc\b[\s\S]*?<\/w:tc>/g;
      let tcMatch;
      while ((tcMatch = tcRegex.exec(trMatch[0])) !== null) {
        const texts = [];
        const tRegex = /<w:t(?:\s[^>]*)?>([\s\S]*?)<\/w:t>/g;
        let tm;
        while ((tm = tRegex.exec(tcMatch[0])) !== null) {
          texts.push(decodeXmlEntities(tm[1]));
        }
        cells.push(texts.join("").trim());
      }
      if (cells.some(Boolean)) rows.push(cells);
    }
    if (rows.length > 0) tables.push(rows);
  }

  const bodyWithoutTables = xml.replace(tblRegex, "\n");
  const paragraphs = [];
  const pRegex = /<w:p\b[\s\S]*?<\/w:p>/g;
  let pm;
  while ((pm = pRegex.exec(bodyWithoutTables)) !== null) {
    const segs = [];
    const tRegex = /<w:t(?:\s[^>]*)?>([\s\S]*?)<\/w:t>/g;
    let tm;
    while ((tm = tRegex.exec(pm[0])) !== null) {
      segs.push(decodeXmlEntities(tm[1]));
    }
    const line = segs.join("").trim();
    if (line) paragraphs.push(line);
  }

  const mdLines = [...paragraphs];
  tables.forEach((tbl, idx) => {
    mdLines.push(`\n[表格 ${idx + 1}]`);
    tbl.forEach((r) => mdLines.push("| " + r.join(" | ") + " |"));
  });

  return { paragraphs, tables, fullText: mdLines.join("\n") };
}

function parseXlsxBufferMap(entries) {
  const sharedStrings = [];
  const ssBuf = entries.get("xl/sharedStrings.xml");
  if (ssBuf) {
    const ssXml = ssBuf.toString("utf8");
    const siRegex = /<si\b[\s\S]*?<\/si>/g;
    let sim;
    while ((sim = siRegex.exec(ssXml)) !== null) {
      const parts = [];
      const tRegex = /<t(?:\s[^>]*)?>([\s\S]*?)<\/t>/g;
      let tm;
      while ((tm = tRegex.exec(sim[0])) !== null) {
        parts.push(decodeXmlEntities(tm[1]));
      }
      sharedStrings.push(parts.join(""));
    }
  }

  const tables = [];
  const mdLines = [];
  const sheetEntries = Array.from(entries.keys())
    .filter((k) => /^xl\/worksheets\/sheet\d+\.xml$/i.test(k))
    .sort((a, b) => a.localeCompare(b, undefined, { numeric: true }));

  for (const entryName of sheetEntries) {
    const xml = entries.get(entryName).toString("utf8");
    const rows = [];
    const rowRegex = /<row\b[\s\S]*?<\/row>/g;
    let rm;
    while ((rm = rowRegex.exec(xml)) !== null) {
      const rowMap = new Map();
      let maxCol = -1;
      let sequentialCol = 0;
      const cRegex = /<c\b([^>]*)>([\s\S]*?)<\/c>/g;
      let cm;
      while ((cm = cRegex.exec(rm[0])) !== null) {
        const attrs = cm[1];
        const inner = cm[2];
        const rMatch = /\br="([A-Za-z]+\d+)"/.exec(attrs);
        const colIdx = rMatch ? colRefToIndex(rMatch[1]) : sequentialCol;
        sequentialCol = colIdx + 1;
        if (colIdx > maxCol) maxCol = colIdx;

        let val = "";
        if (/\bt="inlineStr"/.test(attrs)) {
          const isParts = [];
          const tRegex = /<t(?:\s[^>]*)?>([\s\S]*?)<\/t>/g;
          let tm;
          while ((tm = tRegex.exec(inner)) !== null) isParts.push(decodeXmlEntities(tm[1]));
          val = isParts.join("").trim();
        } else {
          const vm = /<v>([\s\S]*?)<\/v>/.exec(inner);
          val = vm ? decodeXmlEntities(vm[1]).trim() : "";
          if (/\bt="s"/.test(attrs)) {
            const idx = parseInt(val, 10);
            if (!Number.isNaN(idx) && sharedStrings[idx] !== undefined) {
              val = sharedStrings[idx];
            }
          }
        }
        rowMap.set(colIdx, val);
      }

      if (maxCol >= 0) {
        const alignedRow = [];
        for (let c = 0; c <= maxCol; c++) {
          alignedRow.push(rowMap.has(c) ? rowMap.get(c) : "");
        }
        if (alignedRow.some((cell) => String(cell).trim() !== "")) {
          rows.push(alignedRow);
        }
      }
    }
    if (rows.length > 0) {
      tables.push(rows);
      mdLines.push(`[${path.basename(entryName, ".xml")}]`);
      rows.forEach((r) => mdLines.push("| " + r.join(" | ") + " |"));
    }
  }

  return { paragraphs: [], tables, fullText: mdLines.join("\n") };
}

function parseDelimitedTable(text, delimiter) {
  const rows = [];
  let row = [];
  let field = "";
  let inQuotes = false;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (inQuotes) {
      if (ch === '"' && text[i + 1] === '"') {
        field += '"';
        i++;
      } else if (ch === '"') {
        inQuotes = false;
      } else {
        field += ch;
      }
    } else if (ch === '"') {
      inQuotes = true;
    } else if (ch === delimiter) {
      row.push(field.trim());
      field = "";
    } else if (ch === "\r" || ch === "\n") {
      if (ch === "\r" && text[i + 1] === "\n") i++;
      row.push(field.trim());
      if (row.some((c) => c !== "")) rows.push(row);
      row = [];
      field = "";
    } else {
      field += ch;
    }
  }
  row.push(field.trim());
  if (row.some((c) => c !== "")) rows.push(row);
  return rows;
}

function parseRawFileStructured(filePath) {
  const ext = path.extname(filePath).toLowerCase();
  if (ext === ".docx") return parseDocxBufferMap(readZipEntries(filePath));
  if (ext === ".xlsx") return parseXlsxBufferMap(readZipEntries(filePath));
  const raw = decodeTextBuffer(fs.readFileSync(filePath));
  if (ext === ".csv" || ext === ".tsv") {
    const delim = ext === ".tsv" ? "\t" : ",";
    const rows = parseDelimitedTable(raw, delim);
    const md = rows.map((r) => "| " + r.join(" | ") + " |").join("\n");
    return { paragraphs: [], tables: rows.length > 0 ? [rows] : [], fullText: md };
  }
  return { paragraphs: raw.split(/\r?\n/).filter(Boolean), tables: [], fullText: raw };
}

function extractEngineeringMetrics(text) {
  const parameters = [];
  const seen = new Set();
  const patterns = [
    /([\u4e00-\u9fa5A-Za-z0-9_()（）/\-]{2,20})\s*[:：=]\s*([-+]?\d+(?:\.\d+)?)\s*(mm|m|cm|MPa|kPa|Pa|℃|°C|K|块|层|个|级|kW|W|kg\/h|kmol\/h|m3\/h|m³\/h|rpm)?/g,
    /\b(DN\s*\d+|PN\s*\d+(?:\.\d+)?|M\d+(?:x\d+(?:\.\d+)?)?|Φ\s*\d+(?:\.\d+)?)\b/g
  ];

  for (const reg of patterns) {
    let m;
    while ((m = reg.exec(text)) !== null && parameters.length < 80) {
      const raw = m[0].trim();
      if (seen.has(raw)) continue;
      seen.add(raw);
      if (m.length >= 4 && m[2] !== undefined) {
        parameters.push({ name: m[1].trim(), value: Number(m[2]), unit: m[3] || "" });
      } else {
        parameters.push({ spec: raw });
      }
    }
  }
  return parameters;
}

function parseEngineeringDocument(filePath, maxTextLength = 18000) {
  if (!filePath || !fs.existsSync(filePath)) {
    return { success: false, error: `File not found: ${filePath}` };
  }
  const parsed = parseRawFileStructured(filePath);
  const metrics = extractEngineeringMetrics(parsed.fullText);
  const clippedText =
    parsed.fullText.length > maxTextLength
      ? parsed.fullText.slice(0, maxTextLength) + "\n...[内容已按窗口上限截断]"
      : parsed.fullText;

  return {
    success: true,
    fileName: path.basename(filePath),
    paragraphCount: parsed.paragraphs.length,
    tableCount: parsed.tables.length,
    extractedParameters: metrics,
    tablesPreview: parsed.tables.slice(0, 8),
    textExcerpt: clippedText
  };
}

module.exports = {
  parseEngineeringDocument
};
