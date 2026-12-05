using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using CadPilot.Core.Models;
using CadPilot.Standalone.Canvas;

namespace CadPilot.Standalone.Builders
{
    /// <summary>
    /// 独立矢量制图全功能编译引擎：与进程内 ObjectARX 内核共享完全一致的 JSON 蓝图规范、国标图框表头、三大专业参数化包与微操协议。
    /// </summary>
    public static class StandaloneEngine
    {
        private static readonly string[] ValidAxisLetters = new string[]
        {
            "A", "B", "C", "D", "E", "F", "G", "H", "J", "K", "L", "M", "N", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y"
        };

        public static ExecutionSummary ExecuteBlueprint(CadCanvas canvas, BlueprintDocument doc)
        {
            ExecutionSummary summary = new ExecutionSummary();
            double scale = Math.Max(0.01, doc.Sheet.Scale);
            canvas.LtScale = Math.Max(0.5, scale * 0.8);
            canvas.ApplyDomainLineweights(doc.Sheet.DomainStyle);

            if (doc.Sheet.ClearModelSpace)
            {
                canvas.Entities.Clear();
                canvas.ProtectedZones.Clear();
                canvas.Obstacles.Clear();
            }

            int startCount = canvas.Entities.Count;
            List<Box2> obstacles = canvas.Obstacles;
            CanvasPrimitiveSink compSink = new CanvasPrimitiveSink(canvas, scale, doc.Sheet.DomainStyle, summary.NamedAnchors, obstacles);

            // 1. 构建国标图框、标题栏、明细栏、管口表与技术要求
            if (doc.Sheet.IncludeFrame && doc.Sheet.Format != "NONE")
            {
                BuildStandardSheet(canvas, doc);
                canvas.InnerFrameBounds = doc.Sheet.GetInnerFrameBounds();
            }

            // 2. 构建三大专业参数化构件与数学采样曲线
            for (int i = 0; i < doc.Components.Count; i++)
            {
                Dictionary<string, object> comp = doc.Components[i];
                string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
                if (type.StartsWith("mech_"))
                    BuildMechComponent(canvas, comp, scale, summary.NamedAnchors, obstacles);
                else if (type.StartsWith("chem_"))
                    BuildChemComponent(canvas, comp, scale, summary.NamedAnchors, obstacles);
                else if (type.StartsWith("arch_"))
                    BuildArchComponent(canvas, comp, scale, summary.NamedAnchors);
                else if (type == "math_curve")
                    BuildMathCurve(canvas, comp, scale);
            }

            // 3. 构建通用几何图元与块引用
            for (int i = 0; i < doc.Entities.Count; i++)
                BuildPrimitive(canvas, doc.Entities[i], scale, summary.NamedAnchors);

            // 4. 构建智能正交管线与电信号回路（含交叉半圆跳线弧）
            BuildSmartRoutes(canvas, doc.Routes, scale, summary.NamedAnchors, obstacles);

            // 5. 构建工程尺寸公差、粗糙度与形位公差标注
            for (int i = 0; i < doc.Annotations.Count; i++)
                BuildAnnotation(canvas, doc.Annotations[i], scale, doc.Sheet.DomainStyle, summary.NamedAnchors);

            // 6. 执行确定性几何碰撞检测与8向排斥避让微调
            if (doc.Sheet.AutoAuditAndFix)
            {
                int fixedCount;
                summary.AuditIssues = StandaloneAuditAndRender.AuditCanvas(canvas, scale, true, out fixedCount);
                summary.AutoFixedCollisions = fixedCount;
            }

            for (int i = startCount; i < canvas.Entities.Count; i++)
                summary.CreatedHandles.Add(canvas.Entities[i].Handle);

            summary.CreatedEntityCount = canvas.Entities.Count - startCount;
            summary.Success = true;
            summary.Message = string.Format("Compiled blueprint: {0} entities generated, {1} collisions refined.",
                summary.CreatedEntityCount, summary.AutoFixedCollisions);
            return summary;
        }

        private static void BuildStandardSheet(CadCanvas cv, BlueprintDocument doc)
        {
            SheetSetup sheet = doc.Sheet;
            double s = sheet.Scale;
            Box2 outer = sheet.GetOuterBounds();
            Box2 inner = sheet.GetInnerFrameBounds();

            cv.AddRect(outer.MinX, outer.MinY, outer.MaxX, outer.MaxY, "细实线", 0.0, true);
            cv.AddRect(inner.MinX, inner.MinY, inner.MaxX, inner.MaxY, "图框标题栏", 0.5 * s, true);

            double midX = (inner.MinX + inner.MaxX) * 0.5;
            double midY = (inner.MinY + inner.MaxY) * 0.5;
            cv.AddLine(midX, outer.MinY, midX, inner.MinY + 4.0 * s, "图框标题栏", true);
            cv.AddLine(midX, outer.MaxY, midX, inner.MaxY - 4.0 * s, "图框标题栏", true);
            cv.AddLine(outer.MinX + 15.0 * s, midY, inner.MinX + 4.0 * s, midY, "图框标题栏", true);
            cv.AddLine(outer.MaxX, midY, inner.MaxX - 4.0 * s, midY, "图框标题栏", true);

            double currentRightTopY = inner.MinY;
            if (sheet.IncludeTitleBlock)
            {
                double tbW = Math.Min(180.0 * s, inner.Width * 0.58);
                double tbH = 56.0 * s;
                double x0 = inner.MaxX - tbW;
                double y0 = inner.MinY;
                currentRightTopY = y0 + tbH;

                cv.AddRect(x0, y0, inner.MaxX, y0 + tbH, "图框标题栏", 0.4 * s, true);
                double splitX = x0 + tbW * 0.42;
                cv.AddLine(splitX, y0, splitX, y0 + tbH, "细实线", true);

                double rowH = tbH / 8.0;
                for (int r = 1; r < 8; r++)
                    cv.AddLine(x0, y0 + r * rowH, splitX, y0 + r * rowH, "细实线", true);

                double col1 = x0 + (splitX - x0) * 0.28;
                double col2 = x0 + (splitX - x0) * 0.66;
                cv.AddLine(col1, y0, col1, y0 + 5.0 * rowH, "细实线", true);
                cv.AddLine(col2, y0, col2, y0 + 5.0 * rowH, "细实线", true);

                string[] roles = new string[] { "批准", "审核", "工艺", "校对", "设计" };
                string[] vals = new string[] { doc.TitleBlock.ApprovedBy, doc.TitleBlock.CheckedBy, "", doc.TitleBlock.CheckedBy, doc.TitleBlock.DrawnBy };
                for (int i = 0; i < 5; i++)
                {
                    double ry = y0 + (i + 0.5) * rowH;
                    cv.AddText(roles[i], (x0 + col1) * 0.5, ry, 2.4 * s, "文字说明", "center", 0, true);
                    if (!string.IsNullOrEmpty(vals[i]))
                        cv.AddText(vals[i], (col1 + col2) * 0.5, ry, 2.4 * s, "文字说明", "center", 0, true);
                    if (!string.IsNullOrEmpty(doc.TitleBlock.DateText) && (i == 4 || i == 1))
                        cv.AddText(doc.TitleBlock.DateText, (col2 + splitX) * 0.5, ry, 2.1 * s, "文字说明", "center", 0, true);
                }
                cv.AddText("标记", x0 + (splitX - x0) * 0.14, y0 + 5.5 * rowH, 2.2 * s, "文字说明", "center", 0, true);
                cv.AddText("处数", x0 + (splitX - x0) * 0.38, y0 + 5.5 * rowH, 2.2 * s, "文字说明", "center", 0, true);
                cv.AddText("更改文件号", x0 + (splitX - x0) * 0.68, y0 + 5.5 * rowH, 2.2 * s, "文字说明", "center", 0, true);

                double ry1 = y0 + 14.0 * s;
                double ry2 = y0 + 32.0 * s;
                double ry3 = y0 + 46.0 * s;
                cv.AddLine(splitX, ry1, inner.MaxX, ry1, "细实线", true);
                cv.AddLine(splitX, ry2, inner.MaxX, ry2, "细实线", true);
                cv.AddLine(splitX, ry3, inner.MaxX, ry3, "细实线", true);

                double rightW = inner.MaxX - splitX;
                double matSplitX = splitX + rightW * 0.48;
                cv.AddLine(matSplitX, ry2, matSplitX, ry3, "细实线", true);
                cv.AddLine(matSplitX, ry2 + 7.0 * s, inner.MaxX, ry2 + 7.0 * s, "细实线", true);

                double sub1 = matSplitX + (inner.MaxX - matSplitX) / 3.0;
                double sub2 = matSplitX + 2.0 * (inner.MaxX - matSplitX) / 3.0;
                cv.AddLine(sub1, ry2, sub1, ry3, "细实线", true);
                cv.AddLine(sub2, ry2, sub2, ry3, "细实线", true);

                string orgHeader = !string.IsNullOrEmpty(doc.TitleBlock.Organization)
                    ? doc.TitleBlock.Organization
                    : (!string.IsNullOrEmpty(doc.TitleBlock.ProjectName) ? doc.TitleBlock.ProjectName : "工程制图");
                cv.AddText(orgHeader, (splitX + inner.MaxX) * 0.5, (ry3 + y0 + tbH) * 0.5, 3.4 * s, "文字说明", "center", 0, true);
                cv.AddText(!string.IsNullOrEmpty(doc.TitleBlock.Material) ? doc.TitleBlock.Material : "材料标记",
                    (splitX + matSplitX) * 0.5, (ry2 + ry3) * 0.5, 2.8 * s, "文字说明", "center", 0, true);

                cv.AddText("阶段", (matSplitX + sub1) * 0.5, ry2 + 10.5 * s, 2.1 * s, "文字说明", "center", 0, true);
                cv.AddText("重量", (sub1 + sub2) * 0.5, ry2 + 10.5 * s, 2.1 * s, "文字说明", "center", 0, true);
                cv.AddText("比例", (sub2 + inner.MaxX) * 0.5, ry2 + 10.5 * s, 2.1 * s, "文字说明", "center", 0, true);
                cv.AddText(doc.TitleBlock.StageMark, (matSplitX + sub1) * 0.5, ry2 + 3.5 * s, 2.4 * s, "文字说明", "center", 0, true);
                cv.AddText(doc.TitleBlock.Weight, (sub1 + sub2) * 0.5, ry2 + 3.5 * s, 2.4 * s, "文字说明", "center", 0, true);
                cv.AddText(doc.TitleBlock.ScaleText, (sub2 + inner.MaxX) * 0.5, ry2 + 3.5 * s, 2.4 * s, "文字说明", "center", 0, true);

                if (!string.IsNullOrEmpty(doc.TitleBlock.SubTitle))
                {
                    cv.AddText(doc.TitleBlock.DrawingTitle, (splitX + inner.MaxX) * 0.5, ry1 + 11.8 * s, 4.0 * s, "文字说明", "center", 0, true);
                    cv.AddText(doc.TitleBlock.SubTitle, (splitX + inner.MaxX) * 0.5, ry1 + 4.6 * s, 2.6 * s, "文字说明", "center", 0, true);
                }
                else
                {
                    cv.AddText(doc.TitleBlock.DrawingTitle, (splitX + inner.MaxX) * 0.5, (ry1 + ry2) * 0.5, 4.4 * s, "文字说明", "center", 0, true);
                }

                double sheetSplitX = splitX + rightW * 0.68;
                cv.AddLine(sheetSplitX, y0, sheetSplitX, ry1, "细实线", true);
                cv.AddText(doc.TitleBlock.DrawingNumber, (splitX + sheetSplitX) * 0.5, (y0 + ry1) * 0.5, 3.2 * s, "文字说明", "center", 0, true);
                cv.AddText(doc.TitleBlock.SheetInfo, (sheetSplitX + inner.MaxX) * 0.5, (y0 + ry1) * 0.5, 2.3 * s, "文字说明", "center", 0, true);
            }

            // 明细栏（自下而上生长）
            if (doc.BomItems != null && doc.BomItems.Count > 0)
            {
                double tbW = Math.Min(180.0 * s, inner.Width * 0.58);
                double x0 = inner.MaxX - tbW;
                double rowH = 7.0 * s;
                double headerH = 8.0 * s;
                double[] ratios = new double[] { 0.08, 0.21, 0.30, 0.08, 0.18, 0.15 };
                string[] headers = new string[] { "序号", "代号", "名称", "数量", "材料", "备注" };

                double baseY = currentRightTopY;
                double totalH = headerH + doc.BomItems.Count * rowH;
                cv.AddRect(x0, baseY, inner.MaxX, baseY + totalH, "图框标题栏", 0.3 * s, true);
                cv.AddLine(x0, baseY + headerH, inner.MaxX, baseY + headerH, "细实线", true);

                double cx = x0;
                double[] centers = new double[ratios.Length];
                for (int c = 0; c < ratios.Length; c++)
                {
                    double cw = tbW * ratios[c];
                    centers[c] = cx + cw * 0.5;
                    if (c > 0) cv.AddLine(cx, baseY, cx, baseY + totalH, "细实线", true);
                    cv.AddText(headers[c], centers[c], baseY + headerH * 0.5, 2.4 * s, "文字说明", "center", 0, true);
                    cx += cw;
                }

                for (int r = 0; r < doc.BomItems.Count; r++)
                {
                    double ry = baseY + headerH + r * rowH;
                    if (r > 0) cv.AddLine(x0, ry, inner.MaxX, ry, "细实线", true);
                    BomRow b = doc.BomItems[r];
                    string[] vals = new string[] { b.Index, b.Code, b.Name, b.Quantity, b.Material, b.Remark };
                    for (int c = 0; c < vals.Length; c++)
                    {
                        if (!string.IsNullOrEmpty(vals[c]))
                            cv.AddText(vals[c], centers[c], ry + rowH * 0.5, 2.1 * s, "文字说明", "center", 0, true);
                    }
                }
            }

            // 管口表（右上角自上而下）
            if (doc.NozzleSchedule != null && doc.NozzleSchedule.Count > 0)
            {
                double tblW = Math.Min(165.0 * s, inner.Width * 0.48);
                double x0 = inner.MaxX - tblW;
                double topY = inner.MaxY;
                double titleH = 8.0 * s;
                double headerH = 7.5 * s;
                double rowH = 6.8 * s;
                double totalH = titleH + headerH + doc.NozzleSchedule.Count * rowH;

                cv.AddRect(x0, topY - totalH, inner.MaxX, topY, "图框标题栏", 0.3 * s, true);
                cv.AddLine(x0, topY - titleH, inner.MaxX, topY - titleH, "细实线", true);
                cv.AddLine(x0, topY - titleH - headerH, inner.MaxX, topY - titleH - headerH, "细实线", true);
                cv.AddText("管 口 表", x0 + tblW * 0.5, topY - titleH * 0.5, 3.1 * s, "文字说明", "center", 0, true);

                double[] ratios = new double[] { 0.12, 0.15, 0.15, 0.20, 0.38 };
                string[] headers = new string[] { "符号", "公称尺寸", "公称压力", "连接面", "用途及名称" };
                double cx = x0;
                double[] centers = new double[ratios.Length];
                for (int c = 0; c < ratios.Length; c++)
                {
                    double cw = tblW * ratios[c];
                    centers[c] = cx + cw * 0.5;
                    if (c > 0) cv.AddLine(cx, topY - totalH, cx, topY - titleH, "细实线", true);
                    cv.AddText(headers[c], centers[c], topY - titleH - headerH * 0.5, 2.2 * s, "文字说明", "center", 0, true);
                    cx += cw;
                }

                for (int r = 0; r < doc.NozzleSchedule.Count; r++)
                {
                    double ryTop = topY - titleH - headerH - r * rowH;
                    if (r > 0) cv.AddLine(x0, ryTop, inner.MaxX, ryTop, "细实线", true);
                    NozzleRow nz = doc.NozzleSchedule[r];
                    string[] vals = new string[] { nz.Symbol, nz.SizeDN, nz.PressurePN, nz.FlangeStd, nz.Service };
                    for (int c = 0; c < vals.Length; c++)
                    {
                        if (!string.IsNullOrEmpty(vals[c]))
                            cv.AddText(vals[c], centers[c], ryTop - rowH * 0.5, 2.1 * s, "文字说明", "center", 0, true);
                    }
                }
            }

            // 技术要求（置于标题栏左侧安全区）
            if (doc.TechnicalNotes != null && doc.TechnicalNotes.Count > 0)
            {
                double tbW = sheet.IncludeTitleBlock ? Math.Min(180.0 * s, inner.Width * 0.58) : 0.0;
                double noteX = Math.Max(inner.MinX + 10.0 * s, inner.MaxX - tbW - 195.0 * s);
                if (sheet.Format == "A3")
                    noteX = inner.MinX + 10.0 * s;

                double lineStep = 5.4 * s;
                double startY = inner.MinY + (doc.TechnicalNotes.Count + 1.4) * lineStep + 4.0 * s;
                if (sheet.NotesOrigin.HasValue)
                {
                    noteX = sheet.NotesOrigin.Value.X;
                    startY = sheet.NotesOrigin.Value.Y;
                }
                else if (sheet.Format == "A3")
                {
                    double usedRightH = 56.0 * s + (doc.BomItems != null && doc.BomItems.Count > 0 ? (8.0 + doc.BomItems.Count * 7.0) * s : 0.0);
                    noteX = inner.MaxX - tbW + 4.0 * s;
                    startY = inner.MinY + usedRightH + (doc.TechnicalNotes.Count + 1.5) * lineStep + 5.0 * s;
                }

                cv.AddText("技术要求", noteX, startY, 3.5 * s, "文字说明", "left", 0, true);
                for (int i = 0; i < doc.TechnicalNotes.Count; i++)
                {
                    string raw = doc.TechnicalNotes[i];
                    string line = (raw.StartsWith((i + 1) + ".") || raw.StartsWith((i + 1) + "、"))
                        ? raw
                        : string.Format("{0}. {1}", i + 1, raw);
                    cv.AddText(line, noteX, startY - (i + 1.2) * lineStep, 2.5 * s, "文字说明", "left", 0, true);
                }
            }
        }

