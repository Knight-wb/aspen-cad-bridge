using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;

namespace CadPilot.Core.Audit
{
    /// <summary>
    /// 确定性空间几何与国标合规审计器：检测文字重叠、文字压轮廓线、管线近似悬空断连、图框越界与非标图层，并对自由文本执行排斥避让自动微调。
    /// </summary>
    public static class DrawingAuditor
    {
        private class TextEntry
        {
            public ObjectId Id;
            public string Handle;
            public DBText DbTextRef;
            public Box2 Bounds;
            public bool IsProtectedTableText;
        }

        private struct ContourSeg
        {
            public string Handle;
            public Pt2 A;
            public Pt2 B;
            public Box2 Bounds;
        }

        public static Dictionary<string, object> AuditDatabase(Database db, double scale = 1.0, bool autoFix = false)
        {
            Dictionary<string, object> report = new Dictionary<string, object>();
            int fixedCount = 0;
            List<AuditIssue> issues;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                Box2? detectedFrame = DetectInnerFrameBox(tr, ms);
                issues = AuditInTransaction(db, tr, ms, detectedFrame, scale, autoFix, out fixedCount);
                if (autoFix && fixedCount > 0)
                    tr.Commit();
                else
                    tr.Abort();
            }

            List<object> issueList = new List<object>();
            int errCount = 0, warnCount = 0;
            for (int i = 0; i < issues.Count; i++)
            {
                issueList.Add(issues[i].ToDict());
                if (!issues[i].AutoFixed)
                {
                    if (issues[i].Severity == "error") errCount++;
                    else warnCount++;
                }
            }

            report["success"] = true;
            report["errorCount"] = errCount;
            report["warningCount"] = warnCount;
            report["autoFixedCount"] = fixedCount;
            report["clean"] = (errCount == 0 && warnCount == 0);
            report["issues"] = issueList;
            return report;
        }

        public static List<AuditIssue> AuditInTransaction(
            Database db,
            Transaction tr,
            BlockTableRecord ms,
            Box2? innerFrame,
            double scale,
            bool enableAutoFix,
            out int autoFixedCount)
        {
            return AuditInTransaction(db, tr, ms, innerFrame, null, scale, enableAutoFix, out autoFixedCount);
        }

        public static List<AuditIssue> AuditInTransaction(
            Database db,
            Transaction tr,
            BlockTableRecord ms,
            Box2? innerFrame,
            IList<Box2> protectedZones,
            double scale,
            bool enableAutoFix,
            out int autoFixedCount)
        {
            return AuditInTransaction(db, tr, ms, innerFrame, protectedZones, null, scale, enableAutoFix, out autoFixedCount);
        }

