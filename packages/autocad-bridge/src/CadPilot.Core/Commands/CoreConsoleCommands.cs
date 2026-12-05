using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadPilot.Core.Audit;
using CadPilot.Core.Engine;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;
using CoreApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(CadPilot.Core.Commands.CoreBootstrapApplication))]
[assembly: CommandClass(typeof(CadPilot.Core.Commands.CoreConsoleCommands))]

namespace CadPilot.Core.Commands
{
    /// <summary>
    /// 宿主感知启动引导器：在完整 GUI acad.exe 进程中自动拉起 CadPilot.UI 与本地 IPC 桥；在无头 accoreconsole.exe 中仅驻留无界面核心。
    /// </summary>
    public class CoreBootstrapApplication : IExtensionApplication
    {
        private static bool _uiBootstrapped;

        public void Initialize()
        {
            try
            {
                string procName = Process.GetCurrentProcess().ProcessName ?? "";
                if (procName.IndexOf("accoreconsole", StringComparison.OrdinalIgnoreCase) >= 0)
                    return;

                CoreApp.Idle += OnFirstApplicationIdle;
            }
            catch
            {
            }
        }

        private static void OnFirstApplicationIdle(object sender, EventArgs e)
        {
            if (_uiBootstrapped)
            {
                CoreApp.Idle -= OnFirstApplicationIdle;
                return;
            }

            if (CoreApp.DocumentManager == null || CoreApp.DocumentManager.MdiActiveDocument == null)
                return;

            CoreApp.Idle -= OnFirstApplicationIdle;
            _uiBootstrapped = true;

            try
            {
                string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string uiDll = Path.Combine(dir ?? "", "CadPilot.UI.dll");
                if (File.Exists(uiDll))
                {
                    Assembly uiAsm = Assembly.LoadFrom(uiDll);
                    Type entryType = uiAsm.GetType("CadPilot.UI.PluginEntry", false);
                    if (entryType != null)
                    {
                        object instance = Activator.CreateInstance(entryType);
                        MethodInfo initMethod = entryType.GetMethod("Initialize");
                        if (initMethod != null) initMethod.Invoke(instance, null);
                    }
                }
            }
            catch
            {
            }
        }

        public void Terminate()
        {
            try
            {
                CoreApp.Idle -= OnFirstApplicationIdle;
            }
            catch
            {
            }
        }
    }
    /// <summary>
    /// 同时适用于 AutoCAD GUI 与无头 accoreconsole.exe 的批处理事务命令集。
    /// 输入输出统一通过 UTF-8 JSON 文件交换，彻底规避控制台代码页乱码与交互阻塞。
    /// </summary>
    public class CoreConsoleCommands
    {
        /// <summary>
        /// 单清单文件统一批处理入口：脚本仅需传入纯 ASCII 临时路径的 UTF-8 清单文件，所有含中文或空格的工程路径均在托管 Unicode 层读写。
        /// </summary>
        [CommandMethod("CP_JOB", CommandFlags.Modal)]
        public void ExecuteUnifiedJobCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string jobManifestPath = PromptFilePath(doc.Editor, "\nJob manifest JSON path: ");
            if (string.IsNullOrEmpty(jobManifestPath) || !File.Exists(jobManifestPath))
                return;

            Dictionary<string, object> manifest = SimpleJson.ParseObject(File.ReadAllText(jobManifestPath, Encoding.UTF8));
            string outResultPath = JsonAccessor.Str(manifest, "resultJsonPath", "");
            string taskType = JsonAccessor.Str(manifest, "task", "execute_blueprint").ToLowerInvariant();
            string inputDwg = JsonAccessor.Str(manifest, "inputDwgPath", "");
            string outputDwg = JsonAccessor.Str(manifest, "outputDwgPath", "");
            string outputPng = JsonAccessor.Str(manifest, "outputPngPath", "");
            bool renderGrid = JsonAccessor.Bool(manifest, "renderGrid", false);
            int renderW = JsonAccessor.Int(manifest, "renderWidth", 2600);
            int renderH = JsonAccessor.Int(manifest, "renderHeight", 1840);

