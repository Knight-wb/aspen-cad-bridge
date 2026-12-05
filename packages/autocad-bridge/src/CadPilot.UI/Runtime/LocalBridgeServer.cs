using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Audit;
using CadPilot.Core.Engine;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.UI.Runtime
{
    /// <summary>
    /// 基于用户态 TcpListener 的本地回环 HTTP/1.1 桥接服务（默认 127.0.0.1:18620），
    /// 支持直接驱动当前活动窗口图面实时成图，也支持通过内存旁路 Database 无感读写外部指定 DWG 文件。
    /// </summary>
    public static class LocalBridgeServer
    {
        public const int DefaultPort = 18620;

        private static TcpListener _listener;
        private static Thread _acceptThread;
        private static volatile bool _running;
        public static int ActivePort { get; private set; }

        public static bool IsRunning { get { return _running; } }

        public static bool Start(int port = DefaultPort)
        {
            if (_running) return true;
            for (int offset = 0; offset < 5; offset++)
            {
                int candidate = port + offset;
                try
                {
                    _listener = new TcpListener(IPAddress.Loopback, candidate);
                    _listener.Start();
                    ActivePort = candidate;
                    _running = true;
                    _acceptThread = new Thread(AcceptLoop);
                    _acceptThread.IsBackground = true;
                    _acceptThread.Name = "CadPilotBridgeAccept";
                    _acceptThread.Start();
                    return true;
                }
                catch
                {
                    _listener = null;
                }
            }
            return false;
        }

        public static void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
        }

        private static void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private static void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            client.ReceiveTimeout = 60000;
            client.SendTimeout = 60000;

            try
            {
                using (NetworkStream ns = client.GetStream())
                {
                    string method;
                    string path;
                    string body = ReadHttpRequest(ns, out method, out path);
                    if (string.IsNullOrEmpty(path)) return;

                    int statusCode = 200;
                    Dictionary<string, object> resp = DispatchRoute(method, path, body, out statusCode);
                    WriteHttpResponse(ns, statusCode, SimpleJson.Stringify(resp, false));
                }
            }
            catch (Exception ex)
            {
                try
                {
                    if (client.Connected)
                    {
                        Dictionary<string, object> err = new Dictionary<string, object>();
                        err["success"] = false;
                        err["error"] = ex.Message;
                        WriteHttpResponse(client.GetStream(), 500, SimpleJson.Stringify(err, false));
                    }
                }
                catch { }
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private static Dictionary<string, object> RunWithTargetDatabase(
            Document activeDoc,
            string inputDwgPath,
            Func<Database, bool, Dictionary<string, object>> work)
        {
            if (!string.IsNullOrEmpty(inputDwgPath) && File.Exists(inputDwgPath))
            {
                using (Database sideDb = new Database(false, true))
                {
                    sideDb.ReadDwgFile(inputDwgPath, FileOpenMode.OpenForReadAndAllShare, true, null);
                    sideDb.CloseInput(true);
                    Database prev = HostApplicationServices.WorkingDatabase;
                    HostApplicationServices.WorkingDatabase = sideDb;
                    try
                    {
                        return work(sideDb, true);
                    }
                    finally
                    {
                        HostApplicationServices.WorkingDatabase = prev;
                    }
                }
            }

            Dictionary<string, object> res = work(activeDoc.Database, false);
            try { activeDoc.Editor.Regen(); } catch { }
            return res;
        }

        private static void SaveDatabaseIfRequested(Database db, string savePath, Dictionary<string, object> res, string dwgVersionCode)
        {
            if (string.IsNullOrEmpty(savePath)) return;
            string dir = Path.GetDirectoryName(savePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            db.SaveAs(savePath, GbStandardManager.ResolveDwgVersion(dwgVersionCode));
            res["savedDwgPath"] = savePath;
        }

        private static Dictionary<string, object> DispatchRoute(string method, string path, string body, out int statusCode)
        {
            statusCode = 200;
            Dictionary<string, object> req = SimpleJson.ParseObject(body);
            string inputDwg = JsonAccessor.Str(req, "inputDwgPath", "");

            if (path == "/health" || path == "/status")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["ok"] = true;
                    d["version"] = "2.1.0";
                    d["bridgePort"] = ActivePort;
                    d["documentName"] = doc.Name;
                    d["selectedHandles"] = GetImpliedSelectionHandles(doc);
                    return d;
                }, false, 8000);
            }

            if (path == "/scene")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return RunWithTargetDatabase(doc, inputDwg, delegate(Database targetDb, bool isSideDb)
                    {
                        string mode = JsonAccessor.Str(req, "mode", "overview").ToLowerInvariant();
                        if (mode == "region" || mode == "handles")
                            return SceneGraphExtractor.InspectRegionOrHandles(targetDb, req);

                        List<string> sel = isSideDb ? new List<string>() : GetImpliedSelectionHandles(doc);
                        Dictionary<string, object> res = SceneGraphExtractor.ExtractOverview(targetDb, sel);
                        res["success"] = true;
                        res["documentName"] = isSideDb ? Path.GetFileName(inputDwg) : doc.Name;
                        res["selectedHandles"] = sel;
                        return res;
                    });
                }, false);
            }

            if (path == "/execute-blueprint")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return RunWithTargetDatabase(doc, inputDwg, delegate(Database targetDb, bool isSideDb)
                    {
                        Dictionary<string, object> bpNode = JsonAccessor.Obj(req, "blueprint") ?? req;
                        BlueprintDocument bp = BlueprintDocument.FromJson(bpNode);
                        ExecutionSummary sum = BlueprintExecutor.Execute(targetDb, bp);
                        Dictionary<string, object> res = sum.ToDict();

                        string renderPath = JsonAccessor.Str(req, "renderOutputPath", "");
                        if (!string.IsNullOrEmpty(renderPath))
                        {
                            bool grid = JsonAccessor.Bool(req, "renderGrid", false);
                            res["render"] = DrawingRenderer.RenderToPng(targetDb, renderPath, 2600, 1840, grid, null);
                        }

                        string dwgVer = JsonAccessor.Str(req, "dwgVersion", "");
                        if (string.IsNullOrEmpty(dwgVer)) dwgVer = bp.Sheet.DwgVersionCode;
                        SaveDatabaseIfRequested(targetDb, JsonAccessor.Str(req, "saveDwgPath", ""), res, dwgVer);
                        return res;
                    });
                }, true);
            }

            if (path == "/surgical-edit")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return RunWithTargetDatabase(doc, inputDwg, delegate(Database targetDb, bool isSideDb)
                    {
                        Dictionary<string, object> res = SurgicalEditor.ApplyOperations(targetDb, req);
                        NativeSanitizer.SanitizeDatabase(targetDb);
                        string renderPath = JsonAccessor.Str(req, "renderOutputPath", "");
                        if (!string.IsNullOrEmpty(renderPath))
                            res["render"] = DrawingRenderer.RenderToPng(targetDb, renderPath, 2600, 1840, false, null);
                        SaveDatabaseIfRequested(targetDb, JsonAccessor.Str(req, "saveDwgPath", ""), res, JsonAccessor.Str(req, "dwgVersion", ""));
                        return res;
                    });
                }, true);
            }

            if (path == "/audit-render")
            {
                bool autoFix = JsonAccessor.Bool(req, "autoFix", false);
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return RunWithTargetDatabase(doc, inputDwg, delegate(Database targetDb, bool isSideDb)
                    {
                        double scale = JsonAccessor.Num(req, "scale", 1.0);
                        bool drawGrid = JsonAccessor.Bool(req, "drawGrid", true);
                        Dictionary<string, object> res = DrawingAuditor.AuditDatabase(targetDb, scale, autoFix);
                        string outPng = JsonAccessor.Str(req, "outputPngPath", "");
                        if (!string.IsNullOrEmpty(outPng))
                        {
                            int w = JsonAccessor.Int(req, "width", 2600);
                            int h = JsonAccessor.Int(req, "height", 1840);
                            res["render"] = DrawingRenderer.RenderToPng(targetDb, outPng, w, h, drawGrid, null);
                        }
                        SaveDatabaseIfRequested(targetDb, JsonAccessor.Str(req, "saveDwgPath", ""), res, JsonAccessor.Str(req, "dwgVersion", ""));
                        return res;
                    });
                }, autoFix);
            }

            if (path == "/import-blocks")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return RunWithTargetDatabase(doc, inputDwg, delegate(Database targetDb, bool isSideDb)
                    {
                        string src = JsonAccessor.Str(req, "sourcePath", "");
                        string overrideName = JsonAccessor.Str(req, "blockName", "");
                        Dictionary<string, object> res = SurgicalEditor.ImportBlockLibrary(targetDb, src, overrideName);
                        SaveDatabaseIfRequested(targetDb, JsonAccessor.Str(req, "saveDwgPath", ""), res, JsonAccessor.Str(req, "dwgVersion", ""));
                        return res;
                    });
                }, true);
            }

            if (path == "/clean-save")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return RunWithTargetDatabase(doc, inputDwg, delegate(Database targetDb, bool isSideDb)
                    {
                        Dictionary<string, object> res = new Dictionary<string, object>();
                        res["sanitize"] = NativeSanitizer.SanitizeDatabase(
                            targetDb,
                            JsonAccessor.Str(req, "author", ""),
                            JsonAccessor.Str(req, "title", ""));
                        SaveDatabaseIfRequested(targetDb, JsonAccessor.Str(req, "saveDwgPath", ""), res, JsonAccessor.Str(req, "dwgVersion", ""));
                        res["success"] = true;
                        return res;
                    });
                }, true);
            }

            if (path == "/convert-dxf-to-dwg")
            {
                string dxfPath = JsonAccessor.Str(req, "inputDxfPath", "");
                string outDwgPath = JsonAccessor.Str(req, "saveDwgPath", "");
                string outPdfPath = JsonAccessor.Str(req, "savePdfPath", "");
                string dwgVer = JsonAccessor.Str(req, "dwgVersion", "2004");
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    Dictionary<string, object> res = new Dictionary<string, object>();
                    if (string.IsNullOrEmpty(dxfPath) || !File.Exists(dxfPath))
                    {
                        res["success"] = false;
                        res["error"] = "Input DXF file not found: " + dxfPath;
                        return res;
                    }
                    if (string.IsNullOrEmpty(outDwgPath))
                        outDwgPath = Path.ChangeExtension(dxfPath, ".dwg");

                    string logPath = Path.Combine(Path.GetTempPath(), "cadpilot_dxfin.log");
                    using (Database sideDb = new Database(false, true))
                    {
                        Database prev = HostApplicationServices.WorkingDatabase;
                        HostApplicationServices.WorkingDatabase = sideDb;
                        try
                        {
                            sideDb.DxfIn(dxfPath, logPath);
                            res["sanitize"] = NativeSanitizer.SanitizeDatabase(sideDb);
                            SaveDatabaseIfRequested(sideDb, outDwgPath, res, dwgVer);
                            if (!string.IsNullOrEmpty(outPdfPath))
                            {
                                DrawingRenderer.RenderToPdf(sideDb, outPdfPath, 2600, 1840, false);
                                res["savedPdfPath"] = outPdfPath;
                            }
                            res["success"] = true;
                        }
                        finally
                        {
                            HostApplicationServices.WorkingDatabase = prev;
                        }
                    }
                    return res;
                }, true);
            }

            if (path == "/pick-point")
            {
                return MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    Dictionary<string, object> res = new Dictionary<string, object>();
                    string prompt = JsonAccessor.Str(req, "prompt", "\n请在绘图区点选基准坐标: ");
                    PromptPointResult ppr = doc.Editor.GetPoint(prompt);
                    if (ppr.Status == PromptStatus.OK)
                    {
                        Point3d pt = ppr.Value;
                        res["success"] = true;
                        res["point"] = new List<object> { Math.Round(pt.X, 2), Math.Round(pt.Y, 2) };
                    }
                    else
                    {
                        res["success"] = false;
                        res["cancelled"] = true;
                    }
                    return res;
                }, false, 120000);
            }

            statusCode = 404;
            Dictionary<string, object> nf = new Dictionary<string, object>();
            nf["success"] = false;
            nf["error"] = "Unknown endpoint: " + path;
            return nf;
        }

        public static List<string> GetImpliedSelectionHandles(Document doc)
        {
            List<string> handles = new List<string>();
            try
            {
                short cmdActive = Convert.ToInt16(Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("CMDACTIVE"));
                if (cmdActive != 0)
                    return handles;

                PromptSelectionResult psr = doc.Editor.SelectImplied();
                if (psr.Status == PromptStatus.OK && psr.Value != null)
                {
                    ObjectId[] ids = psr.Value.GetObjectIds();
                    for (int i = 0; i < ids.Length; i++)
                    {
                        if (!ids[i].IsNull && ids[i].IsValid)
                            handles.Add(ids[i].Handle.ToString());
                    }
                }
            }
            catch { }
            return handles;
        }

        private static string ReadHttpRequest(NetworkStream ns, out string method, out string path)
        {
            method = "GET";
            path = "";
            MemoryStream headerBuf = new MemoryStream();
            int prev3 = 0, prev2 = 0, prev1 = 0;
            while (true)
            {
                int b = ns.ReadByte();
                if (b < 0) break;
                headerBuf.WriteByte((byte)b);
                if (prev3 == '\r' && prev2 == '\n' && prev1 == '\r' && b == '\n')
                    break;
                prev3 = prev2; prev2 = prev1; prev1 = b;
                if (headerBuf.Length > 32768) break;
            }

            string headerText = Encoding.ASCII.GetString(headerBuf.ToArray());
            string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return "";

            string[] firstParts = lines[0].Split(' ');
            if (firstParts.Length >= 2)
            {
                method = firstParts[0].ToUpperInvariant();
                path = firstParts[1];
                int qIdx = path.IndexOf('?');
                if (qIdx >= 0) path = path.Substring(0, qIdx);
            }

            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(lines[i].Substring(15).Trim(), out contentLength);
                }
            }

            if (contentLength <= 0) return "";
            byte[] bodyBytes = new byte[contentLength];
            int offset = 0;
            while (offset < contentLength)
            {
                int n = ns.Read(bodyBytes, offset, contentLength - offset);
                if (n <= 0) break;
                offset += n;
            }
            return Encoding.UTF8.GetString(bodyBytes, 0, offset);
        }

        private static void WriteHttpResponse(NetworkStream ns, int statusCode, string jsonBody)
        {
            byte[] payload = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
            string statusText = statusCode == 200 ? "OK" : (statusCode == 404 ? "Not Found" : "Internal Server Error");
            string headers = string.Format(
                "HTTP/1.1 {0} {1}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                statusCode, statusText, payload.Length);
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            ns.Write(headerBytes, 0, headerBytes.Length);
            ns.Write(payload, 0, payload.Length);
            ns.Flush();
        }
    }
}