        public static List<AuditIssue> AuditInTransaction(
            Database db,
            Transaction tr,
            BlockTableRecord ms,
            Box2? innerFrame,
            IList<Box2> protectedZones,
            IList<Box2> equipmentObstacles,
            double scale,
            bool enableAutoFix,
            out int autoFixedCount)
        {
            autoFixedCount = 0;
            if (scale <= 0.01) scale = 1.0;

            List<AuditIssue> issues = new List<AuditIssue>();
            List<TextEntry> texts = new List<TextEntry>();
            List<ContourSeg> contours = new List<ContourSeg>();
            List<ContourSeg> pipeSegs = new List<ContourSeg>();

            // 保护右下角标题栏/明细表与右上角管口表内部单元格文字及登记受保护区域不被误判挪位
            List<Box2> tableZones = new List<Box2>();
            if (protectedZones != null)
                tableZones.AddRange(protectedZones);
            if (innerFrame.HasValue)
            {
                Box2 f = innerFrame.Value;
                tableZones.Add(new Box2(f.MaxX - 185.0 * scale, f.MinY - 2.0 * scale, f.MaxX + 2.0 * scale, f.MinY + 135.0 * scale));
                tableZones.Add(new Box2(f.MaxX - 165.0 * scale, f.MaxY - 95.0 * scale, f.MaxX + 2.0 * scale, f.MaxY + 2.0 * scale));
            }

            foreach (ObjectId oid in ms)
            {
                Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                string h = ent.Handle.ToString();

                // 1. 非国标默认图层检查
                if (ent.Layer == "0" || string.Equals(ent.Layer, "Defpoints", StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new AuditIssue
                    {
                        Severity = "warning",
                        Category = "layer_standard",
                        Message = string.Format("图元 {0} 位于默认图层 '{1}'，建议归入国标专业图层。", h, ent.Layer),
                        EntityHandle = h
                    });
                }

                // 2. 图框越界检查（排除外图框线与对中符号本身）
                if (innerFrame.HasValue && ent.Layer != "图框标题栏" && ent.Layer != "细实线")
                {
                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        Box2 eb = new Box2(ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y);
                        if (eb.Contains(innerFrame.Value, 1.0 * scale))
                            continue; // 外图框裁切边线包围内图框，属于图幅组成部分
                        if (Box2.IsInProtectedZones(eb, protectedZones, 1.5 * scale))
                            continue; // 分区图框/会签栏属于图幅边框区域
                        if (!innerFrame.Value.Contains(eb, 2.5 * scale))
                        {
                            Pt2 c = eb.Center;
                            issues.Add(new AuditIssue
                            {
                                Severity = "error",
                                Category = "frame_overflow",
                                Message = string.Format("图元 {0} ({1}) 超出内图框有效边界。", h, ent.GetType().Name),
                                EntityHandle = h,
                                X = c.X,
                                Y = c.Y
                            });
                        }
                    }
                    catch { }
                }

                // 收集文本与轮廓线段
                DBText dbt = ent as DBText;
                if (dbt != null && !string.IsNullOrEmpty(dbt.TextString))
                {
                    Box2 tb = EstimateDbTextBox(dbt);
                    bool inTable = false;
                    for (int z = 0; z < tableZones.Count; z++)
                    {
                        if (tableZones[z].Contains(tb, 1.0)) { inTable = true; break; }
                    }
                    texts.Add(new TextEntry { Id = oid, Handle = h, DbTextRef = dbt, Bounds = tb, IsProtectedTableText = inTable });
                    continue;
                }

                Line ln = ent as Line;
                if (ln != null)
                {
                    Pt2 a = new Pt2(ln.StartPoint.X, ln.StartPoint.Y);
                    Pt2 b = new Pt2(ln.EndPoint.X, ln.EndPoint.Y);
                    ContourSeg seg = new ContourSeg { Handle = h, A = a, B = b, Bounds = new Box2(a.X, a.Y, b.X, b.Y) };
                    if (ent.Layer == "粗实线" || ent.Layer == "墙体线" || ent.Layer == "工艺主物料线")
                        contours.Add(seg);
                    if (ent.Layer == "工艺主物料线" || ent.Layer == "辅物料管线")
                        pipeSegs.Add(seg);
                }
            }

            // 3. 文字互撞与文字压粗实线检测 + 8 向排斥力自动避让微调
            for (int i = 0; i < texts.Count; i++)
            {
                TextEntry ti = texts[i];
                if (ti.IsProtectedTableText) continue;

                string hitHandle = null;
                string hitCat = null;

                for (int j = 0; j < i; j++)
                {
                    if (texts[j].Bounds.Intersects(ti.Bounds, -0.35 * scale))
                    {
                        hitHandle = texts[j].Handle;
                        hitCat = "text_overlap";
                        break;
                    }
                }

                if (hitCat == null)
                {
                    for (int c = 0; c < contours.Count; c++)
                    {
                        if (SegmentIntersectsBox(contours[c].A, contours[c].B, ti.Bounds.Expand(-0.2 * scale)))
                        {
                            hitHandle = contours[c].Handle;
                            hitCat = "text_cross_contour";
                            break;
                        }
                    }
                }

                if (hitCat != null)
                {
                    bool fixedOk = false;
                    if (enableAutoFix && ti.DbTextRef != null)
                    {
                        fixedOk = TryRelocateText(db, ti, texts, contours, innerFrame, scale);
                        if (fixedOk) autoFixedCount++;
                    }

                    Pt2 center = ti.Bounds.Center;
                    issues.Add(new AuditIssue
                    {
                        Severity = fixedOk ? "info" : "warning",
                        Category = hitCat,
                        Message = hitCat == "text_overlap"
                            ? string.Format("文本 '{0}' ({1}) 与图元 {2} 发生重叠{3}。", ti.DbTextRef.TextString, ti.Handle, hitHandle, fixedOk ? "（已自动避让微调）" : "")
                            : string.Format("文本 '{0}' ({1}) 压过主轮廓线 {2}{3}。", ti.DbTextRef.TextString, ti.Handle, hitHandle, fixedOk ? "（已自动避让微调）" : ""),
                        EntityHandle = ti.Handle,
                        SecondaryHandle = hitHandle,
                        X = center.X,
                        Y = center.Y,
                        AutoFixed = fixedOk
                    });
                }
            }

