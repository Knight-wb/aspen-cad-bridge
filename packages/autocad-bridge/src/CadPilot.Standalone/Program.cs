using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CadPilot.Core.Models;
using CadPilot.Standalone.Builders;
using CadPilot.Standalone.Canvas;

namespace CadPilot.Standalone
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args == null || args.Length < 2 || args[0] != "--job")
            {
                Console.Error.WriteLine("Usage: CadPilot.Standalone.exe --job <manifest.json>");
                return 2;
            }

            string manifestPath = args[1];
            if (!File.Exists(manifestPath))
            {
                Console.Error.WriteLine("Manifest not found: " + manifestPath);
                return 2;
            }

            Dictionary<string, object> manifest = SimpleJson.ParseObject(File.ReadAllText(manifestPath, Encoding.UTF8));
            string resultJsonPath = JsonAccessor.Str(manifest, "resultJsonPath", "");
            string task = JsonAccessor.Str(manifest, "task", "execute_blueprint").ToLowerInvariant();
            string inputPath = JsonAccessor.Str(manifest, "inputDwgPath", "");
            string outputPath = JsonAccessor.Str(manifest, "outputDwgPath", "");
            string outputDxf = JsonAccessor.Str(manifest, "outputDxfPath", "");
            string outputPng = JsonAccessor.Str(manifest, "outputPngPath", "");
            string outputPdf = JsonAccessor.Str(manifest, "outputPdfPath", "");
            bool renderGrid = JsonAccessor.Bool(manifest, "renderGrid", false);
            int renderW = JsonAccessor.Int(manifest, "renderWidth", 2600);
            int renderH = JsonAccessor.Int(manifest, "renderHeight", 1840);

            Dictionary<string, object> payload = new Dictionary<string, object>();
            try
            {
                CadCanvas canvas = ResolveInputCanvas(inputPath);

                if (task == "execute_blueprint")
                {
                    Dictionary<string, object> bpObj = JsonAccessor.Obj(manifest, "blueprint") ?? manifest;
                    BlueprintDocument bp = BlueprintDocument.FromJson(bpObj);
                    payload = StandaloneEngine.ExecuteBlueprint(canvas, bp).ToDict();
                }
                else if (task == "surgical_edit")
                {
                    payload = StandaloneEngine.ApplySurgicalOperations(canvas, manifest);
                }
                else if (task == "inspect_drawing")
                {
                    payload = StandaloneEngine.ExtractSceneGraph(canvas, manifest);
                }
                else if (task == "audit_and_render")
                {
                    double scale = JsonAccessor.Num(manifest, "scale", 1.0);
                    bool autoFix = JsonAccessor.Bool(manifest, "autoFix", false);
                    int fixedCount;
                    List<AuditIssue> issues = StandaloneAuditAndRender.AuditCanvas(canvas, scale, autoFix, out fixedCount);
                    int errC = 0, warnC = 0;
                    List<object> rawIssues = new List<object>();
                    for (int i = 0; i < issues.Count; i++)
                    {
                        rawIssues.Add(issues[i].ToDict());
                        if (!issues[i].AutoFixed)
                        {
                            if (issues[i].Severity == "error") errC++; else warnC++;
                        }
                    }
                    payload["success"] = true;
                    payload["errorCount"] = errC;
                    payload["warningCount"] = warnC;
                    payload["autoFixedCount"] = fixedCount;
                    payload["clean"] = (errC == 0 && warnC == 0);
                    payload["issues"] = rawIssues;
                }
                else if (task == "import_blocks")
                {
                    string srcBlk = JsonAccessor.Str(manifest, "sourceBlockPath", "");
                    CadCanvas srcCanvas = ResolveInputCanvas(srcBlk);
                    string blkName = JsonAccessor.Str(manifest, "blockName", Path.GetFileNameWithoutExtension(srcBlk));
                    List<object> blkSummary = new List<object>();

                    if (srcCanvas.Blocks.Count > 0)
                    {
                        foreach (KeyValuePair<string, CadBlockDef> bkv in srcCanvas.Blocks)
                        {
                            CadBlockDef copyDef = new CadBlockDef { Name = bkv.Value.Name };
                            for (int i = 0; i < bkv.Value.Entities.Count; i++)
                                copyDef.Entities.Add(bkv.Value.Entities[i].Clone());
                            canvas.Blocks[copyDef.Name] = copyDef;
                            blkSummary.Add(new Dictionary<string, object>
                            {
                                { "blockName", copyDef.Name },
                                { "entityCount", copyDef.Entities.Count }
                            });
                        }
                    }
                    else
                    {
                        CadBlockDef def = new CadBlockDef { Name = blkName };
                        for (int i = 0; i < srcCanvas.Entities.Count; i++)
                            def.Entities.Add(srcCanvas.Entities[i].Clone());
                        canvas.Blocks[blkName] = def;
                        Box2 b = srcCanvas.ComputeExtents();
                        blkSummary.Add(new Dictionary<string, object>
                        {
                            { "blockName", blkName },
                            { "entityCount", def.Entities.Count },
                            { "width", Math.Round(b.Width, 2) },
                            { "height", Math.Round(b.Height, 2) }
                        });
                    }
                    payload["success"] = true;
                    payload["importedCount"] = blkSummary.Count;
                    payload["blocks"] = blkSummary;
                }
                else if (task == "cleanroom_sanitize")
                {
                    Box2 ext = canvas.ComputeExtents();
                    payload["success"] = true;
                    payload["sanitize"] = new Dictionary<string, object>
                    {
                        { "normalizedLayers", canvas.Entities.Count },
                        { "cleanedXDataCount", 0 },
                        { "extents", new List<object> { Math.Round(ext.MinX, 2), Math.Round(ext.MinY, 2), Math.Round(ext.MaxX, 2), Math.Round(ext.MaxY, 2) } }
                    };
                }

                // 持久化输出洁净工程文件
                string targetSave = !string.IsNullOrEmpty(outputDxf) ? outputDxf : outputPath;
                if (!string.IsNullOrEmpty(targetSave))
                {
                    string dxfOut = targetSave.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)
                        ? Path.ChangeExtension(targetSave, ".dxf")
                        : targetSave;
                    CleanDxfCodec.WriteCleanDxf(canvas, dxfOut);
                    payload["savedDxfPath"] = dxfOut;
                }

                if (!string.IsNullOrEmpty(outputPng))
                {
                    payload["render"] = StandaloneAuditAndRender.RenderToPng(canvas, outputPng, renderW, renderH, renderGrid);
                }
                if (!string.IsNullOrEmpty(outputPdf))
                {
                    payload["pdfRender"] = StandaloneAuditAndRender.RenderToPdf(canvas, outputPdf, renderW, renderH, renderGrid);
                }
            }
            catch (Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
                payload["stackTrace"] = ex.StackTrace;
            }

            if (!string.IsNullOrEmpty(resultJsonPath))
            {
                string dir = Path.GetDirectoryName(resultJsonPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(resultJsonPath, SimpleJson.Stringify(payload, true), new UTF8Encoding(false));
            }
            return 0;
        }

        private static CadCanvas ResolveInputCanvas(string inputPath)
        {
            if (string.IsNullOrEmpty(inputPath)) return new CadCanvas();
            if (File.Exists(inputPath) && inputPath.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                return CleanDxfCodec.ReadDxf(inputPath);
            string companionDxf = Path.ChangeExtension(inputPath, ".dxf");
            if (File.Exists(companionDxf))
                return CleanDxfCodec.ReadDxf(companionDxf);
            return new CadCanvas();
        }
    }
}
