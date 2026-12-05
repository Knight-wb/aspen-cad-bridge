using System;
using System.Collections.Generic;
using System.Drawing;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Windows;
using CadPilot.Core.Audit;
using CadPilot.Core.Standards;
using CadPilot.UI.Palette;
using CadPilot.UI.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(CadPilot.UI.PluginEntry))]

namespace CadPilot.UI
{
    /// <summary>
    /// AutoCAD 进程内插件自动加载入口与交互命令注册。
    /// </summary>
    public class PluginEntry : IExtensionApplication
    {
        private static PaletteSet _paletteSet;
        private static bool _initialized;

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                MainThreadDispatcher.Initialize();
                bool started = LocalBridgeServer.Start(LocalBridgeServer.DefaultPort);

                try
                {
                    Autodesk.AutoCAD.ApplicationServices.Core.Application.SetSystemVariable("FILEDIA", 1);
                    Autodesk.AutoCAD.ApplicationServices.Core.Application.SetSystemVariable("CMDDIA", 1);
                }
                catch { }

                Document doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc != null && started)
                {
                    doc.Editor.WriteMessage(
                        string.Format("\n[CADPilot Studio] 工程自动化内核已就绪 (IPC 127.0.0.1:{0})，输入 CPSTUDIO 打开侧边工作台。\n",
                        LocalBridgeServer.ActivePort));
                }
            }
            catch
            {
            }
        }

        public void Terminate()
        {
            LocalBridgeServer.Stop();
            MainThreadDispatcher.Shutdown();
        }

        [CommandMethod("CPSTUDIO", CommandFlags.Modal)]
        public void OpenStudioPalette()
        {
            if (_paletteSet == null)
            {
                _paletteSet = new PaletteSet("工程自动化制图工作台", new Guid("9A7E4B21-6D13-48F2-B29A-7183E042C519"));
                _paletteSet.Style = PaletteSetStyles.ShowAutoHideButton |
                                    PaletteSetStyles.ShowCloseButton |
                                    PaletteSetStyles.ShowPropertiesMenu;
                _paletteSet.MinimumSize = new Size(340, 480);
                _paletteSet.DockEnabled = DockSides.Left | DockSides.Right;
                _paletteSet.Add("智能制图", new StudioPaletteControl());
            }

            _paletteSet.Visible = true;
            _paletteSet.Dock = DockSides.Right;
        }

        [CommandMethod("CPAUDIT", CommandFlags.Modal)]
        public void QuickAuditActiveDrawing()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            using (doc.LockDocument())
            {
                Dictionary<string, object> rep = DrawingAuditor.AuditDatabase(doc.Database, 1.0, true);
                doc.Editor.WriteMessage(string.Format(
                    "\n[图纸合规体检] 错误: {0} 处, 警告: {1} 处, 自动排斥避让修复: {2} 处。\n",
                    rep["errorCount"], rep["warningCount"], rep["autoFixedCount"]));
            }
        }

        [CommandMethod("CPCLEAN", CommandFlags.Modal)]
        public void CleanSanitizeActiveDrawing()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            using (doc.LockDocument())
            {
                Dictionary<string, object> rep = NativeSanitizer.SanitizeDatabase(doc.Database);
                doc.Editor.WriteMessage(string.Format(
                    "\n[净室规范化] 已归整图层: {0} 处, 清理外部扩展数据: {1} 处, 已校准满屏视口。\n",
                    rep["normalizedLayers"], rep["cleanedXDataCount"]));
            }
        }

        [CommandMethod("CPBRIDGE", CommandFlags.Modal)]
        public void CheckBridgeStatus()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (!LocalBridgeServer.IsRunning)
                LocalBridgeServer.Start(LocalBridgeServer.DefaultPort);
            doc.Editor.WriteMessage(string.Format(
                "\n[本地通信桥] 运行状态: {0}, 监听端口: 127.0.0.1:{1}\n",
                LocalBridgeServer.IsRunning ? "正常" : "未启动",
                LocalBridgeServer.ActivePort));
        }
    }
}