            // 4. 工艺管线微小未闭合缝隙检查（0.3 ~ 2.5 * scale 疑似漏捕点）
            double minGap = 0.3 * scale;
            double maxGap = 2.5 * scale;
            for (int i = 0; i < pipeSegs.Count; i++)
            {
                Pt2[] ends = new Pt2[] { pipeSegs[i].A, pipeSegs[i].B };
                for (int e = 0; e < 2; e++)
                {
                    Pt2 ep = ends[e];
                    bool connected = false;
                    double nearestGap = double.MaxValue;
                    string nearHandle = null;

                    for (int j = 0; j < pipeSegs.Count; j++)
                    {
                        if (i == j) continue;
                        double d = DistancePointToSegment(ep, pipeSegs[j].A, pipeSegs[j].B);
                        if (d < minGap) { connected = true; break; }
                        if (d < nearestGap) { nearestGap = d; nearHandle = pipeSegs[j].Handle; }
                    }

                    if (!connected && nearestGap >= minGap && nearestGap <= maxGap)
                    {
                        issues.Add(new AuditIssue
                        {
                            Severity = "warning",
                            Category = "dangling_endpoint",
                            Message = string.Format("管线 {0} 端点距管线 {1} 存在 {2:0.00}mm 微小未闭合间隙。", pipeSegs[i].Handle, nearHandle, nearestGap),
                            EntityHandle = pipeSegs[i].Handle,
                            SecondaryHandle = nearHandle,
                            X = ep.X,
                            Y = ep.Y
                        });
                    }
                }
            }

            // 5. 管道穿设备本体检测 (pipe_cross_equipment)
            if (equipmentObstacles != null && equipmentObstacles.Count > 0)
            {
                for (int i = 0; i < pipeSegs.Count; i++)
                {
                    Pt2 a = pipeSegs[i].A;
                    Pt2 b = pipeSegs[i].B;
                    double dx = b.X - a.X;
                    double dy = b.Y - a.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 3.6 * scale) continue;
                    Pt2 sa = new Pt2(a.X + dx / len * 1.6 * scale, a.Y + dy / len * 1.6 * scale);
                    Pt2 sb = new Pt2(b.X - dx / len * 1.6 * scale, b.Y - dy / len * 1.6 * scale);
                    for (int ob = 0; ob < equipmentObstacles.Count; ob++)
                    {
                        Box2 insetOb = equipmentObstacles[ob].Expand(-1.5 * scale);
                        if (insetOb.Width <= 1.0 || insetOb.Height <= 1.0) continue;
                        if (SegmentIntersectsBox(sa, sb, insetOb))
                        {
                            Pt2 mid = new Pt2((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                            issues.Add(new AuditIssue
                            {
                                Severity = "error",
                                Category = "pipe_cross_equipment",
                                Message = string.Format("管线 {0} 穿过设备实体边界，必须改为正交绕障布线。", pipeSegs[i].Handle),
                                EntityHandle = pipeSegs[i].Handle,
                                X = mid.X,
                                Y = mid.Y
                            });
                            break;
                        }
                    }
                }
            }

            return issues;
        }

        private static bool TryRelocateText(
            Database db,
            TextEntry target,
            List<TextEntry> allTexts,
            List<ContourSeg> contours,
            Box2? innerFrame,
            double scale)
        {
            double step = Math.Max(2.2 * scale, target.Bounds.Height * 0.75);
            double[,] dirs = new double[,]
            {
                { 0, 1 }, { 0, -1 }, { 1, 0 }, { -1, 0 },
                { 1, 1 }, { -1, 1 }, { 1, -1 }, { -1, -1 }
            };

            for (int ring = 1; ring <= 3; ring++)
            {
                for (int d = 0; d < 8; d++)
                {
                    double dx = dirs[d, 0] * step * ring;
                    double dy = dirs[d, 1] * step * ring;
                    Box2 cand = new Box2(target.Bounds.MinX + dx, target.Bounds.MinY + dy, target.Bounds.MaxX + dx, target.Bounds.MaxY + dy);

                    if (innerFrame.HasValue && !innerFrame.Value.Contains(cand, 0.5))
                        continue;

                    bool hit = false;
                    for (int k = 0; k < allTexts.Count; k++)
                    {
                        if (allTexts[k].Id == target.Id) continue;
                        if (allTexts[k].Bounds.Intersects(cand, -0.15 * scale)) { hit = true; break; }
                    }
                    if (hit) continue;

                    for (int c = 0; c < contours.Count; c++)
                    {
                        if (SegmentIntersectsBox(contours[c].A, contours[c].B, cand)) { hit = true; break; }
                    }
                    if (hit) continue;

                    // 找到干净避让位置，升级写锁执行平移
                    target.DbTextRef.UpgradeOpen();
                    Matrix3d disp = Matrix3d.Displacement(new Vector3d(dx, dy, 0));
                    target.DbTextRef.TransformBy(disp);
                    target.Bounds = cand;
                    return true;
                }
            }
            return false;
        }

