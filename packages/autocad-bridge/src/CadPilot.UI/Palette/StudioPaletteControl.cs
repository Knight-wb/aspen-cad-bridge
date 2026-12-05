using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Audit;
using CadPilot.Core.Engine;
using CadPilot.Core.Standards;
using CadPilot.UI.Gateway;
using CadPilot.UI.Runtime;

namespace CadPilot.UI.Palette
{
    /// <summary>
    /// AutoCAD 进程内可停靠工程自动化工作台面板（深色工业风格，集成选集实时感知、交互取点、计算书挂载、双模型配置与闭环审图控制）。
    /// </summary>
    public class StudioPaletteControl : UserControl
    {
        private Label _lblBridgeStatus;
        private Label _lblSelectionStatus;
        private TextBox _txtLog;
        private TextBox _txtPrompt;
        private Label _lblAttachment;
        private CheckBox _chkVisionLoop;
        private Button _btnExecute;
        private string _attachedDocPath = "";
        private string _attachedImagePath = "";

        public StudioPaletteControl()
        {
            BuildInterface();
            this.Enter += delegate { RefreshSelectionStatus(); };
            this.MouseEnter += delegate { RefreshSelectionStatus(); };
            RefreshSelectionStatus();
        }

        private void BuildInterface()
        {
            this.BackColor = Color.FromArgb(30, 32, 36);
            this.ForeColor = Color.FromArgb(228, 232, 238);
            this.Font = new System.Drawing.Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
            this.Dock = DockStyle.Fill;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.Padding = new Padding(8);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58f));  // 顶部状态与模型配置栏
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));  // 工程附件与图块工具栏
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 58f));   // 执行日志与诊断视窗
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));   // 需求输入框
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72f));  // 底部操作按钮区

            // 1. 顶部状态栏
            Panel headerPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(40, 44, 50), Padding = new Padding(8, 6, 8, 6) };
            _lblBridgeStatus = new Label
            {
                Text = LocalBridgeServer.IsRunning
                    ? string.Format("本地桥接在线 (127.0.0.1:{0})", LocalBridgeServer.ActivePort)
                    : "本地桥接未启动",
                ForeColor = Color.FromArgb(74, 222, 128),
                AutoSize = true,
                Location = new Point(8, 7)
            };
            _lblSelectionStatus = new Label
            {
                Text = "当前框选: 0 个图元",
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true,
                Location = new Point(8, 30)
            };

            Button btnConfig = CreateFlatButton("模型配置", Color.FromArgb(55, 65, 81), 78, 26);
            btnConfig.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnConfig.Location = new Point(headerPanel.Width - 86, 6);
            btnConfig.Click += OnOpenModelConfig;

            Button btnPickPt = CreateFlatButton("图中取点", Color.FromArgb(55, 65, 81), 78, 24);
            btnPickPt.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnPickPt.Location = new Point(headerPanel.Width - 86, 32);
            btnPickPt.Click += OnPickPointInCad;

            headerPanel.Controls.Add(_lblBridgeStatus);
            headerPanel.Controls.Add(_lblSelectionStatus);
            headerPanel.Controls.Add(btnConfig);
            headerPanel.Controls.Add(btnPickPt);

            // 2. 上游计算书 / 参考图 / DWG 图块导入栏
            Panel attachPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 4) };
            FlowLayoutPanel attachButtons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, WrapContents = false };
            Button btnAttachDoc = CreateFlatButton("挂载计算书(.docx/.xlsx)", Color.FromArgb(45, 52, 62), 148, 26);
            btnAttachDoc.Click += OnAttachSpecDoc;
            Button btnAttachImg = CreateFlatButton("参考草图(.png/.jpg)", Color.FromArgb(45, 52, 62), 130, 26);
            btnAttachImg.Click += OnAttachImage;
            Button btnImportBlk = CreateFlatButton("导入DWG块库", Color.FromArgb(45, 52, 62), 96, 26);
            btnImportBlk.Click += OnImportBlockLib;

            attachButtons.Controls.Add(btnAttachDoc);
            attachButtons.Controls.Add(btnAttachImg);
            attachButtons.Controls.Add(btnImportBlk);

            _lblAttachment = new Label
            {
                Text = "未挂载外部计算书或参考图",
                ForeColor = Color.FromArgb(156, 163, 175),
                Dock = DockStyle.Bottom,
                Height = 20,
                AutoEllipsis = true
            };
            attachPanel.Controls.Add(attachButtons);
            attachPanel.Controls.Add(_lblAttachment);

            // 3. 实时日志与审计反馈区
            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(22, 24, 28),
                ForeColor = Color.FromArgb(209, 213, 219),
                BorderStyle = BorderStyle.FixedSingle,
                Text = "工程制图引擎已就绪。\r\n- 支持在外部客户端通过 MCP 实时驱动当前窗口，也可直接在此面板输入制图指令。\r\n- 所有成图与改图动作均封装于独立主线程原子事务，按 Ctrl+Z 可一键撤回整步操作。\r\n"
            };

            // 4. 制图指令输入区
            _txtPrompt = new TextBox
            {
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(38, 41, 47),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            // 5. 底部执行与体检区
            Panel footerPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0) };
            _chkVisionLoop = new CheckBox
            {
                Text = "启用几何碰撞自动避让 + 白底标尺图多模态闭环审图",
                Checked = true,
                AutoSize = true,
                ForeColor = Color.FromArgb(203, 213, 225),
                Location = new Point(2, 2)
            };

            FlowLayoutPanel actionRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                WrapContents = false
            };

            _btnExecute = CreateFlatButton("执行自动作图", Color.FromArgb(37, 99, 235), 132, 32);
            _btnExecute.Click += OnExecuteClicked;

            Button btnAudit = CreateFlatButton("图纸合规体检", Color.FromArgb(55, 65, 81), 98, 32);
            btnAudit.Click += OnRunQuickAudit;

            Button btnSanitize = CreateFlatButton("净室规范化", Color.FromArgb(55, 65, 81), 84, 32);
            btnSanitize.Click += OnRunCleanSanitize;

            Button btnSave2004 = CreateFlatButton("另存2004DWG", Color.FromArgb(55, 65, 81), 94, 32);
            btnSave2004.Click += OnSaveDwg2004Clicked;

            actionRow.Controls.Add(_btnExecute);
            actionRow.Controls.Add(btnAudit);
            actionRow.Controls.Add(btnSanitize);
            actionRow.Controls.Add(btnSave2004);

            footerPanel.Controls.Add(_chkVisionLoop);
            footerPanel.Controls.Add(actionRow);

            root.Controls.Add(headerPanel, 0, 0);
            root.Controls.Add(attachPanel, 0, 1);
            root.Controls.Add(_txtLog, 0, 2);
            root.Controls.Add(_txtPrompt, 0, 3);
            root.Controls.Add(footerPanel, 0, 4);

            this.Controls.Add(root);
        }

        private void RefreshSelectionStatus()
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                List<string> sel = LocalBridgeServer.GetImpliedSelectionHandles(doc);
                _lblSelectionStatus.Text = string.Format("当前框选: {0} 个图元 | 活动文档: {1}", sel.Count, Path.GetFileName(doc.Name));
            }
            catch { }
        }

        private void AppendLog(string line)
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action<string>(AppendLog), line);
                return;
            }
            _txtLog.AppendText(string.Format("[{0:HH:mm:ss}] {1}\r\n", DateTime.Now, line));
        }

        private void OnPickPointInCad(object sender, EventArgs e)
        {
            RefreshSelectionStatus();
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                PromptPointResult ppr = doc.Editor.GetPoint("\n请在绘图区点选目标基准位置: ");
                if (ppr.Status == PromptStatus.OK)
                {
                    Point3d p = ppr.Value;
                    string coordTag = string.Format(" [基准坐标: ({0:0.##}, {1:0.##})] ", p.X, p.Y);
                    _txtPrompt.AppendText(coordTag);
                    AppendLog("已拾取图面坐标" + coordTag);
                }
            }
            catch (Exception ex)
            {
                AppendLog("拾取坐标取消: " + ex.Message);
            }
        }

        private void OnAttachSpecDoc(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "工程设计文档 (*.docx;*.xlsx;*.md;*.csv;*.txt)|*.docx;*.xlsx;*.md;*.csv;*.txt";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    _attachedDocPath = ofd.FileName;
                    UpdateAttachmentLabel();
                    AppendLog("已挂载设计参数文档: " + Path.GetFileName(_attachedDocPath));
                }
            }
        }

        private void OnAttachImage(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "参考图纸或草图 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    _attachedImagePath = ofd.FileName;
                    UpdateAttachmentLabel();
                    AppendLog("已挂载视觉参考图: " + Path.GetFileName(_attachedImagePath));
                }
            }
        }

        private void UpdateAttachmentLabel()
        {
            List<string> items = new List<string>();
            if (!string.IsNullOrEmpty(_attachedDocPath)) items.Add("文档:" + Path.GetFileName(_attachedDocPath));
            if (!string.IsNullOrEmpty(_attachedImagePath)) items.Add("参考图:" + Path.GetFileName(_attachedImagePath));
            _lblAttachment.Text = items.Count > 0 ? string.Join(" | ", items.ToArray()) : "未挂载外部计算书或参考图";
        }

        private void OnImportBlockLib(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "AutoCAD 图块文件 (*.dwg)|*.dwg";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    string path = ofd.FileName;
                    Dictionary<string, object> res = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                    {
                        return SurgicalEditor.ImportBlockLibrary(doc.Database, path);
                    }, true);
                    AppendLog("图块库克隆完成，共载入定义数: " + res["importedCount"]);
                }
            }
        }

        private void OnRunQuickAudit(object sender, EventArgs e)
        {
            try
            {
                Dictionary<string, object> res = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return DrawingAuditor.AuditDatabase(doc.Database, 1.0, true);
                }, true);
                AppendLog(string.Format("几何合规体检完成 -> 错误:{0}, 警告:{1}, 自动避让修复:{2}",
                    res["errorCount"], res["warningCount"], res["autoFixedCount"]));
            }
            catch (Exception ex)
            {
                AppendLog("体检异常: " + ex.Message);
            }
        }

        private void OnRunCleanSanitize(object sender, EventArgs e)
        {
            try
            {
                Dictionary<string, object> res = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return NativeSanitizer.SanitizeDatabase(doc.Database);
                }, true);
                AppendLog(string.Format("净室规范化完成 -> 标准化图层数:{0}, 清除外部扩展数据:{1}, 已对齐满屏主视口。",
                    res["normalizedLayers"], res["cleanedXDataCount"]));
            }
            catch (Exception ex)
            {
                AppendLog("规范化异常: " + ex.Message);
            }
        }

        private void OnSaveDwg2004Clicked(object sender, EventArgs e)
        {
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Filter = "AutoCAD 2004 图形 (*.dwg)|*.dwg";
                sfd.FileName = "drawing_2004.dwg";
                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    string targetPath = sfd.FileName;
                    try
                    {
                        MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                        {
                            NativeSanitizer.SanitizeDatabase(doc.Database);
                            doc.Database.SaveAs(targetPath, Autodesk.AutoCAD.DatabaseServices.DwgVersion.AC1800);
                            return new Dictionary<string, object>();
                        }, true);
                        AppendLog("已净室清洗并导出 AutoCAD 2004 DWG: " + targetPath);
                    }
                    catch (Exception ex)
                    {
                        AppendLog("另存 2004 DWG 异常: " + ex.Message);
                    }
                }
            }
        }

        private void OnExecuteClicked(object sender, EventArgs e)
        {
            RefreshSelectionStatus();
            string instruction = _txtPrompt.Text.Trim();
            if (string.IsNullOrEmpty(instruction))
            {
                AppendLog("请输入制图或改图要求。");
                return;
            }

            _btnExecute.Enabled = false;
            DualModelProfile profile = LlmGatewayClient.LoadActiveProfile();
            string docPath = _attachedDocPath;
            string imgPath = _attachedImagePath;
            bool useVision = _chkVisionLoop.Checked;

            Task.Factory.StartNew(delegate
            {
                try
                {
                    string report = LlmGatewayClient.ExecuteClosedLoopWorkflow(
                        profile, instruction, docPath, imgPath, useVision, AppendLog);
                    AppendLog(report);
                }
                catch (Exception ex)
                {
                    AppendLog("执行终止: " + ex.Message);
                }
                finally
                {
                    this.BeginInvoke(new MethodInvoker(delegate { _btnExecute.Enabled = true; }));
                }
            });
        }

        private void OnOpenModelConfig(object sender, EventArgs e)
        {
            DualModelProfile cur = LlmGatewayClient.LoadActiveProfile();
            using (Form dlg = new Form())
            {
                dlg.Text = "通用模型网关配置（全协议自适应，支持接口模型一键探测）";
                dlg.Size = new Size(575, 510);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Color.FromArgb(34, 37, 42);
                dlg.ForeColor = Color.White;
                dlg.Font = this.Font;

                ComboBox cbPlanProto = new ComboBox { Left = 135, Top = 18, Width = 395, DropDownStyle = ComboBoxStyle.DropDownList };
                cbPlanProto.Items.AddRange(new object[] { "openai", "gemini", "anthropic" });
                cbPlanProto.SelectedItem = cur.Planner.Protocol ?? "openai";

                TextBox tbPlanUrl = new TextBox { Left = 135, Top = 52, Width = 395, Text = cur.Planner.BaseUrl };
                ComboBox cbPlanModel = new ComboBox { Left = 135, Top = 86, Width = 285, DropDownStyle = ComboBoxStyle.DropDown, Text = cur.Planner.Model };
                Button btnProbePlan = CreateFlatButton("探测模型", Color.FromArgb(55, 65, 81), 100, 25);
                btnProbePlan.Location = new Point(430, 85);

                TextBox tbPlanKey = new TextBox { Left = 135, Top = 120, Width = 395, PasswordChar = '*', Text = cur.Planner.ApiKey };
                CheckBox chkPlanVis = new CheckBox { Left = 135, Top = 152, Width = 395, Text = "该主模型端点支持直接传入 PNG 图像（纯文本推理模型请勿勾选）", Checked = cur.Planner.SupportsVision };

                CheckBox chkSep = new CheckBox { Left = 20, Top = 188, Width = 510, Text = "单独指定多模态视觉审图副模型（不勾选则按几何审计闭环）", Checked = cur.UseSeparateVisionModel };
                ComboBox cbVisProto = new ComboBox { Left = 135, Top = 220, Width = 395, DropDownStyle = ComboBoxStyle.DropDownList };
                cbVisProto.Items.AddRange(new object[] { "openai", "gemini", "anthropic" });
                cbVisProto.SelectedItem = cur.VisionReviewer.Protocol ?? "openai";

                TextBox tbVisUrl = new TextBox { Left = 135, Top = 254, Width = 395, Text = cur.VisionReviewer.BaseUrl };
                ComboBox cbVisModel = new ComboBox { Left = 135, Top = 288, Width = 285, DropDownStyle = ComboBoxStyle.DropDown, Text = cur.VisionReviewer.Model };
                Button btnProbeVis = CreateFlatButton("探测模型", Color.FromArgb(55, 65, 81), 100, 25);
                btnProbeVis.Location = new Point(430, 287);

                TextBox tbVisKey = new TextBox { Left = 135, Top = 322, Width = 395, PasswordChar = '*', Text = cur.VisionReviewer.ApiKey };
                CheckBox chkVisVis = new CheckBox { Left = 135, Top = 354, Width = 395, Text = "该视觉审图端点支持图像多模态输入", Checked = cur.VisionReviewer.SupportsVision };

                btnProbePlan.Click += delegate
                {
                    ProbeIntoCombo(Convert.ToString(cbPlanProto.SelectedItem), tbPlanUrl.Text.Trim(), tbPlanKey.Text.Trim(), cbPlanModel);
                };
                btnProbeVis.Click += delegate
                {
                    ProbeIntoCombo(Convert.ToString(cbVisProto.SelectedItem), tbVisUrl.Text.Trim(), tbVisKey.Text.Trim(), cbVisModel);
                };

                dlg.Controls.Add(new Label { Left = 20, Top = 21, Width = 110, Text = "主模型协议:" });
                dlg.Controls.Add(cbPlanProto);
                dlg.Controls.Add(new Label { Left = 20, Top = 55, Width = 110, Text = "主接口 URL:" });
                dlg.Controls.Add(tbPlanUrl);
                dlg.Controls.Add(new Label { Left = 20, Top = 89, Width = 110, Text = "主模型 ID:" });
                dlg.Controls.Add(cbPlanModel);
                dlg.Controls.Add(btnProbePlan);
                dlg.Controls.Add(new Label { Left = 20, Top = 123, Width = 110, Text = "主接口密钥:" });
                dlg.Controls.Add(tbPlanKey);
                dlg.Controls.Add(chkPlanVis);

                dlg.Controls.Add(chkSep);
                dlg.Controls.Add(new Label { Left = 20, Top = 223, Width = 110, Text = "审图协议:" });
                dlg.Controls.Add(cbVisProto);
                dlg.Controls.Add(new Label { Left = 20, Top = 257, Width = 110, Text = "审图 URL:" });
                dlg.Controls.Add(tbVisUrl);
                dlg.Controls.Add(new Label { Left = 20, Top = 291, Width = 110, Text = "审图模型 ID:" });
                dlg.Controls.Add(cbVisModel);
                dlg.Controls.Add(btnProbeVis);
                dlg.Controls.Add(new Label { Left = 20, Top = 325, Width = 110, Text = "审图密钥:" });
                dlg.Controls.Add(tbVisKey);
                dlg.Controls.Add(chkVisVis);

                Label lblTip = new Label
                {
                    Left = 20,
                    Top = 386,
                    Width = 370,
                    Height = 42,
                    ForeColor = Color.FromArgb(148, 163, 184),
                    Text = "支持任意 OpenAI 兼容接口（如官方或第三方中转）、Gemini 原生或 Anthropic 接口，可自由输入最新模型名或点击「探测模型」自动填充。"
                };
                dlg.Controls.Add(lblTip);

                Button btnSave = CreateFlatButton("加密保存配置", Color.FromArgb(37, 99, 235), 130, 34);
                btnSave.Location = new Point(400, 396);
                btnSave.Click += delegate
                {
                    cur.Planner.Protocol = Convert.ToString(cbPlanProto.SelectedItem);
                    cur.Planner.BaseUrl = tbPlanUrl.Text.Trim();
                    cur.Planner.Model = cbPlanModel.Text.Trim();
                    cur.Planner.ApiKey = tbPlanKey.Text.Trim();
                    cur.Planner.SupportsVision = chkPlanVis.Checked;
                    cur.UseSeparateVisionModel = chkSep.Checked;
                    cur.VisionReviewer.Protocol = Convert.ToString(cbVisProto.SelectedItem);
                    cur.VisionReviewer.BaseUrl = tbVisUrl.Text.Trim();
                    cur.VisionReviewer.Model = cbVisModel.Text.Trim();
                    cur.VisionReviewer.ApiKey = tbVisKey.Text.Trim();
                    cur.VisionReviewer.SupportsVision = chkVisVis.Checked;
                    LlmGatewayClient.SaveActiveProfile(cur);
                    AppendLog("模型网关配置已通过系统 DPAPI 本地加密保存。");
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                };
                dlg.Controls.Add(btnSave);
                dlg.ShowDialog(this);
            }
        }

        private void ProbeIntoCombo(string proto, string url, string key, ComboBox target)
        {
            try
            {
                ModelEndpointConfig probeCfg = new ModelEndpointConfig { Protocol = proto, BaseUrl = url, ApiKey = key };
                List<string> found = LlmGatewayClient.ProbeAvailableModels(probeCfg);
                if (found.Count == 0)
                {
                    MessageBox.Show("连接成功，但接口未返回模型列表，请直接在输入框键入模型 ID。", "提示");
                    return;
                }
                string prev = target.Text;
                target.Items.Clear();
                for (int i = 0; i < found.Count; i++) target.Items.Add(found[i]);
                target.Text = !string.IsNullOrEmpty(prev) ? prev : found[0];
                target.DroppedDown = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "探测失败");
            }
        }

        private static Button CreateFlatButton(string text, Color bg, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(75, 85, 99);
            b.BackColor = bg;
            b.ForeColor = Color.White;
            b.Cursor = Cursors.Hand;
            return b;
        }
    }
}