            Dictionary<string, object> payload = new Dictionary<string, object>();
            Database workDb = null;
            bool disposeDb = false;

            try
            {
                if (!string.IsNullOrEmpty(inputDwg) && File.Exists(inputDwg))
                {
                    workDb = new Database(false, true);
                    disposeDb = true;
                    workDb.ReadDwgFile(inputDwg, FileOpenMode.OpenForReadAndAllShare, true, null);
                    workDb.CloseInput(true);
                }
                else
                {
                    workDb = doc.Database;
                }

                Database prevWorking = HostApplicationServices.WorkingDatabase;
                HostApplicationServices.WorkingDatabase = workDb;
                string dwgVerCode = JsonAccessor.Str(manifest, "dwgVersion", "");
                try
                {
                    if (taskType == "execute_blueprint")
                    {
                        Dictionary<string, object> bpObj = JsonAccessor.Obj(manifest, "blueprint") ?? manifest;
                        BlueprintDocument bp = BlueprintDocument.FromJson(bpObj);
                        if (string.IsNullOrEmpty(dwgVerCode)) dwgVerCode = bp.Sheet.DwgVersionCode;
                        payload = BlueprintExecutor.Execute(workDb, bp).ToDict();
                    }
                    else if (taskType == "surgical_edit")
                    {
                        payload = SurgicalEditor.ApplyOperations(workDb, manifest);
                        NativeSanitizer.SanitizeDatabase(workDb);
                    }
                    else if (taskType == "inspect_drawing")
                    {
                        string mode = JsonAccessor.Str(manifest, "mode", "overview").ToLowerInvariant();
                        if (mode == "region" || mode == "handles")
                            payload = SceneGraphExtractor.InspectRegionOrHandles(workDb, manifest);
                        else
                        {
                            payload = SceneGraphExtractor.ExtractOverview(workDb, null);
                            payload["success"] = true;
                        }
                    }
                    else if (taskType == "audit_and_render")
                    {
                        double scale = JsonAccessor.Num(manifest, "scale", 1.0);
                        bool autoFix = JsonAccessor.Bool(manifest, "autoFix", false);
                        payload = DrawingAuditor.AuditDatabase(workDb, scale, autoFix);
                    }
                    else if (taskType == "import_blocks")
                    {
                        string srcBlk = JsonAccessor.Str(manifest, "sourceBlockPath", "");
                        string blkName = JsonAccessor.Str(manifest, "blockName", "");
                        payload = SurgicalEditor.ImportBlockLibrary(workDb, srcBlk, blkName);
                    }
                    else if (taskType == "cleanroom_sanitize")
                    {
                        payload["sanitize"] = NativeSanitizer.SanitizeDatabase(
                            workDb,
                            JsonAccessor.Str(manifest, "author", ""),
                            JsonAccessor.Str(manifest, "title", ""));
                        payload["success"] = true;
                    }

                    if (!string.IsNullOrEmpty(outputPng))
                    {
                        payload["render"] = DrawingRenderer.RenderToPng(workDb, outputPng, renderW, renderH, renderGrid, null);
                    }

                    if (!string.IsNullOrEmpty(outputDwg))
                    {
                        EnsureParentDir(outputDwg);
                        workDb.SaveAs(outputDwg, GbStandardManager.ResolveDwgVersion(dwgVerCode));
                        payload["savedDwgPath"] = outputDwg;
                    }
                }
                finally
                {
                    HostApplicationServices.WorkingDatabase = prevWorking;
                }
            }
            catch (System.Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
                payload["stackTrace"] = ex.StackTrace;
            }
            finally
            {
                if (disposeDb && workDb != null)
                    workDb.Dispose();
            }

            WriteJsonSafe(outResultPath, payload);
        }

        [CommandMethod("CP_EXEC", CommandFlags.Modal)]
        public void ExecuteBlueprintCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string jsonPath = PromptFilePath(ed, "\nBlueprint JSON path: ");
            string outResultPath = PromptFilePath(ed, "\nResult JSON path: ");
            string saveDwgPath = PromptFilePath(ed, "\nOutput DWG path (or NONE): ");
            string renderPngPath = PromptFilePath(ed, "\nOutput PNG path (or NONE): ");