        private static void BuildMechComponent(CadCanvas cv, Dictionary<string, object> comp, double scale, Dictionary<string, Pt2> anchors, List<Box2> obstacles)
        {
            string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
            string idPrefix = JsonAccessor.Str(comp, "id", "mech");

            if (type == "mech_stepped_shaft")
            {
                Pt2 origin = JsonAccessor.Pt(comp, "origin", 50, 210);
                List<Dictionary<string, object>> segs = JsonAccessor.ObjArr(comp, "segments");
                double curX = origin.X, maxDia = 0.0, prevDia = 0.0;

                for (int i = 0; i < segs.Count; i++)
                {
                    Dictionary<string, object> seg = segs[i];
                    double len = Math.Max(2.0, JsonAccessor.Num(seg, "length", 40.0));
                    double dia = Math.Max(4.0, JsonAccessor.Num(seg, "diameter", 30.0));
                    double chL = Math.Max(0.0, JsonAccessor.Num(seg, "chamferLeft", i == 0 ? 1.5 : 0.0));
                    double chR = Math.Max(0.0, JsonAccessor.Num(seg, "chamferRight", i == segs.Count - 1 ? 1.5 : 0.0));
                    if (dia > maxDia) maxDia = dia;

                    double r = dia * 0.5;
                    double x0 = curX, x1 = curX + len;
                    if (i > 0 && Math.Abs(dia - prevDia) > 0.01)
                    {
                        double rMax = Math.Max(r, prevDia * 0.5);
                        cv.AddLine(x0, origin.Y - rMax, x0, origin.Y + rMax, "粗实线");
                    }

                    double topX0 = x0 + chL, topX1 = x1 - chR;
                    if (chL > 0.01 && (i == 0 || dia > prevDia))
                    {
                        double inR = i == 0 ? Math.Max(1.0, r - chL) : Math.Max(prevDia * 0.5, r - chL);
                        cv.AddLine(x0, origin.Y - inR, x0, origin.Y + inR, "粗实线");
                        cv.AddLine(x0, origin.Y + inR, topX0, origin.Y + r, "粗实线");
                        cv.AddLine(x0, origin.Y - inR, topX0, origin.Y - r, "粗实线");
                        cv.AddLine(topX0, origin.Y - r, topX0, origin.Y + r, "细实线");
                    }
                    else if (i == 0)
                    {
                        cv.AddLine(x0, origin.Y - r, x0, origin.Y + r, "粗实线");
                        topX0 = x0;
                    }
                    else topX0 = x0;

                    double nextDia = (i + 1 < segs.Count) ? JsonAccessor.Num(segs[i + 1], "diameter", 30.0) : 0.0;
                    if (chR > 0.01 && (i == segs.Count - 1 || dia > nextDia))
                    {
                        double inR = (i == segs.Count - 1) ? Math.Max(1.0, r - chR) : Math.Max(nextDia * 0.5, r - chR);
                        cv.AddLine(x1, origin.Y - inR, x1, origin.Y + inR, "粗实线");
                        cv.AddLine(topX1, origin.Y + r, x1, origin.Y + inR, "粗实线");
                        cv.AddLine(topX1, origin.Y - r, x1, origin.Y - inR, "粗实线");
                        cv.AddLine(topX1, origin.Y - r, topX1, origin.Y + r, "细实线");
                    }
                    else if (i == segs.Count - 1)
                    {
                        cv.AddLine(x1, origin.Y - r, x1, origin.Y + r, "粗实线");
                        topX1 = x1;
                    }
                    else topX1 = x1;

                    cv.AddLine(topX0, origin.Y + r, topX1, origin.Y + r, "粗实线");
                    cv.AddLine(topX0, origin.Y - r, topX1, origin.Y - r, "粗实线");

                    Dictionary<string, object> kw = JsonAccessor.Obj(seg, "keyway");
                    if (kw != null)
                    {
                        double kwW = JsonAccessor.Num(kw, "width", 8.0);
                        double kwL = JsonAccessor.Num(kw, "length", Math.Max(12.0, len * 0.65));
                        double kwDepth = JsonAccessor.Num(kw, "depth", 4.0);
                        double kwX0 = x0 + (len - kwL) * 0.5;
                        double kwR = kwW * 0.5;
                        double lc = kwX0 + kwR, rc = kwX0 + kwL - kwR;
                        cv.AddLine(lc, origin.Y + kwR, rc, origin.Y + kwR, "粗实线");
                        cv.AddLine(lc, origin.Y - kwR, rc, origin.Y - kwR, "粗实线");
                        cv.AddArc(lc, origin.Y, kwR, Math.PI * 0.5, Math.PI * 1.5, "粗实线");
                        cv.AddArc(rc, origin.Y, kwR, -Math.PI * 0.5, Math.PI * 0.5, "粗实线");

                        if (JsonAccessor.Bool(kw, "drawSection", true))
                        {
                            string secName = JsonAccessor.Str(kw, "sectionLabel", "A");
                            double cutX = (lc + rc) * 0.5;
                            cv.AddRect(cutX - 0.3 * scale, origin.Y + r + 2 * scale, cutX + 0.3 * scale, origin.Y + r + 7.5 * scale, "粗实线", 0.4 * scale);
                            cv.AddRect(cutX - 0.3 * scale, origin.Y - r - 7.5 * scale, cutX + 0.3 * scale, origin.Y - r - 2 * scale, "粗实线", 0.4 * scale);
                            cv.AddText(secName, cutX + 4.2 * scale, origin.Y + r + 5 * scale, 3.4 * scale, "文字说明");
                            cv.AddText(secName, cutX + 4.2 * scale, origin.Y - r - 5 * scale, 3.4 * scale, "文字说明");

                            double secCy = JsonAccessor.Num(kw, "sectionCenterY", origin.Y - maxDia * 1.4 - 18 * scale);
                            DrawKeyedShaftSection(cv, cutX, secCy, r, kwW, kwDepth, secName + "-" + secName, scale);
                        }
                    }

                    anchors[string.Format("{0}.seg{1}_start", idPrefix, i)] = new Pt2(x0, origin.Y);
                    anchors[string.Format("{0}.seg{1}_end", idPrefix, i)] = new Pt2(x1, origin.Y);
                    anchors[string.Format("{0}.seg{1}_top_left", idPrefix, i)] = new Pt2(x0, origin.Y + r);
                    anchors[string.Format("{0}.seg{1}_top_right", idPrefix, i)] = new Pt2(x1, origin.Y + r);
                    anchors[string.Format("{0}.seg{1}_bot_left", idPrefix, i)] = new Pt2(x0, origin.Y - r);
                    anchors[string.Format("{0}.seg{1}_bot_right", idPrefix, i)] = new Pt2(x1, origin.Y - r);
                    prevDia = dia;
                    curX = x1;
                }

                cv.AddLine(origin.X - 7 * scale, origin.Y, curX + 7 * scale, origin.Y, "细点画线");
                anchors[idPrefix + ".left"] = new Pt2(origin.X, origin.Y);
                anchors[idPrefix + ".right"] = new Pt2(curX, origin.Y);
                obstacles.Add(new Box2(origin.X, origin.Y - maxDia * 0.5, curX, origin.Y + maxDia * 0.5));
            }
            else if (type == "mech_spur_gear")
            {
                Pt2 center = JsonAccessor.Pt(comp, "center", 340, 210);
                double m = Math.Max(1.0, JsonAccessor.Num(comp, "module", 2.5));
                int z = Math.Max(10, JsonAccessor.Int(comp, "teeth", 24));
                double boreDia = JsonAccessor.Num(comp, "boreDiameter", 24.0);
                double hubDia = JsonAccessor.Num(comp, "hubDiameter", 36.0);
                double faceW = JsonAccessor.Num(comp, "faceWidth", 24.0);
                double hubW = JsonAccessor.Num(comp, "hubWidth", 32.0);

                double rPitch = 0.5 * m * z;
                double rAdd = rPitch + m;
                double rDed = Math.Max(hubDia * 0.5 + 2.0, rPitch - 1.25 * m);
                double rBore = boreDia * 0.5, rHub = hubDia * 0.5;
                double kwW = Math.Max(4.0, Math.Round(boreDia * 0.28));
                double kwT2 = Math.Max(2.0, Math.Round(kwW * 0.42));

                if (JsonAccessor.Bool(comp, "drawEndView", true))
                {
                    cv.Add(CreateInvoluteGear(center.X, center.Y, m, z, 20.0, "粗实线"));
                    cv.AddCircle(center.X, center.Y, rPitch, "细点画线");
                    cv.AddCircle(center.X, center.Y, rHub, "粗实线");
                    DrawKeyedBore(cv, center.X, center.Y, rBore, kwW, kwT2);

                    double webMidR = 0.5 * (rHub + rDed - 2.5 * m);
                    double holeR = (rDed - 2.5 * m - rHub) * 0.25;
                    if (holeR >= 3.0)
                    {
                        cv.AddCircle(center.X, center.Y, webMidR, "细点画线");
                        for (int k = 0; k < 6; k++)
                        {
                            double a = k * Math.PI / 3.0;
                            cv.AddCircle(center.X + webMidR * Math.Cos(a), center.Y + webMidR * Math.Sin(a), holeR, "粗实线");
                        }
                    }

                    double ext = rAdd + 6 * scale;
                    cv.AddLine(center.X - ext, center.Y, center.X + ext, center.Y, "细点画线");
                    cv.AddLine(center.X, center.Y - ext, center.X, center.Y + ext, "细点画线");
                    obstacles.Add(new Box2(center.X - rAdd, center.Y - rAdd, center.X + rAdd, center.Y + rAdd));
                }

                if (JsonAccessor.Bool(comp, "drawAxialSection", true))
                {
                    double secX = JsonAccessor.Num(comp, "sectionCenterX", center.X - rAdd - hubW - 30 * scale);
                    double secY = center.Y;
                    double halfB = faceW * 0.5, halfHub = hubW * 0.5, halfWeb = Math.Max(6.0, faceW * 0.36) * 0.5;
                    double rRimIn = Math.Max(rHub + 2.0, rDed - 2.5 * m);

                    cv.AddRect(secX - halfB, secY + rDed, secX + halfB, secY + rAdd, "粗实线");
                    cv.AddRect(secX - halfB, secY - rAdd, secX + halfB, secY - rDed, "粗实线");
                    cv.AddLine(secX - halfB - 4 * scale, secY + rPitch, secX + halfB + 4 * scale, secY + rPitch, "细点画线");
                    cv.AddLine(secX - halfB - 4 * scale, secY - rPitch, secX + halfB + 4 * scale, secY - rPitch, "细点画线");

                    CadPolyline upper = CreateGearHalfLoop(secX, secY, +1.0, halfB, halfHub, halfWeb, rDed, rRimIn, rHub, rBore + kwT2);
                    CadPolyline lower = CreateGearHalfLoop(secX, secY, -1.0, halfB, halfHub, halfWeb, rDed, rRimIn, rHub, rBore);
                    cv.Add(upper);
                    cv.Add(lower);
                    cv.AddLine(secX - halfHub, secY - rBore, secX - halfHub, secY + rBore + kwT2, "粗实线");
                    cv.AddLine(secX + halfHub, secY - rBore, secX + halfHub, secY + rBore + kwT2, "粗实线");
                    cv.AddLine(secX - halfHub, secY + rBore, secX + halfHub, secY + rBore, "粗实线");

                    AddPolygonSectionLines(cv, upper.Vertices, 3.0 * scale, Math.PI * 0.25);
                    AddPolygonSectionLines(cv, lower.Vertices, 3.0 * scale, Math.PI * 0.25);
                    cv.AddLine(secX - halfHub - 6 * scale, secY, secX + halfHub + 6 * scale, secY, "细点画线");

                    anchors[idPrefix + ".sec_top_add_left"] = new Pt2(secX - halfB, secY + rAdd);
                    anchors[idPrefix + ".sec_top_add_right"] = new Pt2(secX + halfB, secY + rAdd);
                    anchors[idPrefix + ".sec_bot_add_left"] = new Pt2(secX - halfB, secY - rAdd);
                    anchors[idPrefix + ".sec_bot_add_right"] = new Pt2(secX + halfB, secY - rAdd);
                    anchors[idPrefix + ".sec_hub_left"] = new Pt2(secX - halfHub, secY - rHub);
                    anchors[idPrefix + ".sec_hub_right"] = new Pt2(secX + halfHub, secY - rHub);
                    obstacles.Add(new Box2(secX - halfHub, secY - rAdd, secX + halfHub, secY + rAdd));
                }

                anchors[idPrefix + ".center"] = center;
            }
            else if (type == "mech_flange")
            {
                Pt2 center = JsonAccessor.Pt(comp, "center", 90, 70);
                double od = JsonAccessor.Num(comp, "outerDiameter", 68.0);
                double id = JsonAccessor.Num(comp, "innerDiameter", 26.0);
                double bcd = JsonAccessor.Num(comp, "boltCircleDiameter", 50.0);
                int nBolts = Math.Max(4, JsonAccessor.Int(comp, "boltCount", 6));
                double bhd = JsonAccessor.Num(comp, "boltHoleDiameter", 7.5);
                double sealD = JsonAccessor.Num(comp, "sealingFaceDiameter", 42.0);

                cv.AddCircle(center.X, center.Y, od * 0.5, "粗实线");
                cv.AddCircle(center.X, center.Y, id * 0.5, "粗实线");
                if (sealD > id && sealD < bcd)
                    cv.AddCircle(center.X, center.Y, sealD * 0.5, "细实线");
                cv.AddCircle(center.X, center.Y, bcd * 0.5, "细点画线");

                double rb = bcd * 0.5;
                for (int i = 0; i < nBolts; i++)
                {
                    double ang = (i + 0.5) * (2.0 * Math.PI / nBolts);
                    cv.AddCircle(center.X + rb * Math.Cos(ang), center.Y + rb * Math.Sin(ang), bhd * 0.5, "粗实线");
                    double r1 = rb - bhd * 0.85, r2 = rb + bhd * 0.85;
                    cv.AddLine(center.X + r1 * Math.Cos(ang), center.Y + r1 * Math.Sin(ang),
                               center.X + r2 * Math.Cos(ang), center.Y + r2 * Math.Sin(ang), "细点画线");
                }
                double ext = od * 0.5 + 5 * scale;
                cv.AddLine(center.X - ext, center.Y, center.X + ext, center.Y, "细点画线");
                cv.AddLine(center.X, center.Y - ext, center.X, center.Y + ext, "细点画线");
                anchors[idPrefix + ".center"] = center;
                obstacles.Add(new Box2(center.X - od * 0.5, center.Y - od * 0.5, center.X + od * 0.5, center.Y + od * 0.5));
            }
            else if (type == "mech_surface_roughness")
            {
                DrawSurfaceRoughness(cv, comp, scale);
            }
            else if (type == "mech_gdt_frame")
            {
                DrawGdtFrame(cv, comp, scale);
            }
        }

