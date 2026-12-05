using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.DomainPacks
{
    /// <summary>
    /// 建筑平面施工图参数化组件库（GB/T 50001-2017）：双向定位轴网与两道外包尺寸链、双线墙体自动交叉融合与门窗洞口布尔裁剪、双跑楼梯及房间面积标高标注。
    /// </summary>
    public static class ArchFloorplanPack
    {
        private static readonly string[] ValidAxisLetters = new string[]
        {
            // GB/T 50001-2017 规定定位轴线拉丁字母不得采用 I、O、Z
            "A", "B", "C", "D", "E", "F", "G", "H", "J", "K", "L", "M", "N", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y"
        };

        private class WallDef
        {
            public string Id;
            public Pt2 Start;
            public Pt2 End;
            public double Thickness;
            public List<Interval1D> CutIntervals = new List<Interval1D>();
        }

        private struct Interval1D
        {
            public double T0;
            public double T1;
            public bool CapEnds;
        }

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
            string idPrefix = JsonAccessor.Str(comp, "id", "arch");

            switch (type)
            {
                case "arch_axis_grid":
                    return BuildAxisGrid(db, tr, btr, comp, scale, idPrefix, anchors);
                case "arch_wall_system":
                    return BuildWallSystem(db, tr, btr, comp, scale, idPrefix, anchors);
                case "arch_staircase":
                    return BuildStaircase(db, tr, btr, comp, scale);
                case "arch_room_tag":
                    return BuildRoomTag(db, tr, btr, comp, scale);
                default:
                    return new List<ObjectId>();
            }
        }

        private static List<ObjectId> BuildAxisGrid(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string idPrefix,
            Dictionary<string, Pt2> anchors)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 origin = JsonAccessor.Pt(comp, "origin", 80, 75);
            List<object> rawX = JsonAccessor.Arr(comp, "xSpans");
            List<object> rawY = JsonAccessor.Arr(comp, "ySpans");

            List<double> xs = new List<double> { origin.X };
            for (int i = 0; i < rawX.Count; i++)
                xs.Add(xs[xs.Count - 1] + Math.Max(1.0, JsonAccessor.ToDouble(rawX[i], 3600.0)));

            List<double> ys = new List<double> { origin.Y };
            for (int j = 0; j < rawY.Count; j++)
                ys.Add(ys[ys.Count - 1] + Math.Max(1.0, JsonAccessor.ToDouble(rawY[j], 3300.0)));

            double minX = xs[0], maxX = xs[xs.Count - 1];
            double minY = ys[0], maxY = ys[ys.Count - 1];

            double extLine = 22.0 * scale;
            double bubbleR = 4.0 * scale;
            bool autoDim = JsonAccessor.Bool(comp, "autoDimensions", true);

            // 1. 纵向轴线 (1, 2, 3...)
            for (int i = 0; i < xs.Count; i++)
            {
                double x = xs[i];
                string label = (i + 1).ToString();
                double botEnd = minY - extLine;
                double topEnd = maxY + extLine;
                ids.Add(GbStandardManager.AppendLine(btr, tr, x, botEnd, x, topEnd, "定位轴线"));

                // 下端与上端轴号圆
                ids.AddRange(DrawAxisBubble(btr, tr, textStyleId, x, botEnd - bubbleR, bubbleR, label, scale));
                if (JsonAccessor.Bool(comp, "topBubbles", true))
                    ids.AddRange(DrawAxisBubble(btr, tr, textStyleId, x, topEnd + bubbleR, bubbleR, label, scale));
            }

            // 2. 横向轴线 (A, B, C... 跳过 I, O, Z)
            for (int j = 0; j < ys.Count; j++)
            {
                double y = ys[j];
                string label = j < ValidAxisLetters.Length ? ValidAxisLetters[j] : ("Y" + (j + 1));
                double leftEnd = minX - extLine;
                double rightEnd = maxX + extLine;
                ids.Add(GbStandardManager.AppendLine(btr, tr, leftEnd, y, rightEnd, y, "定位轴线"));

                ids.AddRange(DrawAxisBubble(btr, tr, textStyleId, leftEnd - bubbleR, y, bubbleR, label, scale));
                if (JsonAccessor.Bool(comp, "rightBubbles", false))
                    ids.AddRange(DrawAxisBubble(btr, tr, textStyleId, rightEnd + bubbleR, y, bubbleR, label, scale));
            }

            // 登记交点锚点，如 grid.1_A, grid.2_B
            for (int i = 0; i < xs.Count; i++)
            {
                for (int j = 0; j < ys.Count; j++)
                {
                    string xLab = (i + 1).ToString();
                    string yLab = j < ValidAxisLetters.Length ? ValidAxisLetters[j] : ("Y" + (j + 1));
                    anchors[string.Format("{0}.{1}_{2}", idPrefix, xLab, yLab)] = new Pt2(xs[i], ys[j]);
                }
            }

            // 3. 自动生成建筑标准两道外包尺寸链（第一道开间/进深轴距，第二道总长/总宽，带 45° 建筑起止斜短线）
            if (autoDim && xs.Count >= 2 && ys.Count >= 2)
            {
                double dimTier1 = 10.5 * scale;
                double dimTier2 = 16.5 * scale;

                // 下侧水平两道尺寸链
                for (int i = 0; i + 1 < xs.Count; i++)
                    ids.AddRange(DrawArchLinearDim(btr, tr, textStyleId, new Pt2(xs[i], minY), new Pt2(xs[i + 1], minY), minY - dimTier1, true, scale));
                ids.AddRange(DrawArchLinearDim(btr, tr, textStyleId, new Pt2(minX, minY), new Pt2(maxX, minY), minY - dimTier2, true, scale));

                // 左侧垂直两道尺寸链
                for (int j = 0; j + 1 < ys.Count; j++)
                    ids.AddRange(DrawArchLinearDim(btr, tr, textStyleId, new Pt2(minX, ys[j]), new Pt2(minX, ys[j + 1]), minX - dimTier1, false, scale));
                ids.AddRange(DrawArchLinearDim(btr, tr, textStyleId, new Pt2(minX, minY), new Pt2(minX, maxY), minX - dimTier2, false, scale));
            }

            return ids;
        }

        private static List<ObjectId> BuildWallSystem(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string idPrefix,
            Dictionary<string, Pt2> anchors)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double defaultThick = JsonAccessor.Num(comp, "defaultThickness", 240.0);

            List<Dictionary<string, object>> rawWalls = JsonAccessor.ObjArr(comp, "walls");
            List<WallDef> walls = new List<WallDef>();
            Dictionary<string, WallDef> wallMap = new Dictionary<string, WallDef>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < rawWalls.Count; i++)
            {
                Dictionary<string, object> rw = rawWalls[i];
                WallDef w = new WallDef();
                w.Id = JsonAccessor.Str(rw, "id", "W" + (i + 1));
                w.Start = ResolvePtOrAnchor(rw, "start", "startAnchor", anchors);
                w.End = ResolvePtOrAnchor(rw, "end", "endAnchor", anchors);
                w.Thickness = Math.Max(1.0, JsonAccessor.Num(rw, "thickness", defaultThick));
                if (w.Start.DistanceTo(w.End) < 1e-3) continue;
                walls.Add(w);
                wallMap[w.Id] = w;
            }

            // 1. 门洞区间登记（门窗自动切断双线墙并绘制封边短线）
            List<Dictionary<string, object>> doors = JsonAccessor.ObjArr(comp, "doors");
            for (int i = 0; i < doors.Count; i++)
            {
                Dictionary<string, object> dSpec = doors[i];
                string wId = JsonAccessor.Str(dSpec, "wallId", "");
                WallDef w;
                if (!wallMap.TryGetValue(wId, out w)) continue;
                double wallLen = w.Start.DistanceTo(w.End);
                double width = JsonAccessor.Num(dSpec, "width", 900.0);
                double centerDist = JsonAccessor.Num(dSpec, "offset", wallLen * 0.5);
                double d0 = Math.Max(0.0, centerDist - width * 0.5);
                double d1 = Math.Min(wallLen, centerDist + width * 0.5);
                w.CutIntervals.Add(new Interval1D { T0 = d0, T1 = d1, CapEnds = true });
            }

            List<Dictionary<string, object>> windows = JsonAccessor.ObjArr(comp, "windows");
            for (int i = 0; i < windows.Count; i++)
            {
                Dictionary<string, object> wSpec = windows[i];
                string wId = JsonAccessor.Str(wSpec, "wallId", "");
                WallDef w;
                if (!wallMap.TryGetValue(wId, out w)) continue;
                double wallLen = w.Start.DistanceTo(w.End);
                double width = JsonAccessor.Num(wSpec, "width", 1500.0);
                double centerDist = JsonAccessor.Num(wSpec, "offset", wallLen * 0.5);
                double d0 = Math.Max(0.0, centerDist - width * 0.5);
                double d1 = Math.Min(wallLen, centerDist + width * 0.5);
                w.CutIntervals.Add(new Interval1D { T0 = d0, T1 = d1, CapEnds = true });
            }

            // 2. 绘制每一段经门窗及交叉墙洞口布尔裁剪后的双线墙
            for (int i = 0; i < walls.Count; i++)
            {
                WallDef w = walls[i];
                double len = w.Start.DistanceTo(w.End);
                double ux = (w.End.X - w.Start.X) / len;
                double uy = (w.End.Y - w.Start.Y) / len;
                double nx = -uy;
                double ny = ux;
                double halfT = w.Thickness * 0.5;

                // 针对左右两侧边线分别裁剪正交交叉墙的内部重叠段，实现 T 字/十字墙口干净打通
                ids.AddRange(DrawClippedWallSide(btr, tr, w, walls, i, +halfT, ux, uy, nx, ny));
                ids.AddRange(DrawClippedWallSide(btr, tr, w, walls, i, -halfT, ux, uy, nx, ny));

                // 门窗洞口两侧封口短线
                for (int c = 0; c < w.CutIntervals.Count; c++)
                {
                    Interval1D iv = w.CutIntervals[c];
                    if (!iv.CapEnds) continue;
                    if (iv.T0 > 0.01)
                    {
                        double px = w.Start.X + ux * iv.T0;
                        double py = w.Start.Y + uy * iv.T0;
                        ids.Add(GbStandardManager.AppendLine(btr, tr, px - nx * halfT, py - ny * halfT, px + nx * halfT, py + ny * halfT, "墙体线"));
                    }
                    if (iv.T1 < len - 0.01)
                    {
                        double px = w.Start.X + ux * iv.T1;
                        double py = w.Start.Y + uy * iv.T1;
                        ids.Add(GbStandardManager.AppendLine(btr, tr, px - nx * halfT, py - ny * halfT, px + nx * halfT, py + ny * halfT, "墙体线"));
                    }
                }
            }

            // 3. 在已开洞处精确嵌入参数化单扇/双扇开启门
            for (int i = 0; i < doors.Count; i++)
            {
                Dictionary<string, object> dSpec = doors[i];
                WallDef w;
                if (!wallMap.TryGetValue(JsonAccessor.Str(dSpec, "wallId", ""), out w)) continue;
                ids.AddRange(DrawDoorOnWall(btr, tr, w, dSpec));
            }

            // 4. 在已开洞处精确嵌入四线标准建筑窗
            for (int i = 0; i < windows.Count; i++)
            {
                Dictionary<string, object> wSpec = windows[i];
                WallDef w;
                if (!wallMap.TryGetValue(JsonAccessor.Str(wSpec, "wallId", ""), out w)) continue;
                ids.AddRange(DrawWindowOnWall(btr, tr, w, wSpec));
            }

            return ids;
        }

        private static List<ObjectId> DrawClippedWallSide(
            BlockTableRecord btr,
            Transaction tr,
            WallDef w,
            List<WallDef> allWalls,
            int selfIndex,
            double normalOffset,
            double ux, double uy, double nx, double ny)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double len = w.Start.DistanceTo(w.End);
            double sx = w.Start.X + nx * normalOffset;
            double sy = w.Start.Y + ny * normalOffset;

            // 外角点自动延伸半墙厚以闭合 L 形外转角
            double tMin = 0.0;
            double tMax = len;
            for (int k = 0; k < allWalls.Count; k++)
            {
                if (k == selfIndex) continue;
                WallDef other = allWalls[k];
                double dot = Math.Abs(ux * (other.End.X - other.Start.X) + uy * (other.End.Y - other.Start.Y)) / other.Start.DistanceTo(other.End);
                if (dot > 0.25) continue; // 只处理近似正交墙体交汇

                if (w.Start.DistanceTo(other.Start) < 1.0 || w.Start.DistanceTo(other.End) < 1.0)
                    tMin = -other.Thickness * 0.5;
                if (w.End.DistanceTo(other.Start) < 1.0 || w.End.DistanceTo(other.End) < 1.0)
                    tMax = len + other.Thickness * 0.5;
            }

            List<Interval1D> cuts = new List<Interval1D>(w.CutIntervals);

            // 检查这条侧边线穿过哪些正交墙的实体腹内区间，将其剔除避免产生十字封闭小方格
            for (int k = 0; k < allWalls.Count; k++)
            {
                if (k == selfIndex) continue;
                WallDef other = allWalls[k];
                double oLen = other.Start.DistanceTo(other.End);
                double oux = (other.End.X - other.Start.X) / oLen;
                double ouy = (other.End.Y - other.Start.Y) / oLen;
                double denom = ux * ouy - uy * oux;
                if (Math.Abs(denom) < 0.7) continue; // 非正交

                // 求侧边线 P(t) = S + t*U 与正交墙中心线 Q(s) = OStart + s*OU 的交点
                double dx = other.Start.X - sx;
                double dy = other.Start.Y - sy;
                double tCross = (dx * ouy - dy * oux) / denom;
                double sCross = (dx * uy - dy * ux) / denom;

                // 若交点位于正交墙有效长度范围内（含半墙厚容差）
                if (sCross >= -w.Thickness * 0.5 - 0.5 && sCross <= oLen + w.Thickness * 0.5 + 0.5)
                {
                    double halfOther = other.Thickness * 0.5;
                    if (tCross >= tMin - halfOther && tCross <= tMax + halfOther)
                    {
                        cuts.Add(new Interval1D { T0 = tCross - halfOther, T1 = tCross + halfOther, CapEnds = false });
                    }
                }
            }

            cuts.Sort(delegate(Interval1D a, Interval1D b) { return a.T0.CompareTo(b.T0); });

            double cursor = tMin;
            for (int i = 0; i < cuts.Count; i++)
            {
                Interval1D iv = cuts[i];
                if (iv.T1 <= cursor) continue;
                if (iv.T0 > cursor + 0.05)
                {
                    double segEnd = Math.Min(tMax, iv.T0);
                    if (segEnd > cursor + 0.05)
                    {
                        ids.Add(GbStandardManager.AppendLine(
                            btr, tr,
                            sx + ux * cursor, sy + uy * cursor,
                            sx + ux * segEnd, sy + uy * segEnd,
                            "墙体线"));
                    }
                }
                cursor = Math.Max(cursor, iv.T1);
                if (cursor >= tMax) break;
            }

            if (tMax > cursor + 0.05)
            {
                ids.Add(GbStandardManager.AppendLine(
                    btr, tr,
                    sx + ux * cursor, sy + uy * cursor,
                    sx + ux * tMax, sy + uy * tMax,
                    "墙体线"));
            }

            return ids;
        }

        private static List<ObjectId> DrawDoorOnWall(BlockTableRecord btr, Transaction tr, WallDef w, Dictionary<string, object> dSpec)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double wallLen = w.Start.DistanceTo(w.End);
            double ux = (w.End.X - w.Start.X) / wallLen;
            double uy = (w.End.Y - w.Start.Y) / wallLen;
            double nx = -uy;
            double ny = ux;

            double width = JsonAccessor.Num(dSpec, "width", 900.0);
            double centerDist = JsonAccessor.Num(dSpec, "offset", wallLen * 0.5);
            bool doubleLeaf = JsonAccessor.Bool(dSpec, "doubleLeaf", false);
            double swingDir = JsonAccessor.Num(dSpec, "swingNormalSign", 1.0) >= 0 ? 1.0 : -1.0;
            bool hingeAtStart = !string.Equals(JsonAccessor.Str(dSpec, "hingeSide", "start"), "end", StringComparison.OrdinalIgnoreCase);

            double d0 = centerDist - width * 0.5;
            double d1 = centerDist + width * 0.5;
            double baseAngle = Math.Atan2(uy, ux);
            double leafT = Math.Max(w.Thickness * 0.18, width * 0.045);

            if (!doubleLeaf)
            {
                double hingeT = hingeAtStart ? d0 : d1;
                double hx = w.Start.X + ux * hingeT;
                double hy = w.Start.Y + uy * hingeT;

                // 门扇矩形（垂直于墙面展开）
                double openX = hx + nx * swingDir * width;
                double openY = hy + ny * swingDir * width;
                double shiftDir = hingeAtStart ? 1.0 : -1.0;
                Polyline leaf = new Polyline(4);
                leaf.Layer = "门窗构件";
                leaf.AddVertexAt(0, new Point2d(hx, hy), 0, 0, 0);
                leaf.AddVertexAt(1, new Point2d(openX, openY), 0, 0, 0);
                leaf.AddVertexAt(2, new Point2d(openX + ux * shiftDir * leafT, openY + uy * shiftDir * leafT), 0, 0, 0);
                leaf.AddVertexAt(3, new Point2d(hx + ux * shiftDir * leafT, hy + uy * shiftDir * leafT), 0, 0, 0);
                leaf.Closed = true;
                ids.Add(btr.AppendEntity(leaf));
                tr.AddNewlyCreatedDBObject(leaf, true);

                // 90° 门开启轨迹细圆弧
                double wallAng = hingeAtStart ? baseAngle : (baseAngle + Math.PI);
                double openAng = swingDir > 0 ? (baseAngle + Math.PI * 0.5) : (baseAngle - Math.PI * 0.5);
                ids.Add(AppendMinorQuarterArc(btr, tr, hx, hy, width, wallAng, openAng, "细实线"));
            }
            else
            {
                double halfW = width * 0.5;
                double h1x = w.Start.X + ux * d0, h1y = w.Start.Y + uy * d0;
                double h2x = w.Start.X + ux * d1, h2y = w.Start.Y + uy * d1;
                ids.Add(GbStandardManager.AppendLine(btr, tr, h1x, h1y, h1x + nx * swingDir * halfW, h1y + ny * swingDir * halfW, "门窗构件"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, h2x, h2y, h2x + nx * swingDir * halfW, h2y + ny * swingDir * halfW, "门窗构件"));

                double openAng = swingDir > 0 ? (baseAngle + Math.PI * 0.5) : (baseAngle - Math.PI * 0.5);
                ids.Add(AppendMinorQuarterArc(btr, tr, h1x, h1y, halfW, baseAngle, openAng, "细实线"));
                ids.Add(AppendMinorQuarterArc(btr, tr, h2x, h2y, halfW, baseAngle + Math.PI, openAng, "细实线"));
            }

            return ids;
        }

        private static List<ObjectId> DrawWindowOnWall(BlockTableRecord btr, Transaction tr, WallDef w, Dictionary<string, object> wSpec)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double wallLen = w.Start.DistanceTo(w.End);
            double ux = (w.End.X - w.Start.X) / wallLen;
            double uy = (w.End.Y - w.Start.Y) / wallLen;
            double nx = -uy;
            double ny = ux;

            double width = JsonAccessor.Num(wSpec, "width", 1500.0);
            double centerDist = JsonAccessor.Num(wSpec, "offset", wallLen * 0.5);
            double d0 = centerDist - width * 0.5;
            double d1 = centerDist + width * 0.5;
            double halfT = w.Thickness * 0.5;

            // 四线标准平开/推拉窗图例：外侧双窗台线 + 中部双玻璃框线
            double[] offsets = new double[] { -halfT, -halfT * 0.22, halfT * 0.22, halfT };
            for (int k = 0; k < offsets.Length; k++)
            {
                double off = offsets[k];
                string lyr = (k == 0 || k == 3) ? "细实线" : "门窗构件";
                ids.Add(GbStandardManager.AppendLine(
                    btr, tr,
                    w.Start.X + ux * d0 + nx * off, w.Start.Y + uy * d0 + ny * off,
                    w.Start.X + ux * d1 + nx * off, w.Start.Y + uy * d1 + ny * off,
                    lyr));
            }
            return ids;
        }

        private static List<ObjectId> BuildStaircase(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 origin = JsonAccessor.Pt(comp, "origin", 100, 100);
            double width = JsonAccessor.Num(comp, "width", 24.0 * scale);
            double length = JsonAccessor.Num(comp, "length", 42.0 * scale);
            int steps = Math.Max(5, JsonAccessor.Int(comp, "steps", 9));

            double wellGap = width * 0.08;
            double flightW = (width - wellGap) * 0.5;
            double landingDepth = length * 0.24;
            double runLen = length - 2.0 * landingDepth;
            double x0 = origin.X;
            double y0 = origin.Y + landingDepth;

            // 楼梯井与双跑外轮廓
            ids.Add(GbStandardManager.AppendRect(btr, tr, x0, origin.Y, x0 + width, origin.Y + length, "细实线", 0));
            ids.Add(GbStandardManager.AppendRect(btr, tr, x0 + flightW, y0, x0 + flightW + wellGap, y0 + runLen, "细实线", 0));

            double tread = runLen / steps;
            for (int i = 0; i <= steps; i++)
            {
                double sy = y0 + i * tread;
                ids.Add(GbStandardManager.AppendLine(btr, tr, x0, sy, x0 + flightW, sy, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, x0 + flightW + wellGap, sy, x0 + width, sy, "细实线"));
            }

            // 上下跑行进指示线与箭头
            double leftMidX = x0 + flightW * 0.5;
            double rightMidX = x0 + flightW + wellGap + flightW * 0.5;
            ids.Add(GbStandardManager.AppendLine(btr, tr, leftMidX, y0, leftMidX, y0 + runLen, "细实线"));
            ids.Add(MechanicalPack.DrawArrowHead(btr, tr, new Pt2(leftMidX, y0), new Pt2(leftMidX, y0 + runLen), 2.5 * scale, "细实线"));
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, "上", leftMidX, y0 - 2.6 * scale, 2.4 * scale, "文字说明"));

            ids.Add(GbStandardManager.AppendLine(btr, tr, rightMidX, y0 + runLen, rightMidX, y0, "细实线"));
            ids.Add(MechanicalPack.DrawArrowHead(btr, tr, new Pt2(rightMidX, y0 + runLen), new Pt2(rightMidX, y0), 2.5 * scale, "细实线"));
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, "下", rightMidX, y0 + runLen + 2.6 * scale, 2.4 * scale, "文字说明"));
            return ids;
        }

        private static List<ObjectId> BuildRoomTag(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 pos = JsonAccessor.Pt(comp, "center", 120, 120);
            string name = JsonAccessor.Str(comp, "name", "办公室");
            string area = JsonAccessor.Str(comp, "area", "");
            string elev = JsonAccessor.Str(comp, "elevation", "");

            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, name, pos.X, pos.Y + 2.4 * scale, 3.4 * scale, "文字说明"));
            if (!string.IsNullOrEmpty(area))
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, area, pos.X, pos.Y - 2.4 * scale, 2.5 * scale, "文字说明"));

            if (!string.IsNullOrEmpty(elev))
            {
                double ey = pos.Y - 11.2 * scale;
                double h = 2.8 * scale;
                ids.Add(GbStandardManager.AppendLine(btr, tr, pos.X - 6 * scale, ey, pos.X + 10 * scale, ey, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, pos.X - 3.5 * scale, ey + h, pos.X - 3.5 * scale - h, ey + h, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, pos.X - 3.5 * scale - h, ey + h, pos.X - 3.5 * scale - h * 0.5, ey, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, pos.X - 3.5 * scale, ey + h, pos.X - 3.5 * scale - h * 0.5, ey, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, pos.X - 3.5 * scale, ey + h, pos.X + 9 * scale, ey + h, "细实线"));
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, elev, pos.X + 3.2 * scale, ey + h + 2.2 * scale, 2.3 * scale, "文字说明"));
            }

            return ids;
        }

        private static List<ObjectId> DrawAxisBubble(BlockTableRecord btr, Transaction tr, ObjectId textStyleId, double cx, double cy, double r, string text, double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            Circle c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r);
            c.Layer = "细实线";
            ids.Add(btr.AppendEntity(c));
            tr.AddNewlyCreatedDBObject(c, true);
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, text, cx, cy, 3.2 * scale, "文字说明"));
            return ids;
        }

        private static List<ObjectId> DrawArchLinearDim(BlockTableRecord btr, Transaction tr, ObjectId textStyleId, Pt2 p1, Pt2 p2, double dimLineCoord, bool horizontal, double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double tick = 1.6 * scale;
            double extOver = 2.0 * scale;
            double gap = 1.5 * scale;

            if (horizontal)
            {
                double val = Math.Abs(p2.X - p1.X);
                double dir = dimLineCoord < p1.Y ? -1.0 : 1.0;
                ids.Add(GbStandardManager.AppendLine(btr, tr, p1.X - extOver, dimLineCoord, p2.X + extOver, dimLineCoord, "尺寸标注"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, p1.X, p1.Y + dir * gap, p1.X, dimLineCoord + dir * extOver, "尺寸标注"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, p2.X, p2.Y + dir * gap, p2.X, dimLineCoord + dir * extOver, "尺寸标注"));
                // 45° 建筑起止中粗斜短线
                ids.Add(GbStandardManager.AppendLine(btr, tr, p1.X - tick, dimLineCoord - tick, p1.X + tick, dimLineCoord + tick, "粗实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, p2.X - tick, dimLineCoord - tick, p2.X + tick, dimLineCoord + tick, "粗实线"));
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, Math.Round(val).ToString("0"), (p1.X + p2.X) * 0.5, dimLineCoord + 2.2 * scale, 2.6 * scale, "尺寸标注"));
            }
            else
            {
                double val = Math.Abs(p2.Y - p1.Y);
                double dir = dimLineCoord < p1.X ? -1.0 : 1.0;
                ids.Add(GbStandardManager.AppendLine(btr, tr, dimLineCoord, p1.Y - extOver, dimLineCoord, p2.Y + extOver, "尺寸标注"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, p1.X + dir * gap, p1.Y, dimLineCoord + dir * extOver, p1.Y, "尺寸标注"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, p2.X + dir * gap, p2.Y, dimLineCoord + dir * extOver, p2.Y, "尺寸标注"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, dimLineCoord - tick, p1.Y - tick, dimLineCoord + tick, p1.Y + tick, "粗实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, dimLineCoord - tick, p2.Y - tick, dimLineCoord + tick, p2.Y + tick, "粗实线"));

                DBText txt = new DBText();
                txt.TextStyleId = textStyleId;
                txt.Layer = "尺寸标注";
                txt.Height = 2.6 * scale;
                txt.WidthFactor = 0.72;
                txt.Rotation = Math.PI * 0.5;
                txt.TextString = Math.Round(val).ToString("0");
                txt.HorizontalMode = TextHorizontalMode.TextCenter;
                txt.VerticalMode = TextVerticalMode.TextVerticalMid;
                Point3d alignPt = new Point3d(dimLineCoord - 2.2 * scale, (p1.Y + p2.Y) * 0.5, 0);
                txt.Position = alignPt;
                txt.AlignmentPoint = alignPt;
                txt.AdjustAlignment(btr.Database);
                ids.Add(btr.AppendEntity(txt));
                tr.AddNewlyCreatedDBObject(txt, true);
            }

            return ids;
        }

        private static ObjectId AppendMinorQuarterArc(BlockTableRecord btr, Transaction tr, double cx, double cy, double r, double a1, double a2, string layer)
        {
            double diff = NormalizeAngle(a2 - a1);
            double start = diff <= Math.PI ? a1 : a2;
            double sweep = diff <= Math.PI ? diff : (2.0 * Math.PI - diff);
            Arc arc = new Arc(new Point3d(cx, cy, 0), Math.Max(0.1, r), start, start + sweep);
            arc.Layer = GbStandardManager.ResolveLayerName(layer);
            ObjectId id = btr.AppendEntity(arc);
            tr.AddNewlyCreatedDBObject(arc, true);
            return id;
        }

        private static double NormalizeAngle(double rad)
        {
            while (rad < 0) rad += 2.0 * Math.PI;
            while (rad >= 2.0 * Math.PI) rad -= 2.0 * Math.PI;
            return rad;
        }

        private static Pt2 ResolvePtOrAnchor(Dictionary<string, object> d, string ptKey, string anchorKey, Dictionary<string, Pt2> anchors)
        {
            string an = JsonAccessor.Str(d, anchorKey, "");
            if (!string.IsNullOrEmpty(an) && anchors != null)
            {
                Pt2 p;
                if (anchors.TryGetValue(an, out p)) return p;
            }
            return JsonAccessor.Pt(d, ptKey, 0, 0);
        }
    }
}
