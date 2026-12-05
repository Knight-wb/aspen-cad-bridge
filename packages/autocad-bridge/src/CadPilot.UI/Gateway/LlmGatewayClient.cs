using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using CadPilot.Core.Audit;
using CadPilot.Core.Engine;
using CadPilot.Core.Models;
using CadPilot.UI.Runtime;

namespace CadPilot.UI.Gateway
{
    public class ModelEndpointConfig
    {
        public string Name { get; set; }
        public string Protocol { get; set; } // openai | gemini | anthropic
        public string BaseUrl { get; set; }
        public string ApiKey { get; set; }
        public string Model { get; set; }
        public bool SupportsVision { get; set; }

        public ModelEndpointConfig()
        {
            Name = "Default";
            Protocol = "openai";
            BaseUrl = "";
            ApiKey = "";
            Model = "";
            SupportsVision = false;
        }
    }

    public class DualModelProfile
    {
        public string ProfileName { get; set; }
        public ModelEndpointConfig Planner { get; set; }
        public ModelEndpointConfig VisionReviewer { get; set; }
        public bool UseSeparateVisionModel { get; set; }
        public int MaxReviewRounds { get; set; }

        public DualModelProfile()
        {
            ProfileName = "通用工程双模配置";
            Planner = new ModelEndpointConfig { Name = "主规划接口", Protocol = "openai", SupportsVision = false };
            VisionReviewer = new ModelEndpointConfig { Name = "视觉复核接口", Protocol = "openai", SupportsVision = true };
            UseSeparateVisionModel = false;
            MaxReviewRounds = 2;
        }
    }

    /// <summary>
    /// Multi-protocol LLM gateway & closed-loop CAD controller: Blueprint Planning -> Transaction Execution -> Deterministic Geometric Audit -> Optional Vision Review -> Surgical Fix.
    /// 不绑定特定厂商或版本号，API 密钥采用 Windows DPAPI 当前用户范围加密存储。
    /// </summary>
    public static class LlmGatewayClient
    {
        private static readonly Regex ThinkBlockRegex = new Regex(@"<think\b[^>]*>[\s\S]*?</think>", RegexOptions.IgnoreCase);

        private static string GetConfigFilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CADPilotStudio");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return Path.Combine(dir, "gateway_profiles.json");
        }

        public static DualModelProfile LoadActiveProfile()
        {
            DualModelProfile p = new DualModelProfile();
            string path = GetConfigFilePath();
            if (!File.Exists(path)) return p;

            try
            {
                Dictionary<string, object> d = SimpleJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                p.ProfileName = JsonAccessor.Str(d, "profileName", p.ProfileName);
                p.UseSeparateVisionModel = JsonAccessor.Bool(d, "useSeparateVisionModel", false);
                p.MaxReviewRounds = Math.Max(0, Math.Min(3, JsonAccessor.Int(d, "maxReviewRounds", 2)));
                p.Planner = ReadEndpoint(JsonAccessor.Obj(d, "planner"), p.Planner);
                p.VisionReviewer = ReadEndpoint(JsonAccessor.Obj(d, "visionReviewer"), p.VisionReviewer);
            }
            catch { }
            return p;
        }