        private static void DrawKeyedShaftSection(CadCanvas cv, double cx, double cy, double r, double kwW, double kwDepth, string title, double scale)
        {
            double halfW = Math.Min(r * 0.7, kwW * 0.5);
            double ang = Math.Asin(halfW / r);
            double a1 = Math.PI * 0.5 + ang, a2 = Math.PI * 2.5 - ang;
            double topY = Math.Sqrt(r * r - halfW * halfW);
            double botKeyY = topY - kwDepth;

            CadPolyline loop = new CadPolyline { Closed = true, Layer = "粗实线" };
            loop.Vertices.Add(new Pt2(cx - halfW, cy + topY));
            int samples = 36;
            for (int k = 1; k <= samples; k++)
            {
                double t = a1 + (a2 - a1) * k / samples;
                loop.Vertices.Add(new Pt2(cx + r * Math.Cos(t), cy + r * Math.Sin(t)));
            }
            loop.Vertices.Add(new Pt2(cx + halfW, cy + botKeyY));
            loop.Vertices.Add(new Pt2(cx - halfW, cy + botKeyY));
            cv.Add(loop);
            AddPolygonSectionLines(cv, loop.Vertices, 3.0 * scale, Math.PI * 0.25);

            double ext = r + 4 * scale;
            cv.AddLine(cx - ext, cy, cx + ext, cy, "细点画线");
            cv.AddLine(cx, cy - ext, cx, cy + ext, "细点画线");
            cv.AddText(title, cx, cy + r + 6.5 * scale, 3.4 * scale, "文字说明", "center", 0, true);
        }

        private static void DrawKeyedBore(CadCanvas cv, double cx, double cy, double rBore, double kwW, double kwT2)
        {
            double halfW = Math.Min(rBore * 0.72, kwW * 0.5);
            double ang = Math.Asin(halfW / rBore);
            double a1 = Math.PI * 0.5 + ang, a2 = Math.PI * 2.5 - ang;
            double topCircleY = Math.Sqrt(rBore * rBore - halfW * halfW);

            CadPolyline pl = new CadPolyline { Closed = true, Layer = "粗实线" };
            pl.Vertices.Add(new Pt2(cx - halfW, cy + rBore + kwT2));
            pl.Vertices.Add(new Pt2(cx - halfW, cy + topCircleY));
            for (int i = 1; i <= 32; i++)
            {
                double t = a1 + (a2 - a1) * i / 32.0;
                pl.Vertices.Add(new Pt2(cx + rBore * Math.Cos(t), cy + rBore * Math.Sin(t)));
            }
            pl.Vertices.Add(new Pt2(cx + halfW, cy + rBore + kwT2));
            cv.Add(pl);
        }

        private static CadPolyline CreateGearHalfLoop(double cx, double cy, double sign, double halfB, double halfHub, double halfWeb, double rDed, double rRimIn, double rHub, double rIn)
        {
            CadPolyline pl = new CadPolyline { Closed = true, Layer = "粗实线" };
            pl.Vertices.Add(new Pt2(cx - halfHub, cy + sign * rIn));
            pl.Vertices.Add(new Pt2(cx + halfHub, cy + sign * rIn));
            pl.Vertices.Add(new Pt2(cx + halfHub, cy + sign * rHub));
            pl.Vertices.Add(new Pt2(cx + halfWeb, cy + sign * rHub));
            pl.Vertices.Add(new Pt2(cx + halfWeb, cy + sign * rRimIn));
            pl.Vertices.Add(new Pt2(cx + halfB, cy + sign * rRimIn));
            pl.Vertices.Add(new Pt2(cx + halfB, cy + sign * rDed));
            pl.Vertices.Add(new Pt2(cx - halfB, cy + sign * rDed));
            pl.Vertices.Add(new Pt2(cx - halfB, cy + sign * rRimIn));
            pl.Vertices.Add(new Pt2(cx - halfWeb, cy + sign * rRimIn));
            pl.Vertices.Add(new Pt2(cx - halfWeb, cy + sign * rHub));
            pl.Vertices.Add(new Pt2(cx - halfHub, cy + sign * rHub));
            return pl;
        }

        public static CadPolyline CreateInvoluteGear(double cx, double cy, double m, int z, double alphaDeg, string layer)
        {
            double alpha = alphaDeg * Math.PI / 180.0;
            double rPitch = 0.5 * m * z;
            double rBase = rPitch * Math.Cos(alpha);
            double rAdd = rPitch + m;
            double rDed = Math.Max(1.0, rPitch - 1.25 * m);
            double invAlpha = Math.Tan(alpha) - alpha;
            double halfPitchAng = (Math.PI / (2.0 * z)) + invAlpha;
            double maxRoll = rAdd > rBase ? Math.Sqrt((rAdd * rAdd) / (rBase * rBase) - 1.0) : 0.3;

            CadPolyline pl = new CadPolyline { Closed = true, Layer = layer };
            int steps = 7;
            for (int tooth = 0; tooth < z; tooth++)
            {
                double cAng = tooth * (2.0 * Math.PI / z);
                double rootR = cAng - halfPitchAng;
                if (rDed < rBase)
                    pl.Vertices.Add(new Pt2(cx + rDed * Math.Cos(rootR), cy + rDed * Math.Sin(rootR)));

                for (int s = 0; s <= steps; s++)
                {
                    double t = maxRoll * s / steps;
                    double r = rBase * Math.Sqrt(1.0 + t * t);
                    if (r < rDed) continue;
                    double ang = cAng - (halfPitchAng - (t - Math.Atan(t)));
                    pl.Vertices.Add(new Pt2(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang)));
                }

                pl.Vertices.Add(new Pt2(cx + rAdd * Math.Cos(cAng), cy + rAdd * Math.Sin(cAng)));

                for (int s = steps; s >= 0; s--)
                {
                    double t = maxRoll * s / steps;
                    double r = rBase * Math.Sqrt(1.0 + t * t);
                    if (r < rDed) continue;
                    double ang = cAng + (halfPitchAng - (t - Math.Atan(t)));
                    pl.Vertices.Add(new Pt2(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang)));
                }

                double rootL = cAng + halfPitchAng;
                if (rDed < rBase)
                    pl.Vertices.Add(new Pt2(cx + rDed * Math.Cos(rootL), cy + rDed * Math.Sin(rootL)));

