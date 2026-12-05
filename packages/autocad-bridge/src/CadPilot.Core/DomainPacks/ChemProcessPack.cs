using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.DomainPacks
{
    /// <summary>
    /// 化工工艺与设备工程参数化组件库：筛板/浮阀精馏塔、列管式换热器、储罐/回流罐、离心泵、调节阀、HG/T 20505 仪表回路及带自动跨线跳弧的正交管线路由。
    /// </summary>
    public static class ChemProcessPack
    {
        public struct Seg2D
        {
            public Pt2 A;
            public Pt2 B;
            public bool IsHorizontal;
            public bool IsInstrument;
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
            return BuildComponent(db, tr, btr, comp, scale, "chemical", anchors, obstacles);
        }

        public static List<ObjectId> BuildComponent(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string domainStyle,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            string type = JsonAccessor.Str(comp, "type", "").ToLowerInvariant();
            string idPrefix = JsonAccessor.Str(comp, "id", "chem");
            string eqLayer = "粗实线";

            switch (type)
            {
                case "chem_distillation_column":
                    return BuildDistillationColumn(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                case "chem_heat_exchanger":
                    return BuildHeatExchanger(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                case "chem_vessel":
                case "chem_tank":
                    return BuildVessel(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                case "chem_pump":
                    return BuildCentrifugalPump(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                case "chem_valve":
                    return BuildValve(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors);
                case "chem_instrument":
                case "chem_instrument_bubble":
                    return BuildInstrumentBubble(db, tr, btr, comp, scale, idPrefix, anchors);
                case "chem_mixer_tee":
                    return BuildMixerTee(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                case "chem_decanter":
                    return BuildDecanter(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                case "chem_agitated_reactor":
                    return BuildAgitatedReactor(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
                default:
                    return new List<ObjectId>();
            }
        }

        private static List<ObjectId> BuildDistillationColumn(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string eqLayer,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 baseCenter = JsonAccessor.Pt(comp, "baseCenter", 130, 45);
            double dia = Math.Max(14.0, JsonAccessor.Num(comp, "diameter", 38.0));
            double shellH = Math.Max(40.0, JsonAccessor.Num(comp, "shellHeight", 145.0));
            double skirtH = Math.Max(12.0, JsonAccessor.Num(comp, "skirtHeight", 28.0));
            double wallT = Math.Max(0.8 * scale, JsonAccessor.Num(comp, "wallThickness", 1.4 * scale));
            int trayCount = Math.Max(0, JsonAccessor.Int(comp, "trayCount", 10));
            int feedTrayIndex = JsonAccessor.Int(comp, "feedTrayIndex", trayCount / 2);
            string tag = JsonAccessor.Str(comp, "tag", "");

            double rIn = dia * 0.5;
            double rOut = rIn + wallT;
            double headHIn = rIn * 0.5; // 标准 2:1 椭圆形封头长短半轴比 2:1
            double headHOut = rOut * 0.5;

            double cx = baseCenter.X;
            double yBase = baseCenter.Y;
            double yBottomTan = yBase + skirtH + headHOut;
            double yTopTan = yBottomTan + shellH;
            double yTopCrown = yTopTan + headHOut;

            // 1. 筒体内外壁（依图种适用粗/细实线）
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx - rOut, yBottomTan, cx - rOut, yTopTan, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx + rOut, yBottomTan, cx + rOut, yTopTan, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx - rIn, yBottomTan, cx - rIn, yTopTan, "细实线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx + rIn, yBottomTan, cx + rIn, yTopTan, "细实线"));
            // 封头切线拼缝细实线
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx - rOut, yBottomTan, cx + rOut, yBottomTan, "细实线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx - rOut, yTopTan, cx + rOut, yTopTan, "细实线"));

            // 2. 上下标准 2:1 椭圆封头（内外双壁采样）
            ids.Add(AppendEllipticalHead(btr, tr, cx, yTopTan, rOut, headHOut, true, eqLayer));
            ids.Add(AppendEllipticalHead(btr, tr, cx, yTopTan, rIn, headHIn, true, "细实线"));
            ids.Add(AppendEllipticalHead(btr, tr, cx, yBottomTan, rOut, headHOut, false, eqLayer));
            ids.Add(AppendEllipticalHead(btr, tr, cx, yBottomTan, rIn, headHIn, false, "细实线"));

            // 3. 裙座（微锥式或圆筒式裙座 + 地脚螺栓环座 + 检查孔）
            double rSkirtBot = rOut * 1.08;
            double ySkirtWeld = yBottomTan - headHOut * 0.32;
            double rSkirtTop = rOut * 0.96;
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx - rSkirtTop, ySkirtWeld, cx - rSkirtBot, yBase + 2.5 * scale, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx + rSkirtTop, ySkirtWeld, cx + rSkirtBot, yBase + 2.5 * scale, eqLayer));
            // 底座地脚环板
            double baseRingHalf = rSkirtBot + 5.0 * scale;
            ids.Add(GbStandardManager.AppendRect(btr, tr, cx - baseRingHalf, yBase, cx + baseRingHalf, yBase + 2.5 * scale, eqLayer, 0));
            // 裙座人孔/检查孔
            double accessR = Math.Min(rIn * 0.28, skirtH * 0.22);
            if (accessR >= 2.5 * scale)
            {
                Circle accessHole = new Circle(new Point3d(cx, yBase + skirtH * 0.45, 0), Vector3d.ZAxis, accessR);
                accessHole.Layer = "细实线";
                ids.Add(btr.AppendEntity(accessHole));
                tr.AddNewlyCreatedDBObject(accessHole, true);
            }

            // 4. 塔内件：精馏段与提馏段筛板、交替降液管及中部加料空间
            if (trayCount > 0)
            {
                double bottomSpace = shellH * 0.12;
                double topSpace = shellH * 0.10;
                double feedGap = shellH * 0.08;
                double usableH = shellH - bottomSpace - topSpace - feedGap;
                double spacing = trayCount > 1 ? usableH / (trayCount - 1) : 0.0;
                double downcomerW = rIn * 0.24;

                for (int t = 0; t < trayCount; t++)
                {
                    double ty = yBottomTan + bottomSpace + t * spacing + (t >= feedTrayIndex ? feedGap : 0.0);
                    bool downRight = (t % 2 == 0);
                    double trayX0 = downRight ? (cx - rIn) : (cx - rIn + downcomerW);
                    double trayX1 = downRight ? (cx + rIn - downcomerW) : (cx + rIn);
                    ids.Add(GbStandardManager.AppendLine(btr, tr, trayX0, ty, trayX1, ty, "细实线"));

                    // 溢流堰与降液管垂板
                    double weirX = downRight ? trayX1 : trayX0;
                    double dropH = Math.Min(spacing * 0.72, 7.5 * scale);
                    if (dropH > 1.0)
                    {
                        ids.Add(GbStandardManager.AppendLine(btr, tr, weirX, ty + 1.4 * scale, weirX, ty - dropH, "细实线"));
                    }
                }
            }

            // 5. 全塔主轴中心线（细点画线）
            ids.Add(GbStandardManager.AppendLine(btr, tr, cx, yBase - 6.0 * scale, cx, yTopCrown + 12.0 * scale, "细点画线"));

            if (!string.IsNullOrEmpty(tag))
            {
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, cx, yBottomTan + shellH * 0.52, 4.0 * scale, "文字说明"));
            }

            // 6. 参数化带颈法兰管口与自动引线标号泡（N1, N2...）
            List<Dictionary<string, object>> nozzles = JsonAccessor.ObjArr(comp, "nozzles");
            for (int i = 0; i < nozzles.Count; i++)
            {
                Dictionary<string, object> nz = nozzles[i];
                string sym = JsonAccessor.Str(nz, "symbol", "N" + (i + 1));
                string side = JsonAccessor.Str(nz, "side", "right").ToLowerInvariant(); // left | right | top | bottom
                double relH = JsonAccessor.Num(nz, "relHeight", 0.5); // 0~1 沿筒体相对高度
                double neckLen = JsonAccessor.Num(nz, "length", 9.0 * scale);
                double pipeW = JsonAccessor.Num(nz, "pipeDiameter", 3.2 * scale);
                double flgW = pipeW * 2.1;
                double flgT = 1.4 * scale;
                bool showBubble = JsonAccessor.Bool(nz, "showBubble", true);

                Pt2 flangeFacePt;
                if (side == "top")
                {
                    double ny0 = yTopCrown;
                    double ny1 = ny0 + neckLen;
                    ids.Add(GbStandardManager.AppendLine(btr, tr, cx - pipeW * 0.5, ny0 - 1.0 * scale, cx - pipeW * 0.5, ny1, eqLayer));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, cx + pipeW * 0.5, ny0 - 1.0 * scale, cx + pipeW * 0.5, ny1, eqLayer));
                    ids.Add(GbStandardManager.AppendRect(btr, tr, cx - flgW * 0.5, ny1 - flgT, cx + flgW * 0.5, ny1, eqLayer, 0));
                    flangeFacePt = new Pt2(cx, ny1);
                    if (showBubble)
                        ids.AddRange(DrawNozzleBubble(btr, tr, textStyleId, flangeFacePt, new Pt2(cx + 14.0 * scale, ny1 + 4.0 * scale), sym, scale));
                }
                else if (side == "bottom")
                {
                    double ny0 = yBottomTan - headHOut;
                    double ny1 = ny0 - neckLen;
                    ids.Add(GbStandardManager.AppendLine(btr, tr, cx - pipeW * 0.5, ny0 + 1.0 * scale, cx - pipeW * 0.5, ny1, eqLayer));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, cx + pipeW * 0.5, ny0 + 1.0 * scale, cx + pipeW * 0.5, ny1, eqLayer));
                    ids.Add(GbStandardManager.AppendRect(btr, tr, cx - flgW * 0.5, ny1, cx + flgW * 0.5, ny1 + flgT, eqLayer, 0));
                    flangeFacePt = new Pt2(cx, ny1);
                    if (showBubble)
                        ids.AddRange(DrawNozzleBubble(btr, tr, textStyleId, flangeFacePt, new Pt2(cx + 14.0 * scale, ny1 - 2.0 * scale), sym, scale));
                }
                else
                {
                    double dir = (side == "left") ? -1.0 : 1.0;
                    double ny = yBottomTan + Math.Max(0.05, Math.Min(0.95, relH)) * shellH;
                    double nx0 = cx + dir * rOut;
                    double nx1 = nx0 + dir * neckLen;
                    ids.Add(GbStandardManager.AppendLine(btr, tr, nx0, ny - pipeW * 0.5, nx1, ny - pipeW * 0.5, eqLayer));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, nx0, ny + pipeW * 0.5, nx1, ny + pipeW * 0.5, eqLayer));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, nx0 - dir * 2.0 * scale, ny, nx1 + dir * 2.5 * scale, ny, "细点画线"));

                    double fx0 = dir > 0 ? nx1 - flgT : nx1;
                    double fx1 = dir > 0 ? nx1 : nx1 + flgT;
                    ids.Add(GbStandardManager.AppendRect(btr, tr, Math.Min(fx0, fx1), ny - flgW * 0.5, Math.Max(fx0, fx1), ny + flgW * 0.5, eqLayer, 0));
                    flangeFacePt = new Pt2(nx1, ny);
                    if (showBubble)
                        ids.AddRange(DrawNozzleBubble(btr, tr, textStyleId, flangeFacePt, new Pt2(nx1 + dir * 11.5 * scale, ny + 4.5 * scale), sym, scale));
                }

                anchors[idPrefix + "." + sym] = flangeFacePt;
            }

            anchors[idPrefix + ".base"] = new Pt2(cx, yBase);
            anchors[idPrefix + ".bottom"] = new Pt2(cx, yBase);
            anchors[idPrefix + ".top"] = new Pt2(cx, yTopCrown);
            anchors[idPrefix + ".left_shell"] = new Pt2(cx - rOut, (yBottomTan + yTopTan) * 0.5);
            anchors[idPrefix + ".right_shell"] = new Pt2(cx + rOut, (yBottomTan + yTopTan) * 0.5);
            anchors[idPrefix + ".base_left"] = new Pt2(cx - baseRingHalf, yBase);
            anchors[idPrefix + ".base_right"] = new Pt2(cx + baseRingHalf, yBase);
            anchors[idPrefix + ".shell_bot_left"] = new Pt2(cx - rOut, yBottomTan);
            anchors[idPrefix + ".shell_top_left"] = new Pt2(cx - rOut, yTopTan);
            anchors[idPrefix + ".shell_top_right"] = new Pt2(cx + rOut, yTopTan);

            obstacles.Add(new Box2(cx - rOut - 2.0 * scale, yBase, cx + rOut + 2.0 * scale, yTopCrown));
            return ids;
        }

        private static List<ObjectId> BuildHeatExchanger(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string eqLayer,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 center = JsonAccessor.Pt(comp, "center", 240, 210);
            double shellL = Math.Max(20.0, JsonAccessor.Num(comp, "length", 48.0));
            double shellD = Math.Max(10.0, JsonAccessor.Num(comp, "diameter", 18.0));
            string tag = JsonAccessor.Str(comp, "tag", "E-101");
            bool drawTubeBundle = JsonAccessor.Bool(comp, "drawTubeBundle", true);

            double r = shellD * 0.5;
            double headW = r * 0.55;
            double xLeftTan = center.X - shellL * 0.5;
            double xRightTan = center.X + shellL * 0.5;

            // 壳体与两端管板
            ids.Add(GbStandardManager.AppendRect(btr, tr, xLeftTan, center.Y - r, xRightTan, center.Y + r, eqLayer, 0));
            ids.Add(GbStandardManager.AppendLine(btr, tr, xLeftTan + 2.5 * scale, center.Y - r, xLeftTan + 2.5 * scale, center.Y + r, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, xRightTan - 2.5 * scale, center.Y - r, xRightTan - 2.5 * scale, center.Y + r, eqLayer));

            // 左右椭圆封头管箱
            ids.Add(AppendHorizontalHead(btr, tr, xLeftTan, center.Y, headW, r, true, eqLayer));
            ids.Add(AppendHorizontalHead(btr, tr, xRightTan, center.Y, headW, r, false, eqLayer));

            if (drawTubeBundle)
            {
                int tubes = 3;
                for (int i = -tubes / 2; i <= tubes / 2; i++)
                {
                    if (i == 0) continue;
                    double ty = center.Y + i * (r * 0.48);
                    ids.Add(GbStandardManager.AppendLine(btr, tr, xLeftTan + 2.5 * scale, ty, xRightTan - 2.5 * scale, ty, "细实线"));
                }
                // 弓形折流板
                int baffles = 3;
                for (int b = 1; b <= baffles; b++)
                {
                    double bx = xLeftTan + b * (shellL / (baffles + 1));
                    double y0 = (b % 2 == 1) ? center.Y - r : center.Y - r * 0.45;
                    double y1 = (b % 2 == 1) ? center.Y + r * 0.45 : center.Y + r;
                    ids.Add(GbStandardManager.AppendLine(btr, tr, bx, y0, bx, y1, "细实线"));
                }
            }

            ids.Add(GbStandardManager.AppendLine(btr, tr, xLeftTan - headW - 4 * scale, center.Y, xRightTan + headW + 4 * scale, center.Y, "细点画线"));
            if (!string.IsNullOrEmpty(tag))
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, center.X, center.Y + r + 5.0 * scale, 3.2 * scale, "文字说明"));

            // 管程与壳程标准接口锚点
            double nzLen = 4.5 * scale;
            Pt2 shellIn = new Pt2(center.X - shellL * 0.25, center.Y + r + nzLen);
            Pt2 shellOut = new Pt2(center.X + shellL * 0.25, center.Y - r - nzLen);
            Pt2 tubeIn = new Pt2(xRightTan + headW * 0.4, center.Y - r - nzLen * 0.8);
            Pt2 tubeOut = new Pt2(xLeftTan - headW * 0.4, center.Y + r + nzLen * 0.8);

            ids.Add(GbStandardManager.AppendLine(btr, tr, shellIn.X, center.Y + r, shellIn.X, shellIn.Y, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, shellOut.X, center.Y - r, shellOut.X, shellOut.Y, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, tubeIn.X, center.Y - r * 0.72, tubeIn.X, tubeIn.Y, "细实线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, tubeOut.X, center.Y + r * 0.72, tubeOut.X, tubeOut.Y, "细实线"));

            anchors[idPrefix + ".shell_in"] = shellIn;
            anchors[idPrefix + ".shell_out"] = shellOut;
            anchors[idPrefix + ".tube_in"] = tubeIn;
            anchors[idPrefix + ".tube_out"] = tubeOut;
            anchors[idPrefix + ".left"] = new Pt2(xLeftTan - headW, center.Y);
            anchors[idPrefix + ".right"] = new Pt2(xRightTan + headW, center.Y);

            obstacles.Add(new Box2(xLeftTan - headW, center.Y - r, xRightTan + headW, center.Y + r));
            return ids;
        }

        private static List<ObjectId> BuildVessel(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string eqLayer,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 center = JsonAccessor.Pt(comp, "center", 250, 145);
            string orient = JsonAccessor.Str(comp, "orientation", "horizontal").ToLowerInvariant();
            double len = Math.Max(14.0, JsonAccessor.Num(comp, "length", 34.0));
            double dia = Math.Max(8.0, JsonAccessor.Num(comp, "diameter", 15.0));
            string tag = JsonAccessor.Str(comp, "tag", "V-101");
            double r = dia * 0.5;
            double head = r * 0.5;

            if (orient == "horizontal")
            {
                double x0 = center.X - len * 0.5;
                double x1 = center.X + len * 0.5;
                ids.Add(GbStandardManager.AppendLine(btr, tr, x0, center.Y + r, x1, center.Y + r, eqLayer));
                ids.Add(GbStandardManager.AppendLine(btr, tr, x0, center.Y - r, x1, center.Y - r, eqLayer));
                ids.Add(AppendHorizontalHead(btr, tr, x0, center.Y, head, r, true, eqLayer));
                ids.Add(AppendHorizontalHead(btr, tr, x1, center.Y, head, r, false, eqLayer));

                // 鞍式支座
                double s1 = x0 + len * 0.22;
                double s2 = x1 - len * 0.22;
                ids.Add(GbStandardManager.AppendLine(btr, tr, s1 - 2 * scale, center.Y - r - 3.5 * scale, s1, center.Y - r, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, s1 + 2 * scale, center.Y - r - 3.5 * scale, s1, center.Y - r, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, s2 - 2 * scale, center.Y - r - 3.5 * scale, s2, center.Y - r, "细实线"));
                ids.Add(GbStandardManager.AppendLine(btr, tr, s2 + 2 * scale, center.Y - r - 3.5 * scale, s2, center.Y - r, "细实线"));

                if (!string.IsNullOrEmpty(tag))
                    ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, center.X, center.Y, 3.0 * scale, "文字说明"));

                anchors[idPrefix + ".top_in"] = new Pt2(center.X - len * 0.22, center.Y + r);
                anchors[idPrefix + ".top_vent"] = new Pt2(center.X + len * 0.25, center.Y + r);
                anchors[idPrefix + ".bottom_out"] = new Pt2(center.X, center.Y - r);
                anchors[idPrefix + ".right_level"] = new Pt2(x1 + head, center.Y);
                obstacles.Add(new Box2(x0 - head, center.Y - r - 3.5 * scale, x1 + head, center.Y + r));
            }
            else
            {
                double y0 = center.Y - len * 0.5;
                double y1 = center.Y + len * 0.5;
                ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - r, y0, center.X - r, y1, eqLayer));
                ids.Add(GbStandardManager.AppendLine(btr, tr, center.X + r, y0, center.X + r, y1, eqLayer));
                ids.Add(AppendEllipticalHead(btr, tr, center.X, y1, r, head, true, eqLayer));
                ids.Add(AppendEllipticalHead(btr, tr, center.X, y0, r, head, false, eqLayer));
                if (!string.IsNullOrEmpty(tag))
                    ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, center.X, center.Y, 3.0 * scale, "文字说明"));

                anchors[idPrefix + ".top"] = new Pt2(center.X, y1 + head);
                anchors[idPrefix + ".bottom"] = new Pt2(center.X, y0 - head);
                anchors[idPrefix + ".left"] = new Pt2(center.X - r, center.Y);
                anchors[idPrefix + ".right"] = new Pt2(center.X + r, center.Y);
                obstacles.Add(new Box2(center.X - r, y0 - head, center.X + r, y1 + head));
            }

            return ids;
        }

        private static List<ObjectId> BuildCentrifugalPump(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string eqLayer,
            string idPrefix,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 center = JsonAccessor.Pt(comp, "center", 250, 75);
            double r = JsonAccessor.Num(comp, "radius", 5.5 * scale);
            string tag = JsonAccessor.Str(comp, "tag", "P-101");
            bool facingLeft = string.Equals(JsonAccessor.Str(comp, "suctionSide", "left"), "left", StringComparison.OrdinalIgnoreCase);

            Circle volute = new Circle(new Point3d(center.X, center.Y, 0), Vector3d.ZAxis, r);
            volute.Layer = eqLayer;
            ids.Add(btr.AppendEntity(volute));
            tr.AddNewlyCreatedDBObject(volute, true);

            // 底座三角支脚
            ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - r * 0.55, center.Y - r * 0.82, center.X - r * 0.95, center.Y - r * 1.35, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, center.X + r * 0.55, center.Y - r * 0.82, center.X + r * 0.95, center.Y - r * 1.35, eqLayer));
            ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - r * 1.15, center.Y - r * 1.35, center.X + r * 1.15, center.Y - r * 1.35, eqLayer));

            // 轴向吸入管与切向顶排出口
            double sucDir = facingLeft ? -1.0 : 1.0;
            Pt2 suctionPt = new Pt2(center.X + sucDir * (r + 3.0 * scale), center.Y);
            ids.Add(GbStandardManager.AppendLine(btr, tr, center.X + sucDir * r, center.Y, suctionPt.X, suctionPt.Y, eqLayer));

            double disX = center.X - sucDir * (r * 0.65);
            Pt2 dischargePt = new Pt2(disX, center.Y + r + 3.5 * scale);
            ids.Add(GbStandardManager.AppendLine(btr, tr, disX, center.Y + Math.Sqrt(Math.Max(0, r * r - (disX - center.X) * (disX - center.X))), dischargePt.X, dischargePt.Y, eqLayer));

            if (!string.IsNullOrEmpty(tag))
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, center.X, center.Y - r * 1.95, 2.8 * scale, "文字说明"));

            anchors[idPrefix + ".suction"] = suctionPt;
            anchors[idPrefix + ".discharge"] = dischargePt;
            obstacles.Add(new Box2(center.X - r * 1.2, center.Y - r * 1.4, center.X + r * 1.2, center.Y + r + 2 * scale));
            return ids;
        }

        public static List<ObjectId> BuildValve(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string idPrefix,
            Dictionary<string, Pt2> anchors)
        {
            return BuildValve(db, tr, btr, comp, scale, "粗实线", idPrefix, anchors);
        }

        public static List<ObjectId> BuildValve(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> comp,
            double scale,
            string eqLayer,
            string idPrefix,
            Dictionary<string, Pt2> anchors)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);

            Pt2 center = JsonAccessor.Pt(comp, "center", 200, 100);
            bool vertical = string.Equals(JsonAccessor.Str(comp, "orientation", "horizontal"), "vertical", StringComparison.OrdinalIgnoreCase);
            bool isControl = JsonAccessor.Bool(comp, "controlActuator", false);
            string tag = JsonAccessor.Str(comp, "tag", "");
            double halfL = 3.2 * scale;
            double halfW = 1.8 * scale;

            if (!vertical)
            {
                Polyline bow = new Polyline(5);
                bow.Layer = eqLayer;
                bow.AddVertexAt(0, new Point2d(center.X - halfL, center.Y - halfW), 0, 0, 0);
                bow.AddVertexAt(1, new Point2d(center.X - halfL, center.Y + halfW), 0, 0, 0);
                bow.AddVertexAt(2, new Point2d(center.X + halfL, center.Y - halfW), 0, 0, 0);
                bow.AddVertexAt(3, new Point2d(center.X + halfL, center.Y + halfW), 0, 0, 0);
                bow.AddVertexAt(4, new Point2d(center.X - halfL, center.Y - halfW), 0, 0, 0);
                ids.Add(btr.AppendEntity(bow));
                tr.AddNewlyCreatedDBObject(bow, true);

                if (isControl)
                {
                    double stemTop = center.Y + 4.8 * scale;
                    double domeR = 2.6 * scale;
                    ids.Add(GbStandardManager.AppendLine(btr, tr, center.X, center.Y, center.X, stemTop, "细实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - domeR, stemTop, center.X + domeR, stemTop, "细实线"));
                    Arc dome = new Arc(new Point3d(center.X, stemTop, 0), domeR, 0.0, Math.PI);
                    dome.Layer = "细实线";
                    ids.Add(btr.AppendEntity(dome));
                    tr.AddNewlyCreatedDBObject(dome, true);
                    anchors[idPrefix + ".actuator"] = new Pt2(center.X, stemTop + domeR);
                }

                if (!string.IsNullOrEmpty(tag))
                    ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, center.X, center.Y - halfW - 2.6 * scale, 2.3 * scale, "文字说明"));

                anchors[idPrefix + ".in"] = new Pt2(center.X - halfL, center.Y);
                anchors[idPrefix + ".out"] = new Pt2(center.X + halfL, center.Y);
            }
            else
            {
                Polyline bow = new Polyline(5);
                bow.Layer = eqLayer;
                bow.AddVertexAt(0, new Point2d(center.X - halfW, center.Y - halfL), 0, 0, 0);
                bow.AddVertexAt(1, new Point2d(center.X + halfW, center.Y - halfL), 0, 0, 0);
                bow.AddVertexAt(2, new Point2d(center.X - halfW, center.Y + halfL), 0, 0, 0);
                bow.AddVertexAt(3, new Point2d(center.X + halfW, center.Y + halfL), 0, 0, 0);
                bow.AddVertexAt(4, new Point2d(center.X - halfW, center.Y - halfL), 0, 0, 0);
                ids.Add(btr.AppendEntity(bow));
                tr.AddNewlyCreatedDBObject(bow, true);

                if (isControl)
                {
                    double stemX = center.X + 4.8 * scale;
                    double domeR = 2.6 * scale;
                    ids.Add(GbStandardManager.AppendLine(btr, tr, center.X, center.Y, stemX, center.Y, "细实线"));
                    ids.Add(GbStandardManager.AppendLine(btr, tr, stemX, center.Y - domeR, stemX, center.Y + domeR, "细实线"));
                    Arc dome = new Arc(new Point3d(stemX, center.Y, 0), domeR, -Math.PI * 0.5, Math.PI * 0.5);
                    dome.Layer = "细实线";
                    ids.Add(btr.AppendEntity(dome));
                    tr.AddNewlyCreatedDBObject(dome, true);
                    anchors[idPrefix + ".actuator"] = new Pt2(stemX + domeR, center.Y);
                }

                if (!string.IsNullOrEmpty(tag))
                    ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, center.X - halfW - 5.5 * scale, center.Y, 2.3 * scale, "文字说明"));

                anchors[idPrefix + ".in"] = new Pt2(center.X, center.Y - halfL);
                anchors[idPrefix + ".out"] = new Pt2(center.X, center.Y + halfL);
            }

            return ids;
        }

        /// <summary>
        /// HG/T 20505 自控工程设计仪表功能标志圆圈（上半圆功能字母 TIC/PIC/LIC/FIC，下半圆回路号 101，带可选集中盘装中横线）。
        /// </summary>
        private static List<ObjectId> BuildInstrumentBubble(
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

            Pt2 center = JsonAccessor.Pt(comp, "center", 180, 220);
            double r = JsonAccessor.Num(comp, "radius", 5.2 * scale);
            string funcCode = JsonAccessor.Str(comp, "function", "TIC");
            string loopNum = JsonAccessor.Str(comp, "loopNumber", "101");
            bool panelMounted = JsonAccessor.Bool(comp, "panelMounted", true);

            Circle c = new Circle(new Point3d(center.X, center.Y, 0), Vector3d.ZAxis, r);
            c.Layer = "细实线";
            ids.Add(btr.AppendEntity(c));
            tr.AddNewlyCreatedDBObject(c, true);

            if (panelMounted)
                ids.Add(GbStandardManager.AppendLine(btr, tr, center.X - r, center.Y, center.X + r, center.Y, "细实线"));

            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, funcCode, center.X, center.Y + r * 0.44, 2.3 * scale, "文字说明"));
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, loopNum, center.X, center.Y - r * 0.44, 2.3 * scale, "文字说明"));

            anchors[idPrefix + ".top"] = new Pt2(center.X, center.Y + r);
            anchors[idPrefix + ".bottom"] = new Pt2(center.X, center.Y - r);
            anchors[idPrefix + ".left"] = new Pt2(center.X - r, center.Y);
            anchors[idPrefix + ".right"] = new Pt2(center.X + r, center.Y);
            return ids;
        }

        /// <summary>
        /// 智能正交管线与信号路由引擎：支持锚点寻址、设备包围盒避障、交叉半圆跳线弧、流向实心箭头及管道代号标注。
        /// </summary>
        public static List<ObjectId> DrawSmartRoutes(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            List<Dictionary<string, object>> routes,
            double scale,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            if (routes == null || routes.Count == 0) return ids;

            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);
            List<Seg2D> placedVerticals = new List<Seg2D>();
            List<List<Pt2>> resolvedRoutes = new List<List<Pt2>>();
            List<string> resolvedLayers = new List<string>();
            double jumpR = 1.8 * scale;

            // Pass 1: 收集所有路由路径与竖直主干段，消除绘制顺序依赖
            for (int rIdx = 0; rIdx < routes.Count; rIdx++)
            {
                Dictionary<string, object> rt = routes[rIdx];
                string layer = GbStandardManager.ResolveLayerName(JsonAccessor.Str(rt, "layer", "工艺主物料线"));
                GbStandardManager.EnsureLayer(db, tr, layer);
                bool isSignal = layer == "仪表控制线";

                Pt2 startPt = ResolveEndpoint(rt, "from", "fromAnchor", anchors, new Pt2(0, 0));
                Pt2 endPt = ResolveEndpoint(rt, "to", "toAnchor", anchors, new Pt2(50, 50));
                List<Pt2> customWaypoints = JsonAccessor.Pts(rt, "waypoints");

                List<Pt2> polyPts;
                if (customWaypoints.Count > 0)
                {
                    polyPts = new List<Pt2>();
                    polyPts.Add(startPt);
                    polyPts.AddRange(customWaypoints);
                    polyPts.Add(endPt);
                }
                else
                {
                    string prefer = JsonAccessor.Str(rt, "routingMode", "auto").ToLowerInvariant();
                    polyPts = ComputeOrthogonalPath(startPt, endPt, prefer, obstacles, 5.5 * scale);
                }
                resolvedRoutes.Add(polyPts);
                resolvedLayers.Add(layer);

                if (!isSignal)
                {
                    for (int s = 0; s + 1 < polyPts.Count; s++)
                    {
                        Pt2 p0 = polyPts[s];
                        Pt2 p1 = polyPts[s + 1];
                        if (p0.DistanceTo(p1) < 0.05) continue;
                        if (Math.Abs(p0.X - p1.X) < 0.5 && Math.Abs(p0.Y - p1.Y) > 0.5)
                            placedVerticals.Add(new Seg2D { A = p0, B = p1, IsHorizontal = false, IsInstrument = false });
                    }
                }
            }

            // Pass 2: 统一绘制全部竖直段、带跳弧横段、箭头与标注
            for (int rIdx = 0; rIdx < routes.Count; rIdx++)
            {
                Dictionary<string, object> rt = routes[rIdx];
                string layer = resolvedLayers[rIdx];
                bool isSignal = layer == "仪表控制线";
                List<Pt2> polyPts = resolvedRoutes[rIdx];

                for (int s = 0; s + 1 < polyPts.Count; s++)
                {
                    Pt2 p0 = polyPts[s];
                    Pt2 p1 = polyPts[s + 1];
                    if (p0.DistanceTo(p1) < 0.05) continue;

                    bool horiz = Math.Abs(p0.Y - p1.Y) <= Math.Abs(p0.X - p1.X) && Math.Abs(p0.Y - p1.Y) < 0.5;
                    bool vert = Math.Abs(p0.X - p1.X) < 0.5 && Math.Abs(p0.Y - p1.Y) > 0.5;

                    if (vert)
                    {
                        ids.Add(GbStandardManager.AppendLine(btr, tr, p0.X, p0.Y, p1.X, p1.Y, layer));
                    }
                    else if (horiz && !isSignal)
                    {
                        double minX = Math.Min(p0.X, p1.X);
                        double maxX = Math.Max(p0.X, p1.X);
                        double y = p0.Y;

                        List<double> crossXs = new List<double>();
                        for (int v = 0; v < placedVerticals.Count; v++)
                        {
                            Seg2D vs = placedVerticals[v];
                            double vx = vs.A.X;
                            double vyMin = Math.Min(vs.A.Y, vs.B.Y);
                            double vyMax = Math.Max(vs.A.Y, vs.B.Y);
                            if (vx > minX + jumpR * 1.6 && vx < maxX - jumpR * 1.6 &&
                                y > vyMin + jumpR * 1.2 && y < vyMax - jumpR * 1.2)
                            {
                                crossXs.Add(vx);
                            }
                        }
                        crossXs.Sort();

                        double cur = minX;
                        for (int c = 0; c < crossXs.Count; c++)
                        {
                            double cx = crossXs[c];
                            if (cx - jumpR > cur + 0.1)
                            {
                                ids.Add(GbStandardManager.AppendLine(btr, tr, cur, y, cx - jumpR, y, layer));
                                Arc bridge = new Arc(new Point3d(cx, y, 0), jumpR, 0.0, Math.PI);
                                bridge.Layer = layer;
                                ids.Add(btr.AppendEntity(bridge));
                                tr.AddNewlyCreatedDBObject(bridge, true);
                                cur = cx + jumpR;
                            }
                        }
                        if (maxX > cur + 0.05)
                            ids.Add(GbStandardManager.AppendLine(btr, tr, cur, y, maxX, y, layer));
                    }
                    else
                    {
                        ids.Add(GbStandardManager.AppendLine(btr, tr, p0.X, p0.Y, p1.X, p1.Y, layer));
                    }
                }

                // 终点流向箭头
                if (JsonAccessor.Bool(rt, "flowArrow", !isSignal) && polyPts.Count >= 2)
                {
                    Pt2 prev = polyPts[polyPts.Count - 2];
                    Pt2 last = polyPts[polyPts.Count - 1];
                    if (prev.DistanceTo(last) > 3.5 * scale)
                        ids.Add(MechanicalPack.DrawArrowHead(btr, tr, prev, last, 3.2 * scale, layer));
                }

                // 管线代号标注（取最长直线段中点上方）
                string label = JsonAccessor.Str(rt, "label", "");
                if (!string.IsNullOrEmpty(label) && polyPts.Count >= 2)
                {
                    int bestIdx = 0;
                    double bestLen = -1;
                    for (int s = 0; s + 1 < polyPts.Count; s++)
                    {
                        double d = polyPts[s].DistanceTo(polyPts[s + 1]);
                        if (d > bestLen) { bestLen = d; bestIdx = s; }
                    }
                    Pt2 a = polyPts[bestIdx];
                    Pt2 b = polyPts[bestIdx + 1];
                    bool segHoriz = Math.Abs(a.X - b.X) >= Math.Abs(a.Y - b.Y);
                    double mx = (a.X + b.X) * 0.5 + (segHoriz ? 0.0 : 3.2 * scale);
                    double my = (a.Y + b.Y) * 0.5 + (segHoriz ? 2.6 * scale : 0.0);
                    ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, label, mx, my, 2.4 * scale, "文字说明"));
                }
            }

            return ids;
        }

        private static Pt2 ResolveEndpoint(Dictionary<string, object> d, string ptKey, string anchorKey, Dictionary<string, Pt2> anchors, Pt2 fallback)
        {
            string anchorName = JsonAccessor.Str(d, anchorKey, "");
            if (!string.IsNullOrEmpty(anchorName) && anchors != null)
            {
                Pt2 found;
                if (anchors.TryGetValue(anchorName, out found))
                    return found;
            }
            return JsonAccessor.Pt(d, ptKey, fallback.X, fallback.Y);
        }

        private static List<Pt2> ComputeOrthogonalPath(Pt2 a, Pt2 b, string mode, List<Box2> obstacles, double clearance)
        {
            if (Math.Abs(a.X - b.X) < 0.2 || Math.Abs(a.Y - b.Y) < 0.2)
                return new List<Pt2> { a, b };

            // 候选 1：先水平后垂直 (HV)
            List<Pt2> hv = new List<Pt2> { a, new Pt2(b.X, a.Y), b };
            // 候选 2：先垂直后水平 (VH)
            List<Pt2> vh = new List<Pt2> { a, new Pt2(a.X, b.Y), b };

            if (mode == "hv") return hv;
            if (mode == "vh") return vh;

            int hvHits = CountObstacleHits(hv, obstacles);
            int vhHits = CountObstacleHits(vh, obstacles);
            if (hvHits == 0) return hv;
            if (vhHits == 0) return vh;

            // 候选 3：中折三段 Z 字避障路径
            double midX = (a.X + b.X) * 0.5;
            List<Pt2> zMidX = new List<Pt2> { a, new Pt2(midX, a.Y), new Pt2(midX, b.Y), b };
            if (CountObstacleHits(zMidX, obstacles) == 0)
                return zMidX;

            double midY = (a.Y + b.Y) * 0.5;
            List<Pt2> zMidY = new List<Pt2> { a, new Pt2(a.X, midY), new Pt2(b.X, midY), b };
            if (CountObstacleHits(zMidY, obstacles) == 0)
                return zMidY;

            // 外绕通道：向上或向右绕过阻挡包围盒
            for (int i = 0; i < obstacles.Count; i++)
            {
                Box2 ob = obstacles[i].Expand(clearance);
                List<Pt2> detourTop = new List<Pt2> { a, new Pt2(a.X, ob.MaxY), new Pt2(b.X, ob.MaxY), b };
                if (CountObstacleHits(detourTop, obstacles) == 0)
                    return detourTop;
                List<Pt2> detourRight = new List<Pt2> { a, new Pt2(ob.MaxX, a.Y), new Pt2(ob.MaxX, b.Y), b };
                if (CountObstacleHits(detourRight, obstacles) == 0)
                    return detourRight;
            }

            return hvHits <= vhHits ? hv : vh;
        }

        private static int CountObstacleHits(List<Pt2> path, List<Box2> obstacles)
        {
            if (obstacles == null || obstacles.Count == 0) return 0;
            int hits = 0;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                Pt2 p0 = path[i];
                Pt2 p1 = path[i + 1];
                // 收缩端点 1.5mm，允许管线从设备自身管口发源或接入
                double dx = p1.X - p0.X;
                double dy = p1.Y - p0.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 3.5) continue;
                Pt2 s0 = new Pt2(p0.X + dx / len * 1.5, p0.Y + dy / len * 1.5);
                Pt2 s1 = new Pt2(p1.X - dx / len * 1.5, p1.Y - dy / len * 1.5);
                Box2 segBox = new Box2(s0.X, s0.Y, s1.X, s1.Y);
                for (int k = 0; k < obstacles.Count; k++)
                {
                    if (segBox.Intersects(obstacles[k], -0.6))
                        hits++;
                }
            }
            return hits;
        }

        private static ObjectId AppendEllipticalHead(BlockTableRecord btr, Transaction tr, double cx, double yTan, double rx, double ry, bool upper, string layer)
        {
            int n = 28;
            Polyline pl = new Polyline(n + 1);
            pl.Layer = GbStandardManager.ResolveLayerName(layer);
            double sign = upper ? 1.0 : -1.0;
            for (int i = 0; i <= n; i++)
            {
                double ang = Math.PI * i / n;
                double x = cx - rx * Math.Cos(ang);
                double y = yTan + sign * ry * Math.Sin(ang);
                pl.AddVertexAt(i, new Point2d(x, y), 0, 0, 0);
            }
            ObjectId id = btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            return id;
        }

        private static ObjectId AppendHorizontalHead(BlockTableRecord btr, Transaction tr, double xTan, double cy, double rx, double ry, bool leftSide, string layer)
        {
            int n = 24;
            Polyline pl = new Polyline(n + 1);
            pl.Layer = GbStandardManager.ResolveLayerName(layer);
            double sign = leftSide ? -1.0 : 1.0;
            for (int i = 0; i <= n; i++)
            {
                double ang = -Math.PI * 0.5 + Math.PI * i / n;
                double x = xTan + sign * rx * Math.Cos(ang);
                double y = cy + ry * Math.Sin(ang);
                pl.AddVertexAt(i, new Point2d(x, y), 0, 0, 0);
            }
            ObjectId id = btr.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            return id;
        }

        private static List<ObjectId> BuildMixerTee(
            Database db, Transaction tr, BlockTableRecord btr, Dictionary<string, object> comp,
            double scale, string eqLayer, string idPrefix, Dictionary<string, Pt2> anchors, List<Box2> obstacles)
        {
            List<ObjectId> ids = new List<ObjectId>();
            ObjectId textStyleId = GbStandardManager.EnsureTextStyle(db, tr);
            Pt2 c = JsonAccessor.Pt(comp, "center", 120, 300);
            double r = JsonAccessor.Num(comp, "radius", 6.0 * scale);
            string tag = JsonAccessor.Str(comp, "tag", "M0101");

            Circle cir = new Circle(new Point3d(c.X, c.Y, 0), Vector3d.ZAxis, r);
            cir.Layer = eqLayer;
            ids.Add(btr.AppendEntity(cir));
            tr.AddNewlyCreatedDBObject(cir, true);
            ids.Add(GbStandardManager.AppendLine(btr, tr, c.X - r * 0.7, c.Y, c.X + r * 0.7, c.Y, "细实线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, c.X, c.Y - r * 0.7, c.X, c.Y + r * 0.7, "细实线"));
            if (!string.IsNullOrEmpty(tag))
                ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, tag, c.X, c.Y - r - 3.5 * scale, 2.5 * scale, "文字说明"));

            anchors[idPrefix + ".in"] = new Pt2(c.X - r, c.Y);
            anchors[idPrefix + ".out"] = new Pt2(c.X + r, c.Y);
            obstacles.Add(new Box2(c.X - r, c.Y - r, c.X + r, c.Y + r));
            return ids;
        }

        private static List<ObjectId> BuildDecanter(
            Database db, Transaction tr, BlockTableRecord btr, Dictionary<string, object> comp,
            double scale, string eqLayer, string idPrefix, Dictionary<string, Pt2> anchors, List<Box2> obstacles)
        {
            List<ObjectId> ids = BuildVessel(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
            Pt2 c = JsonAccessor.Pt(comp, "center", 250, 145);
            double len = Math.Max(14.0, JsonAccessor.Num(comp, "length", 34.0));
            ids.Add(GbStandardManager.AppendLine(btr, tr, c.X - len * 0.35, c.Y, c.X + len * 0.35, c.Y, "虚线"));
            return ids;
        }

        private static List<ObjectId> BuildAgitatedReactor(
            Database db, Transaction tr, BlockTableRecord btr, Dictionary<string, object> comp,
            double scale, string eqLayer, string idPrefix, Dictionary<string, Pt2> anchors, List<Box2> obstacles)
        {
            List<ObjectId> ids = BuildVessel(db, tr, btr, comp, scale, eqLayer, idPrefix, anchors, obstacles);
            Pt2 c = JsonAccessor.Pt(comp, "center", 250, 145);
            double len = Math.Max(14.0, JsonAccessor.Num(comp, "length", 34.0));
            double dia = Math.Max(8.0, JsonAccessor.Num(comp, "diameter", 15.0));
            ids.Add(GbStandardManager.AppendLine(btr, tr, c.X, c.Y + len * 0.65, c.X, c.Y - len * 0.35, "细实线"));
            ids.Add(GbStandardManager.AppendLine(btr, tr, c.X - dia * 0.25, c.Y - len * 0.25, c.X + dia * 0.25, c.Y - len * 0.25, "细实线"));
            return ids;
        }

        private static List<ObjectId> DrawNozzleBubble(BlockTableRecord btr, Transaction tr, ObjectId textStyleId, Pt2 fromPt, Pt2 bubbleCenter, string symbol, double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double r = 3.2 * scale;
            double dx = bubbleCenter.X - fromPt.X;
            double dy = bubbleCenter.Y - fromPt.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > r + 0.5)
            {
                double edgeX = bubbleCenter.X - (dx / dist) * r;
                double edgeY = bubbleCenter.Y - (dy / dist) * r;
                ids.Add(GbStandardManager.AppendLine(btr, tr, fromPt.X, fromPt.Y, edgeX, edgeY, "细实线"));
            }
            Circle c = new Circle(new Point3d(bubbleCenter.X, bubbleCenter.Y, 0), Vector3d.ZAxis, r);
            c.Layer = "细实线";
            ids.Add(btr.AppendEntity(c));
            tr.AddNewlyCreatedDBObject(c, true);
            ids.Add(GbStandardManager.AppendCenteredText(btr, tr, textStyleId, symbol, bubbleCenter.X, bubbleCenter.Y, 2.4 * scale, "文字说明"));
            return ids;
        }
    }
}
