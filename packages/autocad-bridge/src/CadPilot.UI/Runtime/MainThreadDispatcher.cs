using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPilot.UI.Runtime
{
    /// <summary>
    /// AutoCAD 主线程封送与文档写锁调度器：将后台 IPC 网络线程与异步网络回调安全封送至 AutoCAD 主消息泵执行，杜绝 0x0048 跨线程内存违例。
    /// </summary>
    public static class MainThreadDispatcher
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_NULL = 0x0000;

        private class WorkItem
        {
            public Func<Document, object> Action;
            public bool LockDocument;
            public object Result;
            public Exception Error;
            public ManualResetEvent DoneEvent = new ManualResetEvent(false);
        }

        private static readonly ConcurrentQueue<WorkItem> Queue = new ConcurrentQueue<WorkItem>();
        private static Control _marshalControl;
        private static int _mainThreadId;
        private static bool _initialized;

        public static void Initialize()
        {
            if (_initialized) return;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _marshalControl = new Control();
            IntPtr handle = _marshalControl.Handle; // 强制在主 UI 线程创建 Win32 消息句柄
            AcApp.Idle += OnApplicationIdle;
            _initialized = true;
        }

        public static void Shutdown()
        {
            if (!_initialized) return;
            AcApp.Idle -= OnApplicationIdle;
            if (_marshalControl != null)
            {
                _marshalControl.Dispose();
                _marshalControl = null;
            }
            _initialized = false;
        }

        public static T InvokeOnMainThread<T>(Func<Document, T> func, bool requireDocLock = true, int timeoutMs = 60000)
        {
            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId)
            {
                Document activeDoc = AcApp.DocumentManager.MdiActiveDocument;
                if (activeDoc == null)
                    throw new InvalidOperationException("No active AutoCAD document.");
                if (requireDocLock)
                {
                    using (activeDoc.LockDocument())
                    {
                        return func(activeDoc);
                    }
                }
                return func(activeDoc);
            }

            WorkItem item = new WorkItem
            {
                Action = delegate(Document d) { return func(d); },
                LockDocument = requireDocLock
            };
            Queue.Enqueue(item);
            WakeUpMainLoop();

            if (!item.DoneEvent.WaitOne(timeoutMs))
            {
                item.DoneEvent.Dispose();
                throw new TimeoutException("Timed out waiting for AutoCAD main thread (check if a modal dialog or command is active).");
            }

            item.DoneEvent.Dispose();
            if (item.Error != null)
                throw item.Error;
            return (T)item.Result;
        }

        private static void WakeUpMainLoop()
        {
            try
            {
                if (_marshalControl != null && _marshalControl.IsHandleCreated)
                {
                    _marshalControl.BeginInvoke(new MethodInvoker(DrainQueue));
                }
                IntPtr mainHwnd = AcApp.MainWindow.Handle;
                if (mainHwnd != IntPtr.Zero)
                    PostMessage(mainHwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        private static void OnApplicationIdle(object sender, EventArgs e)
        {
            DrainQueue();
        }

        private static void DrainQueue()
        {
            WorkItem item;
            while (Queue.TryDequeue(out item))
            {
                try
                {
                    Document doc = AcApp.DocumentManager.MdiActiveDocument;
                    if (doc == null)
                        throw new InvalidOperationException("AutoCAD currently has no open drawing.");

                    if (item.LockDocument)
                    {
                        using (doc.LockDocument())
                        {
                            item.Result = item.Action(doc);
                        }
                    }
                    else
                    {
                        item.Result = item.Action(doc);
                    }

                    if (item.LockDocument)
                    {
                        try
                        {
                            short cmdActive = Convert.ToInt16(Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("CMDACTIVE"));
                            if (cmdActive == 0)
                                doc.Editor.UpdateScreen();
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    item.Error = ex;
                }
                finally
                {
                    try { item.DoneEvent.Set(); } catch { }
                }
            }
        }
    }
}