        private static Box2 EstimateDbTextBox(DBText txt)
        {
            try
            {
                Extents3d ext = txt.GeometricExtents;
                if (ext.MaxPoint.X > ext.MinPoint.X && ext.MaxPoint.Y > ext.MinPoint.Y)
                    return new Box2(ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y);
            }
            catch { }

            double h = Math.Max(1.5, txt.Height);
            double w = Math.Max(h, (txt.TextString != null ? txt.TextString.Length : 1) * h * 0.68);
            Point3d p = (txt.HorizontalMode == TextHorizontalMode.TextLeft && txt.VerticalMode == TextVerticalMode.TextBase)
                ? txt.Position
                : txt.AlignmentPoint;
            if (txt.HorizontalMode == TextHorizontalMode.TextCenter)
                return new Box2(p.X - w * 0.5, p.Y - h * 0.5, p.X + w * 0.5, p.Y + h * 0.5);
            return new Box2(p.X, p.Y, p.X + w, p.Y + h);
        }

        private static Box2? DetectInnerFrameBox(Transaction tr, BlockTableRecord ms)
        {
            Box2? largest = null;
            double maxArea = 0;
            foreach (ObjectId oid in ms)
            {
                Polyline pl = tr.GetObject(oid, OpenMode.ForRead) as Polyline;
                if (pl == null || pl.IsErased || pl.Layer != "图框标题栏" || !pl.Closed || pl.NumberOfVertices != 4)
                    continue;
                try
                {
                    Extents3d ext = pl.GeometricExtents;
                    Box2 b = new Box2(ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y);
                    double area = b.Width * b.Height;
                    if (area > maxArea) { maxArea = area; largest = b; }
                }
                catch { }
            }
            return largest;
        }

        private static bool SegmentIntersectsBox(Pt2 a, Pt2 b, Box2 box)
        {
            Box2 sb = new Box2(a.X, a.Y, b.X, b.Y);
            if (!sb.Intersects(box)) return false;

            // 四顶点在框内或与四边相交
            if (a.X >= box.MinX && a.X <= box.MaxX && a.Y >= box.MinY && a.Y <= box.MaxY) return true;
            if (b.X >= box.MinX && b.X <= box.MaxX && b.Y >= box.MinY && b.Y <= box.MaxY) return true;

            Pt2 c00 = new Pt2(box.MinX, box.MinY), c10 = new Pt2(box.MaxX, box.MinY);
            Pt2 c11 = new Pt2(box.MaxX, box.MaxY), c01 = new Pt2(box.MinX, box.MaxY);
            return SegmentsCross(a, b, c00, c10) || SegmentsCross(a, b, c10, c11) ||
                   SegmentsCross(a, b, c11, c01) || SegmentsCross(a, b, c01, c00);
        }

        private static bool SegmentsCross(Pt2 p1, Pt2 p2, Pt2 p3, Pt2 p4)
        {
            double d1 = Cross(p3, p4, p1);
            double d2 = Cross(p3, p4, p2);
            double d3 = Cross(p1, p2, p3);
            double d4 = Cross(p1, p2, p4);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
                   ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        private static double Cross(Pt2 a, Pt2 b, Pt2 c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }

        private static double DistancePointToSegment(Pt2 p, Pt2 a, Pt2 b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq < 1e-9) return p.DistanceTo(a);
            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;
            return p.DistanceTo(new Pt2(a.X + t * dx, a.Y + t * dy));
        }
    }
}
