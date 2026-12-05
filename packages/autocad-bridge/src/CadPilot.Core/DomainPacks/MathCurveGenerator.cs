using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.DomainPacks
{
    /// <summary>
    /// 数学参数曲线与隐式截面采样生成器：用于渐开线齿廓、波纹曲线、阿基米德螺线及周期极小曲面二维截面。
    /// </summary>
    public static class MathCurveGenerator
    {
        public static List<ObjectId> GenerateCurve(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            Dictionary<string, object> spec,
            double scale)
        {
            List<ObjectId> ids = new List<ObjectId>();
            string curveType = JsonAccessor.Str(spec, "curveType", "sine").ToLowerInvariant();
            string layer = GbStandardManager.ResolveLayerName(JsonAccessor.Str(spec, "layer", "粗实线"));
            GbStandardManager.EnsureLayer(db, tr, layer);
            Pt2 origin = JsonAccessor.Pt(spec, "origin", 0, 0);

            if (curveType == "involute_gear")
            {
                double module = JsonAccessor.Num(spec, "module", 3.0);
                int teeth = Math.Max(8, JsonAccessor.Int(spec, "teeth", 24));
                double pressureDeg = JsonAccessor.Num(spec, "pressureAngle", 20.0);
                Polyline gear = CreateInvoluteGearPolyline(origin.X, origin.Y, module, teeth, pressureDeg, layer);
                ids.Add(btr.AppendEntity(gear));
                tr.AddNewlyCreatedDBObject(gear, true);
                return ids;
            }

            if (curveType == "tpms_gyroid_section")
            {
                double size = JsonAccessor.Num(spec, "size", 80.0);
                double periods = JsonAccessor.Num(spec, "periods", 2.0);
                double zSlice = JsonAccessor.Num(spec, "zSlice", 0.25);
                double isoLevel = JsonAccessor.Num(spec, "isoLevel", 0.0);
                int gridN = Math.Max(32, Math.Min(180, JsonAccessor.Int(spec, "resolution", 96)));
                ids.AddRange(GenerateGyroidContours(btr, tr, origin.X, origin.Y, size, periods, zSlice, isoLevel, gridN, layer));
                return ids;
            }

            int samples = Math.Max(16, Math.Min(1000, JsonAccessor.Int(spec, "samples", 120)));
            Polyline pl = new Polyline(samples + 1);
            pl.Layer = layer;

            if (curveType == "sine" || curveType == "corrugated")
            {
                double length = JsonAccessor.Num(spec, "length", 100.0);
                double amplitude = JsonAccessor.Num(spec, "amplitude", 8.0);
                double waves = JsonAccessor.Num(spec, "waves", 4.0);
                double angleDeg = JsonAccessor.Num(spec, "rotation", 0.0);
                double rad = angleDeg * Math.PI / 180.0;
                double cosA = Math.Cos(rad), sinA = Math.Sin(rad);

                for (int i = 0; i <= samples; i++)
                {
                    double u = (double)i / samples;
                    double lx = u * length;
                    double ly = amplitude * Math.Sin(u * waves * 2.0 * Math.PI);
                    double gx = origin.X + lx * cosA - ly * sinA;
                    double gy = origin.Y + lx * sinA + ly * cosA;
                    pl.AddVertexAt(i, new Point2d(gx, gy), 0, 0, 0);
                }
            }
            else if (curveType == "archimedean_spiral")
            {
                double rStart = JsonAccessor.Num(spec, "rStart", 5.0);
                double pitch = JsonAccessor.Num(spec, "pitch", 12.0);
                double turns = JsonAccessor.Num(spec, "turns", 2.5);
                double maxTheta = turns * 2.0 * Math.PI;
                for (int i = 0; i <= samples; i++)
                {
                    double theta = maxTheta * i / samples;
                    double r = rStart + (pitch / (2.0 * Math.PI)) * theta;
                    pl.AddVertexAt(i, new Point2d(origin.X + r * Math.Cos(theta), origin.Y + r * Math.Sin(theta)), 0, 0, 0);
                }
            }
            else if (curveType == "parabola")
            {
                double span = JsonAccessor.Num(spec, "span", 120.0);
                double rise = JsonAccessor.Num(spec, "rise", 30.0);
                for (int i = 0; i <= samples; i++)
                {
                    double u = -1.0 + 2.0 * i / samples;
                    double lx = u * (span * 0.5);
                    double ly = rise * (1.0 - u * u);
                    pl.AddVertexAt(i, new Point2d(origin.X + lx, origin.Y + ly), 0, 0, 0);
                }
            }

            if (pl.NumberOfVertices >= 2)
            {
                pl.Closed = JsonAccessor.Bool(spec, "closed", false);
                ids.Add(btr.AppendEntity(pl));
                tr.AddNewlyCreatedDBObject(pl, true);
            }
            else
            {
                pl.Dispose();
            }

            return ids;
        }

        /// <summary>
        /// 生成精确标准渐开线直齿圆柱齿轮闭合齿廓多段线。
        /// </summary>
        public static Polyline CreateInvoluteGearPolyline(double cx, double cy, double m, int z, double alphaDeg, string layer)
        {
            double alpha = alphaDeg * Math.PI / 180.0;
            double rPitch = 0.5 * m * z;
            double rBase = rPitch * Math.Cos(alpha);
            double rAdd = rPitch + 1.0 * m;
            double rDed = Math.Max(1.0, rPitch - 1.25 * m);

            double invAlpha = Math.Tan(alpha) - alpha;
            // 分度圆处半齿厚角
            double halfToothAnglePitch = (Math.PI / (2.0 * z)) + invAlpha;
            double maxRoll = rAdd > rBase ? Math.Sqrt((rAdd * rAdd) / (rBase * rBase) - 1.0) : 0.3;

            int sideSteps = 7;
            List<Point2d> pts = new List<Point2d>(z * (sideSteps * 2 + 4));

            for (int tooth = 0; tooth < z; tooth++)
            {
                double centerAng = tooth * (2.0 * Math.PI / z);

                // 右侧与左侧齿根起始点
                double rootRightAng = centerAng - halfToothAnglePitch;
                if (rDed < rBase)
                {
                    pts.Add(Polar2d(cx, cy, rDed, rootRightAng));
                }

                // 下侧渐开线（从基圆滚向齿顶圆）
                for (int s = 0; s <= sideSteps; s++)
                {
                    double t = maxRoll * s / sideSteps;
                    double r = rBase * Math.Sqrt(1.0 + t * t);
                    if (r < rDed) continue;
                    double invPhi = t - Math.Atan(t);
                    double ang = centerAng - (halfToothAnglePitch - invPhi);
                    pts.Add(Polar2d(cx, cy, r, ang));
                }

                // 齿顶圆中点过渡
                double tipHalfAng = Math.Max(0.002, halfToothAnglePitch - (maxRoll - Math.Atan(maxRoll)));
                pts.Add(Polar2d(cx, cy, rAdd, centerAng));

                // 上侧对称渐开线（从齿顶滚回基圆）
                for (int s = sideSteps; s >= 0; s--)
                {
                    double t = maxRoll * s / sideSteps;
                    double r = rBase * Math.Sqrt(1.0 + t * t);
                    if (r < rDed) continue;
                    double invPhi = t - Math.Atan(t);
                    double ang = centerAng + (halfToothAnglePitch - invPhi);
                    pts.Add(Polar2d(cx, cy, r, ang));
                }

                double rootLeftAng = centerAng + halfToothAnglePitch;
                if (rDed < rBase)
                {
                    pts.Add(Polar2d(cx, cy, rDed, rootLeftAng));
                }

                // 齿槽底圆弧中点
                double nextCenterAng = (tooth + 1) * (2.0 * Math.PI / z);
                double nextRootRightAng = nextCenterAng - halfToothAnglePitch;
                double gapMidAng = 0.5 * (rootLeftAng + nextRootRightAng);
                pts.Add(Polar2d(cx, cy, rDed, gapMidAng));
            }

            Polyline pl = new Polyline(pts.Count);
            pl.Layer = layer;
            for (int i = 0; i < pts.Count; i++)
                pl.AddVertexAt(i, pts[i], 0, 0, 0);
            pl.Closed = true;
            return pl;
        }

        private static List<ObjectId> GenerateGyroidContours(
            BlockTableRecord btr,
            Transaction tr,
            double ox,
            double oy,
            double size,
            double periods,
            double zNorm,
            double iso,
            int n,
            string layer)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double k = 2.0 * Math.PI * periods / size;
            double zVal = zNorm * 2.0 * Math.PI;
            double step = size / n;

            double[,] field = new double[n + 1, n + 1];
            for (int i = 0; i <= n; i++)
            {
                double x = i * step;
                for (int j = 0; j <= n; j++)
                {
                    double y = j * step;
                    // Gyroid 隐式方程: sin(kx)cos(ky) + sin(ky)cos(kz) + sin(kz)cos(kx) - iso = 0
                    field[i, j] = Math.Sin(k * x) * Math.Cos(k * y)
                                + Math.Sin(k * y) * Math.Cos(zVal)
                                + Math.Sin(zVal) * Math.Cos(k * x) - iso;
                }
            }

            // Marching Squares 等值线段提取
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    double v00 = field[i, j];
                    double v10 = field[i + 1, j];
                    double v11 = field[i + 1, j + 1];
                    double v01 = field[i, j + 1];

                    double x0 = ox + i * step, x1 = ox + (i + 1) * step;
                    double y0 = oy + j * step, y1 = oy + (j + 1) * step;

                    List<Point2d> edgePts = new List<Point2d>(4);
                    if ((v00 >= 0) != (v10 >= 0))
                        edgePts.Add(new Point2d(LerpZero(x0, x1, v00, v10), y0));
                    if ((v10 >= 0) != (v11 >= 0))
                        edgePts.Add(new Point2d(x1, LerpZero(y0, y1, v10, v11)));
                    if ((v11 >= 0) != (v01 >= 0))
                        edgePts.Add(new Point2d(LerpZero(x1, x0, v11, v01), y1));
                    if ((v01 >= 0) != (v00 >= 0))
                        edgePts.Add(new Point2d(x0, LerpZero(y1, y0, v01, v00)));

                    if (edgePts.Count == 2)
                    {
                        Line seg = new Line(new Point3d(edgePts[0].X, edgePts[0].Y, 0), new Point3d(edgePts[1].X, edgePts[1].Y, 0));
                        seg.Layer = layer;
                        ids.Add(btr.AppendEntity(seg));
                        tr.AddNewlyCreatedDBObject(seg, true);
                    }
                }
            }

            // 外包边界框
            ids.Add(GbStandardManager.AppendRect(btr, tr, ox, oy, ox + size, oy + size, "细实线", 0));
            return ids;
        }

        private static double LerpZero(double a, double b, double va, double vb)
        {
            double denom = va - vb;
            if (Math.Abs(denom) < 1e-9) return 0.5 * (a + b);
            return a + (va / denom) * (b - a);
        }

        private static Point2d Polar2d(double cx, double cy, double r, double ang)
        {
            return new Point2d(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang));
        }
    }
}
