"use strict";

const MCP_TOOLS = [
  {
    name: "cad_get_status",
    description:
      "Probe CAD execution channels: checks whether an open AutoCAD GUI window is connected via local IPC bridge (127.0.0.1:18620), whether headless accoreconsole.exe + CadPilot.Core.dll native DWG engine is ready, and returns active selection state.",
    inputSchema: {
      type: "object",
      properties: {},
      additionalProperties: false
    }
  },
  {
    name: "cad_inspect_drawing",
    description:
      "Extract a hierarchical spatial scene graph from the active AutoCAD session or an existing .dwg file without overflowing context. Mode 'overview' returns extents, GB/T layers, block definitions, 4x4 spatial sector summaries, and current mouse PickFirst selection; mode 'region' or 'handles' drills into exact coordinates and attributes.",
    inputSchema: {
      type: "object",
      properties: {
        inputDwgPath: {
          type: "string",
          description: "Optional absolute path to an existing .dwg file. Omit to inspect the active open AutoCAD document."
        },
        mode: {
          type: "string",
          enum: ["overview", "region", "handles"],
          description: "Inspection granularity. Default 'overview'."
        },
        handles: {
          type: "array",
          items: { type: "string" },
          description: "Entity hex handles to inspect when mode='handles'."
        },
        window: {
          type: "object",
          properties: {
            minX: { type: "number" },
            minY: { type: "number" },
            maxX: { type: "number" },
            maxY: { type: "number" }
          },
          description: "Spatial bounding box when mode='region'."
        },
        limit: {
          type: "integer",
          description: "Max detailed entities to return (10-500, default 150)."
        }
      }
    }
  },
  {
    name: "cad_execute_blueprint",
    description:
      "Execute a declarative GB/T engineering blueprint in a single atomic transaction (Ctrl+Z undoable). Builds A0-A4 standard frames, title blocks, BOM/nozzle schedules, parametric mechanical/chemical/architectural components and math curves, runs deterministic geometric collision audit, and saves clean DXF / native AutoCAD DWG & PNG.",
    inputSchema: {
      type: "object",
      properties: {
        blueprint: {
          type: "object",
          description: "Structured engineering blueprint document (sheet.dwgVersion='2004'|'current', sheet.domainStyle='mechanical'|'chemical'|'architectural', titleBlock, bom, nozzleSchedule, technicalNotes, components, entities, routes, annotations)."
        },
        inputDwgPath: {
          type: "string",
          description: "Optional base .dwg path to build upon; omit to draw in active AutoCAD session or fresh native file."
        },
        outputDwgPath: {
          type: "string",
          description: "Optional absolute path to save native AutoCAD .dwg (or companion clean .dxf when running standalone)."
        },
        outputDxfPath: {
          type: "string",
          description: "Optional absolute path to save clean AC1015 .dxf."
        },
        outputPngPath: {
          type: "string",
          description: "Optional absolute path to render calibrated white-background PNG preview."
        },
        preferStandalone: {
          type: "boolean",
          description: "Set true to batch-compile offline without touching the interactive AutoCAD viewport."
        },
        renderGrid: {
          type: "boolean",
          description: "Overlay millimeter coordinate grid & rulers on rendered PNG for precise visual auditing."
        },
        returnPreviewImage: {
          type: "boolean",
          description: "Attach rendered PNG image directly in MCP tool response for multimodal inspection."
        }
      },
      required: ["blueprint"]
    }
  },
  {
    name: "cad_surgical_edit",
    description:
      "Apply surgical handle-based or window/layer-filtered modifications (move, copy, rotate, scale, mirror, array_rect, array_polar, offset, modify_properties, modify_text, delete) to an existing drawing in one atomic transaction.",
    inputSchema: {
      type: "object",
      properties: {
        inputDwgPath: {
          type: "string",
          description: "Optional .dwg file to modify; omit to target active open AutoCAD session."
        },
        outputDwgPath: {
          type: "string",
          description: "Optional path to save modified .dwg."
        },
        outputPngPath: {
          type: "string",
          description: "Optional path to export updated PNG preview."
        },
        returnPreviewImage: {
          type: "boolean"
        },
        operations: {
          type: "array",
          items: {
            type: "object",
            properties: {
              action: {
                type: "string",
                enum: [
                  "move",
                  "copy",
                  "rotate",
                  "scale",
                  "mirror",
                  "array_rect",
                  "array_polar",
                  "offset",
                  "modify_properties",
                  "modify_text",
                  "delete"
                ]
              },
              handles: { type: "array", items: { type: "string" } },
              layerFilter: { type: "string" },
              window: { type: "object" },
              delta: { type: "array", items: { type: "number" } },
              basePoint: { type: "array", items: { type: "number" } },
              angle: { type: "number" },
              factor: { type: "number" },
              distance: { type: "number" },
              layer: { type: "string" },
              colorIndex: { type: "integer" },
              find: { type: "string" },
              replaceWith: { type: "string" }
            },
            required: ["action"]
          }
        }
      },
      required: ["operations"]
    }
  },
  {
    name: "cad_audit_and_render",
    description:
      "Run deterministic spatial geometry & GB/T standard audit (text overlap, text crossing contour lines, dangling pipe gaps, frame overflow, non-standard layers) with optional automatic repulsion layout refinement, and export a high-DPI white-background engineering PNG.",
    inputSchema: {
      type: "object",
      properties: {
        inputDwgPath: { type: "string" },
        outputDwgPath: { type: "string" },
        outputPngPath: { type: "string" },
        scale: { type: "number", description: "Drawing scale factor (default 1.0)." },
        autoFix: { type: "boolean", description: "Automatically nudge colliding free labels into clear space." },
        renderGrid: { type: "boolean", description: "Draw calibrated (X,Y) coordinate grid & rulers (default true)." },
        returnPreviewImage: { type: "boolean", description: "Embed rendered PNG in MCP tool result (default true)." }
      }
    }
  },
  {
    name: "cad_import_block_library",
    description:
      "Clone block definitions from an external .dwg file or folder of .dwg blocks into the active or target drawing, returning discovered block names, bounding sizes, and attribute tags.",
    inputSchema: {
      type: "object",
      properties: {
        sourceBlockPath: { type: "string", description: "Absolute path to external .dwg file or directory." },
        blockName: { type: "string", description: "Optional block name override when importing a single model-space DWG." },
        inputDwgPath: { type: "string" },
        outputDwgPath: { type: "string" }
      },
      required: ["sourceBlockPath"]
    }
  },
  {
    name: "cad_extract_engineering_spec",
    description:
      "Parse engineering calculation sheets and parameter tables (.docx, .xlsx, .csv, .md) to extract dimensions, equipment parameters, nozzle schedules, and design specifications for parametric CAD generation.",
    inputSchema: {
      type: "object",
      properties: {
        filePath: { type: "string", description: "Absolute path to .docx, .xlsx, .csv, or .md specification file." },
        maxTextLength: { type: "integer", description: "Max character length of extracted text excerpt (default 18000)." }
      },
      required: ["filePath"]
    }
  },
  {
    name: "cad_cleanroom_sanitize",
    description:
      "Normalize layers to GB/T standard names, clean non-native XData/SummaryInfo metadata, calibrate LTSCALE, and center the active viewport extents.",
    inputSchema: {
      type: "object",
      properties: {
        inputDwgPath: { type: "string" },
        outputDwgPath: { type: "string" },
        author: { type: "string" },
        title: { type: "string" }
      }
    }
  }
];

module.exports = { MCP_TOOLS };