        public static void SaveActiveProfile(DualModelProfile p)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["profileName"] = p.ProfileName ?? "Default";
            d["useSeparateVisionModel"] = p.UseSeparateVisionModel;
            d["maxReviewRounds"] = p.MaxReviewRounds;
            d["planner"] = WriteEndpoint(p.Planner);
            d["visionReviewer"] = WriteEndpoint(p.VisionReviewer);
            File.WriteAllText(GetConfigFilePath(), SimpleJson.Stringify(d, true), new UTF8Encoding(false));
        }

        private static ModelEndpointConfig ReadEndpoint(Dictionary<string, object> d, ModelEndpointConfig defCfg)
        {
            if (d == null) return defCfg;
            ModelEndpointConfig c = new ModelEndpointConfig();
            c.Name = JsonAccessor.Str(d, "name", defCfg.Name);
            c.Protocol = JsonAccessor.Str(d, "protocol", defCfg.Protocol);
            c.BaseUrl = JsonAccessor.Str(d, "baseUrl", defCfg.BaseUrl);
            c.Model = JsonAccessor.Str(d, "model", defCfg.Model);
            c.SupportsVision = JsonAccessor.Bool(d, "supportsVision", defCfg.SupportsVision);
            c.ApiKey = UnprotectSecret(JsonAccessor.Str(d, "encryptedKey", ""));
            return c;
        }

        private static Dictionary<string, object> WriteEndpoint(ModelEndpointConfig c)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = c.Name ?? "";
            d["protocol"] = c.Protocol ?? "openai";
            d["baseUrl"] = c.BaseUrl ?? "";
            d["model"] = c.Model ?? "";
            d["supportsVision"] = c.SupportsVision;
            d["encryptedKey"] = ProtectSecret(c.ApiKey ?? "");
            return d;
        }

        private static string ProtectSecret(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(plain);
                byte[] enc = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(enc);
            }
            catch
            {
                return "";
            }
        }

        private static string UnprotectSecret(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) return "";
            try
            {
                byte[] enc = Convert.FromBase64String(cipher);
                byte[] dec = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(dec);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 动态探测远端接口当前可用模型列表（支持 OpenAI /models 与 Gemini /models）。
        /// </summary>
        public static List<string> ProbeAvailableModels(ModelEndpointConfig cfg)
        {
            List<string> models = new List<string>();
            if (cfg == null || string.IsNullOrEmpty(cfg.BaseUrl) || string.IsNullOrEmpty(cfg.ApiKey))
                throw new InvalidOperationException("请先填写接口 URL 与 API Key 再探测模型列表。");

            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            string proto = (cfg.Protocol ?? "openai").ToLowerInvariant();
            string baseRoot = cfg.BaseUrl.TrimEnd('/');

            if (proto == "gemini")
            {
                string url = string.Format("{0}/models?key={1}", baseRoot, Uri.EscapeDataString(cfg.ApiKey));
                string raw = GetHttpJson(url, null);
                Dictionary<string, object> parsed = SimpleJson.ParseObject(raw);
                List<Dictionary<string, object>> arr = JsonAccessor.ObjArr(parsed, "models");
                for (int i = 0; i < arr.Count; i++)
                {
                    string name = JsonAccessor.Str(arr[i], "name", "");
                    if (name.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                        name = name.Substring(7);
                    if (!string.IsNullOrEmpty(name)) models.Add(name);
                }
                return models;
            }

            if (!baseRoot.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) && !baseRoot.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
                baseRoot += "/v1";
            string oaUrl = baseRoot + "/models";
            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["Authorization"] = "Bearer " + cfg.ApiKey;
            string oaRaw = GetHttpJson(oaUrl, headers);
            Dictionary<string, object> oaParsed = SimpleJson.ParseObject(oaRaw);
            List<Dictionary<string, object>> data = JsonAccessor.ObjArr(oaParsed, "data");
            for (int i = 0; i < data.Count; i++)
            {
                string id = JsonAccessor.Str(data[i], "id", "");
                if (!string.IsNullOrEmpty(id)) models.Add(id);
            }
            return models;
        }

        /// <summary>
        /// Execute closed-loop workflow: Spec/Image -> Blueprint -> Main-thread CAD -> Geometric Audit -> Optional Vision Review -> Surgical Fix.
        /// </summary>
        public static string ExecuteClosedLoopWorkflow(
            DualModelProfile profile,
            string userInstruction,
            string attachedDocPath,
            string referenceImagePath,
            bool enableAuditLoop,
            Action<string> onProgress)
        {
            if (profile == null || profile.Planner == null ||
                string.IsNullOrEmpty(profile.Planner.BaseUrl) ||
                string.IsNullOrEmpty(profile.Planner.Model) ||
                string.IsNullOrEmpty(profile.Planner.ApiKey))
            {
                throw new InvalidOperationException("请先在「模型配置」填写主接口 URL、模型名称与 API Key（或使用外部客户端通过 MCP / 命令行桥调用）。");
            }

            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;

            if (onProgress != null) onProgress("正在提取当前图纸分层场景摘要与鼠标选集...");
            Dictionary<string, object> sceneSnap = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
            {
                List<string> sel = LocalBridgeServer.GetImpliedSelectionHandles(doc);
                return SceneGraphExtractor.ExtractOverview(doc.Database, sel);
            }, false);

            StringBuilder contextBuilder = new StringBuilder();
            contextBuilder.AppendLine("【当前图纸状态摘要】");
            contextBuilder.AppendLine(SimpleJson.Stringify(sceneSnap, false));

            if (!string.IsNullOrEmpty(attachedDocPath) && File.Exists(attachedDocPath))
            {
                if (onProgress != null) onProgress("正在解析工程设计文档参数: " + Path.GetFileName(attachedDocPath));
                string docContent = SpecDocumentReader.ExtractSpecificationText(attachedDocPath, 14000);
                contextBuilder.AppendLine("\n【上游设计计算书/参数表摘录】");
                contextBuilder.AppendLine(docContent);
            }

            contextBuilder.AppendLine("\n【用户制图需求】");
            contextBuilder.AppendLine(userInstruction);

            string refImg = (profile.Planner.SupportsVision && !string.IsNullOrEmpty(referenceImagePath) && File.Exists(referenceImagePath))
                ? referenceImagePath
                : null;
            if (!profile.Planner.SupportsVision && !string.IsNullOrEmpty(referenceImagePath) && File.Exists(referenceImagePath))
            {
                if (onProgress != null) onProgress("当前主模型未启用图像输入，已自动转为纯文本与计算参数规划模式。");
            }

            if (onProgress != null) onProgress("正在请求主规划模型生成工程蓝图 (" + profile.Planner.Model + ")...");
            string plannerReply = CallModel(profile.Planner, BuildPlannerSystemPrompt(), contextBuilder.ToString(), refImg);

            Dictionary<string, object> actionJson = ExtractFirstJsonObject(plannerReply);
            if (actionJson == null || actionJson.Count == 0)
                throw new InvalidOperationException("模型返回内容未包含有效蓝图 JSON，原始响应片段: " + Truncate(plannerReply, 280));

            string actionMode = JsonAccessor.Str(actionJson, "mode", "blueprint").ToLowerInvariant();
            string tempRenderDir = Path.Combine(Path.GetTempPath(), "CadPilotPreviews");
            if (!Directory.Exists(tempRenderDir)) Directory.CreateDirectory(tempRenderDir);

            string summaryLog = ApplyModelActionToCad(actionMode, actionJson, onProgress);

            int maxRounds = enableAuditLoop ? Math.Max(1, profile.MaxReviewRounds) : 0;
            ModelEndpointConfig reviewerCfg = (profile.UseSeparateVisionModel && !string.IsNullOrEmpty(profile.VisionReviewer.ApiKey) && !string.IsNullOrEmpty(profile.VisionReviewer.Model))
                ? profile.VisionReviewer
                : profile.Planner;
            bool reviewerHasVision = reviewerCfg.SupportsVision;

            for (int round = 1; round <= maxRounds; round++)
            {
                string previewPng = Path.Combine(tempRenderDir, string.Format("audit_round_{0}.png", round));
                if (onProgress != null) onProgress(string.Format("第 {0}/{1} 轮闭环复核：正在执行几何与国赛规范审计...", round, maxRounds));

                Dictionary<string, object> auditRes = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    Dictionary<string, object> ar = DrawingAuditor.AuditDatabase(doc.Database, 1.0, true);
                    if (reviewerHasVision)
                        ar["render"] = DrawingRenderer.RenderToPng(doc.Database, previewPng, 2200, 1556, true, null);
                    return ar;
                }, true);

                // 若几何完全零错误零警告且未配置独立视觉复核，可直接通过减少不必要开销
                bool cleanGeometry = JsonAccessor.Bool(auditRes, "clean", false);
                if (cleanGeometry && !reviewerHasVision)
                {
                    summaryLog += "\n确定性几何与规范审计一次性通过（0 错误，0 警告）。";
                    break;
                }

                string reviewPrompt = (reviewerHasVision
                    ? "请结合附带的白底带坐标标尺工程图与以下确定性几何审计报告，检查是否存在布局重叠、断线、越界或漏标问题。"
                    : "Structured geometric audit closed-loop mode (no image attached). Apply handle-level surgical fixes strictly for the following geometric audit issues.") +
                    "若已全部合格，请仅输出 {\"approved\": true, \"comment\": \"...\"}；" +
                    "若需局部修正，请输出 {\"approved\": false, \"mode\": \"surgical\", \"operations\": [...]}。\n审计报告：" +
                    SimpleJson.Stringify(auditRes, false);

                if (onProgress != null) onProgress(string.Format("第 {0}/{1} 轮闭环复核：正在请求审图模型核验 ({2})...", round, maxRounds, reviewerCfg.Model));
                string reviewReply = CallModel(reviewerCfg, BuildReviewerSystemPrompt(), reviewPrompt, reviewerHasVision ? previewPng : null);
                Dictionary<string, object> reviewObj = ExtractFirstJsonObject(reviewReply);
                if (reviewObj == null || JsonAccessor.Bool(reviewObj, "approved", true))
                {
                    string comment = reviewObj != null ? JsonAccessor.Str(reviewObj, "comment", "图纸布局与国标几何校验通过。") : "图纸复核完成。";
                    summaryLog += "\n审图复核通过: " + comment;
                    break;
                }

                string fixMode = JsonAccessor.Str(reviewObj, "mode", "surgical").ToLowerInvariant();
                summaryLog += "\n第 " + round + " 轮修正: " + ApplyModelActionToCad(fixMode, reviewObj, onProgress);
            }

            return summaryLog;
        }

        private static string ApplyModelActionToCad(string mode, Dictionary<string, object> payload, Action<string> onProgress)
        {
            if (mode == "surgical" || payload.ContainsKey("operations"))
            {
                if (onProgress != null) onProgress("正在主线程原子事务中执行句柄级微操修改...");
                Dictionary<string, object> sr = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    return SurgicalEditor.ApplyOperations(doc.Database, payload);
                }, true);
                return string.Format("局部微操完成（修改 {0} 项，新增 {1} 项，删除 {2} 项）。",
                    JsonAccessor.Int(sr, "modifiedCount", 0),
                    JsonAccessor.Int(sr, "createdCount", 0),
                    JsonAccessor.Int(sr, "deletedCount", 0));
            }
            else
            {
                if (onProgress != null) onProgress("正在主线程原子事务中渲染声明式工程蓝图...");
                Dictionary<string, object> bpNode = JsonAccessor.Obj(payload, "blueprint") ?? payload;
                ExecutionSummary exec = MainThreadDispatcher.InvokeOnMainThread(delegate(Document doc)
                {
                    BlueprintDocument bpDoc = BlueprintDocument.FromJson(bpNode);
                    return BlueprintExecutor.Execute(doc.Database, bpDoc);
                }, true);
                return string.Format("成图完成：共构建 {0} 个国标图元，自动避让修复 {1} 处文本碰撞，残留审计条目 {2} 条。",
                    exec.CreatedEntityCount, exec.AutoFixedCollisions, exec.AuditIssues.Count);
            }
        }

        public static string CallModel(ModelEndpointConfig cfg, string systemPrompt, string userText, string imagePath)
        {
            string effectiveImg = (cfg.SupportsVision && !string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
                ? imagePath
                : null;
            string proto = (cfg.Protocol ?? "openai").ToLowerInvariant();
            if (proto == "gemini")
                return CallGeminiNative(cfg, systemPrompt, userText, effectiveImg);
            if (proto == "anthropic")
                return CallAnthropicNative(cfg, systemPrompt, userText, effectiveImg);
            return CallOpenAiCompatible(cfg, systemPrompt, userText, effectiveImg);
        }

        private static string CallOpenAiCompatible(ModelEndpointConfig cfg, string sysPrompt, string userText, string imagePath)
        {
            string url = (cfg.BaseUrl ?? "").TrimEnd('/');
            if (!url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                if (!url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) && !url.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
                    url += "/v1";
                url += "/chat/completions";
            }

            List<object> messages = new List<object>();
            messages.Add(new Dictionary<string, object> { { "role", "system" }, { "content", sysPrompt } });

            Dictionary<string, object> usrMsg = new Dictionary<string, object>();
            usrMsg["role"] = "user";
            if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
            {
                string b64 = Convert.ToBase64String(File.ReadAllBytes(imagePath));
                string mime = imagePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
                List<object> parts = new List<object>();
                parts.Add(new Dictionary<string, object> { { "type", "text" }, { "text", userText } });
                parts.Add(new Dictionary<string, object>
                {
                    { "type", "image_url" },
                    { "image_url", new Dictionary<string, object> { { "url", "data:" + mime + ";base64," + b64 } } }
                });
                usrMsg["content"] = parts;
            }
            else
            {
                usrMsg["content"] = userText;
            }
            messages.Add(usrMsg);

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = cfg.Model;
            body["messages"] = messages;
            body["temperature"] = 0.15;

            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["Authorization"] = "Bearer " + cfg.ApiKey;

            string rawResp;
            try
            {
                rawResp = PostJsonHttp(url, SimpleJson.Stringify(body, false), headers);
            }
            catch (InvalidOperationException ex)
            {
                // 部分推理模型端点不接受自定义 temperature，自动退回无 temperature 重试一次
                if (ex.Message.IndexOf("temperature", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    body.Remove("temperature");
                    rawResp = PostJsonHttp(url, SimpleJson.Stringify(body, false), headers);
                }
                else
                {
                    throw;
                }
            }

            Dictionary<string, object> parsed = SimpleJson.ParseObject(rawResp);
            List<Dictionary<string, object>> choices = JsonAccessor.ObjArr(parsed, "choices");
            if (choices.Count > 0)
            {
                Dictionary<string, object> msg = JsonAccessor.Obj(choices[0], "message");
                string content = JsonAccessor.Str(msg, "content", "");
                if (string.IsNullOrEmpty(content))
                    content = JsonAccessor.Str(msg, "reasoning_content", "");
                return CleanModelText(content);
            }
            throw new InvalidOperationException("接口响应异常: " + Truncate(rawResp, 300));
        }

        private static string CallGeminiNative(ModelEndpointConfig cfg, string sysPrompt, string userText, string imagePath)
        {
            string baseRoot = string.IsNullOrEmpty(cfg.BaseUrl) ? "https://generativelanguage.googleapis.com/v1beta" : cfg.BaseUrl.TrimEnd('/');
            string url = string.Format("{0}/models/{1}:generateContent?key={2}", baseRoot, cfg.Model, Uri.EscapeDataString(cfg.ApiKey));

            List<object> parts = new List<object>();
            parts.Add(new Dictionary<string, object> { { "text", userText } });
            if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
            {
                string b64 = Convert.ToBase64String(File.ReadAllBytes(imagePath));
                string mime = imagePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
                parts.Add(new Dictionary<string, object>
                {
                    { "inline_data", new Dictionary<string, object> { { "mime_type", mime }, { "data", b64 } } }
                });
            }

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["systemInstruction"] = new Dictionary<string, object>
            {
                { "parts", new List<object> { new Dictionary<string, object> { { "text", sysPrompt } } } }
            };
            body["contents"] = new List<object>
            {
                new Dictionary<string, object> { { "role", "user" }, { "parts", parts } }
            };

            string rawResp = PostJsonHttp(url, SimpleJson.Stringify(body, false), null);
            Dictionary<string, object> parsed = SimpleJson.ParseObject(rawResp);
            List<Dictionary<string, object>> cands = JsonAccessor.ObjArr(parsed, "candidates");
            if (cands.Count > 0)
            {
                Dictionary<string, object> content = JsonAccessor.Obj(cands[0], "content");
                List<Dictionary<string, object>> outParts = JsonAccessor.ObjArr(content, "parts");
                StringBuilder outText = new StringBuilder();
                for (int i = 0; i < outParts.Count; i++)
                {
                    string t = JsonAccessor.Str(outParts[i], "text", "");
                    if (!string.IsNullOrEmpty(t)) outText.AppendLine(t);
                }
                if (outText.Length > 0)
                    return CleanModelText(outText.ToString());
            }
            throw new InvalidOperationException("原生接口响应异常: " + Truncate(rawResp, 300));
        }

        private static string CallAnthropicNative(ModelEndpointConfig cfg, string sysPrompt, string userText, string imagePath)
        {
            string baseRoot = string.IsNullOrEmpty(cfg.BaseUrl) ? "https://api.anthropic.com/v1" : cfg.BaseUrl.TrimEnd('/');
            string url = baseRoot.EndsWith("/messages", StringComparison.OrdinalIgnoreCase) ? baseRoot : (baseRoot + "/messages");

            List<object> contentBlocks = new List<object>();
            if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
            {
                string b64 = Convert.ToBase64String(File.ReadAllBytes(imagePath));
                string mime = imagePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
                contentBlocks.Add(new Dictionary<string, object>
                {
                    { "type", "image" },
                    { "source", new Dictionary<string, object> { { "type", "base64" }, { "media_type", mime }, { "data", b64 } } }
                });
            }
            contentBlocks.Add(new Dictionary<string, object> { { "type", "text" }, { "text", userText } });

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = cfg.Model;
            body["max_tokens"] = 8192;
            body["system"] = sysPrompt;
            body["messages"] = new List<object>
            {
                new Dictionary<string, object> { { "role", "user" }, { "content", contentBlocks } }
            };

            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["x-api-key"] = cfg.ApiKey;
            headers["anthropic-version"] = "2023-06-01";

            string rawResp = PostJsonHttp(url, SimpleJson.Stringify(body, false), headers);
            Dictionary<string, object> parsed = SimpleJson.ParseObject(rawResp);
            List<Dictionary<string, object>> blocks = JsonAccessor.ObjArr(parsed, "content");
            for (int i = 0; i < blocks.Count; i++)
            {
                if (JsonAccessor.Str(blocks[i], "type", "") == "text")
                    return CleanModelText(JsonAccessor.Str(blocks[i], "text", ""));
            }
            throw new InvalidOperationException("接口响应异常: " + Truncate(rawResp, 300));
        }

        private static string GetHttpJson(string url, Dictionary<string, string> headers)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 15000;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> kv in headers)
                    req.Headers[kv.Key] = kv.Value;
            }
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        throw new InvalidOperationException("探测模型列表失败: " + sr.ReadToEnd());
                }
                throw;
            }
        }

        private static string PostJsonHttp(string url, string jsonPayload, Dictionary<string, string> headers)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = 180000;
            req.ReadWriteTimeout = 180000;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> kv in headers)
                    req.Headers[kv.Key] = kv.Value;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(jsonPayload);
            req.ContentLength = bytes.Length;
            using (Stream reqStream = req.GetRequestStream())
            {
                reqStream.Write(bytes, 0, bytes.Length);
            }

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        throw new InvalidOperationException("HTTP 请求错误: " + sr.ReadToEnd());
                }
                throw;
            }
        }

        private static string CleanModelText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string stripped = ThinkBlockRegex.Replace(text, "");
            int closeTag = stripped.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (closeTag >= 0) stripped = stripped.Substring(closeTag + 8);
            return stripped.Trim();
        }

        private static Dictionary<string, object> ExtractFirstJsonObject(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string cleaned = CleanModelText(text);

            int start = cleaned.IndexOf('{');
            while (start >= 0)
            {
                int depth = 0;
                bool inStr = false;
                bool esc = false;
                for (int i = start; i < cleaned.Length; i++)
                {
                    char c = cleaned[i];
                    if (inStr)
                    {
                        if (esc) esc = false;
                        else if (c == '\\') esc = true;
                        else if (c == '"') inStr = false;
                        continue;
                    }
                    if (c == '"') { inStr = true; continue; }
                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            string candidate = cleaned.Substring(start, i - start + 1);
                            try
                            {
                                Dictionary<string, object> obj = SimpleJson.ParseObject(candidate);
                                if (obj != null && obj.Count > 0) return obj;
                            }
                            catch { }
                            break;
                        }
                    }
                }
                start = cleaned.IndexOf('{', start + 1);
            }
            return null;
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? "";
            return s.Substring(0, maxLen) + "...";
        }

        private static string BuildPlannerSystemPrompt()
        {
            return "You are a senior mechanical, chemical process, and architectural CAD engineer. Output strictly one valid JSON object.\n" +
                   "1. New or full drawing: {\"mode\":\"blueprint\", \"sheet\":{\"format\":\"A1|A2|A3\",\"orientation\":\"landscape\",\"scale\":1.0,\"domainStyle\":\"mechanical|chemical|architectural\",\"dwgVersion\":\"2004|current\",\"clearModelSpace\":true,\"autoAuditAndFix\":true}, \"titleBlock\":{\"organization\":\"...\",\"projectName\":\"...\",\"drawingTitle\":\"...\",\"drawingNumber\":\"...\",\"drawnBy\":\"...\",\"checkedBy\":\"...\"}, \"bom\":[...], \"nozzleSchedule\":[...], \"technicalNotes\":[...], \"components\":[...], \"entities\":[...], \"routes\":[...], \"annotations\":[...]}\n" +
                   "Available component types: mech_stepped_shaft, mech_spur_gear, mech_flange, mech_surface_roughness, mech_gdt_frame, chem_distillation_column, chem_heat_exchanger, chem_vessel, chem_pump, chem_valve, chem_instrument_bubble, chem_mixer_tee, chem_decanter, chem_agitated_reactor, arch_axis_grid, arch_wall_system, arch_staircase, arch_room_tag, math_curve.\n" +
                   "2. Surgical edit on existing drawing: {\"mode\":\"surgical\", \"operations\":[{\"action\":\"move|copy|rotate|scale|mirror|array_rect|array_polar|offset|modify_properties|modify_text|delete\", \"handles\":[...], ...}]}.";
        }

        private static string BuildReviewerSystemPrompt()
        {
            return "You are a principal CAD quality reviewer. Inspect the geometric audit report (and optional preview image) and output strictly one JSON object: if acceptable output {\"approved\":true,\"comment\":\"...\"}; if collisions, overlaps, or out-of-frame issues exist output {\"approved\":false,\"mode\":\"surgical\",\"operations\":[...]}.";
        }
    }
}
