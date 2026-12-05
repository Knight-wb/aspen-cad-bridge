using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.DomainPacks
{
    /// <summary>
    /// 机械工程参数化组件库：阶梯轴（含键槽、倒角、移出断面）、标准渐开线直齿圆柱齿轮（啮合端面+全剖主视）、法兰盘孔阵、粗糙度与形位公差。
    /// </summary>
    public static class MechanicalPack
    {
        public static List<ObjectId> BuildComponent(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
            string idPrefix = JsonAccessor.Str(comp, "id", "mech");

            switch (type)
            {
                case "mech_stepped_shaft":
                    return BuildSteppedShaft(db, tr, btr, comp, scale, idPrefix, anchors, obstacles);
                case "mech_spur_gear":
                    return BuildSpurGear(db, tr, btr, comp, scale, idPrefix, anchors, obstacles);
                case "mech_flange":
                    return BuildFlange(db, tr, btr, comp, scale, idPrefix, anchors, obstacles);
                case "mech_surface_roughness":
                    return BuildSurfaceRoughness(db, tr, btr, comp, scale);
                case "mech_gdt_frame":
                    return BuildGdtFrame(db, tr, btr, comp, scale);
                default:
                    return new List<ObjectId>();
            }
        }

        private static List<ObjectId> BuildSteppedShaft(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            Pt2 origin = JsonAccessor.Pt(comp, "origin", 80, 160);
            List<Dictionary<string, object>> segs = JsonAccessor.ObjArr(comp, "segments");
            if (segs.Count == 0) return ids;

            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);
            double curX = origin.X;
            double maxDia = 0.0;
            double prevDia = 0.0;

            for (int i = 0; i < segs.Count; i++)
            {
                Dictionary<string, object> seg = segs[i];
                double len = Math.Max(2.0, JsonAccessor.Num(seg, "length", 40.0));
                double dia = Math.Max(4.0, JsonAccessor.Num(seg, "diameter", 30.0));
                double chL = Math.Max(0.0, JsonAccessor.Num(seg, "chamferLeft", i == 0 ? 1.5 : 0.0));
                double chR = Math.Max(0.0, JsonAccessor.Num(seg, "chamferRight", i == segs.Count - 1 ? 1.5 : 0.0));
                if (dia > maxDia) maxDia = dia;

                double r = dia * 0.5;
                double x0 = curX;
                double x1 = curX + len;

                // 阶梯台阶端面线
                if (i > 0 && Math.Abs(dia - prevDia) > 0.01)
                {
                    double rMax = Math.Max(r, prevDia * 0.5);
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x0, origin.Y - rMax, x0, origin.Y + rMax, "粗实线"));
                }

                // 左端倒角与端面
                double topX0 = x0 + chL;
                double topX1 = x1 - chR;
                if (chL > 0.01 && (i == 0 || dia > prevDia))
                {
                    double innerR = i == 0 ? Math.Max(1.0, r - chL) : Math.Max(prevDia * 0.5, r - chL);
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x0, origin.Y - innerR, x0, origin.Y + innerR, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x0, origin.Y + innerR, topX0, origin.Y + r, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x0, origin.Y - innerR, topX0, origin.Y - r, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, topX0, origin.Y - r, topX0, origin.Y + r, "细实线"));
                }
                else if (i == 0)
                {
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x0, origin.Y - r, x0, origin.Y + r, "粗实线"));
                    topX0 = x0;
                }
                else
                {
                    topX0 = x0;
                }

                // 右端倒角与端面
                double nextDia = (i + 1 < segs.Count) ? JsonAccessor.Num(segs[i + 1], "diameter", 30.0) : 0.0;
                if (chR > 0.01 && (i == segs.Count - 1 || dia > nextDia))
                {
                    double innerR = (i == segs.Count - 1) ? Math.Max(1.0, r - chR) : Math.Max(nextDia * 0.5, r - chR);
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x1, origin.Y - innerR, x1, origin.Y + innerR, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, topX1, origin.Y + r, x1, origin.Y + innerR, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, topX1, origin.Y - r, x1, origin.Y - innerR, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, topX1, origin.Y - r, topX1, origin.Y + r, "细实线"));
                }
                else if (i == segs.Count - 1)
                {
                    ids.Add(GbStandardManager.AppendLine(btr, tr, x1, origin.Y - r, x1, origin.Y + r, "粗实线"));
                    topX1 = x1;
                }
                else
                {
                    topX1 = x1;
                }

                // 上下母线
                ids.Add(GbStandardManager.AppendLine(btr, tr, topX0, origin.Y + r, topX1, origin.Y + r, "粗实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, topX0, origin.Y - r, topX1, origin.Y - r, "粗实线"));

                // 平键键槽（正投影俯视跑道圆腰形槽 + 移出断面图）
                Dictionary<string, object> kw = JsonAccessor.Obj(seg, "keyway");
                if (kw != null)
                {
                    double kwW = JsonAccessor.Num(kw, "width", 8.0);
                    double kwL = JsonAccessor.Num(kw, "length", Math.Max(12.0, len * 0.65));
                    double kwDepth = JsonAccessor.Num(kw, "depth", 4.0);
                    double kwX0 = x0 + (len - kwL) * 0.5;
                    double kwR = kwW * 0.5;
                    double leftCenter = kwX0 + kwR;
                    double rightCenter = kwX0 + kwL - kwR;

                    // 主视图上的圆头平键槽轮廓
                    ids.Add(GbStandardManager.AppendLine(btr, tr, leftCenter, origin.Y + kwR, rightCenter, origin.Y + kwR, "粗实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, leftCenter, origin.Y - kwR, rightCenter, origin.Y - kwR, "粗实线"));
                    ids.Add(AppendArc(btr, tr, leftCenter, origin.Y, kwR, Math.PI * 0.5, Math.PI * 1.5, "粗实线"));
                    ids.Add(AppendArc(btr, tr, rightCenter, origin.Y, kwR, -Math.PI * 0.5, Math.PI * 0.5, "粗实线"));

                    // 可选自动生成下方移出断面图 A-A
                    if (JsonAccessor.Bool(kw, "drawSection", true))
                    {
                        string secName = JsonAccessor.Str(kw, "sectionLabel", "A");
                        double cutX = (leftCenter + rightCenter) * 0.5;
                        double cutTickLen = 6.0 * scale;
                        ids.Add(GbStandardManager.AppendRect(btr, tr, cutX - 0.3 * scale, origin.Y + r + 2.0 * scale, cutX + 0.3 * scale, origin.Y + r + 2.0 * scale + cutTickLen, "粗实线", 0.5 * scale));
                        ids.Add(GbStandardManager.AppendRect(btr, tr, cutX - 0.3 * scale, origin.Y - r - 2.0 * scale - cutTickLen, cutX + 0.3 * scale, origin.Y - r - 2.0 * scale, "粗实线", 0.5 * scale));
                        ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, secName, cutX + 4.5 * scale, origin.Y + r + 5.0 * scale, 3.8 * scale, "文字说明"));
                        ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, secName, cutX + 4.5 * scale, origin.Y - r - 5.0 * scale, 3.8 * scale, "文字说明"));

                        double secCy = JsonAccessor.Num(kw, "sectionCenterY", origin.Y - maxDia * 1.35 - 18.0 * scale);
                        double secCx = cutX;
                        ids.AddRange(DrawKeyedShaftSection(btr, tr, textStyleId, secCx, secCy, r, kwW, kwDepth, secName + "-" + secName, scale));
                        anchors[idPrefix + ".section_" + secName + "_center"] = new Pt2(secCx, secCy);
                    }
                }

                anchors[string.Format("{0}.seg{1}_start", idPrefix, i)] = new Pt2(x0, origin.Y);
                anchors[string.Format("{0}.seg{1}_end", idPrefix, i)] = new Pt2(x1, origin.Y);
                anchors[string.Format("{0}.seg{1}_top", idPrefix, i)] = new Pt2((x0 + x1) * 0.5, origin.Y + r);
                anchors[string.Format("{0}.seg{1}_bot", idPrefix, i)] = new Pt2((x0 + x1) * 0.5, origin.Y - r);
                anchors[string.Format("{0}.seg{1}_top_left", idPrefix, i)] = new Pt2(x0, origin.Y + r);
                anchors[string.Format("{0}.seg{1}_top_right", idPrefix, i)] = new Pt2(x1, origin.Y + r);
                anchors[string.Format("{0}.seg{1}_bot_left", idPrefix, i)] = new Pt2(x0, origin.Y - r);
                anchors[string.Format("{0}.seg{1}_bot_right", idPrefix, i)] = new Pt2(x1, origin.Y - r);

                prevDia = dia;
                curX = x1;
            }

            // 全轴对称细点画线（左右各伸出 8mm）
            double ext = 8.0 * scale;
            ids.Add(GbStandardManager.AppendLine(btr, tr, origin.X - ext, origin.Y, curX + ext, origin.Y, "细点画线"));

            anchors[idPrefix + ".left"] = new Pt2(origin.X, origin.Y);
            anchors[idPrefix + ".right"] = new Pt2(curX, origin.Y);
            obstacles.Add(new Box2(origin.X, origin.Y - maxDia * 0.5, curX, origin.Y + maxDia * 0.5));
            return ids;
        }

        private static List<ObjectId> DrawKeyedShaftSection(
            BlockTableRecord btr,
            Transaction tr,
            ObjectId textStyleId,
            double cx,
            double cy,
            double r,
            double kwW,
            double kwDepth,
            string title,
            double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double halfW = Math.Min(r * 0.7, kwW * 0.5);
            double angRight = Math.Asin(halfW / r); // 顶部开口右角 (从 +Y 顺时针算 -> 极角 pi/2 - angRight)
            double a1 = Math.PI * 0.5 + angRight;
            double a2 = Math.PI * 2.5 - angRight;
            double topY = Math.Sqrt(r * r - halfW * halfW);
            double bottomKeyY = topY - kwDepth;

            // 构造闭合带键槽圆形截面多段线并填充金属剖面线
            int arcSamples = 40;
            Polyline loop = new Polyline(arcSamples + 5);
            loop.Layer = "粗实线";
            loop.AddVertexAt(0, new Point2d(cx - halfW, cy + topY), 0, 0, 0);
            for (int k = 1; k <= arcSamples; k++)
            {
                double ang = a1 + (a2 - a1) * k / arcSamples;
                loop.AddVertexAt(k, new Point2d(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang)), 0, 0, 0);
            }
            loop.AddVertexAt(arcSamples + 1, new Point2d(cx + halfW, cy + bottomKeyY), 0, 0, 0);
            loop.AddVertexAt(arcSamples + 2, new Point2d(cx - halfW, cy + bottomKeyY), 0, 0, 0);
            loop.Closed = true;

            ObjectId loopId = btr.AppendEntity(loop);
            tr.AddNewlyCreatedDBObject(loop, true);
            ids.Add(loopId);

            ids.AddRange(AppendManualSectionLines(btr, tr, cx - r, cy - r, cx + r, cy + r, 3.2 * scale, Math.PI * 0.25, loop));

            double cExt = r + 4.5 * scale;
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx - cExt, cy, cx + cExt, cy, "细点画线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx, cy - cExt, cx, cy + cExt, "细点画线"));
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, title, cx, cy + r + 8.5 * scale, 4.0 * scale, "文字说明"));
            return ids;
        }

        private static List<ObjectId> BuildSpurGear(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            Pt2 center = JsonAccessor.Pt(comp, "center", 230, 175);
            double m = Math.Max(1.0, JsonAccessor.Num(comp, "module", 3.0));
            int z = Math.Max(10, JsonAccessor.Int(comp, "teeth", 28));
            double boreDia = JsonAccessor.Num(comp, "boreDiameter", 26.0);
            double hubDia = JsonAccessor.Num(comp, "hubDiameter", 46.0);
            double faceWidth = JsonAccessor.Num(comp, "faceWidth", 28.0);
            double hubWidth = JsonAccessor.Num(comp, "hubWidth", 36.0);
            bool drawFrontTeeth = JsonAccessor.Bool(comp, "drawEndView", true);
            bool drawAxialSection = JsonAccessor.Bool(comp, "drawAxialSection", true);

            double rPitch = 0.5 * m * z;
            double rAdd = rPitch + m;
            double rDed = Math.Max(hubDia * 0.5 + 2.0, rPitch - 1.25 * m);
            double rBore = boreDia * 0.5;
            double rHub = hubDia * 0.5;

            if (drawFrontTeeth)
            {
                Polyline gearOutline = MathCurveGenerator.CreateInvoluteGearPolyline(center.X, center.Y, m, z, 20.0, "粗实线");
                ids.Add(btr.AppendEntity(gearOutline));
                tr.AddNewlyCreatedDBObject(gearOutline, true);

                // 分度圆（细点画线）
                ids.Add(AppendCircle(btr, tr, center.X, center.Y, rPitch, "细点画线"));
                // 轮毂外圆与带键槽轴孔
                ids.Add(AppendCircle(btr, tr, center.X, center.Y, rHub, "粗实线"));

                double kwW = Math.Max(4.0, Math.Round(boreDia * 0.28));
                double kwT2 = Math.Max(2.0, Math.Round(kwW * 0.42));
                ids.Add(AppendKeyedBore(btr, tr, center.X, center.Y, rBore, kwW, kwT2));

                // 腹板均布 6 个减重孔（当齿根圆与轮毂空间充足时自动生成）
                double webMidR = 0.5 * (rHub + rDed - 3.0 * m);
                double holeR = (rDed - 3.0 * m - rHub) * 0.26;
                if (holeR >= 3.5)
                {
                    ids.Add(AppendCircle(btr, tr, center.X, center.Y, webMidR, "细点画线"));
                    for (int k = 0; k < 6; k++)
                    {
                        double ang = k * Math.PI / 3.0;
                        double hx = center.X + webMidR * Math.Cos(ang);
                        double hy = center.Y + webMidR * Math.Sin(ang);
                        ids.Add(AppendCircle(btr, tr, hx, hy, holeR, "粗实线"));
                    }
                }

                double cExt = rAdd + 8.0 * scale;
                ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - cExt, center.Y, center.X + cExt, center.Y, "细点画线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, center.X, center.Y - cExt, center.X, center.Y + cExt, "细点画线"));
                obstacles.Add(new Box2(center.X - rAdd, center.Y - rAdd, center.X + rAdd, center.Y + rAdd));
            }

            // 轴向全剖主视图（国标规定：齿顶圆粗实线、分度圆细点画线、齿根圆在剖视图中画粗实线且轮齿部分不画剖面线！）
            if (drawAxialSection)
            {
                double secX = JsonAccessor.Num(comp, "sectionCenterX", center.X - rAdd - Math.Max(faceWidth, hubWidth) - 36.0 * scale);
                double secY = center.Y;
                double halfB = faceWidth * 0.5;
                double halfHub = hubWidth * 0.5;
                double halfWeb = Math.Max(6.0, faceWidth * 0.36) * 0.5;
                double rRimInner = Math.Max(rHub + 2.0, rDed - 2.5 * m);
                double kwT2 = Math.Max(2.0, Math.Round(boreDia * 0.28 * 0.42));

                // 齿圈上下外轮廓（轮齿区不填充剖面线）
                ids.Add(GbStandardManager.AppendRect(btr, tr, secX - halfB, secY + rDed, secX + halfB, secY + rAdd, "粗实线", 0));
                ids.Add(GbStandardManager.AppendRect(btr, tr, secX - halfB, secY - rAdd, secX + halfB, secY - rDed, "粗实线", 0));
                ids.Add(GbStandardManager.AppendLine(btr, tr, secX - halfB - 5 * scale, secY + rPitch, secX + halfB + 5 * scale, secY + rPitch, "细点画线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, secX - halfB - 5 * scale, secY - rPitch, secX + halfB + 5 * scale, secY - rPitch, "细点画线"));

                // 上半剖体（含键槽顶线 rBore + kwT2）与下半剖体（rBore）多边形及金属 45° 剖面线
                Polyline upperBody = CreateGearHalfSectionLoop(secX, secY, +1.0, halfB, halfHub, halfWeb, rDed, rRimInner, rHub, rBore + kwT2);
                Polyline lowerBody = CreateGearHalfSectionLoop(secX, secY, -1.0, halfB, halfHub, halfWeb, rDed, rRimInner, rHub, rBore);
                ids.Add(btr.AppendEntity(upperBody));
                tr.AddNewlyCreatedDBObject(upperBody, true);
                ids.Add(btr.AppendEntity(lowerBody));
                tr.AddNewlyCreatedDBObject(lowerBody, true);

                // 连接上下半剖视图的内孔通线与外缘轮廓竖线
                ids.Add(GbStandardManager.AppendLine(btr, tr, secX - halfHub, secY - rBore, secX - halfHub, secY + rBore + kwT2, "粗实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, secX + halfHub, secY - rBore, secX + halfHub, secY + rBore + kwT2, "粗实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, secX - halfHub, secY + rBore, secX + halfHub, secY + rBore, "粗实线"));

                ids.AddRange(AppendManualSectionLines(btr, tr, secX - halfHub, secY, secX + halfHub, secY + rDed, 3.0 * scale, Math.PI * 0.25, upperBody));
                ids.AddRange(AppendManualSectionLines(btr, tr, secX - halfHub, secY - rDed, secX + halfHub, secY, 3.0 * scale, Math.PI * 0.25, lowerBody));

                ids.Add(GbStandardManager.AppendLine(btr, tr, secX - halfHub - 8 * scale, secY, secX + halfHub + 8 * scale, secY, "细点画线"));

                anchors[idPrefix + ".sec_top_add_left"] = new Pt2(secX - halfB, secY + rAdd);
                anchors[idPrefix + ".sec_top_add_right"] = new Pt2(secX + halfB, secY + rAdd);
                anchors[idPrefix + ".sec_bot_add_left"] = new Pt2(secX - halfB, secY - rAdd);
                anchors[idPrefix + ".sec_bot_add_right"] = new Pt2(secX + halfB, secY - rAdd);
                anchors[idPrefix + ".sec_hub_left"] = new Pt2(secX - halfHub, secY + rHub);
                anchors[idPrefix + ".sec_hub_right"] = new Pt2(secX + halfHub, secY + rHub);
                anchors[idPrefix + ".sec_bore_top"] = new Pt2(secX - halfHub, secY + rBore);
                anchors[idPrefix + ".sec_bore_bot"] = new Pt2(secX - halfHub, secY - rBore);
                obstacles.Add(new Box2(secX - halfHub, secY - rAdd, secX + halfHub, secY + rAdd));
            }

            anchors[idPrefix + ".center"] = center;
            anchors[idPrefix + ".pitch_top"] = new Pt2(center.X, center.Y + rPitch);
            anchors[idPrefix + ".add_top"] = new Pt2(center.X, center.Y + rAdd);
            return ids;
        }

        private static Polyline CreateGearHalfSectionLoop(
            double cx, double cy, double sign,
            double halfB, double halfHub, double halfWeb,
            double rDed, double rRimInner, double rHub, double rInner)
        {
            List<Point2d> pts = new List<Point2d>
            {
                new Point2d(cx - halfHub, cy + sign * rInner),
                new Point2d(cx + halfHub, cy + sign * rInner),
                new Point2d(cx + halfHub, cy + sign * rHub),
                new Point2d(cx + halfWeb, cy + sign * rHub),
                new Point2d(cx + halfWeb, cy + sign * rRimInner),
                new Point2d(cx + halfB, cy + sign * rRimInner),
                new Point2d(cx + halfB, cy + sign * rDed),
                new Point2d(cx - halfB, cy + sign * rDed),
                new Point2d(cx - halfB, cy + sign * rRimInner),
                new Point2d(cx - halfWeb, cy + sign * rRimInner),
                new Point2d(cx - halfWeb, cy + sign * rHub),
                new Point2d(cx - halfHub, cy + sign * rHub)
            };
            Polyline pl = new Polyline(pts.Count);
            pl.Layer = "粗实线";
            for (int i = 0; i < pts.Count; i++)
                pl.AddVertexAt(i, pts[i], 0, 0, 0);
            pl.Closed = true;
            return pl;
        }

        private static List<ObjectId> BuildFlange(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            Pt2 center = JsonAccessor.Pt(comp, "center", 160, 150);
            double outerD = JsonAccessor.Num(comp, "outerDiameter", 160.0);
            double innerD = JsonAccessor.Num(comp, "innerDiameter", 65.0);
            double boltCircleD = JsonAccessor.Num(comp, "boltCircleDiameter", 125.0);
            int boltCount = Math.Max(4, JsonAccessor.Int(comp, "boltCount", 8));
            double boltHoleD = JsonAccessor.Num(comp, "boltHoleDiameter", 18.0);
            double sealingFaceD = JsonAccessor.Num(comp, "sealingFaceDiameter", 102.0);

            ids.Add(AppendCircle(btr, tr, center.X, center.Y, outerD * 0.5, "粗实线"));
            ids.Add(AppendCircle(btr, tr, center.X, center.Y, innerD * 0.5, "粗实线"));
            if (sealingFaceD > innerD && sealingFaceD < boltCircleD)
                ids.Add(AppendCircle(btr, tr, center.X, center.Y, sealingFaceD * 0.5, "细实线"));
            ids.Add(AppendCircle(btr, tr, center.X, center.Y, boltCircleD * 0.5, "细点画线"));

            double rBolt = boltCircleD * 0.5;
            for (int i = 0; i < boltCount; i++)
            {
                double ang = (i + 0.5) * (2.0 * Math.PI / boltCount); // 跨中均布（工程法兰惯例：螺栓孔跨主轴线对称均布）
                double bx = center.X + rBolt * Math.Cos(ang);
                double by = center.Y + rBolt * Math.Sin(ang);
                ids.Add(AppendCircle(btr, tr, bx, by, boltHoleD * 0.5, "粗实线"));
                double tickR1 = rBolt - boltHoleD * 0.85;
                double tickR2 = rBolt + boltHoleD * 0.85;
                ids.Add(GbStandardManager.AppendLine(
                    btr, tr,
                    center.X + tickR1 * Math.Cos(ang), center.Y + tickR1 * Math.Sin(ang),
                    center.X + tickR2 * Math.Cos(ang), center.Y + tickR2 * Math.Sin(ang),
                    "细点画线"));
            }

            double cExt = outerD * 0.5 + 8.0 * scale;
            ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - cExt, center.Y, center.X + cExt, center.Y, "细点画线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, center.X, center.Y - cExt, center.X, center.Y + cExt, "细点画线"));

            anchors[idPrefix + ".center"] = center;
            obstacles.Add(new Box2(center.X - outerD * 0.5, center.Y - outerD * 0.5, center.X + outerD * 0.5, center.Y + outerD * 0.5));
            return ids;
        }

        /// <summary>
        /// GB/T 131 表面粗糙度符号（去除材料 60° 闭合三角 + 长腿挑线 + Ra 数值）。
        /// </summary>
        public static List<ObjectId> BuildSurfaceRoughness(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            Pt2 pos = JsonAccessor.Pt(comp, "position", 100, 100);
            string value = JsonAccessor.Str(comp, "value", "Ra 3.2");
            double angleDeg = JsonAccessor.Num(comp, "rotation", 0.0); // 0=朝上贴在水平顶面, 180=朝下贴在水平底面
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            double h1 = 4.2 * scale;
            double h2 = 8.5 * scale;
            double rad = angleDeg * Math.PI / 180.0;

            Point2d pTip = new Point2d(0, 0);
            Point2d pLeft = new Point2d(-h1 * 0.577, h1);
            Point2d pRightShort = new Point2d(h1 * 0.577, h1);
            Point2d pRightTop = new Point2d(h2 * 0.577, h2);

            ids.Add(AppendTransformedLine(btr, tr, pos, rad, pLeft, pTip, "细实线"));
            ids.Add(AppendTransformedLine(btr, tr, pos, rad, pTip, pRightTop, "细实线"));
            ids.Add(AppendTransformedLine(btr, tr, pos, rad, pLeft, pRightShort, "细实线"));

            // 文字放在符号上方偏左，字头始终朝上或朝左便于读图
            Point2d localTxt = new Point2d(0.5 * scale, h1 + 2.6 * scale);
            Point2d worldTxt = TransformPt(pos, rad, localTxt);
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, value, worldTxt.X, worldTxt.Y, 2.8 * scale, "文字说明"));
            return ids;
        }

        /// <summary>
        /// GB/T 1182 形位公差框格与指引箭头（例如 [ ⊥ | Φ0.02 | A ]）及可选基准符号。
        /// </summary>
        public static List<ObjectId> BuildGdtFrame(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            Pt2 target = JsonAccessor.Pt(comp, "target", 100, 100);
            Pt2 frameOrigin = JsonAccessor.Pt(comp, "frameOrigin", target.X + 18 * scale, target.Y + 20 * scale);
            string symbol = JsonAccessor.Str(comp, "symbol", "◎"); // 同轴度/垂直度/圆跳动等
            string tolVal = JsonAccessor.Str(comp, "tolerance", "%%c0.02");
            string datum = JsonAccessor.Str(comp, "datum", "A");
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            double boxH = 7.0 * scale;
            double w1 = 8.0 * scale;
            double w2 = Math.Max(14.0 * scale, (tolVal.Length * 2.4 + 4.0) * scale);
            double w3 = string.IsNullOrEmpty(datum) ? 0.0 : 8.0 * scale;
            double totalW = w1 + w2 + w3;

            double fx = frameOrigin.X;
            double fy = frameOrigin.Y;
            ids.Add(GbStandardManager.AppendRect(btr, tr, fx, fy, fx + totalW, fy + boxH, "细实线", 0));
            ids.Add(GbStandardManager.AppendLine(btr, tr, fx + w1, fy, fx + w1, fy + boxH, "细实线"));
            if (w3 > 0)
                ids.Add(GbStandardManager.AppendLine(btr, tr, fx + w1 + w2, fy, fx + w1 + w2, fy + boxH, "细实线"));

            DrawGeometricSymbol(btr, tr, textStyleId, symbol, fx + w1 * 0.5, fy + boxH * 0.5, 3.0 * scale, ids);
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tolVal.Replace("%%c", "Φ"), fx + w1 + w2 * 0.5, fy + boxH * 0.5, 3.0 * scale, "文字说明"));
            if (w3 > 0)
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, datum, fx + w1 + w2 + w3 * 0.5, fy + boxH * 0.5, 3.0 * scale, "文字说明"));

            // 引线与实心箭头
            double connectX = target.X <= fx + totalW * 0.5 ? fx : fx + totalW;
            double connectY = fy + boxH * 0.5;
            double elbowX = target.X;
            double elbowY = connectY;
            ids.Add(GbStandardManager.AppendLine(btr, tr, target.X, target.Y, elbowX, elbowY, "细实线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, elbowX, elbowY, connectX, connectY, "细实线"));
            ids.Add(DrawArrowHead(btr, tr, new Pt2(elbowX, elbowY), target, 3.2 * scale, "细实线"));

            // 可选绘制基准要素三角形符号 [A]
            Dictionary<string, object> datumSpec = JsonAccessor.Obj(comp, "datumTarget");
            if (datumSpec != null)
            {
                Pt2 dPos = JsonAccessor.Pt(datumSpec, "position", target.X - 25 * scale, target.Y);
                string dName = JsonAccessor.Str(datumSpec, "label", string.IsNullOrEmpty(datum) ? "A" : datum);
                double triS = 3.2 * scale;
                Polyline tri = new Polyline(3);
                tri.Layer = "细实线";
                tri.AddVertexAt(0, new Point2d(dPos.X - triS * 0.65, dPos.Y), 0, 0, 0);
                tri.AddVertexAt(1, new Point2d(dPos.X + triS * 0.65, dPos.Y), 0, 0, 0);
                tri.AddVertexAt(2, new Point2d(dPos.X, dPos.Y - triS), 0, 0, 0);
                tri.Closed = true;
                ids.Add(btr.AppendEntity(tri));
                tr.AddNewlyCreatedDBObject(tri, true);

                double dBoxY = dPos.Y - 12.0 * scale;
                ids.Add(GbStandardManager.AppendLine(btr, tr, dPos.X, dPos.Y - triS, dPos.X, dBoxY + 3.5 * scale, "细实线"));
                ids.Add(GbStandardManager.AppendRect(btr, tr, dPos.X - 3.5 * scale, dBoxY - 3.5 * scale, dPos.X + 3.5 * scale, dBoxY + 3.5 * scale, "细实线", 0));
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, dName, dPos.X, dBoxY, 3.0 * scale, "文字说明"));
            }

            return ids;
        }

        private static void DrawGeometricSymbol(BlockTableRecord btr, Transaction tr, ObjectId textStyleId, string sym, double cx, double cy, double h, List<ObjectId> ids)
        {
            string s = sym.ToLowerInvariant();
            if (s == "concentricity" || s == "◎")
            {
                ids.Add(AppendCircle(btr, tr, cx, cy, h * 0.62, "细实线"));
                ids.Add(AppendCircle(btr, tr, cx, cy, h * 0.30, "细实线"));
            }
            else if (s == "perpendicularity" || s == "⊥")
            {
                ids.Add(GbStandardManager.AppendLine(btr, tr, cx - h * 0.6, cy - h * 0.5, cx + h * 0.6, cy - h * 0.5, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, cx, cy - h * 0.5, cx, cy + h * 0.6, "细实线"));
            }
            else if (s == "parallelism" || s == "//")
            {
                ids.Add(GbStandardManager.AppendLine(btr, tr, cx - h * 0.5, cy - h * 0.5, cx - h * 0.1, cy + h * 0.5, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, cx + h * 0.1, cy - h * 0.5, cx + h * 0.5, cy + h * 0.5, "细实线"));
            }
            else if (s == "runout" || s == "↗")
            {
                Pt2 a = new Pt2(cx - h * 0.45, cy - h * 0.45);
                Pt2 b = new Pt2(cx + h * 0.45, cy + h * 0.45);
                ids.Add(GbStandardManager.AppendLine(btr, tr, a.X, a.Y, b.X, b.Y, "细实线"));
                ids.Add(DrawArrowHead(btr, tr, a, b, h * 0.55, "细实线"));
            }
            else
            {
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, sym, cx, cy, h, "文字说明"));
            }
        }

        public static ObjectId DrawArrowHead(BlockTableRecord btr, Transaction tr, Pt2 fromPt, Pt2 tipPt, double len, string layer)
        {
            double dx = tipPt.X - fromPt.X;
            double dy = tipPt.Y - fromPt.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 1e-6) { dx = 0; dy = -1; dist = 1; }
            double ux = dx / dist;
            double uy = dy / dist;
            double px = -uy;
            double py = ux;
            double halfW = len * 0.18;

            Polyline arrow = new Polyline(2);
            arrow.Layer = GbStandardManager.ResolveLayerName(layer);
            arrow.AddVertexAt(0, new Point2d(tipPt.X, tipPt.Y), 0, 0.0, halfW * 2.0);
            arrow.AddVertexAt(1, new Point2d(tipPt.X - ux * len, tipPt.Y - uy * len), 0, 0.0, 0.0);
            ObjectId id = btr.AppendEntity(arrow);
            tr.AddNewlyCreatedDBObject(arrow, true);
            return id;
        }

        private static ObjectId AppendKeyedBore(BlockTableRecord btr, Transaction tr, double cx, double cy, double rBore, double kwW, double kwT2)
        {
            double halfW = Math.Min(rBore * 0.72, kwW * 0.5);
            double ang = Math.Asin(halfW / rBore);
            double a1 = Math.PI * 0.5 + ang;
            double a2 = Math.PI * 2.5 - ang;
            double topCircleY = Math.Sqrt(rBore * rBore - halfW * halfW);
            double slotTopY = rBore + kwT2;

            int n = 36;
            Polyline pl = new Polyline(n + 5);
            pl.Layer = "粗实线";
            pl.AddVertexAt(0, new Point2d(cx - halfW, cy + slotTopY), 0, 0, 0);
            pl.AddVertexAt(1, new Point2d(cx - halfW, cy + topCircleY), 0, 0, 0);
            for (int i = 1; i <= n; i++)
            {
                double theta = a1 + (a2 - a1) * i / n;
                pl.AddVertexAt(i + 1, new Point2d(cx + rBore * Math.Cos(theta), cy + rBore * Math.Sin(theta)), 0, 0, 0);
            }
            pl.AddVertexAt(n + 2, new Point2d(cx + halfW, cy + slotTopY), 0, 0, 0);
            pl.Closed = true;
            ObjectId id = btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            return id;
        }

        /// <summary>
        /// 确定性几何裁剪剖面线生成器：通过射线奇偶交点精确裁剪闭合多段线内部 45° 金属剖面线，避免 AutoCAD Hatch 边界容差偶发 eInvalidInput 异常。
        /// </summary>
        public static List<ObjectId> AppendManualSectionLines(
            BlockTableRecord btr,
            Transaction tr,
            double minX,
            double minY,
            double maxX,
            double maxY,
            double pitch,
            double angleRad,
            Polyline boundary)
        {
            List<ObjectId> ids = new List<ObjectId>();
            if (pitch <= 0.2) pitch = 3.0;

            int vCount = boundary.NumberOfVertices;
            if (vCount < 3) return ids;

            Point2d[] verts = new Point2d[vCount];
            for (int i = 0; i < vCount; i++)
                verts[i] = boundary.GetPoint2dAt(i);

            double cosA = Math.Cos(angleRad);
            double sinA = Math.Sin(angleRad);
            // 法向量 (-sinA, cosA)
            double nx = -sinA;
            double ny = cosA;

            double[] cornersProj = new double[]
            {
                minX * nx + minY * ny,
                maxX * nx + minY * ny,
                maxX * nx + maxY * ny,
                minX * nx + maxY * ny
            };
            double pMin = Math.Min(Math.Min(cornersProj[0], cornersProj[1]), Math.Min(cornersProj[2], cornersProj[3]));
            double pMax = Math.Max(Math.Max(cornersProj[0], cornersProj[1]), Math.Max(cornersProj[2], cornersProj[3]));

            for (double d = pMin + pitch * 0.5; d <= pMax - pitch * 0.2; d += pitch)
            {
                // 直线参数方程: P(t) = d * N + t * Dir
                Point2d p0 = new Point2d(d * nx, d * ny);
                List<double> ts = new List<double>();

                for (int i = 0; i < vCount; i++)
                {
                    Point2d a = verts[i];
                    Point2d b = verts[(i + 1) % vCount];
                    double dnA = a.X * nx + a.Y * ny - d;
                    double dnB = b.X * nx + b.Y * ny - d;

                    // 半开区间判定避免正好穿过顶点时重复计数
                    if ((dnA < 0 && dnB >= 0) || (dnB < 0 && dnA >= 0))
                    {
                        double frac = dnA / (dnA - dnB);
                        double ix = a.X + frac * (b.X - a.X);
                        double iy = a.Y + frac * (b.Y - a.Y);
                        double tParam = (ix - p0.X) * cosA + (iy - p0.Y) * sinA;
                        ts.Add(tParam);
                    }
                }

                ts.Sort();
                for (int k = 0; k + 1 < ts.Count; k += 2)
                {
                    double t1 = ts[k];
                    double t2 = ts[k + 1];
                    if (t2 - t1 < 0.15) continue;
                    Line hLine = new Line(
                        new Point3d(p0.X + t1 * cosA, p0.Y + t1 * sinA, 0),
                        new Point3d(p0.X + t2 * cosA, p0.Y + t2 * sinA, 0));
                    hLine.Layer = "剖面线";
                    ids.Add(btr.AppendEntity(hLine));
                    tr.AddNewlyCreatedDBObject(hLine, true);
                }
            }

            return ids;
        }

        private static ObjectId AppendCircle(BlockTableRecord btr, Transaction tr, double cx, double cy, double r, string layer)
        {
            Circle c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, Math.Max(0.1, r));
            c.Layer = GbStandardManager.ResolveLayerName(layer);
            ObjectId id = btr.AppendEntity(c);
            tr.AddNewlyCreatedDBObject(c, true);
            return id;
        }

        private static ObjectId AppendArc(BlockTableRecord btr, Transaction tr, double cx, double cy, double r, double startRad, double endRad, string layer)
        {
            Arc a = new Arc(new Point3d(cx, cy, 0), Math.Max(0.1, r), startRad, endRad);
            a.Layer = GbStandardManager.ResolveLayerName(layer);
            ObjectId id = btr.AppendEntity(a);
            tr.AddNewlyCreatedDBObject(a, true);
            return id;
        }

        private static Point2d TransformPt(Pt2 origin, double rad, Point2d local)
        {
            double c = Math.Cos(rad), s = Math.Sin(rad);
            return new Point2d(origin.X + local.X * c - local.Y * s, origin.Y + local.X * s + local.Y * c);
        }

        private static ObjectId AppendTransformedLine(BlockTableRecord btr, Transaction tr, Pt2 origin, double rad, Point2d a, Point2d b, string layer)
        {
            Point2d wa = TransformPt(origin, rad, a);
            Point2d wb = TransformPt(origin, rad, b);
            return GbStandardManager.AppendLine(btr, tr, wa.X, wa.Y, wb.X, wb.Y, layer);
        }
    }
}
