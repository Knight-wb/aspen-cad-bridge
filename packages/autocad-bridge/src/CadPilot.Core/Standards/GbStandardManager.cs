using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;

namespace CadPilot.Core.Standards
{
    /// <summary>
    /// 国家工程制图标准（GB/T 14689、GB/T 4457.4、GB/T 14691、GB/T 10609.1、HG/T 20519）初始化与图框表头构建器。
    /// </summary>
    public static class GbStandardManager
    {
        public const string TextStyleEngineering = "GB_ENGINEERING";
        public const string DimStyleMechanical = "GB_MECH";
        public const string DimStyleArchitectural = "GB_ARCH";

        private static readonly Dictionary<string, string> LayerAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "contour", "粗实线" },
            { "visible", "粗实线" },
            { "thick", "粗实线" },
            { "01-轮廓线", "粗实线" },
            { "thin", "细实线" },
            { "fine", "细实线" },
            { "hidden", "虚线" },
            { "dashed", "虚线" },
            { "center", "细点画线" },
            { "centerline", "细点画线" },
            { "中心线", "细点画线" },
            { "phantom", "双点画线" },
            { "dim", "尺寸标注" },
            { "dimension", "尺寸标注" },
            { "hatch", "剖面线" },
            { "section", "剖面线" },
            { "text", "文字说明" },
            { "note", "文字说明" },
            { "frame", "图框标题栏" },
            { "border", "图框标题栏" },
            { "title", "图框标题栏" },
            { "process_main", "工艺主物料线" },
            { "pipe_main", "工艺主物料线" },
            { "process_aux", "辅物料管线" },
            { "pipe_aux", "辅物料管线" },
            { "instrument", "仪表控制线" },
            { "signal", "仪表控制线" },
            { "wall", "墙体线" },
            { "opening", "门窗构件" },
            { "door_window", "门窗构件" },
            { "axis", "定位轴线" },
            { "grid", "定位轴线" }
        };

        public static DwgVersion ResolveDwgVersion(string versionCode)
        {
            string c = (versionCode ?? "").Trim().ToLowerInvariant();
            if (c == "2004" || c == "ac1018" || c == "ac1800")
                return DwgVersion.AC1800;
            if (c == "2007" || c == "ac1021")
                return DwgVersion.AC1021;
            if (c == "2010" || c == "ac1024")
                return DwgVersion.AC1024;
            if (c == "2013" || c == "ac1027")
                return DwgVersion.AC1027;
            return DwgVersion.Current;
        }

        public static string ResolveLayerName(string requested)
        {
            if (string.IsNullOrEmpty(requested))
                return "粗实线";
            string mapped;
            if (LayerAliases.TryGetValue(requested.Trim(), out mapped))
                return mapped;
            return requested.Trim();
        }

        public static void EnsureStandards(Database db, Transaction tr, double drawingScale, string domainStyle)
        {
            if (drawingScale <= 0.0) drawingScale = 1.0;

            EnsureLinetypes(db, tr, drawingScale);
            ObjectId textStyleId = EnsureTextStyle(db, tr);
            EnsureStandardLayers(db, tr, domainStyle);
            EnsureDimStyles(db, tr, textStyleId, drawingScale, domainStyle);

            db.Ltscale = Math.Max(0.5, drawingScale * 0.8);
            db.Celtscale = 1.0;
            db.LineWeightDisplay = true;
            db.Textstyle = textStyleId;
        }

        private static void EnsureLinetypes(Database db, Transaction tr, double scale)
        {
            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForWrite);

            // 直接在数据库中构造 ISO/GB 标准线型几何节距，不依赖外部 .lin 文件搜索路径
            CreateLinetypeIfMissing(ltt, tr, "DASHED", "虚线 __ __ __", new double[] { 6.0, -3.0 });
            CreateLinetypeIfMissing(ltt, tr, "CENTER", "细点画线 ____ . ____", new double[] { 14.0, -3.0, 1.5, -3.0 });
            CreateLinetypeIfMissing(ltt, tr, "PHANTOM", "双点画线 ____ .. ____", new double[] { 16.0, -3.0, 1.5, -2.5, 1.5, -3.0 });
        }

        private static void CreateLinetypeIfMissing(LinetypeTable ltt, Transaction tr, string name, string desc, double[] dashes)
        {
            if (ltt.Has(name)) return;

            LinetypeTableRecord ltr = new LinetypeTableRecord();
            ltr.Name = name;
            ltr.AsciiDescription = desc;
            ltr.NumDashes = dashes.Length;

            double total = 0.0;
            for (int i = 0; i < dashes.Length; i++)
                total += Math.Abs(dashes[i]);
            ltr.PatternLength = total;

            for (int i = 0; i < dashes.Length; i++)
                ltr.SetDashLengthAt(i, dashes[i]);

            ltt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static ObjectId EnsureTextStyle(Database db, Transaction tr)
        {
            TextStyleTable tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
            if (tst.Has(TextStyleEngineering))
                return tst[TextStyleEngineering];

            TextStyleTableRecord tsr = new TextStyleTableRecord();
            tsr.Name = TextStyleEngineering;
            tsr.XScale = 0.72; // GB/T 14691 长仿宋工程字宽高比

            string acadDir = FindAcadFontsDir();
            bool hasShx = !string.IsNullOrEmpty(acadDir) &&
                          File.Exists(Path.Combine(acadDir, "gbenor.shx")) &&
                          File.Exists(Path.Combine(acadDir, "gbcbig.shx"));

            if (hasShx)
            {
                tsr.FileName = "gbenor.shx";
                tsr.BigFontFileName = "gbcbig.shx";
            }
            else
            {
                tsr.FileName = "simplex.shx";
                if (!string.IsNullOrEmpty(acadDir) && File.Exists(Path.Combine(acadDir, "gbcbig.shx")))
                    tsr.BigFontFileName = "gbcbig.shx";
            }

            ObjectId id = tst.Add(tsr);
            tr.AddNewlyCreatedDBObject(tsr, true);
            return id;
        }

        private static string FindAcadFontsDir()
        {
            string envFonts = Environment.GetEnvironmentVariable("ACAD_FONTS_DIR");
            string[] candidates = new string[]
            {
                string.IsNullOrEmpty(envFonts) ? "" : envFonts,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fonts"),
                @"C:\Program Files\Autodesk\AutoCAD 2025\Fonts",
                @"C:\Program Files\Autodesk\AutoCAD 2024\Fonts",
                @"C:\Program Files\Autodesk\AutoCAD 2022\Fonts",
                @"C:\Program Files\Autodesk\AutoCAD 2020\Fonts"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (!string.IsNullOrEmpty(candidates[i]) && Directory.Exists(candidates[i]))
                    return candidates[i];
            }
            return null;
        }

        private static void EnsureStandardLayers(Database db, Transaction tr, string domainStyle)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

            ObjectId contId = ltt["Continuous"];
            ObjectId dashId = ltt.Has("DASHED") ? ltt["DASHED"] : contId;
            ObjectId centerId = ltt.Has("CENTER") ? ltt["CENTER"] : contId;
            ObjectId phantomId = ltt.Has("PHANTOM") ? ltt["PHANTOM"] : contId;

            LineWeight thickLw = LineWeight.LineWeight050;

            AddOrUpdateLayer(lt, tr, "粗实线", 7, thickLw, contId, true);
            AddOrUpdateLayer(lt, tr, "细实线", 7, LineWeight.LineWeight025, contId, true);
            AddOrUpdateLayer(lt, tr, "虚线", 2, LineWeight.LineWeight025, dashId, false);
            AddOrUpdateLayer(lt, tr, "细点画线", 1, LineWeight.LineWeight018, centerId, false);
            AddOrUpdateLayer(lt, tr, "双点画线", 6, LineWeight.LineWeight018, phantomId, false);
            AddOrUpdateLayer(lt, tr, "尺寸标注", 3, LineWeight.LineWeight025, contId, false);
            AddOrUpdateLayer(lt, tr, "剖面线", 8, LineWeight.LineWeight018, contId, false);
            AddOrUpdateLayer(lt, tr, "文字说明", 7, LineWeight.LineWeight025, contId, false);
            AddOrUpdateLayer(lt, tr, "图框标题栏", 7, LineWeight.LineWeight050, contId, false);
            AddOrUpdateLayer(lt, tr, "工艺主物料线", 5, LineWeight.LineWeight070, contId, true);
            AddOrUpdateLayer(lt, tr, "辅物料管线", 4, LineWeight.LineWeight040, contId, true);
            AddOrUpdateLayer(lt, tr, "仪表控制线", 2, LineWeight.LineWeight018, dashId, false);
            AddOrUpdateLayer(lt, tr, "墙体线", 7, LineWeight.LineWeight050, contId, false);
            AddOrUpdateLayer(lt, tr, "门窗构件", 4, LineWeight.LineWeight025, contId, false);
            AddOrUpdateLayer(lt, tr, "定位轴线", 1, LineWeight.LineWeight018, centerId, false);
        }

        public static ObjectId EnsureLayer(Database db, Transaction tr, string rawLayerName)
        {
            string name = ResolveLayerName(rawLayerName);
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name))
                return lt[name];

            lt.UpgradeOpen();
            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            return AddOrUpdateLayer(lt, tr, name, 7, LineWeight.LineWeight025, ltt["Continuous"], false);
        }

        private static ObjectId AddOrUpdateLayer(LayerTable lt, Transaction tr, string name, short colorIndex, LineWeight lw, ObjectId linetypeId, bool updateWeightIfExists)
        {
            if (lt.Has(name))
            {
                ObjectId existingId = lt[name];
                if (updateWeightIfExists)
                {
                    LayerTableRecord existing = (LayerTableRecord)tr.GetObject(existingId, OpenMode.ForWrite);
                    existing.LineWeight = lw;
                }
                return existingId;
            }

            LayerTableRecord ltr = new LayerTableRecord();
            ltr.Name = name;
            ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex);
            ltr.LineWeight = lw;
            ltr.LinetypeObjectId = linetypeId;
            ObjectId id = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return id;
        }

        private static void EnsureDimStyles(Database db, Transaction tr, ObjectId textStyleId, double scale, string domainStyle)
        {
            DimStyleTable dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForWrite);

            ObjectId mechId = CreateOrUpdateDimStyle(dst, tr, DimStyleMechanical, textStyleId, scale, false);
            ObjectId archId = CreateOrUpdateDimStyle(dst, tr, DimStyleArchitectural, textStyleId, scale, true);

            if (string.Equals(domainStyle, "architectural", StringComparison.OrdinalIgnoreCase))
                db.Dimstyle = archId;
            else
                db.Dimstyle = mechId;
        }

        private static ObjectId CreateOrUpdateDimStyle(DimStyleTable dst, Transaction tr, string name, ObjectId textStyleId, double scale, bool architecturalTick)
        {
            DimStyleTableRecord dsr;
            ObjectId id;
            if (dst.Has(name))
            {
                id = dst[name];
                dsr = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForWrite);
            }
            else
            {
                dsr = new DimStyleTableRecord();
                dsr.Name = name;
                id = dst.Add(dsr);
                tr.AddNewlyCreatedDBObject(dsr, true);
            }

            dsr.Dimtxsty = textStyleId;
            dsr.Dimscale = Math.Max(0.1, scale);
            dsr.Dimtxt = architecturalTick ? 3.0 : 3.5;
            dsr.Dimasz = architecturalTick ? 2.5 : 3.2;
            dsr.Dimexe = 2.0;
            dsr.Dimexo = 1.5;
            dsr.Dimgap = 1.0;
            dsr.Dimtad = 1;      // 文字位于尺寸线上方
            dsr.Dimtih = false;  // 尺寸界线内文字与尺寸线对齐
            dsr.Dimtoh = false;  // 尺寸界线外文字与尺寸线对齐
            dsr.Dimdec = architecturalTick ? 0 : 1;
            dsr.Dimzin = 8;      // 消除小数点后末尾多余零
            dsr.Dimclrd = Color.FromColorIndex(ColorMethod.ByAci, 3);
            dsr.Dimclre = Color.FromColorIndex(ColorMethod.ByAci, 3);
            dsr.Dimclrt = Color.FromColorIndex(ColorMethod.ByAci, 7);

            return id;
        }

        /// <summary>
        /// 绘制符合 GB/T 14689-2008 与 GB/T 10609.1-2008 规范的标准图框、对中符号、标题栏、自下而上明细表、化工管口表及技术要求。
        /// </summary>
        public static List<ObjectId> BuildStandardSheet(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            BlueprintDocument doc)
        {
            List<ObjectId> created = new List<ObjectId>();
            SheetSetup sheet = doc.Sheet;
            if (!sheet.IncludeFrame || sheet.Format == "NONE")
                return created;

            double s = sheet.Scale;
            Box2 outer = sheet.GetOuterBounds();
            Box2 inner = sheet.GetInnerFrameBounds();
            ObjectId textStyleId = EnsureTextStyle(db, tr);

            // 1. 外图框（细实线）与内图框（粗实线）
            created.Add(AppendRect(btr, tr, outer.MinX, outer.MinY, outer.MaxX, outer.MaxY, "细实线", 0.0));
            created.Add(AppendRect(btr, tr, inner.MinX, inner.MinY, inner.MaxX, inner.MaxY, "图框标题栏", 0.5 * s));

            // 四边对中符号（伸入内框 5mm）
            double midX = (inner.MinX + inner.MaxX) * 0.5;
            double midY = (inner.MinY + inner.MaxY) * 0.5;
            created.Add(AppendLine(btr, tr, midX, outer.MinY, midX, inner.MinY + 4.0 * s, "图框标题栏"));
            created.Add(AppendLine(btr, tr, midX, outer.MaxY, midX, inner.MaxY - 4.0 * s, "图框标题栏"));
            created.Add(AppendLine(btr, tr, outer.MinX + 15.0 * s, midY, inner.MinX + 4.0 * s, midY, "图框标题栏"));
            created.Add(AppendLine(btr, tr, outer.MaxX, midY, inner.MaxX - 4.0 * s, midY, "图框标题栏"));

            double currentRightTableTopY = inner.MinY;

            // 2. 国标标题栏（180 x 56 mm，位于内框右下角）
            if (sheet.IncludeTitleBlock)
            {
                double tbW = Math.Min(180.0 * s, inner.Width * 0.58);
                double tbH = 56.0 * s;
                double x0 = inner.MaxX - tbW;
                double y0 = inner.MinY;
                currentRightTableTopY = y0 + tbH;

                created.Add(AppendRect(btr, tr, x0, y0, inner.MaxX, y0 + tbH, "图框标题栏", 0.4 * s));

                // 左侧签字与更改区 (宽 0.42 * tbW)，右侧项目/材料/图名/图号区 (宽 0.58 * tbW)
                double splitX = x0 + tbW * 0.42;
                created.Add(AppendLine(btr, tr, splitX, y0, splitX, y0 + tbH, "细实线"));

                // 左侧水平行 8 等分 (每格 7mm)
                double rowH = tbH / 8.0;
                for (int r = 1; r < 8; r++)
                    created.Add(AppendLine(btr, tr, x0, y0 + r * rowH, splitX, y0 + r * rowH, "细实线"));

                double colSign1 = x0 + (splitX - x0) * 0.28;
                double colSign2 = x0 + (splitX - x0) * 0.66;
                created.Add(AppendLine(btr, tr, colSign1, y0, colSign1, y0 + 5.0 * rowH, "细实线"));
                created.Add(AppendLine(btr, tr, colSign2, y0, colSign2, y0 + 5.0 * rowH, "细实线"));

                string[] roles = new string[] { "批准", "审核", "工艺", "校对", "设计" };
                string[] roleVals = new string[]
                {
                    doc.TitleBlock.ApprovedBy,
                    doc.TitleBlock.CheckedBy,
                    "",
                    doc.TitleBlock.CheckedBy,
                    doc.TitleBlock.DrawnBy
                };
                for (int i = 0; i < 5; i++)
                {
                    double ry = y0 + (i + 0.5) * rowH;
                    created.Add(AppendCenteredText(btr, tr, textStyleId, roles[i], (x0 + colSign1) * 0.5, ry, 2.5 * s, "文字说明"));
                    if (!string.IsNullOrEmpty(roleVals[i]))
                        created.Add(AppendCenteredText(btr, tr, textStyleId, roleVals[i], (colSign1 + colSign2) * 0.5, ry, 2.5 * s, "文字说明"));
                    if (!string.IsNullOrEmpty(doc.TitleBlock.DateText) && (i == 4 || i == 1))
                        created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.DateText, (colSign2 + splitX) * 0.5, ry, 2.2 * s, "文字说明"));
                }
                created.Add(AppendCenteredText(btr, tr, textStyleId, "标记", x0 + (splitX - x0) * 0.14, y0 + 5.5 * rowH, 2.3 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, "处数", x0 + (splitX - x0) * 0.38, y0 + 5.5 * rowH, 2.3 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, "更改文件号", x0 + (splitX - x0) * 0.68, y0 + 5.5 * rowH, 2.3 * s, "文字说明"));

                // 右侧分栏：自下而上 图号区(14mm) | 图名区(18mm) | 材料与阶段/重量/比例区(14mm) | 单位/工程名区(10mm)
                double ry1 = y0 + 14.0 * s;
                double ry2 = y0 + 32.0 * s;
                double ry3 = y0 + 46.0 * s;
                created.Add(AppendLine(btr, tr, splitX, ry1, inner.MaxX, ry1, "细实线"));
                created.Add(AppendLine(btr, tr, splitX, ry2, inner.MaxX, ry2, "细实线"));
                created.Add(AppendLine(btr, tr, splitX, ry3, inner.MaxX, ry3, "细实线"));

                double rightW = inner.MaxX - splitX;
                double matSplitX = splitX + rightW * 0.48;
                created.Add(AppendLine(btr, tr, matSplitX, ry2, matSplitX, ry3, "细实线"));
                created.Add(AppendLine(btr, tr, matSplitX, ry2 + 7.0 * s, inner.MaxX, ry2 + 7.0 * s, "细实线"));

                double subCol1 = matSplitX + (inner.MaxX - matSplitX) / 3.0;
                double subCol2 = matSplitX + 2.0 * (inner.MaxX - matSplitX) / 3.0;
                created.Add(AppendLine(btr, tr, subCol1, ry2, subCol1, ry3, "细实线"));
                created.Add(AppendLine(btr, tr, subCol2, ry2, subCol2, ry3, "细实线"));

                // 单位 / 项目名称
                string topHeader = !string.IsNullOrEmpty(doc.TitleBlock.Organization)
                    ? doc.TitleBlock.Organization
                    : (!string.IsNullOrEmpty(doc.TitleBlock.ProjectName) ? doc.TitleBlock.ProjectName : "工程技术图纸");
                created.Add(AppendCenteredText(btr, tr, textStyleId, topHeader, (splitX + inner.MaxX) * 0.5, (ry3 + y0 + tbH) * 0.5, 3.5 * s, "文字说明"));

                // 材料 + 阶段标记 / 重量 / 比例
                if (!string.IsNullOrEmpty(doc.TitleBlock.Material))
                    created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.Material, (splitX + matSplitX) * 0.5, (ry2 + ry3) * 0.5, 3.0 * s, "文字说明"));
                else
                    created.Add(AppendCenteredText(btr, tr, textStyleId, "材料标记", (splitX + matSplitX) * 0.5, (ry2 + ry3) * 0.5, 2.5 * s, "文字说明"));

                created.Add(AppendCenteredText(btr, tr, textStyleId, "阶段", (matSplitX + subCol1) * 0.5, ry2 + 10.5 * s, 2.2 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, "重量", (subCol1 + subCol2) * 0.5, ry2 + 10.5 * s, 2.2 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, "比例", (subCol2 + inner.MaxX) * 0.5, ry2 + 10.5 * s, 2.2 * s, "文字说明"));

                created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.StageMark, (matSplitX + subCol1) * 0.5, ry2 + 3.5 * s, 2.6 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.Weight, (subCol1 + subCol2) * 0.5, ry2 + 3.5 * s, 2.6 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.ScaleText, (subCol2 + inner.MaxX) * 0.5, ry2 + 3.5 * s, 2.6 * s, "文字说明"));

                // 图名与副标题
                if (!string.IsNullOrEmpty(doc.TitleBlock.SubTitle))
                {
                    created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.DrawingTitle, (splitX + inner.MaxX) * 0.5, ry1 + 11.5 * s, 4.5 * s, "文字说明"));
                    created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.SubTitle, (splitX + inner.MaxX) * 0.5, ry1 + 4.8 * s, 2.8 * s, "文字说明"));
                }
                else
                {
                    created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.DrawingTitle, (splitX + inner.MaxX) * 0.5, (ry1 + ry2) * 0.5, 4.8 * s, "文字说明"));
                }

                // 图号与张次
                double sheetSplitX = splitX + rightW * 0.68;
                created.Add(AppendLine(btr, tr, sheetSplitX, y0, sheetSplitX, ry1, "细实线"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.DrawingNumber, (splitX + sheetSplitX) * 0.5, (y0 + ry1) * 0.5, 3.5 * s, "文字说明"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, doc.TitleBlock.SheetInfo, (sheetSplitX + inner.MaxX) * 0.5, (y0 + ry1) * 0.5, 2.4 * s, "文字说明"));
            }

            // 3. GB/T 10609.2 明细栏（紧贴标题栏上沿，序号自下而上递增）
            if (doc.BomItems != null && doc.BomItems.Count > 0)
            {
                double tbW = Math.Min(180.0 * s, inner.Width * 0.58);
                double x0 = inner.MaxX - tbW;
                double rowH = 7.0 * s;
                double headerH = 8.0 * s;
                double[] colRatios = new double[] { 0.08, 0.22, 0.28, 0.09, 0.18, 0.15 }; // 序号 | 代号 | 名称 | 数量 | 材料 | 备注
                string[] headers = new string[] { "序号", "代号", "名称", "数量", "材料", "备注" };

                // 表头放在底部紧贴标题栏，条目自下而上堆叠
                double baseY = currentRightTableTopY;
                double totalH = headerH + doc.BomItems.Count * rowH;

                created.Add(AppendRect(btr, tr, x0, baseY, inner.MaxX, baseY + totalH, "图框标题栏", 0.3 * s));
                created.Add(AppendLine(btr, tr, x0, baseY + headerH, inner.MaxX, baseY + headerH, "细实线"));

                double cx = x0;
                double[] colCenters = new double[colRatios.Length];
                for (int c = 0; c < colRatios.Length; c++)
                {
                    double cw = tbW * colRatios[c];
                    colCenters[c] = cx + cw * 0.5;
                    if (c > 0)
                        created.Add(AppendLine(btr, tr, cx, baseY, cx, baseY + totalH, "细实线"));
                    created.Add(AppendCenteredText(btr, tr, textStyleId, headers[c], colCenters[c], baseY + headerH * 0.5, 2.5 * s, "文字说明"));
                    cx += cw;
                }

                for (int r = 0; r < doc.BomItems.Count; r++)
                {
                    double ry = baseY + headerH + r * rowH;
                    if (r > 0)
                        created.Add(AppendLine(btr, tr, x0, ry, inner.MaxX, ry, "细实线"));
                    BomRow item = doc.BomItems[r];
                    string[] vals = new string[] { item.Index, item.Code, item.Name, item.Quantity, item.Material, item.Remark };
                    for (int c = 0; c < vals.Length; c++)
                    {
                        if (!string.IsNullOrEmpty(vals[c]))
                            created.Add(AppendCenteredText(btr, tr, textStyleId, vals[c], colCenters[c], ry + rowH * 0.5, 2.4 * s, "文字说明"));
                    }
                }
                currentRightTableTopY = baseY + totalH;
            }

            // 4. HG/T 20519 化工设备管口表（置于内框右上角自上而下排列）
            if (doc.NozzleSchedule != null && doc.NozzleSchedule.Count > 0)
            {
                double tblW = Math.Min(160.0 * s, inner.Width * 0.50);
                double x0 = inner.MaxX - tblW;
                double topY = inner.MaxY;
                double titleH = 8.0 * s;
                double headerH = 7.5 * s;
                double rowH = 6.8 * s;
                double totalH = titleH + headerH + doc.NozzleSchedule.Count * rowH;

                created.Add(AppendRect(btr, tr, x0, topY - totalH, inner.MaxX, topY, "图框标题栏", 0.3 * s));
                created.Add(AppendLine(btr, tr, x0, topY - titleH, inner.MaxX, topY - titleH, "细实线"));
                created.Add(AppendLine(btr, tr, x0, topY - titleH - headerH, inner.MaxX, topY - titleH - headerH, "细实线"));
                created.Add(AppendCenteredText(btr, tr, textStyleId, "管 口 表", x0 + tblW * 0.5, topY - titleH * 0.5, 3.2 * s, "文字说明"));

                double[] colRatios = new double[] { 0.12, 0.14, 0.14, 0.22, 0.38 };
                string[] headers = new string[] { "符号", "公称尺寸", "公称压力", "连接面形式", "用途及名称" };
                double cx = x0;
                double[] colCenters = new double[colRatios.Length];
                for (int c = 0; c < colRatios.Length; c++)
                {
                    double cw = tblW * colRatios[c];
                    colCenters[c] = cx + cw * 0.5;
                    if (c > 0)
                        created.Add(AppendLine(btr, tr, cx, topY - totalH, cx, topY - titleH, "细实线"));
                    created.Add(AppendCenteredText(btr, tr, textStyleId, headers[c], colCenters[c], topY - titleH - headerH * 0.5, 2.3 * s, "文字说明"));
                    cx += cw;
                }

                for (int r = 0; r < doc.NozzleSchedule.Count; r++)
                {
                    double ryTop = topY - titleH - headerH - r * rowH;
                    if (r > 0)
                        created.Add(AppendLine(btr, tr, x0, ryTop, inner.MaxX, ryTop, "细实线"));
                    NozzleRow nz = doc.NozzleSchedule[r];
                    string[] vals = new string[] { nz.Symbol, nz.SizeDN, nz.PressurePN, nz.FlangeStd, nz.Service };
                    for (int c = 0; c < vals.Length; c++)
                    {
                        if (!string.IsNullOrEmpty(vals[c]))
                            created.Add(AppendCenteredText(btr, tr, textStyleId, vals[c], colCenters[c], ryTop - rowH * 0.5, 2.3 * s, "文字说明"));
                    }
                }
            }

            // 5. 技术要求块（自动排版在标题栏左侧上方或左下方安全留白处）
            if (doc.TechnicalNotes != null && doc.TechnicalNotes.Count > 0)
            {
                double tbW = sheet.IncludeTitleBlock ? Math.Min(180.0 * s, inner.Width * 0.58) : 0.0;
                double noteX = inner.MaxX - tbW - 145.0 * s;
                if (noteX < inner.MinX + 12.0 * s)
                    noteX = inner.MinX + 12.0 * s;

                double lineStep = 5.5 * s;
                double startY = inner.MinY + (doc.TechnicalNotes.Count + 1.5) * lineStep + 6.0 * s;
                if (sheet.NotesOrigin.HasValue)
                {
                    noteX = sheet.NotesOrigin.Value.X;
                    startY = sheet.NotesOrigin.Value.Y;
                }

                DBText header = new DBText();
                header.TextStyleId = textStyleId;
                header.Layer = "文字说明";
                header.Height = 3.8 * s;
                header.WidthFactor = 0.72;
                header.TextString = "技术要求";
                header.Position = new Point3d(noteX, startY, 0);
                btr.AppendEntity(header);
                tr.AddNewlyCreatedDBObject(header, true);
                created.Add(header.ObjectId);

                for (int i = 0; i < doc.TechnicalNotes.Count; i++)
                {
                    string raw = doc.TechnicalNotes[i];
                    string prefix = (raw.StartsWith((i + 1).ToString() + ".") || raw.StartsWith((i + 1).ToString() + "、"))
                        ? raw
                        : string.Format("{0}. {1}", i + 1, raw);

                    DBText line = new DBText();
                    line.TextStyleId = textStyleId;
                    line.Layer = "文字说明";
                    line.Height = 2.8 * s;
                    line.WidthFactor = 0.72;
                    line.TextString = prefix;
                    line.Position = new Point3d(noteX, startY - (i + 1.25) * lineStep, 0);
                    btr.AppendEntity(line);
                    tr.AddNewlyCreatedDBObject(line, true);
                    created.Add(line.ObjectId);
                }
            }

            return created;
        }

        public static ObjectId AppendLine(BlockTableRecord btr, Transaction tr, double x1, double y1, double x2, double y2, string layer)
        {
            Line ln = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            ln.Layer = ResolveLayerName(layer);
            ObjectId id = btr.AppendEntity(ln);
            tr.AddNewlyCreatedDBObject(ln, true);
            return id;
        }

        public static ObjectId AppendRect(BlockTableRecord btr, Transaction tr, double minX, double minY, double maxX, double maxY, string layer, double globalWidth)
        {
            Polyline pl = new Polyline(4);
            pl.AddVertexAt(0, new Point2d(minX, minY), 0, globalWidth, globalWidth);
            pl.AddVertexAt(1, new Point2d(maxX, minY), 0, globalWidth, globalWidth);
            pl.AddVertexAt(2, new Point2d(maxX, maxY), 0, globalWidth, globalWidth);
            pl.AddVertexAt(3, new Point2d(minX, maxY), 0, globalWidth, globalWidth);
            pl.Closed = true;
            pl.Layer = ResolveLayerName(layer);
            ObjectId id = btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            return id;
        }

        public static ObjectId AppendCenteredText(BlockTableRecord btr, Transaction tr, ObjectId textStyleId, string content, double cx, double cy, double height, string layer)
        {
            DBText txt = new DBText();
            txt.TextStyleId = textStyleId;
            txt.Layer = ResolveLayerName(layer);
            txt.Height = Math.Max(1.2, height);
            txt.WidthFactor = 0.72;
            txt.TextString = content ?? "";
            txt.HorizontalMode = TextHorizontalMode.TextCenter;
            txt.VerticalMode = TextVerticalMode.TextVerticalMid;
            Point3d pt = new Point3d(cx, cy, 0);
            txt.Position = pt;
            txt.AlignmentPoint = pt;
            txt.AdjustAlignment(btr.Database);
            ObjectId id = btr.AppendEntity(txt);
            tr.AddNewlyCreatedDBObject(txt, true);
            return id;
        }
    }
}