                double nextRootR = (tooth + 1) * (2.0 * Math.PI / z) - halfPitchAng;
                double midGap = 0.5 * (rootL + nextRootR);
                pl.Vertices.Add(new Pt2(cx + rDed * Math.Cos(midGap), cy + rDed * Math.Sin(midGap)));
            }
            return pl;
        }

        public static void AddPolygonSectionLines(CadCanvas cv, List<Pt2> verts, double pitch, double angleRad)
        {
            if (verts == null || verts.Count < 3) return;
            if (pitch <= 0.2) pitch = 3.0;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i < verts.Count; i++)
            {
                if (verts[i].X < minX) minX = verts[i].X;
                if (verts[i].Y < minY) minY = verts[i].Y;
                if (verts[i].X > maxX) maxX = verts[i].X;
                if (verts[i].Y > maxY) maxY = verts[i].Y;
            }

            double cosA = Math.Cos(angleRad), sinA = Math.Sin(angleRad);
            double nx = -sinA, ny = cosA;
            double[] proj = new double[] { minX * nx + minY * ny, maxX * nx + minY * ny, maxX * nx + maxY * ny, minX * nx + maxY * ny };
            double pMin = Math.Min(Math.Min(proj[0], proj[1]), Math.Min(proj[2], proj[3]));
            double pMax = Math.Max(Math.Max(proj[0], proj[1]), Math.Max(proj[2], proj[3]));

            for (double d = pMin + pitch * 0.5; d <= pMax - pitch * 0.2; d += pitch)
            {
                double p0x = d * nx, p0y = d * ny;
                List<double> ts = new List<double>();
                for (int i = 0; i < verts.Count; i++)
                {
                    Pt2 a = verts[i];
                    Pt2 b = verts[(i + 1) % verts.Count];
                    double dnA = a.X * nx + a.Y * ny - d;
                    double dnB = b.X * nx + b.Y * ny - d;
                    if ((dnA < 0 && dnB >= 0) || (dnB < 0 && dnA >= 0))
                    {
                        double frac = dnA / (dnA - dnB);
                        double ix = a.X + frac * (b.X - a.X);
                        double iy = a.Y + frac * (b.Y - a.Y);
                        ts.Add((ix - p0x) * cosA + (iy - p0y) * sinA);
                    }
                }
                ts.Sort();
                for (int k = 0; k + 1 < ts.Count; k += 2)
                {
                    if (ts[k + 1] - ts[k] < 0.15) continue;
                    cv.AddLine(p0x + ts[k] * cosA, p0y + ts[k] * sinA, p0x + ts[k + 1] * cosA, p0y + ts[k + 1] * sinA, "剖面线");
                }
            }
        }

        private static void DrawSurfaceRoughness(CadCanvas cv, Dictionary<string, object> spec, double scale)
        {
            Pt2 pos = JsonAccessor.Pt(spec, "position", 100, 100);
            string val = JsonAccessor.Str(spec, "value", "Ra 3.2");
            double rad = JsonAccessor.Num(spec, "rotation", 0.0) * Math.PI / 180.0;
            double h1 = 4.0 * scale, h2 = 8.0 * scale;

            Pt2 pTip = pos;
            Pt2 pLeft = Xform(pos, rad, -h1 * 0.577, h1);
            Pt2 pRightS = Xform(pos, rad, h1 * 0.577, h1);
            Pt2 pRightT = Xform(pos, rad, h2 * 0.577, h2);
            cv.AddLine(pLeft.X, pLeft.Y, pTip.X, pTip.Y, "细实线", true);
            cv.AddLine(pTip.X, pTip.Y, pRightT.X, pRightT.Y, "细实线", true);
            cv.AddLine(pLeft.X, pLeft.Y, pRightS.X, pRightS.Y, "细实线", true);

            Pt2 txtPt = Xform(pos, rad, 0.2 * scale, h1 + 2.5 * scale);
            cv.AddText(val, txtPt.X, txtPt.Y, 2.5 * scale, "文字说明", "center", 0, true);
        }

        private static void DrawGdtFrame(CadCanvas cv, Dictionary<string, object> spec, double scale)
        {
            Pt2 target = JsonAccessor.Pt(spec, "target", 100, 100);
            Pt2 fo = JsonAccessor.Pt(spec, "frameOrigin", target.X + 16 * scale, target.Y + 18 * scale);
            string sym = JsonAccessor.Str(spec, "symbol", "◎");
            string tol = JsonAccessor.Str(spec, "tolerance", "Φ0.02").Replace("%%c", "Φ");
            string datum = JsonAccessor.Str(spec, "datum", "A");

            double bh = 6.8 * scale, w1 = 7.5 * scale;
            double w2 = Math.Max(14.0 * scale, (tol.Length * 2.3 + 4.0) * scale);
            double w3 = string.IsNullOrEmpty(datum) ? 0.0 : 7.5 * scale;
            double totalW = w1 + w2 + w3;

            cv.AddRect(fo.X, fo.Y, fo.X + totalW, fo.Y + bh, "细实线", 0, true);
            cv.AddLine(fo.X + w1, fo.Y, fo.X + w1, fo.Y + bh, "细实线", true);
            if (w3 > 0) cv.AddLine(fo.X + w1 + w2, fo.Y, fo.X + w1 + w2, fo.Y + bh, "细实线", true);

            if (sym == "◎" || sym == "concentricity")
            {
                cv.AddCircle(fo.X + w1 * 0.5, fo.Y + bh * 0.5, 2.1 * scale, "细实线");
                cv.AddCircle(fo.X + w1 * 0.5, fo.Y + bh * 0.5, 1.0 * scale, "细实线");
            }
            else
            {
                cv.AddText(sym, fo.X + w1 * 0.5, fo.Y + bh * 0.5, 2.8 * scale, "文字说明", "center", 0, true);
            }

            cv.AddText(tol, fo.X + w1 + w2 * 0.5, fo.Y + bh * 0.5, 2.7 * scale, "文字说明", "center", 0, true);
            if (w3 > 0) cv.AddText(datum, fo.X + w1 + w2 + w3 * 0.5, fo.Y + bh * 0.5, 2.7 * scale, "文字说明", "center", 0, true);

            double connX = target.X <= fo.X + totalW * 0.5 ? fo.X : fo.X + totalW;
            double connY = fo.Y + bh * 0.5;
            cv.AddLine(target.X, target.Y, target.X, connY, "细实线", true);
            cv.AddLine(target.X, connY, connX, connY, "细实线", true);
            cv.AddArrow(new Pt2(target.X, connY), target, 3.0 * scale, "细实线");

            Dictionary<string, object> dt = JsonAccessor.Obj(spec, "datumTarget");
            if (dt != null)
            {
                Pt2 dp = JsonAccessor.Pt(dt, "position", target.X + 40 * scale, target.Y);
                string dl = JsonAccessor.Str(dt, "label", datum);
                double ts = 3.0 * scale;
                CadPolyline tri = new CadPolyline { Closed = true, Layer = "细实线", IsProtectedTableItem = true };
                tri.Vertices.Add(new Pt2(dp.X - ts * 0.65, dp.Y));
                tri.Vertices.Add(new Pt2(dp.X + ts * 0.65, dp.Y));
                tri.Vertices.Add(new Pt2(dp.X, dp.Y - ts));
                cv.Add(tri);
                double by = dp.Y - 11.0 * scale;
                cv.AddLine(dp.X, dp.Y - ts, dp.X, by + 3.4 * scale, "细实线", true);
                cv.AddRect(dp.X - 3.4 * scale, by - 3.4 * scale, dp.X + 3.4 * scale, by + 3.4 * scale, "细实线", 0, true);
                cv.AddText(dl, dp.X, by, 2.8 * scale, "文字说明", "center", 0, true);
            }
        }

        private static void BuildChemComponent(CadCanvas cv, Dictionary<string, object> comp, double scale, Dictionary<string, Pt2> anchors, List<Box2> obstacles)
        {
            string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
            string idPrefix = JsonAccessor.Str(comp, "id", "chem");
            string eqLayer = "粗实线";

            if (type == "chem_distillation_column")
            {
                Pt2 bc = JsonAccessor.Pt(comp, "baseCenter", 132, 42);
                double dia = Math.Max(14.0, JsonAccessor.Num(comp, "diameter", 52.0));
                double shellH = Math.Max(40.0, JsonAccessor.Num(comp, "shellHeight", 236.0));
                double skirtH = Math.Max(12.0, JsonAccessor.Num(comp, "skirtHeight", 38.0));
                double wallT = Math.Max(0.8 * scale, JsonAccessor.Num(comp, "wallThickness", 1.4 * scale));
                int trayCount = Math.Max(0, JsonAccessor.Int(comp, "trayCount", 14));
                int feedIdx = JsonAccessor.Int(comp, "feedTrayIndex", trayCount / 2);
                string tag = JsonAccessor.Str(comp, "tag", "");

                double rIn = dia * 0.5, rOut = rIn + wallT;
                double headIn = rIn * 0.5, headOut = rOut * 0.5;
                double cx = bc.X, yBase = bc.Y;
                double yBotTan = yBase + skirtH + headOut;
                double yTopTan = yBotTan + shellH;
                double yTopCrown = yTopTan + headOut;

                cv.AddLine(cx - rOut, yBotTan, cx - rOut, yTopTan, eqLayer);
                cv.AddLine(cx + rOut, yBotTan, cx + rOut, yTopTan, eqLayer);
                cv.AddLine(cx - rIn, yBotTan, cx - rIn, yTopTan, "细实线");
                cv.AddLine(cx + rIn, yBotTan, cx + rIn, yTopTan, "细实线");
                cv.AddLine(cx - rOut, yBotTan, cx + rOut, yBotTan, "细实线");
                cv.AddLine(cx - rOut, yTopTan, cx + rOut, yTopTan, "细实线");

                AddEllipticalHead(cv, cx, yTopTan, rOut, headOut, true, eqLayer);
                AddEllipticalHead(cv, cx, yTopTan, rIn, headIn, true, "细实线");
                AddEllipticalHead(cv, cx, yBotTan, rOut, headOut, false, eqLayer);
                AddEllipticalHead(cv, cx, yBotTan, rIn, headIn, false, "细实线");

                double rSkirtBot = rOut * 1.08, rSkirtTop = rOut * 0.96;
                double ySkirtWeld = yBotTan - headOut * 0.32;
                cv.AddLine(cx - rSkirtTop, ySkirtWeld, cx - rSkirtBot, yBase + 2.5 * scale, eqLayer);
                cv.AddLine(cx + rSkirtTop, ySkirtWeld, cx + rSkirtBot, yBase + 2.5 * scale, eqLayer);
                double baseHalf = rSkirtBot + 5.0 * scale;
                cv.AddRect(cx - baseHalf, yBase, cx + baseHalf, yBase + 2.5 * scale, eqLayer);
                cv.AddCircle(cx, yBase + skirtH * 0.45, Math.Min(rIn * 0.25, skirtH * 0.2), "细实线");

                if (trayCount > 0)
                {
                    double botSp = shellH * 0.11, topSp = shellH * 0.09, feedGap = shellH * 0.08;
                    double usable = shellH - botSp - topSp - feedGap;
                    double step = trayCount > 1 ? usable / (trayCount - 1) : 0.0;
                    double dcW = rIn * 0.24;
                    for (int t = 0; t < trayCount; t++)
                    {
                        double ty = yBotTan + botSp + t * step + (t >= feedIdx ? feedGap : 0.0);
                        bool downR = (t % 2 == 0);
                        double x0 = downR ? (cx - rIn) : (cx - rIn + dcW);
                        double x1 = downR ? (cx + rIn - dcW) : (cx + rIn);
                        cv.AddLine(x0, ty, x1, ty, "细实线");
                        double wx = downR ? x1 : x0;
                        cv.AddLine(wx, ty + 1.3 * scale, wx, ty - Math.Min(step * 0.7, 7 * scale), "细实线");
                    }
                }

                cv.AddLine(cx, yBase - 5 * scale, cx, yTopCrown + 10 * scale, "细点画线");
                if (!string.IsNullOrEmpty(tag))
                    cv.AddText(tag, cx, yBotTan + shellH * 0.51, 3.8 * scale, "文字说明", "center", 0, true);

                List<Dictionary<string, object>> nozzles = JsonAccessor.ObjArr(comp, "nozzles");
                for (int i = 0; i < nozzles.Count; i++)
                {
                    Dictionary<string, object> nz = nozzles[i];
                    string sym = JsonAccessor.Str(nz, "symbol", "N" + (i + 1));
                    string side = JsonAccessor.Str(nz, "side", "right").ToLowerInvariant();
                    double relH = JsonAccessor.Num(nz, "relHeight", 0.5);
                    double neck = JsonAccessor.Num(nz, "length", 10 * scale);
                    double pw = JsonAccessor.Num(nz, "pipeDiameter", 3.2 * scale);
                    double fw = pw * 2.1, ft = 1.4 * scale;
                    Pt2 facePt;

                    if (side == "top")
                    {
                        double ny0 = yTopCrown, ny1 = ny0 + neck;
                        cv.AddLine(cx - pw * 0.5, ny0 - 0.8 * scale, cx - pw * 0.5, ny1, eqLayer);
                        cv.AddLine(cx + pw * 0.5, ny0 - 0.8 * scale, cx + pw * 0.5, ny1, eqLayer);
                        cv.AddRect(cx - fw * 0.5, ny1 - ft, cx + fw * 0.5, ny1, eqLayer);
                        facePt = new Pt2(cx, ny1);
                        if (JsonAccessor.Bool(nz, "showBubble", true))
                            DrawNozzleBubble(cv, facePt, new Pt2(cx + 13 * scale, ny1 + 4 * scale), sym, scale);
                    }
                    else if (side == "bottom")
                    {
                        double ny0 = yBotTan - headOut, ny1 = ny0 - neck;
                        cv.AddLine(cx - pw * 0.5, ny0 + 0.8 * scale, cx - pw * 0.5, ny1, eqLayer);
                        cv.AddLine(cx + pw * 0.5, ny0 + 0.8 * scale, cx + pw * 0.5, ny1, eqLayer);
                        cv.AddRect(cx - fw * 0.5, ny1, cx + fw * 0.5, ny1 + ft, eqLayer);
                        facePt = new Pt2(cx, ny1);
                        if (JsonAccessor.Bool(nz, "showBubble", true))
                            DrawNozzleBubble(cv, facePt, new Pt2(cx + 14 * scale, ny1 - 2 * scale), sym, scale);
                    }
                    else
                    {
                        double dir = side == "left" ? -1.0 : 1.0;
                        double ny = yBotTan + Math.Max(0.05, Math.Min(0.95, relH)) * shellH;
                        double nx0 = cx + dir * rOut, nx1 = nx0 + dir * neck;
                        cv.AddLine(nx0, ny - pw * 0.5, nx1, ny - pw * 0.5, eqLayer);
                        cv.AddLine(nx0, ny + pw * 0.5, nx1, ny + pw * 0.5, eqLayer);
                        double fx0 = dir > 0 ? nx1 - ft : nx1, fx1 = dir > 0 ? nx1 : nx1 + ft;
                        cv.AddRect(Math.Min(fx0, fx1), ny - fw * 0.5, Math.Max(fx0, fx1), ny + fw * 0.5, eqLayer);
                        facePt = new Pt2(nx1, ny);
                        if (JsonAccessor.Bool(nz, "showBubble", true))
                            DrawNozzleBubble(cv, facePt, new Pt2(nx1 + dir * 11 * scale, ny + 5.5 * scale), sym, scale);
                    }
                    anchors[idPrefix + "." + sym] = facePt;
                }

                anchors[idPrefix + ".base_left"] = new Pt2(cx - baseHalf, yBase);
                anchors[idPrefix + ".base"] = new Pt2(cx, yBase);
                anchors[idPrefix + ".bottom"] = new Pt2(cx, yBase);
                anchors[idPrefix + ".top"] = new Pt2(cx, yTopCrown);
                anchors[idPrefix + ".left_shell"] = new Pt2(cx - rOut, yBotTan + shellH * 0.5);
                anchors[idPrefix + ".right_shell"] = new Pt2(cx + rOut, yBotTan + shellH * 0.5);
                anchors[idPrefix + ".shell_bot_left"] = new Pt2(cx - rOut, yBotTan);
                anchors[idPrefix + ".shell_top_left"] = new Pt2(cx - rOut, yTopTan);
                anchors[idPrefix + ".shell_top_right"] = new Pt2(cx + rOut, yTopTan);
                obstacles.Add(new Box2(cx - rOut - 2 * scale, yBase, cx + rOut + 2 * scale, yTopCrown));
            }
            else if (type == "chem_heat_exchanger")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 280, 340);
                double L = JsonAccessor.Num(comp, "length", 50.0);
                double D = JsonAccessor.Num(comp, "diameter", 18.0);
                string tag = JsonAccessor.Str(comp, "tag", "E-101");
                double r = D * 0.5, hw = r * 0.55;
                double xL = c.X - L * 0.5, xR = c.X + L * 0.5;

                cv.AddRect(xL, c.Y - r, xR, c.Y + r, eqLayer);
                cv.AddLine(xL + 2.5 * scale, c.Y - r, xL + 2.5 * scale, c.Y + r, eqLayer);
                cv.AddLine(xR - 2.5 * scale, c.Y - r, xR - 2.5 * scale, c.Y + r, eqLayer);
                AddHorizHead(cv, xL, c.Y, hw, r, true, eqLayer);
                AddHorizHead(cv, xR, c.Y, hw, r, false, eqLayer);

                if (JsonAccessor.Bool(comp, "drawTubeBundle", true))
                {
                    cv.AddLine(xL + 2.5 * scale, c.Y - r * 0.45, xR - 2.5 * scale, c.Y - r * 0.45, "细实线");
                    cv.AddLine(xL + 2.5 * scale, c.Y + r * 0.45, xR - 2.5 * scale, c.Y + r * 0.45, "细实线");
                    for (int b = 1; b <= 3; b++)
                    {
                        double bx = xL + b * (L / 4.0);
                        cv.AddLine(bx, b % 2 == 1 ? c.Y - r : c.Y - r * 0.4, bx, b % 2 == 1 ? c.Y + r * 0.4 : c.Y + r, "细实线");
                    }
                }
                cv.AddLine(xL - hw - 3 * scale, c.Y, xR + hw + 3 * scale, c.Y, "细点画线");
                if (!string.IsNullOrEmpty(tag))
                    cv.AddText(tag, c.X, c.Y + r + 5.2 * scale, 2.9 * scale, "文字说明");

                double nl = 4.2 * scale;
                Pt2 sIn = new Pt2(c.X - L * 0.25, c.Y + r + nl);
                Pt2 sOut = new Pt2(c.X + L * 0.25, c.Y - r - nl);
                Pt2 tIn = new Pt2(xR + hw * 0.4, c.Y - r - nl * 0.8);
                Pt2 tOut = new Pt2(xL - hw * 0.4, c.Y + r + nl * 0.8);
                cv.AddLine(sIn.X, c.Y + r, sIn.X, sIn.Y, eqLayer);
                cv.AddLine(sOut.X, c.Y - r, sOut.X, sOut.Y, eqLayer);
                cv.AddLine(tIn.X, c.Y - r * 0.7, tIn.X, tIn.Y, "细实线");
                cv.AddLine(tOut.X, c.Y + r * 0.7, tOut.X, tOut.Y, "细实线");

                anchors[idPrefix + ".shell_in"] = sIn;
                anchors[idPrefix + ".shell_out"] = sOut;
                anchors[idPrefix + ".tube_in"] = tIn;
                anchors[idPrefix + ".tube_out"] = tOut;
                anchors[idPrefix + ".left"] = new Pt2(xL - hw, c.Y);
                anchors[idPrefix + ".right"] = new Pt2(xR + hw, c.Y);
                obstacles.Add(new Box2(xL - hw, c.Y - r, xR + hw, c.Y + r));
            }
            else if (type == "chem_vessel" || type == "chem_tank")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 298, 276);
                string orient = JsonAccessor.Str(comp, "orientation", "horizontal").ToLowerInvariant();
                double L = JsonAccessor.Num(comp, "length", 40.0);
                double D = JsonAccessor.Num(comp, "diameter", 16.0);
                string tag = JsonAccessor.Str(comp, "tag", "V-101");

                if (orient == "vertical")
                {
                    double r = D * 0.5, hh = r * 0.5;
                    double y0 = c.Y - L * 0.5, y1 = c.Y + L * 0.5;

                    cv.AddLine(c.X - r, y0, c.X - r, y1, eqLayer);
                    cv.AddLine(c.X + r, y0, c.X + r, y1, eqLayer);
                    cv.AddLine(c.X - r, y0, c.X + r, y0, "细实线");
                    cv.AddLine(c.X - r, y1, c.X + r, y1, "细实线");
                    AddEllipticalHead(cv, c.X, y1, r, hh, true, eqLayer);
                    AddEllipticalHead(cv, c.X, y0, r, hh, false, eqLayer);
                    cv.AddLine(c.X, y0 - hh - 3 * scale, c.X, y1 + hh + 3 * scale, "细点画线");
                    if (!string.IsNullOrEmpty(tag))
                        cv.AddText(tag, c.X, c.Y, 2.8 * scale, "文字说明", "center", 0, true);

                    anchors[idPrefix + ".top"] = new Pt2(c.X, y1 + hh);
                    anchors[idPrefix + ".bottom"] = new Pt2(c.X, y0 - hh);
                    anchors[idPrefix + ".left"] = new Pt2(c.X - r, c.Y);
                    anchors[idPrefix + ".right"] = new Pt2(c.X + r, c.Y);
                    anchors[idPrefix + ".top_in"] = new Pt2(c.X, y1 + hh);
                    anchors[idPrefix + ".bottom_out"] = new Pt2(c.X, y0 - hh);
                    anchors[idPrefix + ".right_level"] = new Pt2(c.X + r, c.Y + L * 0.15);
                    obstacles.Add(new Box2(c.X - r, y0 - hh, c.X + r, y1 + hh));
                }
                else
                {
                    double r = D * 0.5, hw = r * 0.5;
                    double x0 = c.X - L * 0.5, x1 = c.X + L * 0.5;

                    cv.AddLine(x0, c.Y + r, x1, c.Y + r, eqLayer);
                    cv.AddLine(x0, c.Y - r, x1, c.Y - r, eqLayer);
                    cv.AddLine(x0, c.Y - r, x0, c.Y + r, "细实线");
                    cv.AddLine(x1, c.Y - r, x1, c.Y + r, "细实线");
                    AddHorizHead(cv, x0, c.Y, hw, r, true, eqLayer);
                    AddHorizHead(cv, x1, c.Y, hw, r, false, eqLayer);
                    cv.AddLine(x0 - hw - 3 * scale, c.Y, x1 + hw + 3 * scale, c.Y, "细点画线");
                    if (!string.IsNullOrEmpty(tag))
                        cv.AddText(tag, c.X, c.Y, 2.8 * scale, "文字说明", "center", 0, true);

                    anchors[idPrefix + ".top_in"] = new Pt2(c.X - L * 0.22, c.Y + r);
                    anchors[idPrefix + ".bottom_out"] = new Pt2(c.X, c.Y - r);
                    anchors[idPrefix + ".right_level"] = new Pt2(x1 + hw, c.Y);
                    anchors[idPrefix + ".top"] = new Pt2(c.X, c.Y + r);
                    anchors[idPrefix + ".bottom"] = new Pt2(c.X, c.Y - r);
                    anchors[idPrefix + ".left"] = new Pt2(x0 - hw, c.Y);
                    anchors[idPrefix + ".right"] = new Pt2(x1 + hw, c.Y);
                    obstacles.Add(new Box2(x0 - hw, c.Y - r, x1 + hw, c.Y + r));
                }
            }
            else if (type == "chem_pump")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 266, 214);
                double r = JsonAccessor.Num(comp, "radius", 6.0 * scale);
                string tag = JsonAccessor.Str(comp, "tag", "P-101");
                bool leftSuc = string.Equals(JsonAccessor.Str(comp, "suctionSide", "left"), "left", StringComparison.OrdinalIgnoreCase);

                cv.AddCircle(c.X, c.Y, r, eqLayer);
                cv.AddLine(c.X - r * 0.55, c.Y - r * 0.82, c.X - r * 0.95, c.Y - r * 1.35, eqLayer);
                cv.AddLine(c.X + r * 0.55, c.Y - r * 0.82, c.X + r * 0.95, c.Y - r * 1.35, eqLayer);
                cv.AddLine(c.X - r * 1.15, c.Y - r * 1.35, c.X + r * 1.15, c.Y - r * 1.35, eqLayer);

                double sDir = leftSuc ? -1.0 : 1.0;
                Pt2 suc = new Pt2(c.X + sDir * (r + 3.0 * scale), c.Y);
                cv.AddLine(c.X + sDir * r, c.Y, suc.X, suc.Y, eqLayer);
                double dx = c.X - sDir * (r * 0.65);
                Pt2 dis = new Pt2(dx, c.Y + r + 3.5 * scale);
                cv.AddLine(dx, c.Y + Math.Sqrt(Math.Max(0, r * r - (dx - c.X) * (dx - c.X))), dis.X, dis.Y, eqLayer);

                if (!string.IsNullOrEmpty(tag))
                    cv.AddText(tag, c.X, c.Y - r * 2.0, 2.6 * scale, "文字说明");

                anchors[idPrefix + ".suction"] = suc;
                anchors[idPrefix + ".discharge"] = dis;
                obstacles.Add(new Box2(c.X - r, c.Y - r * 1.35, c.X + r, c.Y + r));
            }
            else if (type == "chem_valve")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 200, 100);
                bool ctrl = JsonAccessor.Bool(comp, "controlActuator", false);
                bool vert = string.Equals(JsonAccessor.Str(comp, "orientation", "horizontal"), "vertical", StringComparison.OrdinalIgnoreCase);
                string tag = JsonAccessor.Str(comp, "tag", "");
                double hl = 3.2 * scale, hw = 1.8 * scale;

                CadPolyline bow = new CadPolyline { Closed = true, Layer = eqLayer };
                if (vert)
                {
                    bow.Vertices.Add(new Pt2(c.X - hw, c.Y - hl));
                    bow.Vertices.Add(new Pt2(c.X + hw, c.Y - hl));
                    bow.Vertices.Add(new Pt2(c.X - hw, c.Y + hl));
                    bow.Vertices.Add(new Pt2(c.X + hw, c.Y + hl));
                    cv.Add(bow);

                    if (ctrl)
                    {
                        double st = c.X + 4.8 * scale, dr = 2.6 * scale;
                        cv.AddLine(c.X, c.Y, st, c.Y, "细实线");
                        cv.AddLine(st, c.Y - dr, st, c.Y + dr, "细实线");
                        cv.AddArc(st, c.Y, dr, -Math.PI * 0.5, Math.PI * 0.5, "细实线");
                        anchors[idPrefix + ".actuator"] = new Pt2(st + dr, c.Y);
                    }
                    if (!string.IsNullOrEmpty(tag))
                        cv.AddText(tag, c.X - hw - 3.6 * scale, c.Y, 2.3 * scale, "文字说明");
                    anchors[idPrefix + ".in"] = new Pt2(c.X, c.Y - hl);
                    anchors[idPrefix + ".out"] = new Pt2(c.X, c.Y + hl);
                }
                else
                {
                    bow.Vertices.Add(new Pt2(c.X - hl, c.Y - hw));
                    bow.Vertices.Add(new Pt2(c.X - hl, c.Y + hw));
                    bow.Vertices.Add(new Pt2(c.X + hl, c.Y - hw));
                    bow.Vertices.Add(new Pt2(c.X + hl, c.Y + hw));
                    cv.Add(bow);

                    if (ctrl)
                    {
                        double st = c.Y + 4.8 * scale, dr = 2.6 * scale;
                        cv.AddLine(c.X, c.Y, c.X, st, "细实线");
                        cv.AddLine(c.X - dr, st, c.X + dr, st, "细实线");
                        cv.AddArc(c.X, st, dr, 0.0, Math.PI, "细实线");
                        anchors[idPrefix + ".actuator"] = new Pt2(c.X, st + dr);
                    }
                    if (!string.IsNullOrEmpty(tag))
                        cv.AddText(tag, c.X, c.Y - hw - 2.8 * scale, 2.3 * scale, "文字说明");
                    anchors[idPrefix + ".in"] = new Pt2(c.X - hl, c.Y);
                    anchors[idPrefix + ".out"] = new Pt2(c.X + hl, c.Y);
                }
            }
            else if (type == "chem_instrument" || type == "chem_instrument_bubble")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 180, 220);
                double r = JsonAccessor.Num(comp, "radius", 5.8 * scale);
                string fn = JsonAccessor.Str(comp, "function", "TIC");
                string lp = JsonAccessor.Str(comp, "loopNumber", "101");
                cv.AddCircle(c.X, c.Y, r, "细实线");
                if (JsonAccessor.Bool(comp, "panelMounted", true))
                    cv.AddLine(c.X - r, c.Y, c.X + r, c.Y, "细实线");
                cv.AddText(fn, c.X, c.Y + r * 0.44, 2.2 * scale, "文字说明", "center", 0, true);
                cv.AddText(lp, c.X, c.Y - r * 0.44, 2.2 * scale, "文字说明", "center", 0, true);
                anchors[idPrefix + ".top"] = new Pt2(c.X, c.Y + r);
                anchors[idPrefix + ".bottom"] = new Pt2(c.X, c.Y - r);
                anchors[idPrefix + ".left"] = new Pt2(c.X - r, c.Y);
                anchors[idPrefix + ".right"] = new Pt2(c.X + r, c.Y);
            }
            else if (type == "chem_mixer_tee")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 160, 300);
                double r = JsonAccessor.Num(comp, "radius", 6.0 * scale);
                string tag = JsonAccessor.Str(comp, "tag", "");
                cv.AddCircle(c.X, c.Y, r, eqLayer);
                cv.AddLine(c.X - r, c.Y, c.X + r, c.Y, "细实线");
                cv.AddLine(c.X, c.Y - r, c.X, c.Y + r, "细实线");
                if (!string.IsNullOrEmpty(tag))
                    cv.AddText(tag, c.X, c.Y - r - 2.6 * scale, 2.3 * scale, "文字说明");
                anchors[idPrefix + ".in_default"] = new Pt2(c.X - r, c.Y);
                anchors[idPrefix + ".out_default"] = new Pt2(c.X + r, c.Y);
                anchors[idPrefix + ".left"] = new Pt2(c.X - r, c.Y);
                anchors[idPrefix + ".right"] = new Pt2(c.X + r, c.Y);
                anchors[idPrefix + ".top"] = new Pt2(c.X, c.Y + r);
                anchors[idPrefix + ".bottom"] = new Pt2(c.X, c.Y - r);
                obstacles.Add(new Box2(c.X - r, c.Y - r, c.X + r, c.Y + r));
            }
            else if (type == "chem_decanter")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 240, 260);
                double L = JsonAccessor.Num(comp, "length", 30.0 * scale);
                double D = JsonAccessor.Num(comp, "diameter", 14.0 * scale);
                string tag = JsonAccessor.Str(comp, "tag", "");
                double r = D * 0.5, hw = r * 0.5;
                double x0 = c.X - L * 0.5, x1 = c.X + L * 0.5;
                cv.AddLine(x0, c.Y - r, x1, c.Y - r, eqLayer);
                cv.AddLine(x0, c.Y + r, x1, c.Y + r, eqLayer);
                AddHorizHead(cv, x0, c.Y, hw, r, true, eqLayer);
                AddHorizHead(cv, x1, c.Y, hw, r, false, eqLayer);
                cv.AddLine(c.X + L * 0.1, c.Y - r, c.X + L * 0.1, c.Y + r * 0.35, "细实线");
                cv.AddLine(x0, c.Y, x1, c.Y, "虚线");
                if (!string.IsNullOrEmpty(tag))
                    cv.AddText(tag, c.X, c.Y + r + 3.2 * scale, 2.6 * scale, "文字说明");
                anchors[idPrefix + ".top_in"] = new Pt2(c.X - L * 0.22, c.Y + r);
                anchors[idPrefix + ".bottom_out"] = new Pt2(c.X, c.Y - r);
                anchors[idPrefix + ".top"] = new Pt2(c.X, c.Y + r);
                anchors[idPrefix + ".bottom"] = new Pt2(c.X, c.Y - r);
                anchors[idPrefix + ".left"] = new Pt2(x0 - hw, c.Y);
                anchors[idPrefix + ".right"] = new Pt2(x1 + hw, c.Y);
                obstacles.Add(new Box2(x0 - hw, c.Y - r, x1 + hw, c.Y + r));
            }
            else if (type == "chem_agitated_reactor")
            {
                Pt2 c = JsonAccessor.Pt(comp, "center", 180, 300);
                double D = JsonAccessor.Num(comp, "diameter", 18.0 * scale);
                double H = JsonAccessor.Num(comp, "height", JsonAccessor.Num(comp, "shellHeight", 32.0 * scale));
                string tag = JsonAccessor.Str(comp, "tag", "");
                double r = D * 0.5, head = r * 0.5;
                double y0 = c.Y - H * 0.5, y1 = c.Y + H * 0.5;
                cv.AddRect(c.X - r, y0, c.X + r, y1, eqLayer);
                AddEllipticalHead(cv, c.X, y1, r, head, true, eqLayer);
                AddEllipticalHead(cv, c.X, y0, r, head, false, eqLayer);
                double motY = y1 + head + 4.5 * scale;
                cv.AddLine(c.X, motY - 2.0 * scale, c.X, y0 + H * 0.22, "细实线");
                cv.AddRect(c.X - 2.4 * scale, motY - 2.0 * scale, c.X + 2.4 * scale, motY + 2.0 * scale, "细实线");
                cv.AddLine(c.X - r * 0.55, c.Y - H * 0.12, c.X + r * 0.55, c.Y - H * 0.12, "细实线");
                if (!string.IsNullOrEmpty(tag))
                    cv.AddText(tag, c.X, c.Y + 2.0 * scale, 2.8 * scale, "文字说明");
                anchors[idPrefix + ".left"] = new Pt2(c.X - r, c.Y);
                anchors[idPrefix + ".right"] = new Pt2(c.X + r, c.Y);
                anchors[idPrefix + ".top"] = new Pt2(c.X, y1 + head);
                anchors[idPrefix + ".bottom"] = new Pt2(c.X, y0 - head);
                obstacles.Add(new Box2(c.X - r - 1.5 * scale, y0 - head, c.X + r + 1.5 * scale, y1 + head));
            }
        }

        private static void BuildArchComponent(CadCanvas cv, Dictionary<string, object> comp, double scale, Dictionary<string, Pt2> anchors)
        {
            string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
            string idPrefix = JsonAccessor.Str(comp, "id", "arch");

            if (type == "arch_axis_grid")
            {
                Pt2 origin = JsonAccessor.Pt(comp, "origin", 8000, 10000);
                List<object> rx = JsonAccessor.Arr(comp, "xSpans");
                List<object> ry = JsonAccessor.Arr(comp, "ySpans");

                List<double> xs = new List<double> { origin.X };
                for (int i = 0; i < rx.Count; i++) xs.Add(xs[xs.Count - 1] + Math.Max(1.0, JsonAccessor.ToDouble(rx[i], 3600)));
                List<double> ys = new List<double> { origin.Y };
                for (int j = 0; j < ry.Count; j++) ys.Add(ys[ys.Count - 1] + Math.Max(1.0, JsonAccessor.ToDouble(ry[j], 3300)));

                double minX = xs[0], maxX = xs[xs.Count - 1], minY = ys[0], maxY = ys[ys.Count - 1];
                double ext = 22.0 * scale, br = 4.0 * scale;

                for (int i = 0; i < xs.Count; i++)
                {
                    double x = xs[i];
                    string lab = (i + 1).ToString();
                    cv.AddLine(x, minY - ext, x, maxY + ext, "定位轴线");
                    cv.AddCircle(x, minY - ext - br, br, "细实线");
                    cv.AddText(lab, x, minY - ext - br, 3.0 * scale, "文字说明", "center", 0, true);
                    if (JsonAccessor.Bool(comp, "topBubbles", true))
                    {
                        cv.AddCircle(x, maxY + ext + br, br, "细实线");
                        cv.AddText(lab, x, maxY + ext + br, 3.0 * scale, "文字说明", "center", 0, true);
                    }
                }

                for (int j = 0; j < ys.Count; j++)
                {
                    double y = ys[j];
                    string lab = j < ValidAxisLetters.Length ? ValidAxisLetters[j] : ("Y" + (j + 1));
                    cv.AddLine(minX - ext, y, maxX + ext, y, "定位轴线");
                    cv.AddCircle(minX - ext - br, y, br, "细实线");
                    cv.AddText(lab, minX - ext - br, y, 3.0 * scale, "文字说明", "center", 0, true);
                }

                for (int i = 0; i < xs.Count; i++)
                    for (int j = 0; j < ys.Count; j++)
                        anchors[string.Format("{0}.{1}_{2}", idPrefix, i + 1, j < ValidAxisLetters.Length ? ValidAxisLetters[j] : ("Y" + (j + 1)))] = new Pt2(xs[i], ys[j]);

                if (JsonAccessor.Bool(comp, "autoDimensions", true) && xs.Count >= 2 && ys.Count >= 2)
                {
                    double t1 = 10.5 * scale, t2 = 16.5 * scale;
                    for (int i = 0; i + 1 < xs.Count; i++)
                        DrawArchTickDim(cv, new Pt2(xs[i], minY), new Pt2(xs[i + 1], minY), minY - t1, true, scale);
                    DrawArchTickDim(cv, new Pt2(minX, minY), new Pt2(maxX, minY), minY - t2, true, scale);

                    for (int j = 0; j + 1 < ys.Count; j++)
                        DrawArchTickDim(cv, new Pt2(minX, ys[j]), new Pt2(minX, ys[j + 1]), minX - t1, false, scale);
                    DrawArchTickDim(cv, new Pt2(minX, minY), new Pt2(minX, maxY), minX - t2, false, scale);
                }
            }
            else if (type == "arch_wall_system")
            {
                BuildArchWalls(cv, comp, anchors);
            }
            else if (type == "arch_staircase")
            {
                Pt2 o = JsonAccessor.Pt(comp, "origin", 10000, 10000);
                double w = JsonAccessor.Num(comp, "width", 2600);
                double l = JsonAccessor.Num(comp, "length", 5000);
                int steps = Math.Max(5, JsonAccessor.Int(comp, "steps", 9));
                double gap = w * 0.08, fw = (w - gap) * 0.5, land = l * 0.22, run = l - 2 * land;
                double y0 = o.Y + land;

                cv.AddRect(o.X, o.Y, o.X + w, o.Y + l, "细实线");
                cv.AddRect(o.X + fw, y0, o.X + fw + gap, y0 + run, "细实线");
                double tread = run / steps;
                for (int i = 0; i <= steps; i++)
                {
                    double sy = y0 + i * tread;
                    cv.AddLine(o.X, sy, o.X + fw, sy, "细实线");
                    cv.AddLine(o.X + fw + gap, sy, o.X + w, sy, "细实线");
                }
                double lx = o.X + fw * 0.5, rx = o.X + fw + gap + fw * 0.5;
                cv.AddLine(lx, y0, lx, y0 + run, "细实线");
                cv.AddArrow(new Pt2(lx, y0), new Pt2(lx, y0 + run), 2.4 * scale, "细实线");
                cv.AddText("上", lx, y0 - 2.6 * scale, 2.3 * scale, "文字说明", "center", 0, true);
                cv.AddLine(rx, y0 + run, rx, y0, "细实线");
                cv.AddArrow(new Pt2(rx, y0 + run), new Pt2(rx, y0), 2.4 * scale, "细实线");
                cv.AddText("下", rx, y0 + run + 2.6 * scale, 2.3 * scale, "文字说明", "center", 0, true);
            }
            else if (type == "arch_room_tag")
            {
                Pt2 pos = JsonAccessor.Pt(comp, "center", 12000, 12000);
                string name = JsonAccessor.Str(comp, "name", "");
                string area = JsonAccessor.Str(comp, "area", "");
                string elev = JsonAccessor.Str(comp, "elevation", "");
                cv.AddText(name, pos.X, pos.Y + 2.5 * scale, 3.2 * scale, "文字说明", "center", 0, true);
                if (!string.IsNullOrEmpty(area))
                    cv.AddText(area, pos.X, pos.Y - 2.2 * scale, 2.4 * scale, "文字说明", "center", 0, true);
                if (!string.IsNullOrEmpty(elev))
                {
                    double ey = pos.Y - 11.2 * scale, h = 2.6 * scale;
                    cv.AddLine(pos.X - 6 * scale, ey, pos.X + 9 * scale, ey, "细实线", true);
                    cv.AddLine(pos.X - 3.5 * scale, ey + h, pos.X - 3.5 * scale - h, ey + h, "细实线", true);
                    cv.AddLine(pos.X - 3.5 * scale - h, ey + h, pos.X - 3.5 * scale - h * 0.5, ey, "细实线", true);
                    cv.AddLine(pos.X - 3.5 * scale, ey + h, pos.X - 3.5 * scale - h * 0.5, ey, "细实线", true);
                    cv.AddLine(pos.X - 3.5 * scale, ey + h, pos.X + 8.5 * scale, ey + h, "细实线", true);
                    cv.AddText(elev, pos.X + 2.8 * scale, ey + h + 2.0 * scale, 2.1 * scale, "文字说明", "center", 0, true);
                }
            }
        }

        private class SArchWall
        {
            public string Id;
            public Pt2 Start;
            public Pt2 End;
            public double Thickness;
            public List<CutSpan> Cuts = new List<CutSpan>();
        }

        private struct CutSpan
        {
            public double T0;
            public double T1;
            public bool Cap;
        }

        private static void BuildArchWalls(CadCanvas cv, Dictionary<string, object> comp, Dictionary<string, Pt2> anchors)
        {
            double defT = JsonAccessor.Num(comp, "defaultThickness", 240.0);
            List<Dictionary<string, object>> rawW = JsonAccessor.ObjArr(comp, "walls");
            List<SArchWall> walls = new List<SArchWall>();
            Dictionary<string, SArchWall> map = new Dictionary<string, SArchWall>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < rawW.Count; i++)
            {
                SArchWall w = new SArchWall
                {
                    Id = JsonAccessor.Str(rawW[i], "id", "W" + (i + 1)),
                    Start = ResolvePt(rawW[i], "start", "startAnchor", anchors, new Pt2(0, 0)),
                    End = ResolvePt(rawW[i], "end", "endAnchor", anchors, new Pt2(100, 0)),
                    Thickness = Math.Max(1.0, JsonAccessor.Num(rawW[i], "thickness", defT))
                };
                if (w.Start.DistanceTo(w.End) < 1e-3) continue;
                walls.Add(w);
                map[w.Id] = w;
            }

            List<Dictionary<string, object>> doors = JsonAccessor.ObjArr(comp, "doors");
            for (int i = 0; i < doors.Count; i++)
            {
                SArchWall w;
                if (!map.TryGetValue(JsonAccessor.Str(doors[i], "wallId", ""), out w)) continue;
                double wl = w.Start.DistanceTo(w.End);
                double dw = JsonAccessor.Num(doors[i], "width", 900.0);
                double off = JsonAccessor.Num(doors[i], "offset", wl * 0.5);
                w.Cuts.Add(new CutSpan { T0 = Math.Max(0, off - dw * 0.5), T1 = Math.Min(wl, off + dw * 0.5), Cap = true });
            }

            List<Dictionary<string, object>> wins = JsonAccessor.ObjArr(comp, "windows");
            for (int i = 0; i < wins.Count; i++)
            {
                SArchWall w;
                if (!map.TryGetValue(JsonAccessor.Str(wins[i], "wallId", ""), out w)) continue;
                double wl = w.Start.DistanceTo(w.End);
                double ww = JsonAccessor.Num(wins[i], "width", 1500.0);
                double off = JsonAccessor.Num(wins[i], "offset", wl * 0.5);
                w.Cuts.Add(new CutSpan { T0 = Math.Max(0, off - ww * 0.5), T1 = Math.Min(wl, off + ww * 0.5), Cap = true });
            }

            for (int i = 0; i < walls.Count; i++)
            {
                SArchWall w = walls[i];
                double len = w.Start.DistanceTo(w.End);
                double ux = (w.End.X - w.Start.X) / len, uy = (w.End.Y - w.Start.Y) / len;
                double nx = -uy, ny = ux, ht = w.Thickness * 0.5;

                EmitClippedWallSide(cv, w, walls, i, +ht, ux, uy, nx, ny);
                EmitClippedWallSide(cv, w, walls, i, -ht, ux, uy, nx, ny);

                for (int c = 0; c < w.Cuts.Count; c++)
                {
                    CutSpan iv = w.Cuts[c];
                    if (!iv.Cap) continue;
                    if (iv.T0 > 0.05)
                    {
                        double px = w.Start.X + ux * iv.T0, py = w.Start.Y + uy * iv.T0;
                        cv.AddLine(px - nx * ht, py - ny * ht, px + nx * ht, py + ny * ht, "墙体线");
                    }
                    if (iv.T1 < len - 0.05)
                    {
                        double px = w.Start.X + ux * iv.T1, py = w.Start.Y + uy * iv.T1;
                        cv.AddLine(px - nx * ht, py - ny * ht, px + nx * ht, py + ny * ht, "墙体线");
                    }
                }
            }

            for (int i = 0; i < doors.Count; i++)
            {
                SArchWall w;
                if (!map.TryGetValue(JsonAccessor.Str(doors[i], "wallId", ""), out w)) continue;
                double len = w.Start.DistanceTo(w.End);
                double ux = (w.End.X - w.Start.X) / len, uy = (w.End.Y - w.Start.Y) / len;
                double nx = -uy, ny = ux;
                double dw = JsonAccessor.Num(doors[i], "width", 900.0);
                double off = JsonAccessor.Num(doors[i], "offset", len * 0.5);
                bool dbl = JsonAccessor.Bool(doors[i], "doubleLeaf", false);
                double sgn = JsonAccessor.Num(doors[i], "swingNormalSign", 1.0) >= 0 ? 1.0 : -1.0;
                bool startHinge = !string.Equals(JsonAccessor.Str(doors[i], "hingeSide", "start"), "end", StringComparison.OrdinalIgnoreCase);

                double d0 = off - dw * 0.5, d1 = off + dw * 0.5;
                double baseAng = Math.Atan2(uy, ux);
                double openAng = sgn > 0 ? (baseAng + Math.PI * 0.5) : (baseAng - Math.PI * 0.5);

                if (!dbl)
                {
                    double ht = startHinge ? d0 : d1;
                    double hx = w.Start.X + ux * ht, hy = w.Start.Y + uy * ht;
                    cv.AddLine(hx, hy, hx + nx * sgn * dw, hy + ny * sgn * dw, "门窗构件");
                    AddQuarterArc(cv, hx, hy, dw, startHinge ? baseAng : (baseAng + Math.PI), openAng, "细实线");
                }
                else
                {
                    double hw = dw * 0.5;
                    double h1x = w.Start.X + ux * d0, h1y = w.Start.Y + uy * d0;
                    double h2x = w.Start.X + ux * d1, h2y = w.Start.Y + uy * d1;
                    cv.AddLine(h1x, h1y, h1x + nx * sgn * hw, h1y + ny * sgn * hw, "门窗构件");
                    cv.AddLine(h2x, h2y, h2x + nx * sgn * hw, h2y + ny * sgn * hw, "门窗构件");
                    AddQuarterArc(cv, h1x, h1y, hw, baseAng, openAng, "细实线");
                    AddQuarterArc(cv, h2x, h2y, hw, baseAng + Math.PI, openAng, "细实线");
                }
            }

            for (int i = 0; i < wins.Count; i++)
            {
                SArchWall w;
                if (!map.TryGetValue(JsonAccessor.Str(wins[i], "wallId", ""), out w)) continue;
                double len = w.Start.DistanceTo(w.End);
                double ux = (w.End.X - w.Start.X) / len, uy = (w.End.Y - w.Start.Y) / len;
                double nx = -uy, ny = ux, ht = w.Thickness * 0.5;
                double ww = JsonAccessor.Num(wins[i], "width", 1500.0);
                double off = JsonAccessor.Num(wins[i], "offset", len * 0.5);
                double d0 = off - ww * 0.5, d1 = off + ww * 0.5;
                double[] offs = new double[] { -ht, -ht * 0.22, ht * 0.22, ht };
                for (int k = 0; k < 4; k++)
                {
                    cv.AddLine(w.Start.X + ux * d0 + nx * offs[k], w.Start.Y + uy * d0 + ny * offs[k],
                               w.Start.X + ux * d1 + nx * offs[k], w.Start.Y + uy * d1 + ny * offs[k],
                               (k == 0 || k == 3) ? "细实线" : "门窗构件");
                }
            }
        }

        private static void EmitClippedWallSide(CadCanvas cv, SArchWall w, List<SArchWall> all, int selfIdx, double normOff, double ux, double uy, double nx, double ny)
        {
            double len = w.Start.DistanceTo(w.End);
            double sx = w.Start.X + nx * normOff, sy = w.Start.Y + ny * normOff;
            double tMin = 0.0, tMax = len;

            for (int k = 0; k < all.Count; k++)
            {
                if (k == selfIdx) continue;
                SArchWall o = all[k];
                double dot = Math.Abs(ux * (o.End.X - o.Start.X) + uy * (o.End.Y - o.Start.Y)) / o.Start.DistanceTo(o.End);
                if (dot > 0.25) continue;
                if (w.Start.DistanceTo(o.Start) < 1.0 || w.Start.DistanceTo(o.End) < 1.0) tMin = -o.Thickness * 0.5;
                if (w.End.DistanceTo(o.Start) < 1.0 || w.End.DistanceTo(o.End) < 1.0) tMax = len + o.Thickness * 0.5;
            }

            List<CutSpan> cuts = new List<CutSpan>(w.Cuts);
            for (int k = 0; k < all.Count; k++)
            {
                if (k == selfIdx) continue;
                SArchWall o = all[k];
                double oLen = o.Start.DistanceTo(o.End);
                double oux = (o.End.X - o.Start.X) / oLen, ouy = (o.End.Y - o.Start.Y) / oLen;
                double denom = ux * ouy - uy * oux;
                if (Math.Abs(denom) < 0.7) continue;
                double dx = o.Start.X - sx, dy = o.Start.Y - sy;
                double tCross = (dx * ouy - dy * oux) / denom;
                double sCross = (dx * uy - dy * ux) / denom;
                if (sCross >= -w.Thickness * 0.5 - 0.5 && sCross <= oLen + w.Thickness * 0.5 + 0.5)
                {
                    double ho = o.Thickness * 0.5;
                    if (tCross >= tMin - ho && tCross <= tMax + ho)
                        cuts.Add(new CutSpan { T0 = tCross - ho, T1 = tCross + ho, Cap = false });
                }
            }

            cuts.Sort(delegate(CutSpan a, CutSpan b) { return a.T0.CompareTo(b.T0); });
            double cur = tMin;
            for (int i = 0; i < cuts.Count; i++)
            {
                if (cuts[i].T1 <= cur) continue;
                if (cuts[i].T0 > cur + 0.05)
                {
                    double se = Math.Min(tMax, cuts[i].T0);
                    if (se > cur + 0.05)
                        cv.AddLine(sx + ux * cur, sy + uy * cur, sx + ux * se, sy + uy * se, "墙体线");
                }
                cur = Math.Max(cur, cuts[i].T1);
                if (cur >= tMax) break;
            }
            if (tMax > cur + 0.05)
                cv.AddLine(sx + ux * cur, sy + uy * cur, sx + ux * tMax, sy + uy * tMax, "墙体线");
        }

        private static void BuildMathCurve(CadCanvas cv, Dictionary<string, object> spec, double scale)
        {
            string ct = JsonAccessor.Str(spec, "curveType", "sine").ToLowerInvariant();
            string layer = JsonAccessor.Str(spec, "layer", "粗实线");
            Pt2 origin = JsonAccessor.Pt(spec, "origin", 0, 0);

            if (ct == "involute_gear")
            {
                cv.Add(CreateInvoluteGear(origin.X, origin.Y, JsonAccessor.Num(spec, "module", 3.0), Math.Max(8, JsonAccessor.Int(spec, "teeth", 24)), 20.0, layer));
                return;
            }
            if (ct == "tpms_gyroid_section")
            {
                double size = JsonAccessor.Num(spec, "size", 50.0);
                double periods = JsonAccessor.Num(spec, "periods", 2.0);
                double zNorm = JsonAccessor.Num(spec, "zSlice", 0.22);
                double iso = JsonAccessor.Num(spec, "isoLevel", 0.0);
                int n = Math.Max(24, Math.Min(160, JsonAccessor.Int(spec, "resolution", 80)));
                double k = 2.0 * Math.PI * periods / size;
                double zv = zNorm * 2.0 * Math.PI;
                double step = size / n;
                double[,] f = new double[n + 1, n + 1];
                for (int i = 0; i <= n; i++)
                {
                    double x = i * step;
                    for (int j = 0; j <= n; j++)
                    {
                        double y = j * step;
                        f[i, j] = Math.Sin(k * x) * Math.Cos(k * y) + Math.Sin(k * y) * Math.Cos(zv) + Math.Sin(zv) * Math.Cos(k * x) - iso;
                    }
                }
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        double v00 = f[i, j], v10 = f[i + 1, j], v11 = f[i + 1, j + 1], v01 = f[i, j + 1];
                        double x0 = origin.X + i * step, x1 = origin.X + (i + 1) * step;
                        double y0 = origin.Y + j * step, y1 = origin.Y + (j + 1) * step;
                        List<Pt2> ep = new List<Pt2>(4);
                        if ((v00 >= 0) != (v10 >= 0)) ep.Add(new Pt2(LerpZ(x0, x1, v00, v10), y0));
                        if ((v10 >= 0) != (v11 >= 0)) ep.Add(new Pt2(x1, LerpZ(y0, y1, v10, v11)));
                        if ((v11 >= 0) != (v01 >= 0)) ep.Add(new Pt2(LerpZ(x1, x0, v11, v01), y1));
                        if ((v01 >= 0) != (v00 >= 0)) ep.Add(new Pt2(x0, LerpZ(y1, y0, v01, v00)));
                        if (ep.Count == 2) cv.AddLine(ep[0].X, ep[0].Y, ep[1].X, ep[1].Y, layer);
                    }
                }
                cv.AddRect(origin.X, origin.Y, origin.X + size, origin.Y + size, "细实线");
                return;
            }

            int samples = Math.Max(16, JsonAccessor.Int(spec, "samples", 100));
            CadPolyline pl = new CadPolyline { Layer = layer };
            if (ct == "sine" || ct == "corrugated")
            {
                double len = JsonAccessor.Num(spec, "length", 100.0), amp = JsonAccessor.Num(spec, "amplitude", 8.0), waves = JsonAccessor.Num(spec, "waves", 4.0);
                for (int i = 0; i <= samples; i++)
                {
                    double u = (double)i / samples;
                    pl.Vertices.Add(new Pt2(origin.X + u * len, origin.Y + amp * Math.Sin(u * waves * 2.0 * Math.PI)));
                }
            }
            else if (ct == "archimedean_spiral")
            {
                double r0 = JsonAccessor.Num(spec, "rStart", 5.0), pitch = JsonAccessor.Num(spec, "pitch", 12.0), turns = JsonAccessor.Num(spec, "turns", 2.5);
                for (int i = 0; i <= samples; i++)
                {
                    double th = turns * 2.0 * Math.PI * i / samples;
                    double r = r0 + (pitch / (2.0 * Math.PI)) * th;
                    pl.Vertices.Add(new Pt2(origin.X + r * Math.Cos(th), origin.Y + r * Math.Sin(th)));
                }
            }
            if (pl.Vertices.Count >= 2) cv.Add(pl);
        }

        private static void BuildPrimitive(CadCanvas cv, Dictionary<string, object> spec, double scale, Dictionary<string, Pt2> anchors)
        {
            string type = JsonAccessor.Str(spec, "type", "line").ToLowerInvariant();
            string layer = JsonAccessor.Str(spec, "layer", "粗实线");

            if (type == "line")
            {
                Pt2 a = ResolvePt(spec, "start", "startAnchor", anchors, new Pt2(0, 0));
                Pt2 b = ResolvePt(spec, "end", "endAnchor", anchors, new Pt2(10, 0));
                cv.AddLine(a.X, a.Y, b.X, b.Y, layer);
            }
            else if (type == "polyline")
            {
                List<Pt2> pts = JsonAccessor.Pts(spec, "points");
                if (pts.Count >= 2)
                {
                    CadPolyline pl = new CadPolyline { Layer = layer, Closed = JsonAccessor.Bool(spec, "closed", false), ConstantWidth = JsonAccessor.Num(spec, "width", 0.0) };
                    pl.Vertices.AddRange(pts);
                    cv.Add(pl);
                }
            }
            else if (type == "rectangle" || type == "rect")
            {
                Pt2 mn = JsonAccessor.Pt(spec, "min", 0, 0), mx = JsonAccessor.Pt(spec, "max", 10, 10);
                if (spec.ContainsKey("center"))
                {
                    Pt2 c = JsonAccessor.Pt(spec, "center", 0, 0);
                    double rw = JsonAccessor.Num(spec, "width", 20.0), rh = JsonAccessor.Num(spec, "height", 10.0);
                    mn = new Pt2(c.X - rw * 0.5, c.Y - rh * 0.5);
                    mx = new Pt2(c.X + rw * 0.5, c.Y + rh * 0.5);
                }
                cv.AddRect(mn.X, mn.Y, mx.X, mx.Y, layer, JsonAccessor.Num(spec, "lineWidth", 0.0));
            }
            else if (type == "circle")
            {
                Pt2 c = ResolvePt(spec, "center", "centerAnchor", anchors, new Pt2(0, 0));
                double r = JsonAccessor.Num(spec, "radius", JsonAccessor.Num(spec, "diameter", 10.0) * 0.5);
                cv.AddCircle(c.X, c.Y, r, layer);
            }
            else if (type == "arc")
            {
                Pt2 c = ResolvePt(spec, "center", "centerAnchor", anchors, new Pt2(0, 0));
                cv.AddArc(c.X, c.Y, JsonAccessor.Num(spec, "radius", 10.0), JsonAccessor.Num(spec, "startAngle", 0.0) * Math.PI / 180.0, JsonAccessor.Num(spec, "endAngle", 90.0) * Math.PI / 180.0, layer);
            }
            else if (type == "section_hatch" || type == "hatch")
            {
                List<Pt2> pts = JsonAccessor.Pts(spec, "points");
                if (pts.Count >= 3)
                {
                    AddPolygonSectionLines(cv, pts, JsonAccessor.Num(spec, "pitch", 3.0 * scale), JsonAccessor.Num(spec, "angle", 45.0) * Math.PI / 180.0);
                    if (JsonAccessor.Bool(spec, "drawBoundary", false))
                    {
                        CadPolyline pl = new CadPolyline { Layer = layer, Closed = true };
                        pl.Vertices.AddRange(pts);
                        cv.Add(pl);
                    }
                }
            }
            else if (type == "text" || type == "mtext")
            {
                Pt2 pos = ResolvePt(spec, "position", "anchor", anchors, new Pt2(0, 0));
                string align = JsonAccessor.Str(spec, "align", "left").ToLowerInvariant();
                cv.AddText(
                    JsonAccessor.Str(spec, "text", ""),
                    pos.X, pos.Y,
                    JsonAccessor.Num(spec, "height", 3.2 * scale),
                    string.IsNullOrEmpty(JsonAccessor.Str(spec, "layer", "")) ? "文字说明" : layer,
                    align,
                    JsonAccessor.Num(spec, "rotation", 0.0) * Math.PI / 180.0);
            }
            else if (type == "block_insert")
            {
                string bn = JsonAccessor.Str(spec, "blockName", "");
                Pt2 pos = ResolvePt(spec, "position", "anchor", anchors, new Pt2(0, 0));
                cv.Add(new CadBlockInsert
                {
                    BlockName = bn,
                    Position = pos,
                    Layer = layer,
                    ScaleFactor = JsonAccessor.Num(spec, "scale", 1.0),
                    RotationRad = JsonAccessor.Num(spec, "rotation", 0.0) * Math.PI / 180.0
                });
            }
        }

        private static void BuildSmartRoutes(CadCanvas cv, List<Dictionary<string, object>> routes, double scale, Dictionary<string, Pt2> anchors, List<Box2> obstacles)
        {
            if (routes == null || routes.Count == 0) return;
            List<CadLine> verticals = new List<CadLine>();
            double jumpR = 1.8 * scale;

            List<List<Pt2>> allPts = new List<List<Pt2>>(routes.Count);
            List<string> allLayers = new List<string>(routes.Count);
            List<bool> allSig = new List<bool>(routes.Count);

            for (int rIdx = 0; rIdx < routes.Count; rIdx++)
            {
                Dictionary<string, object> rt = routes[rIdx];
                string layer = cv.ResolveLayer(JsonAccessor.Str(rt, "layer", "工艺主物料线"));
                bool isSig = (layer == "仪表控制线");
                Pt2 start = ResolvePt(rt, "from", "fromAnchor", anchors, new Pt2(0, 0));
                Pt2 end = ResolvePt(rt, "to", "toAnchor", anchors, new Pt2(50, 50));
                List<Pt2> wps = JsonAccessor.Pts(rt, "waypoints");

                List<Pt2> pts = new List<Pt2>();
                pts.Add(start);
                if (wps.Count > 0)
                {
                    pts.AddRange(wps);
                    pts.Add(end);
                }
                else if (Math.Abs(start.X - end.X) > 0.2 && Math.Abs(start.Y - end.Y) > 0.2)
                {
                    double midX = (start.X + end.X) * 0.5;
                    List<Pt2> zPath = new List<Pt2> { start, new Pt2(midX, start.Y), new Pt2(midX, end.Y), end };
                    List<Pt2> hv = new List<Pt2> { start, new Pt2(end.X, start.Y), end };
                    List<Pt2> vh = new List<Pt2> { start, new Pt2(start.X, end.Y), end };
                    double maxObsY = Math.Max(start.Y, end.Y) + 8.0 * scale;
                    for (int k = 0; k < obstacles.Count; k++)
                    {
                        if (obstacles[k].MaxY + 8.0 * scale > maxObsY &&
                            obstacles[k].MaxX >= Math.Min(start.X, end.X) - 6.0 * scale &&
                            obstacles[k].MinX <= Math.Max(start.X, end.X) + 6.0 * scale)
                            maxObsY = obstacles[k].MaxY + 8.0 * scale;
                    }
                    List<Pt2> detourTop = new List<Pt2> { start, new Pt2(start.X, maxObsY), new Pt2(end.X, maxObsY), end };
                    double detX = Math.Max(start.X, end.X) + 12.0 * scale;
                    List<Pt2> detourRight = new List<Pt2> { start, new Pt2(detX, start.Y), new Pt2(detX, end.Y), end };

                    List<List<Pt2>> cands = new List<List<Pt2>> { zPath, hv, vh, detourTop, detourRight };
                    pts = cands[0];
                    int bestHits = CountObsHits(pts, obstacles);
                    for (int ci = 1; ci < cands.Count && bestHits > 0; ci++)
                    {
                        int h = CountObsHits(cands[ci], obstacles);
                        if (h < bestHits) { bestHits = h; pts = cands[ci]; }
                    }
                }
                else
                {
                    pts.Add(end);
                }

                allPts.Add(pts);
                allLayers.Add(layer);
                allSig.Add(isSig);

                for (int s = 0; s + 1 < pts.Count; s++)
                {
                    Pt2 p0 = pts[s], p1 = pts[s + 1];
                    if (p0.DistanceTo(p1) < 0.05) continue;
                    bool vert = Math.Abs(p0.X - p1.X) < 0.5 && Math.Abs(p0.Y - p1.Y) > 0.5;
                    bool horiz = Math.Abs(p0.Y - p1.Y) < 0.5 && Math.Abs(p0.X - p1.X) > 0.5;

                    if (vert)
                    {
                        CadLine vl = cv.AddLine(p0.X, p0.Y, p1.X, p1.Y, layer);
                        if (!isSig) verticals.Add(vl);
                    }
                    else if (!horiz || isSig)
                    {
                        cv.AddLine(p0.X, p0.Y, p1.X, p1.Y, layer);
                    }
                }
            }

            for (int rIdx = 0; rIdx < routes.Count; rIdx++)
            {
                Dictionary<string, object> rt = routes[rIdx];
                List<Pt2> pts = allPts[rIdx];
                string layer = allLayers[rIdx];
                bool isSig = allSig[rIdx];

                if (!isSig)
                {
                    for (int s = 0; s + 1 < pts.Count; s++)
                    {
                        Pt2 p0 = pts[s], p1 = pts[s + 1];
                        if (p0.DistanceTo(p1) < 0.05) continue;
                        bool horiz = Math.Abs(p0.Y - p1.Y) < 0.5 && Math.Abs(p0.X - p1.X) > 0.5;
                        if (!horiz) continue;

                        double minX = Math.Min(p0.X, p1.X), maxX = Math.Max(p0.X, p1.X), y = p0.Y;
                        List<double> cxs = new List<double>();
                        for (int v = 0; v < verticals.Count; v++)
                        {
                            double vx = verticals[v].Start.X;
                            double vy0 = Math.Min(verticals[v].Start.Y, verticals[v].End.Y);
                            double vy1 = Math.Max(verticals[v].Start.Y, verticals[v].End.Y);
                            if (vx > minX + jumpR * 1.6 && vx < maxX - jumpR * 1.6 && y > vy0 + jumpR * 1.2 && y < vy1 - jumpR * 1.2)
                                cxs.Add(vx);
                        }
                        cxs.Sort();
                        double cur = minX;
                        for (int c = 0; c < cxs.Count; c++)
                        {
                            if (cxs[c] - jumpR > cur + 0.1)
                            {
                                cv.AddLine(cur, y, cxs[c] - jumpR, y, layer);
                                cv.AddArc(cxs[c], y, jumpR, 0.0, Math.PI, layer);
                                cur = cxs[c] + jumpR;
                            }
                        }
                        if (maxX > cur + 0.05) cv.AddLine(cur, y, maxX, y, layer);
                    }
                }

                if (JsonAccessor.Bool(rt, "flowArrow", !isSig) && pts.Count >= 2)
                {
                    Pt2 prev = pts[pts.Count - 2], last = pts[pts.Count - 1];
                    if (prev.DistanceTo(last) > 3.5 * scale)
                        cv.AddArrow(prev, last, 3.2 * scale, layer);
                }

                string label = JsonAccessor.Str(rt, "label", "");
                if (!string.IsNullOrEmpty(label) && pts.Count >= 2)
                {
                    int bi = 0; double bl = -1;
                    for (int s = 0; s + 1 < pts.Count; s++)
                    {
                        double d = pts[s].DistanceTo(pts[s + 1]);
                        if (d > bl) { bl = d; bi = s; }
                    }
                    Pt2 a = pts[bi], b = pts[bi + 1];
                    bool sh = Math.Abs(a.X - b.X) >= Math.Abs(a.Y - b.Y);
                    cv.AddText(label, (a.X + b.X) * 0.5 + (sh ? 0 : 4.2 * scale), (a.Y + b.Y) * 0.5 + (sh ? 3.2 * scale : 0), 2.4 * scale, "文字说明");
                }
            }
        }

        private static void BuildAnnotation(CadCanvas cv, Dictionary<string, object> ann, double scale, string domainStyle, Dictionary<string, Pt2> anchors)
        {
            string type = JsonAccessor.Str(ann, "type", "linear_dim").ToLowerInvariant();
            if (type == "roughness") { DrawSurfaceRoughness(cv, ann, scale); return; }
            if (type == "gdt_frame") { DrawGdtFrame(cv, ann, scale); return; }

            if (type == "linear_dim")
            {
                Pt2 p1 = ResolvePt(ann, "p1", "p1Anchor", anchors, new Pt2(0, 0));
                Pt2 p2 = ResolvePt(ann, "p2", "p2Anchor", anchors, new Pt2(50, 0));
                string dir = JsonAccessor.Str(ann, "direction", "auto").ToLowerInvariant();
                double off = JsonAccessor.Num(ann, "offset", 12.0 * scale);
                bool horiz = dir == "horizontal" || (dir == "auto" && Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y));
                string txtOverride = JsonAccessor.Str(ann, "text", "").Replace("%%c", "Φ");
                string prefix = JsonAccessor.Str(ann, "prefix", "").Replace("%%c", "Φ");
                string tol = JsonAccessor.Str(ann, "tolerance", "");

                double gap = 1.5 * scale, extOver = 2.0 * scale, arrowLen = 2.8 * scale;

                if (horiz)
                {
                    double yDim = (off >= 0 ? Math.Max(p1.Y, p2.Y) : Math.Min(p1.Y, p2.Y)) + off;
                    double s1 = yDim >= p1.Y ? 1.0 : -1.0, s2 = yDim >= p2.Y ? 1.0 : -1.0;
                    cv.AddLine(p1.X, p1.Y + s1 * gap, p1.X, yDim + s1 * extOver, "尺寸标注", true);
                    cv.AddLine(p2.X, p2.Y + s2 * gap, p2.X, yDim + s2 * extOver, "尺寸标注", true);
                    cv.AddLine(p1.X, yDim, p2.X, yDim, "尺寸标注", true);

                    double span = Math.Abs(p2.X - p1.X);
                    Pt2 left = p1.X <= p2.X ? new Pt2(p1.X, yDim) : new Pt2(p2.X, yDim);
                    Pt2 right = p1.X <= p2.X ? new Pt2(p2.X, yDim) : new Pt2(p1.X, yDim);
                    if (span >= arrowLen * 2.6)
                    {
                        cv.AddArrow(right, left, arrowLen, "尺寸标注");
                        cv.AddArrow(left, right, arrowLen, "尺寸标注");
                    }
                    string label = !string.IsNullOrEmpty(txtOverride) ? txtOverride : string.Format("{0}{1:0.##}{2}", prefix, span, string.IsNullOrEmpty(tol) ? "" : (" " + tol));
                    cv.AddText(label, (left.X + right.X) * 0.5, yDim + 2.2 * scale, 2.8 * scale, "尺寸标注", "center", 0, true);
                }
                else
                {
                    double xDim = (off >= 0 ? Math.Max(p1.X, p2.X) : Math.Min(p1.X, p2.X)) + off;
                    double s1 = xDim >= p1.X ? 1.0 : -1.0, s2 = xDim >= p2.X ? 1.0 : -1.0;
                    cv.AddLine(p1.X + s1 * gap, p1.Y, xDim + s1 * extOver, p1.Y, "尺寸标注", true);
                    cv.AddLine(p2.X + s2 * gap, p2.Y, xDim + s2 * extOver, p2.Y, "尺寸标注", true);
                    cv.AddLine(xDim, p1.Y, xDim, p2.Y, "尺寸标注", true);

                    double span = Math.Abs(p2.Y - p1.Y);
                    Pt2 bot = p1.Y <= p2.Y ? new Pt2(xDim, p1.Y) : new Pt2(xDim, p2.Y);
                    Pt2 top = p1.Y <= p2.Y ? new Pt2(xDim, p2.Y) : new Pt2(xDim, p1.Y);
                    if (span >= arrowLen * 2.6)
                    {
                        cv.AddArrow(top, bot, arrowLen, "尺寸标注");
                        cv.AddArrow(bot, top, arrowLen, "尺寸标注");
                    }
                    string label = !string.IsNullOrEmpty(txtOverride) ? txtOverride : string.Format("{0}{1:0.##}{2}", prefix, span, string.IsNullOrEmpty(tol) ? "" : (" " + tol));
                    cv.AddText(label, xDim - 2.3 * scale, (bot.Y + top.Y) * 0.5, 2.8 * scale, "尺寸标注", "center", Math.PI * 0.5, true);
                }
            }
            else if (type == "diameter_dim" || type == "radial_dim")
            {
                Pt2 c = ResolvePt(ann, "center", "centerAnchor", anchors, new Pt2(0, 0));
                double r = Math.Max(0.5, JsonAccessor.Num(ann, "radius", JsonAccessor.Num(ann, "diameter", 20.0) * 0.5));
                double ang = JsonAccessor.Num(ann, "angle", 40.0) * Math.PI / 180.0;
                double lead = JsonAccessor.Num(ann, "leaderLength", 9.0 * scale);
                Pt2 edge = new Pt2(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang));
                Pt2 knee = new Pt2(edge.X + lead * Math.Cos(ang), edge.Y + lead * Math.Sin(ang));
                double shelfDir = Math.Cos(ang) >= 0 ? 1.0 : -1.0;
                string txt = JsonAccessor.Str(ann, "text", type == "diameter_dim" ? string.Format("Φ{0:0.##}", r * 2) : string.Format("R{0:0.##}", r)).Replace("%%c", "Φ");

                cv.AddLine(c.X, c.Y, knee.X, knee.Y, "尺寸标注", true);
                cv.AddLine(knee.X, knee.Y, knee.X + shelfDir * 11 * scale, knee.Y, "尺寸标注", true);
                cv.AddArrow(knee, edge, 2.8 * scale, "尺寸标注");
                cv.AddText(txt, knee.X + shelfDir * 5.5 * scale, knee.Y + 2.2 * scale, 2.7 * scale, "尺寸标注", "center", 0, true);
            }
            else if (type == "leader")
            {
                Pt2 tip = ResolvePt(ann, "target", "targetAnchor", anchors, new Pt2(0, 0));
                Pt2 land = ResolvePt(ann, "landing", "landingAnchor", anchors, new Pt2(tip.X + 12 * scale, tip.Y + 10 * scale));
                string txt = JsonAccessor.Str(ann, "text", "");
                double dir = land.X >= tip.X ? 1.0 : -1.0;
                double sw = Math.Max(10 * scale, (txt.Length * 2.4 + 3) * scale);
                cv.AddLine(tip.X, tip.Y, land.X, land.Y, "细实线", true);
                cv.AddLine(land.X, land.Y, land.X + dir * sw, land.Y, "细实线", true);
                cv.AddArrow(land, tip, 2.8 * scale, "细实线");
                if (!string.IsNullOrEmpty(txt))
                    cv.AddText(txt, land.X + dir * sw * 0.5, land.Y + 2.2 * scale, 2.6 * scale, "文字说明", "center", 0, true);
            }
        }

        public static Dictionary<string, object> ApplySurgicalOperations(CadCanvas cv, Dictionary<string, object> req)
        {
            List<Dictionary<string, object>> ops = JsonAccessor.ObjArr(req, "operations");
            int modCount = 0, addCount = 0, delCount = 0;

            for (int i = 0; i < ops.Count; i++)
            {
                Dictionary<string, object> op = ops[i];
                string act = JsonAccessor.Str(op, "action", "").ToLowerInvariant();
                List<CadEntity> targets = SelectEntities(cv, op);

                if (act == "move")
                {
                    Pt2 d = JsonAccessor.Pt(op, "delta", 0, 0);
                    for (int k = 0; k < targets.Count; k++) { targets[k].Translate(d.X, d.Y); modCount++; }
                }
                else if (act == "copy")
                {
                    Pt2 d = JsonAccessor.Pt(op, "delta", 20, 0);
                    for (int k = 0; k < targets.Count; k++) { CadEntity cl = targets[k].Clone(); cl.Translate(d.X, d.Y); cv.Add(cl); addCount++; }
                }
                else if (act == "rotate")
                {
                    Pt2 bp = JsonAccessor.Pt(op, "basePoint", 0, 0);
                    double rad = JsonAccessor.Num(op, "angle", 90.0) * Math.PI / 180.0;
                    for (int k = 0; k < targets.Count; k++) { targets[k].Rotate(bp, rad); modCount++; }
                }
                else if (act == "scale")
                {
                    Pt2 bp = JsonAccessor.Pt(op, "basePoint", 0, 0);
                    double f = Math.Max(0.001, JsonAccessor.Num(op, "factor", 1.0));
                    for (int k = 0; k < targets.Count; k++) { targets[k].Scale(bp, f); modCount++; }
                }
                else if (act == "array_rect")
                {
                    int rows = Math.Max(1, JsonAccessor.Int(op, "rows", 2)), cols = Math.Max(1, JsonAccessor.Int(op, "columns", 2));
                    double rs = JsonAccessor.Num(op, "rowSpacing", 30.0), cs = JsonAccessor.Num(op, "columnSpacing", 30.0);
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < cols; c++)
                        {
                            if (r == 0 && c == 0) continue;
                            for (int k = 0; k < targets.Count; k++) { CadEntity cl = targets[k].Clone(); cl.Translate(c * cs, r * rs); cv.Add(cl); addCount++; }
                        }
                }
                else if (act == "modify_properties")
                {
                    string nl = JsonAccessor.Str(op, "layer", "");
                    for (int k = 0; k < targets.Count; k++)
                    {
                        if (!string.IsNullOrEmpty(nl)) targets[k].Layer = cv.ResolveLayer(nl);
                        modCount++;
                    }
                }
                else if (act == "modify_text")
                {
                    string fStr = JsonAccessor.Str(op, "find", ""), rStr = JsonAccessor.Str(op, "replaceWith", "");
                    for (int k = 0; k < targets.Count; k++)
                    {
                        CadText ct = targets[k] as CadText;
                        if (ct != null)
                        {
                            ct.Content = string.IsNullOrEmpty(fStr) ? rStr : ct.Content.Replace(fStr, rStr);
                            modCount++;
                        }
                    }
                }
                else if (act == "delete" || act == "erase")
                {
                    for (int k = 0; k < targets.Count; k++)
                        if (cv.Entities.Remove(targets[k])) delCount++;
                }
            }

            Dictionary<string, object> res = new Dictionary<string, object>();
            res["success"] = true;
            res["modifiedCount"] = modCount;
            res["createdCount"] = addCount;
            res["deletedCount"] = delCount;
            return res;
        }

        public static Dictionary<string, object> ExtractSceneGraph(CadCanvas cv, Dictionary<string, object> query)
        {
            string mode = JsonAccessor.Str(query, "mode", "overview").ToLowerInvariant();
            if (mode == "handles" || mode == "region")
            {
                List<CadEntity> matched = SelectEntities(cv, query);
                List<object> items = new List<object>();
                int cap = Math.Min(matched.Count, Math.Max(10, JsonAccessor.Int(query, "limit", 150)));
                for (int i = 0; i < cap; i++)
                {
                    Box2 b = matched[i].GetBounds();
                    Dictionary<string, object> ed = new Dictionary<string, object>
                    {
                        { "handle", matched[i].Handle },
                        { "type", matched[i].EntityType },
                        { "layer", matched[i].Layer },
                        { "bounds", new List<object> { Math.Round(b.MinX, 2), Math.Round(b.MinY, 2), Math.Round(b.MaxX, 2), Math.Round(b.MaxY, 2) } }
                    };
                    CadText ct = matched[i] as CadText;
                    if (ct != null) ed["text"] = ct.Content;
                    items.Add(ed);
                }
                return new Dictionary<string, object> { { "success", true }, { "entities", items } };
            }

            Box2 ext = cv.ComputeExtents();
            Dictionary<string, int> byLayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> byType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<object> texts = new List<object>();

            for (int i = 0; i < cv.Entities.Count; i++)
            {
                CadEntity e = cv.Entities[i];
                int lc; byLayer[e.Layer] = byLayer.TryGetValue(e.Layer, out lc) ? lc + 1 : 1;
                int tc; byType[e.EntityType] = byType.TryGetValue(e.EntityType, out tc) ? tc + 1 : 1;
                CadText ct = e as CadText;
                if (ct != null && !string.IsNullOrEmpty(ct.Content) && texts.Count < 50)
                {
                    texts.Add(new Dictionary<string, object> { { "handle", e.Handle }, { "text", ct.Content }, { "layer", e.Layer } });
                }
            }

            List<object> sectors = new List<object>();
            double cw = Math.Max(1.0, ext.Width / 4.0), ch = Math.Max(1.0, ext.Height / 4.0);
            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    Box2 sb = new Box2(ext.MinX + c * cw, ext.MinY + r * ch, ext.MinX + (c + 1) * cw, ext.MinY + (r + 1) * ch);
                    int cnt = 0;
                    List<object> sh = new List<object>();
                    for (int k = 0; k < cv.Entities.Count; k++)
                    {
                        if (sb.Intersects(cv.Entities[k].GetBounds()))
                        {
                            cnt++;
                            if (sh.Count < 6) sh.Add(cv.Entities[k].Handle);
                        }
                    }
                    if (cnt > 0)
                    {
                        sectors.Add(new Dictionary<string, object>
                        {
                            { "sector", string.Format("R{0}C{1}", r + 1, c + 1) },
                            { "bounds", new List<object> { Math.Round(sb.MinX, 1), Math.Round(sb.MinY, 1), Math.Round(sb.MaxX, 1), Math.Round(sb.MaxY, 1) } },
                            { "entityCount", cnt },
                            { "sampleHandles", sh }
                        });
                    }
                }
            }

            Dictionary<string, object> layerDict = new Dictionary<string, object>();
            foreach (KeyValuePair<string, int> kv in byLayer) layerDict[kv.Key] = kv.Value;
            Dictionary<string, object> typeDict = new Dictionary<string, object>();
            foreach (KeyValuePair<string, int> kv in byType) typeDict[kv.Key] = kv.Value;
            List<object> blkNames = new List<object>();
            foreach (string bn in cv.Blocks.Keys) blkNames.Add(bn);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "totalEntities", cv.Entities.Count },
                { "extents", new List<object> { Math.Round(ext.MinX, 2), Math.Round(ext.MinY, 2), Math.Round(ext.MaxX, 2), Math.Round(ext.MaxY, 2) } },
                { "layers", layerDict },
                { "entityTypes", typeDict },
                { "blockDefinitions", blkNames },
                { "keyTexts", texts },
                { "spatialSectors", sectors }
            };
        }

        private static List<CadEntity> SelectEntities(CadCanvas cv, Dictionary<string, object> filter)
        {
            List<CadEntity> res = new List<CadEntity>();
            List<object> hs = JsonAccessor.Arr(filter, "handles");
            if (hs.Count > 0)
            {
                HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < hs.Count; i++) set.Add(Convert.ToString(hs[i], CultureInfo.InvariantCulture));
                for (int i = 0; i < cv.Entities.Count; i++)
                    if (set.Contains(cv.Entities[i].Handle)) res.Add(cv.Entities[i]);
                return res;
            }

            string lf = JsonAccessor.Str(filter, "layerFilter", "");
            Dictionary<string, object> win = JsonAccessor.Obj(filter, "window");
            Box2 wb = win != null ? new Box2(JsonAccessor.Num(win, "minX", -1e9), JsonAccessor.Num(win, "minY", -1e9), JsonAccessor.Num(win, "maxX", 1e9), JsonAccessor.Num(win, "maxY", 1e9)) : new Box2(-1e9, -1e9, 1e9, 1e9);

            for (int i = 0; i < cv.Entities.Count; i++)
            {
                CadEntity e = cv.Entities[i];
                if (!string.IsNullOrEmpty(lf) && !string.Equals(e.Layer, lf, StringComparison.OrdinalIgnoreCase) && !string.Equals(e.Layer, cv.ResolveLayer(lf), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (win != null && !wb.Intersects(e.GetBounds())) continue;
                res.Add(e);
            }
            return res;
        }

        private static void AddEllipticalHead(CadCanvas cv, double cx, double yTan, double rx, double ry, bool upper, string layer)
        {
            CadPolyline pl = new CadPolyline { Layer = layer };
            double s = upper ? 1.0 : -1.0;
            for (int i = 0; i <= 28; i++)
            {
                double a = Math.PI * i / 28.0;
                pl.Vertices.Add(new Pt2(cx - rx * Math.Cos(a), yTan + s * ry * Math.Sin(a)));
            }
            cv.Add(pl);
        }

        private static void AddHorizHead(CadCanvas cv, double xTan, double cy, double rx, double ry, bool left, string layer)
        {
            CadPolyline pl = new CadPolyline { Layer = layer };
            double s = left ? -1.0 : 1.0;
            for (int i = 0; i <= 24; i++)
            {
                double a = -Math.PI * 0.5 + Math.PI * i / 24.0;
                pl.Vertices.Add(new Pt2(xTan + s * rx * Math.Cos(a), cy + ry * Math.Sin(a)));
            }
            cv.Add(pl);
        }

        private static void DrawNozzleBubble(CadCanvas cv, Pt2 from, Pt2 center, string sym, double scale)
        {
            double r = 3.2 * scale;
            double dx = center.X - from.X, dy = center.Y - from.Y, d = Math.Sqrt(dx * dx + dy * dy);
            if (d > r + 0.5)
                cv.AddLine(from.X, from.Y, center.X - (dx / d) * r, center.Y - (dy / d) * r, "细实线", true);
            cv.AddCircle(center.X, center.Y, r, "细实线");
            cv.AddText(sym, center.X, center.Y, 2.3 * scale, "文字说明", "center", 0, true);
        }

        private static void DrawArchTickDim(CadCanvas cv, Pt2 p1, Pt2 p2, double coord, bool horiz, double scale)
        {
            double tick = 1.6 * scale, extOver = 2.0 * scale, gap = 1.5 * scale;
            if (horiz)
            {
                double dir = coord < p1.Y ? -1.0 : 1.0;
                cv.AddLine(p1.X - extOver, coord, p2.X + extOver, coord, "尺寸标注", true);
                cv.AddLine(p1.X, p1.Y + dir * gap, p1.X, coord + dir * extOver, "尺寸标注", true);
                cv.AddLine(p2.X, p2.Y + dir * gap, p2.X, coord + dir * extOver, "尺寸标注", true);
                cv.AddLine(p1.X - tick, coord - tick, p1.X + tick, coord + tick, "粗实线", true);
                cv.AddLine(p2.X - tick, coord - tick, p2.X + tick, coord + tick, "粗实线", true);
                cv.AddText(Math.Round(Math.Abs(p2.X - p1.X)).ToString("0"), (p1.X + p2.X) * 0.5, coord + 2.2 * scale, 2.6 * scale, "尺寸标注", "center", 0, true);
            }
            else
            {
                double dir = coord < p1.X ? -1.0 : 1.0;
                cv.AddLine(coord, p1.Y - extOver, coord, p2.Y + extOver, "尺寸标注", true);
                cv.AddLine(p1.X + dir * gap, p1.Y, coord + dir * extOver, p1.Y, "尺寸标注", true);
                cv.AddLine(p2.X + dir * gap, p2.Y, coord + dir * extOver, p2.Y, "尺寸标注", true);
                cv.AddLine(coord - tick, p1.Y - tick, coord + tick, p1.Y + tick, "粗实线", true);
                cv.AddLine(coord - tick, p2.Y - tick, coord + tick, p2.Y + tick, "粗实线", true);
                cv.AddText(Math.Round(Math.Abs(p2.Y - p1.Y)).ToString("0"), coord - 2.2 * scale, (p1.Y + p2.Y) * 0.5, 2.6 * scale, "尺寸标注", "center", Math.PI * 0.5, true);
            }
        }

        private static void AddQuarterArc(CadCanvas cv, double cx, double cy, double r, double a1, double a2, string layer)
        {
            double diff = a2 - a1;
            while (diff < 0) diff += 2.0 * Math.PI;
            while (diff >= 2.0 * Math.PI) diff -= 2.0 * Math.PI;
            double st = diff <= Math.PI ? a1 : a2;
            double sw = diff <= Math.PI ? diff : (2.0 * Math.PI - diff);
            cv.AddArc(cx, cy, r, st, st + sw, layer);
        }

        private static int CountObsHits(List<Pt2> path, List<Box2> obs)
        {
            int hits = 0;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                Box2 sb = new Box2(path[i].X, path[i].Y, path[i + 1].X, path[i + 1].Y);
                for (int k = 0; k < obs.Count; k++)
                    if (sb.Intersects(obs[k], -1.0)) hits++;
            }
            return hits;
        }

        private static Pt2 ResolvePt(Dictionary<string, object> d, string pk, string ak, Dictionary<string, Pt2> anchors, Pt2 def)
        {
            string an = JsonAccessor.Str(d, ak, "");
            if (!string.IsNullOrEmpty(an) && anchors != null)
            {
                Pt2 p;
                if (anchors.TryGetValue(an, out p))
                {
                    Pt2 off = JsonAccessor.Pt(d, "anchorOffset", 0, 0);
                    return p.Offset(off.X, off.Y);
                }
            }
            return JsonAccessor.Pt(d, pk, def.X, def.Y);
        }

        private static Pt2 Xform(Pt2 o, double rad, double lx, double ly)
        {
            double c = Math.Cos(rad), s = Math.Sin(rad);
            return new Pt2(o.X + lx * c - ly * s, o.Y + lx * s + ly * c);
        }

        private static double LerpZ(double a, double b, double va, double vb)
        {
            double d = va - vb;
            return Math.Abs(d) < 1e-9 ? 0.5 * (a + b) : a + (va / d) * (b - a);
        }
    }
}