            Dictionary<string, object> payload = new Dictionary<string, object>();
            try
            {
                string rawJson = File.ReadAllText(jsonPath, Encoding.UTF8);
                Dictionary<string, object> bpObj = SimpleJson.ParseObject(rawJson);
                BlueprintDocument bp = BlueprintDocument.FromJson(bpObj);

                ExecutionSummary execSummary = BlueprintExecutor.Execute(doc.Database, bp);
                payload = execSummary.ToDict();

                if (!string.IsNullOrEmpty(renderPngPath) && !string.Equals(renderPngPath, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    bool withGrid = JsonAccessor.Bool(bpObj, "renderGrid", false);
                    payload["render"] = DrawingRenderer.RenderToPng(doc.Database, renderPngPath, 2600, 1840, withGrid, null);
                }

                if (!string.IsNullOrEmpty(saveDwgPath) && !string.Equals(saveDwgPath, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    EnsureParentDir(saveDwgPath);
                    doc.Database.SaveAs(saveDwgPath, GbStandardManager.ResolveDwgVersion(bp.Sheet.DwgVersionCode));
                    payload["savedDwgPath"] = saveDwgPath;
                }
            }
            catch (System.Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
                payload["stackTrace"] = ex.StackTrace;
            }

            WriteJsonSafe(outResultPath, payload);
        }

        [CommandMethod("CP_SURGICAL", CommandFlags.Modal)]
        public void ExecuteSurgicalCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string reqPath = PromptFilePath(ed, "\nSurgical request JSON path: ");
            string outResultPath = PromptFilePath(ed, "\nResult JSON path: ");
            string saveDwgPath = PromptFilePath(ed, "\nOutput DWG path (or NONE): ");
            string renderPngPath = PromptFilePath(ed, "\nOutput PNG path (or NONE): ");

            Dictionary<string, object> payload = new Dictionary<string, object>();
            try
            {
                Dictionary<string, object> req = SimpleJson.ParseObject(File.ReadAllText(reqPath, Encoding.UTF8));
                payload = SurgicalEditor.ApplyOperations(doc.Database, req);
                NativeSanitizer.SanitizeDatabase(doc.Database);

                if (!string.IsNullOrEmpty(renderPngPath) && !string.Equals(renderPngPath, "NONE", StringComparison.OrdinalIgnoreCase))
                    payload["render"] = DrawingRenderer.RenderToPng(doc.Database, renderPngPath, 2600, 1840, false, null);

                if (!string.IsNullOrEmpty(saveDwgPath) && !string.Equals(saveDwgPath, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    EnsureParentDir(saveDwgPath);
                    doc.Database.SaveAs(saveDwgPath, GbStandardManager.ResolveDwgVersion(JsonAccessor.Str(req, "dwgVersion", "current")));
                    payload["savedDwgPath"] = saveDwgPath;
                }
            }
            catch (System.Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
            }

            WriteJsonSafe(outResultPath, payload);
        }

        [CommandMethod("CP_SCENE", CommandFlags.Modal)]
        public void ExtractSceneCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string queryPath = PromptFilePath(ed, "\nQuery JSON path (or OVERVIEW): ");
            string outResultPath = PromptFilePath(ed, "\nResult JSON path: ");

            Dictionary<string, object> payload = new Dictionary<string, object>();
            try
            {
                if (string.IsNullOrEmpty(queryPath) || string.Equals(queryPath, "OVERVIEW", StringComparison.OrdinalIgnoreCase) || !File.Exists(queryPath))
                {
                    payload = SceneGraphExtractor.ExtractOverview(doc.Database, null);
                    payload["success"] = true;
                }
                else
                {
                    Dictionary<string, object> q = SimpleJson.ParseObject(File.ReadAllText(queryPath, Encoding.UTF8));
                    string mode = JsonAccessor.Str(q, "mode", "overview").ToLowerInvariant();
                    if (mode == "region" || mode == "handles")
                        payload = SceneGraphExtractor.InspectRegionOrHandles(doc.Database, q);
                    else
                    {
                        payload = SceneGraphExtractor.ExtractOverview(doc.Database, null);
                        payload["success"] = true;
                    }
                }
            }
            catch (System.Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
            }

            WriteJsonSafe(outResultPath, payload);
        }

