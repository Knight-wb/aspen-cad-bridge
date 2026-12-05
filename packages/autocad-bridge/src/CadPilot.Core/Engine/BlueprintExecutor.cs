using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Audit;
using CadPilot.Core.DomainPacks;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.Engine
{
    /// <summary>
    /// 声明式工程蓝图执行器：在单个数据库事务中原子构建国标图框、专业领域参数化构件、通用几何图元、避障路由及尺寸公差标注。
    /// </summary>
    public static class BlueprintExecutor
    {
        public static ExecutionSummary Execute(Database db, BlueprintDocument doc)
        {
            ExecutionSummary summary = new ExecutionSummary();
            if (db == null || doc == null)
            {
                summary.Success = false;
                summary.Message = "Database or blueprint is null.";
                return summary;
            }

            List<ObjectId> allCreatedIds = new List<ObjectId>();
            List<Box2> obstacles = new List<Box2>();
            double scale = Math.Max(0.01, doc.Sheet.Scale);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                GbStandardManager.EnsureStandards(db, tr, scale, doc.Sheet.DomainStyle);

                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                if (doc.Sheet.ClearModelSpace)
                {
                    foreach (ObjectId existingId in ms)
                    {
                        DBObject obj = tr.GetObject(existingId, OpenMode.ForWrite, false);
                        if (obj != null && !obj.IsErased)
                            obj.Erase(true);
                    }
                }

                // 1. 构建国标图框、标题栏、明细栏、管口表与技术要求
                AcDbPrimitiveSink compSink = new AcDbPrimitiveSink(
                    db, tr, ms, scale, doc.Sheet.DomainStyle,
                    allCreatedIds, summary.NamedAnchors, obstacles, doc.ProtectedZones);

                if (doc.Sheet.IncludeFrame && doc.Sheet.Format != "NONE")
                    allCreatedIds.AddRange(GbStandardManager.BuildStandardSheet(db, tr, ms, doc));

                // 2. 构建三大领域参数化组件及数学采样曲线
                for (int i = 0; i < doc.Components.Count; i++)
                {
                    Dictionary<string, object> comp = doc.Components[i];
                    string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
                    if (type.StartsWith("mech_"))
                    {
                        allCreatedIds.AddRange(MechanicalPack.BuildComponent(db, tr, ms, comp, scale, summary.NamedAnchors, obstacles));
                    }
                    else if (type.StartsWith("chem_"))
                    {
                        allCreatedIds.AddRange(ChemProcessPack.BuildComponent(db, tr, ms, comp, scale, doc.Sheet.DomainStyle, summary.NamedAnchors, obstacles));
                    }
                    else if (type.StartsWith("arch_"))
                    {
                        allCreatedIds.AddRange(ArchFloorplanPack.BuildComponent(db, tr, ms, comp, scale, summary.NamedAnchors, obstacles));
                    }
                    else if (type == "math_curve")
                    {
                        allCreatedIds.AddRange(MathCurveGenerator.GenerateCurve(db, tr, ms, comp, scale));
                    }
                }

                // 3. 构建通用几何图元与图块插入
                for (int i = 0; i < doc.Entities.Count; i++)
                {
                    allCreatedIds.AddRange(BuildPrimitiveEntity(db, tr, bt, ms, doc.Entities[i], scale, summary.NamedAnchors));
                }

                // 4. 构建智能正交管线与信号路由
                allCreatedIds.AddRange(ChemProcessPack.DrawSmartRoutes(db, tr, ms, doc.Routes, scale, summary.NamedAnchors, obstacles));

                // 5. 构建工程尺寸公差、引线、粗糙度及形位公差标注
                for (int i = 0; i < doc.Annotations.Count; i++)
                {
                    allCreatedIds.AddRange(BuildAnnotation(db, tr, ms, doc.Annotations[i], scale, summary.NamedAnchors));
                }

                // 6. 同一事务内运行确定性几何审计
                if (doc.Sheet.AutoAuditAndFix)
                {
                    Box2? frameBox = (doc.Sheet.IncludeFrame && doc.Sheet.Format != "NONE")
                        ? (Box2?)doc.Sheet.GetInnerFrameBounds()
                        : null;
                    int fixedCount;
                    summary.AuditIssues = DrawingAuditor.AuditInTransaction(db, tr, ms, frameBox, doc.ProtectedZones, obstacles, scale, true, out fixedCount);
                    summary.AutoFixedCollisions = fixedCount;
                }

                for (int i = 0; i < allCreatedIds.Count; i++)
                {
                    ObjectId oid = allCreatedIds[i];
                    if (!oid.IsNull && oid.IsValid)
                        summary.CreatedHandles.Add(oid.Handle.ToString());
                }

                tr.Commit();
            }

            NativeSanitizer.SanitizeDatabase(db, doc.TitleBlock.DrawnBy, doc.TitleBlock.DrawingTitle);

            summary.CreatedEntityCount = allCreatedIds.Count;
            summary.Success = true;
            summary.Message = string.Format("Executed blueprint successfully: {0} entities created, {1} label collisions auto-refined.",
                summary.CreatedEntityCount, summary.AutoFixedCollisions);
            return summary;
        }

        private static List<ObjectId> BuildPrimitiveEntity(
            Database db,
            Transaction tr,
            BlockTable bt,
            BlockTableRecord ms,
            Dictionary<string, object> entSpec,
            double scale,
            Dictionary<string, Pt2> anchors)
        {
            List<ObjectId> ids = new List<ObjectId>();
            string type = JsonAccessor.Str(entSpec, "type", "line").ToLowerInvariant();
            string layer = GbStandardManager.ResolveLayerName(JsonAccessor.Str(entSpec, "layer", "粗实线"));
            GbStandardManager.EnsureLayer(db, tr, layer);
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);
            short colorIdx = (short)JsonAccessor.Int(entSpec, "colorIndex", 0);

            if (type == "line")
            {
                Pt2 a = ResolvePoint(entSpec, "start", "startAnchor", anchors, new Pt2(0, 0));
                Pt2 b = ResolvePoint(entSpec, "end", "endAnchor", anchors, new Pt2(10, 0));
                Line ln = new Line(new Point3d(a.X, a.Y, 0), new Point3d(b.X, b.Y, 0));
                ApplyCommonProps(ln, layer, colorIdx);
                ids.Add(ms.AppendEntity(ln));
                tr.AddNewlyCreatedDBObject(ln, true);
            }
            else if (type == "polyline")
            {
                List<Pt2> pts = JsonAccessor.Pts(entSpec, "points");
                if (pts.Count >= 2)
                {
                    double w = JsonAccessor.Num(entSpec, "width", 0.0);
                    Polyline pl = new Polyline(pts.Count);
                    ApplyCommonProps(pl, layer, colorIdx);
                    for (int i = 0; i < pts.Count; i++)
                        pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, w, w);
                    pl.Closed = JsonAccessor.Bool(entSpec, "closed", false);
                    ids.Add(ms.AppendEntity(pl));
                    tr.AddNewlyCreatedDBObject(pl, true);
                }
            }
            else if (type == "rectangle" || type == "rect")
            {
                Pt2 minPt = JsonAccessor.Pt(entSpec, "min", 0, 0);
                Pt2 maxPt = JsonAccessor.Pt(entSpec, "max", 0, 0);
                if (entSpec.ContainsKey("center"))
                {
                    Pt2 c = JsonAccessor.Pt(entSpec, "center", 0, 0);
                    double rw = JsonAccessor.Num(entSpec, "width", 20.0);
                    double rh = JsonAccessor.Num(entSpec, "height", 10.0);
                    minPt = new Pt2(c.X - rw * 0.5, c.Y - rh * 0.5);
                    maxPt = new Pt2(c.X + rw * 0.5, c.Y + rh * 0.5);
                }
                double lw = JsonAccessor.Num(entSpec, "lineWidth", 0.0);
                ids.Add(GbStandardManager.AppendRect(ms, tr, minPt.X, minPt.Y, maxPt.X, maxPt.Y, layer, lw));
            }
            else if (type == "polygon")
            {
                Pt2 c = ResolvePoint(entSpec, "center", "centerAnchor", anchors, new Pt2(0, 0));
                int sides = Math.Max(3, JsonAccessor.Int(entSpec, "sides", 6));
                double r = Math.Max(0.5, JsonAccessor.Num(entSpec, "radius", 10.0));
                double rot = JsonAccessor.Num(entSpec, "rotation", 0.0) * Math.PI / 180.0;
                Polyline pl = new Polyline(sides);
                ApplyCommonProps(pl, layer, colorIdx);
                for (int i = 0; i < sides; i++)
                {
                    double ang = rot + i * 2.0 * Math.PI / sides;
                    pl.AddVertexAt(i, new Point2d(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang)), 0, 0, 0);
                }
                pl.Closed = true;
                ids.Add(ms.AppendEntity(pl));
                tr.AddNewlyCreatedDBObject(pl, true);
            }
            else if (type == "circle")
            {
                Pt2 c = ResolvePoint(entSpec, "center", "centerAnchor", anchors, new Pt2(0, 0));
                double r = JsonAccessor.Num(entSpec, "radius", JsonAccessor.Num(entSpec, "diameter", 10.0) * 0.5);
                Circle cir = new Circle(new Point3d(c.X, c.Y, 0), Vector3d.ZAxis, Math.Max(0.1, r));
                ApplyCommonProps(cir, layer, colorIdx);
                ids.Add(ms.AppendEntity(cir));
                tr.AddNewlyCreatedDBObject(cir, true);
            }
            else if (type == "arc")
            {
                Pt2 c = ResolvePoint(entSpec, "center", "centerAnchor", anchors, new Pt2(0, 0));
                double r = Math.Max(0.1, JsonAccessor.Num(entSpec, "radius", 10.0));
                double sa = JsonAccessor.Num(entSpec, "startAngle", 0.0) * Math.PI / 180.0;
                double ea = JsonAccessor.Num(entSpec, "endAngle", 90.0) * Math.PI / 180.0;
                Arc arc = new Arc(new Point3d(c.X, c.Y, 0), r, sa, ea);
                ApplyCommonProps(arc, layer, colorIdx);
                ids.Add(ms.AppendEntity(arc));
                tr.AddNewlyCreatedDBObject(arc, true);
            }
            else if (type == "ellipse")
            {
                Pt2 c = ResolvePoint(entSpec, "center", "centerAnchor", anchors, new Pt2(0, 0));
                double rx = Math.Max(0.5, JsonAccessor.Num(entSpec, "rx", 20.0));
                double ry = Math.Max(0.2, JsonAccessor.Num(entSpec, "ry", 10.0));
                double rotRad = JsonAccessor.Num(entSpec, "rotation", 0.0) * Math.PI / 180.0;
                if (ry > rx)
                {
                    double tmp = rx; rx = ry; ry = tmp;
                    rotRad += Math.PI * 0.5;
                }
                Vector3d major = new Vector3d(rx * Math.Cos(rotRad), rx * Math.Sin(rotRad), 0);
                Ellipse el = new Ellipse(new Point3d(c.X, c.Y, 0), Vector3d.ZAxis, major, Math.Max(0.05, ry / rx), 0.0, 2.0 * Math.PI);
                ApplyCommonProps(el, layer, colorIdx);
                ids.Add(ms.AppendEntity(el));
                tr.AddNewlyCreatedDBObject(el, true);
            }
            else if (type == "spline")
            {
                List<Pt2> pts = JsonAccessor.Pts(entSpec, "points");
                if (pts.Count >= 2)
                {
                    Point3dCollection fitPts = new Point3dCollection();
                    for (int i = 0; i < pts.Count; i++)
                        fitPts.Add(new Point3d(pts[i].X, pts[i].Y, 0));
                    Spline sp = new Spline(fitPts, 3, 0.001);
                    ApplyCommonProps(sp, layer, colorIdx);
                    ids.Add(ms.AppendEntity(sp));
                    tr.AddNewlyCreatedDBObject(sp, true);
                }
            }
            else if (type == "section_hatch" || type == "hatch")
            {
                List<Pt2> pts = JsonAccessor.Pts(entSpec, "points");
                if (pts.Count >= 3)
                {
                    Polyline boundary = new Polyline(pts.Count);
                    boundary.Layer = "细实线";
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    for (int i = 0; i < pts.Count; i++)
                    {
                        boundary.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
                        if (pts[i].X < minX) minX = pts[i].X;
                        if (pts[i].Y < minY) minY = pts[i].Y;
                        if (pts[i].X > maxX) maxX = pts[i].X;
                        if (pts[i].Y > maxY) maxY = pts[i].Y;
                    }
                    boundary.Closed = true;
                    bool keepBorder = JsonAccessor.Bool(entSpec, "drawBoundary", false);
                    double pitch = JsonAccessor.Num(entSpec, "pitch", 3.0 * scale);
                    double angRad = JsonAccessor.Num(entSpec, "angle", 45.0) * Math.PI / 180.0;
                    ids.AddRange(MechanicalPack.AppendManualSectionLines(ms, tr, minX, minY, maxX, maxY, pitch, angRad, boundary));
                    if (keepBorder)
                    {
                        ids.Add(ms.AppendEntity(boundary));
                        tr.AddNewlyCreatedDBObject(boundary, true);
                    }
                    else
                    {
                        boundary.Dispose();
                    }
                }
            }
            else if (type == "text")
            {
                Pt2 pos = ResolvePoint(entSpec, "position", "anchor", anchors, new Pt2(0, 0));
                string content = JsonAccessor.Str(entSpec, "text", "");
                double h = JsonAccessor.Num(entSpec, "height", 3.5 * scale);
                double rot = JsonAccessor.Num(entSpec, "rotation", 0.0) * Math.PI / 180.0;
                string align = JsonAccessor.Str(entSpec, "align", "left").ToLowerInvariant();

                DBText txt = new DBText();
                txt.TextStyleId = textStyleId;
                ApplyCommonProps(txt, string.IsNullOrEmpty(JsonAccessor.Str(entSpec, "layer", "")) ? "文字说明" : layer, colorIdx);
                txt.Height = Math.Max(1.2, h);
                txt.WidthFactor = 0.72;
                txt.Rotation = rot;
                txt.TextString = content;

                Point3d pt = new Point3d(pos.X, pos.Y, 0);
                txt.Position = pt;
                if (align == "center" || align == "middle")
                {
                    txt.HorizontalMode = TextHorizontalMode.TextCenter;
                    txt.VerticalMode = TextVerticalMode.TextVerticalMid;
                    txt.AlignmentPoint = pt;
                    txt.AdjustAlignment(db);
                }
                else if (align == "right")
                {
                    txt.HorizontalMode = TextHorizontalMode.TextRight;
                    txt.AlignmentPoint = pt;
                    txt.AdjustAlignment(db);
                }
                ids.Add(ms.AppendEntity(txt));
                tr.AddNewlyCreatedDBObject(txt, true);
            }
            else if (type == "mtext")
            {
                Pt2 pos = ResolvePoint(entSpec, "position", "anchor", anchors, new Pt2(0, 0));
                MText mt = new MText();
                mt.TextStyleId = textStyleId;
                ApplyCommonProps(mt, string.IsNullOrEmpty(JsonAccessor.Str(entSpec, "layer", "")) ? "文字说明" : layer, colorIdx);
                mt.TextHeight = Math.Max(1.5, JsonAccessor.Num(entSpec, "height", 3.5 * scale));
                mt.Width = JsonAccessor.Num(entSpec, "width", 100.0 * scale);
                mt.Location = new Point3d(pos.X, pos.Y, 0);
                mt.Contents = JsonAccessor.Str(entSpec, "text", "");
                ids.Add(ms.AppendEntity(mt));
                tr.AddNewlyCreatedDBObject(mt, true);
            }
            else if (type == "block_insert")
            {
                string blkName = JsonAccessor.Str(entSpec, "blockName", "");
                if (!string.IsNullOrEmpty(blkName) && bt.Has(blkName))
                {
                    Pt2 pos = ResolvePoint(entSpec, "position", "anchor", anchors, new Pt2(0, 0));
                    double sx = JsonAccessor.Num(entSpec, "scale", 1.0);
                    double rot = JsonAccessor.Num(entSpec, "rotation", 0.0) * Math.PI / 180.0;
                    ObjectId btrId = bt[blkName];
                    BlockReference br = new BlockReference(new Point3d(pos.X, pos.Y, 0), btrId);
                    ApplyCommonProps(br, layer, colorIdx);
                    br.ScaleFactors = new Scale3d(sx, sx, sx);
                    br.Rotation = rot;
                    ids.Add(ms.AppendEntity(br));
                    tr.AddNewlyCreatedDBObject(br, true);

                    // 同步克隆块内属性定义 (AttributeDefinition -> AttributeReference)
                    BlockTableRecord defBtr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    Dictionary<string, object> attrVals = JsonAccessor.Obj(entSpec, "attributes");
                    if (defBtr.HasAttributeDefinitions)
                    {
                        foreach (ObjectId subId in defBtr)
                        {
                            AttributeDefinition ad = tr.GetObject(subId, OpenMode.ForRead) as AttributeDefinition;
                            if (ad != null && !ad.Constant)
                            {
                                AttributeReference ar = new AttributeReference();
                                ar.SetAttributeFromBlock(ad, br.BlockTransform);
                                if (attrVals != null && attrVals.ContainsKey(ad.Tag))
                                    ar.TextString = JsonAccessor.Str(attrVals, ad.Tag, ad.TextString);
                                br.AttributeCollection.AppendAttribute(ar);
                                tr.AddNewlyCreatedDBObject(ar, true);
                            }
                        }
                    }
                }
            }

            string regAnchor = JsonAccessor.Str(entSpec, "id", "");
            if (!string.IsNullOrEmpty(regAnchor) && entSpec.ContainsKey("center"))
                anchors[regAnchor] = JsonAccessor.Pt(entSpec, "center", 0, 0);

            return ids;
        }

        private static List<ObjectId> BuildAnnotation(
            Database db,
            Transaction tr,
            BlockTableRecord ms,
            Dictionary<string, object> ann,
            double scale,
            Dictionary<string, Pt2> anchors)
        {
            List<ObjectId> ids = new List<ObjectId>();
            string type = JsonAccessor.Str(ann, "type", "linear_dim").ToLowerInvariant();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            if (type == "linear_dim" || type == "aligned_dim")
            {
                Pt2 p1 = ResolvePoint(ann, "p1", "p1Anchor", anchors, new Pt2(0, 0));
                Pt2 p2 = ResolvePoint(ann, "p2", "p2Anchor", anchors, new Pt2(50, 0));
                string dir = JsonAccessor.Str(ann, "direction", "auto").ToLowerInvariant(); // horizontal | vertical | aligned | auto
                double offset = JsonAccessor.Num(ann, "offset", 12.0 * scale);
                string overrideText = JsonAccessor.Str(ann, "text", "");
                string prefix = JsonAccessor.Str(ann, "prefix", "").Replace("%%c", "Φ");
                string tolerance = JsonAccessor.Str(ann, "tolerance", "");

                if (type == "aligned_dim" || dir == "aligned")
                {
                    double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len > 1e-4)
                    {
                        double nx = -dy / len, ny = dx / len;
                        Point3d dimPt = new Point3d((p1.X + p2.X) * 0.5 + nx * offset, (p1.Y + p2.Y) * 0.5 + ny * offset, 0);
                        string txt = FormatDimLabel(len, overrideText, prefix, tolerance);
                        AlignedDimension ad = new AlignedDimension(
                            new Point3d(p1.X, p1.Y, 0),
                            new Point3d(p2.X, p2.Y, 0),
                            dimPt,
                            txt,
                            db.Dimstyle);
                        ad.Layer = "尺寸标注";
                        ids.Add(ms.AppendEntity(ad));
                        tr.AddNewlyCreatedDBObject(ad, true);
                    }
                }
                else
                {
                    bool isHoriz = dir == "horizontal" || (dir == "auto" && Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y));
                    double rot = isHoriz ? 0.0 : Math.PI * 0.5;
                    double measured = isHoriz ? Math.Abs(p2.X - p1.X) : Math.Abs(p2.Y - p1.Y);
                    Point3d dimLinePt = isHoriz
                        ? new Point3d((p1.X + p2.X) * 0.5, (offset >= 0 ? Math.Max(p1.Y, p2.Y) : Math.Min(p1.Y, p2.Y)) + offset, 0)
                        : new Point3d((offset >= 0 ? Math.Max(p1.X, p2.X) : Math.Min(p1.X, p2.X)) + offset, (p1.Y + p2.Y) * 0.5, 0);

                    string txt = FormatDimLabel(measured, overrideText, prefix, tolerance);
                    RotatedDimension rd = new RotatedDimension(
                        rot,
                        new Point3d(p1.X, p1.Y, 0),
                        new Point3d(p2.X, p2.Y, 0),
                        dimLinePt,
                        txt,
                        db.Dimstyle);
                    rd.Layer = "尺寸标注";
                    ids.Add(ms.AppendEntity(rd));
                    tr.AddNewlyCreatedDBObject(rd, true);
                }
            }
            else if (type == "diameter_dim" || type == "radial_dim")
            {
                Pt2 c = ResolvePoint(ann, "center", "centerAnchor", anchors, new Pt2(0, 0));
                double r = Math.Max(0.5, JsonAccessor.Num(ann, "radius", JsonAccessor.Num(ann, "diameter", 20.0) * 0.5));
                double ang = JsonAccessor.Num(ann, "angle", 45.0) * Math.PI / 180.0;
                double leaderLen = JsonAccessor.Num(ann, "leaderLength", 10.0 * scale);
                string overrideText = JsonAccessor.Str(ann, "text", "");

                if (type == "diameter_dim")
                {
                    Point3d chord1 = new Point3d(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang), 0);
                    Point3d chord2 = new Point3d(c.X - r * Math.Cos(ang), c.Y - r * Math.Sin(ang), 0);
                    string txt = string.IsNullOrEmpty(overrideText) ? string.Format("Φ{0:0.##}", r * 2.0) : overrideText.Replace("%%c", "Φ");
                    DiametricDimension dd = new DiametricDimension(chord1, chord2, leaderLen, txt, db.Dimstyle);
                    dd.Layer = "尺寸标注";
                    ids.Add(ms.AppendEntity(dd));
                    tr.AddNewlyCreatedDBObject(dd, true);
                }
                else
                {
                    Point3d chord = new Point3d(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang), 0);
                    string txt = string.IsNullOrEmpty(overrideText) ? string.Format("R{0:0.##}", r) : overrideText;
                    RadialDimension radDim = new RadialDimension(new Point3d(c.X, c.Y, 0), chord, leaderLen, txt, db.Dimstyle);
                    radDim.Layer = "尺寸标注";
                    ids.Add(ms.AppendEntity(radDim));
                    tr.AddNewlyCreatedDBObject(radDim, true);
                }
            }
            else if (type == "leader")
            {
                Pt2 tip = ResolvePoint(ann, "target", "targetAnchor", anchors, new Pt2(0, 0));
                Pt2 landing = ResolvePoint(ann, "landing", "landingAnchor", anchors, new Pt2(tip.X + 14 * scale, tip.Y + 12 * scale));
                string label = JsonAccessor.Str(ann, "text", "");
                double dir = landing.X >= tip.X ? 1.0 : -1.0;
                double shelfW = Math.Max(10.0 * scale, (label.Length * 2.5 + 3.0) * scale);

                ids.Add(GbStandardManager.AppendLine(ms, tr, tip.X, tip.Y, landing.X, landing.Y, "细实线"));
                ids.Add(GbStandardManager.AppendLine(ms, tr, landing.X, landing.Y, landing.X + dir * shelfW, landing.Y, "细实线"));
                ids.Add(MechanicalPack.DrawArrowHead(ms, tr, landing, tip, 3.0 * scale, "细实线"));

                if (!string.IsNullOrEmpty(label))
                {
                    ids.Add(GbStandardManager.AppendCenteredText(
                        ms, tr, textStyleId, label,
                        landing.X + dir * shelfW * 0.5,
                        landing.Y + 2.4 * scale,
                        2.8 * scale,
                        "文字说明"));
                }
            }
            else if (type == "roughness")
            {
                ids.AddRange(MechanicalPack.BuildSurfaceRoughness(db, tr, ms, ann, scale));
            }
            else if (type == "gdt_frame")
            {
                ids.AddRange(MechanicalPack.BuildGdtFrame(db, tr, ms, ann, scale));
            }

            return ids;
        }

        private static string FormatDimLabel(double measuredVal, string overrideText, string prefix, string tolerance)
        {
            if (!string.IsNullOrEmpty(overrideText))
                return overrideText.Replace("%%c", "Φ");
            if (string.IsNullOrEmpty(prefix) && string.IsNullOrEmpty(tolerance))
                return "<>"; // 使用 AutoCAD 原生关联测量值
            string valStr = Math.Round(measuredVal, 2).ToString("0.##");
            return string.Format("{0}{1}{2}", prefix ?? "", valStr, string.IsNullOrEmpty(tolerance) ? "" : (" " + tolerance));
        }

        private static Pt2 ResolvePoint(Dictionary<string, object> d, string ptKey, string anchorKey, Dictionary<string, Pt2> anchors, Pt2 defPt)
        {
            string an = JsonAccessor.Str(d, anchorKey, "");
            if (!string.IsNullOrEmpty(an) && anchors != null)
            {
                Pt2 found;
                if (anchors.TryGetValue(an, out found))
                {
                    Pt2 delta = JsonAccessor.Pt(d, "anchorOffset", 0, 0);
                    return found.Offset(delta.X, delta.Y);
                }
            }
            return JsonAccessor.Pt(d, ptKey, defPt.X, defPt.Y);
        }

        private static int GetLayerWeightMm100(LayerTable lt, Transaction tr, string layerName, int fallback)
        {
            if (lt == null || !lt.Has(layerName)) return fallback;
            LayerTableRecord ltr = tr.GetObject(lt[layerName], OpenMode.ForRead) as LayerTableRecord;
            if (ltr == null) return fallback;
            int val = (int)ltr.LineWeight;
            return val > 0 ? val : fallback;
        }

        private static void ApplyCommonProps(Entity ent, string layer, short colorIndex)
        {
            ent.Layer = layer;
            if (colorIndex > 0 && colorIndex <= 255)
                ent.Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex);
        }
    }
}