        [CommandMethod("CP_AUDIT", CommandFlags.Modal)]
        public void AuditAndRenderCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string cfgPath = PromptFilePath(ed, "\nAudit config JSON path (or DEFAULT): ");
            string outResultPath = PromptFilePath(ed, "\nResult JSON path: ");
            string renderPngPath = PromptFilePath(ed, "\nOutput PNG path (or NONE): ");

            Dictionary<string, object> payload = new Dictionary<string, object>();
            try
            {
                double scale = 1.0;
                bool autoFix = false;
                bool drawGrid = true;
                if (!string.IsNullOrEmpty(cfgPath) && File.Exists(cfgPath))
                {
                    Dictionary<string, object> cfg = SimpleJson.ParseObject(File.ReadAllText(cfgPath, Encoding.UTF8));
                    scale = JsonAccessor.Num(cfg, "scale", 1.0);
                    autoFix = JsonAccessor.Bool(cfg, "autoFix", false);
                    drawGrid = JsonAccessor.Bool(cfg, "drawGrid", true);
                }

                payload = DrawingAuditor.AuditDatabase(doc.Database, scale, autoFix);
                if (!string.IsNullOrEmpty(renderPngPath) && !string.Equals(renderPngPath, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    payload["render"] = DrawingRenderer.RenderToPng(doc.Database, renderPngPath, 2600, 1840, drawGrid, null);
                }
            }
            catch (System.Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
            }

            WriteJsonSafe(outResultPath, payload);
        }

        [CommandMethod("CP_IMPORT_BLOCKS", CommandFlags.Modal)]
        public void ImportBlocksCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string srcPath = PromptFilePath(ed, "\nSource DWG or folder path: ");
            string outResultPath = PromptFilePath(ed, "\nResult JSON path: ");
            string saveDwgPath = PromptFilePath(ed, "\nOutput DWG path (or NONE): ");

            Dictionary<string, object> payload = SurgicalEditor.ImportBlockLibrary(doc.Database, srcPath);
            if (!string.IsNullOrEmpty(saveDwgPath) && !string.Equals(saveDwgPath, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                EnsureParentDir(saveDwgPath);
                doc.Database.SaveAs(saveDwgPath, DwgVersion.Current);
                payload["savedDwgPath"] = saveDwgPath;
            }
            WriteJsonSafe(outResultPath, payload);
        }

        [CommandMethod("CP_CLEAN", CommandFlags.Modal)]
        public void CleanSanitizeCommand()
        {
            Document doc = CoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string outResultPath = PromptFilePath(ed, "\nResult JSON path: ");
            string saveDwgPath = PromptFilePath(ed, "\nOutput DWG path: ");

            Dictionary<string, object> payload = new Dictionary<string, object>();
            try
            {
                payload["sanitize"] = NativeSanitizer.SanitizeDatabase(doc.Database);
                payload["success"] = true;
                if (!string.IsNullOrEmpty(saveDwgPath) && !string.Equals(saveDwgPath, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    EnsureParentDir(saveDwgPath);
                    doc.Database.SaveAs(saveDwgPath, DwgVersion.Current);
                    payload["savedDwgPath"] = saveDwgPath;
                }
            }
            catch (System.Exception ex)
            {
                payload["success"] = false;
                payload["error"] = ex.Message;
            }

            WriteJsonSafe(outResultPath, payload);
        }

        private static string PromptFilePath(Editor ed, string message)
        {
            PromptStringOptions opts = new PromptStringOptions(message);
            opts.AllowSpaces = true;
            PromptResult res = ed.GetString(opts);
            if (res.Status != PromptStatus.OK || res.StringResult == null)
                return string.Empty;
            return res.StringResult.Trim().Trim('"');
        }

        private static void EnsureParentDir(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }

        private static void WriteJsonSafe(string path, Dictionary<string, object> data)
        {
            if (string.IsNullOrEmpty(path) || string.Equals(path, "NONE", StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                EnsureParentDir(path);
                File.WriteAllText(path, SimpleJson.Stringify(data, true), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
