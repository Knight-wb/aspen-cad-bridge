using System;
using System.Collections.Generic;
using CadPilot.Core.Models;

namespace CadPilot.Standalone.Canvas
{
    /// <summary>
    /// 独立矢量画布图元接收器适配器。
    /// </summary>
    public class CanvasPrimitiveSink : ICadPrimitiveSink
    {
        private readonly CadCanvas _cv;
        private readonly double _scale;
        private readonly string _domainStyle;
        private readonly Dictionary<string, Pt2> _anchors;
        private readonly List<Box2> _obstacles;

        public double Scale { get { return _scale; } }
        public string DomainStyle { get { return _domainStyle; } }

        public CanvasPrimitiveSink(
            CadCanvas cv,
            double scale,
            string domainStyle,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles)
        {
            _cv = cv;
            _scale = Math.Max(0.01, scale);
            _domainStyle = domainStyle ?? "mechanical";
            _anchors = anchors ?? new Dictionary<string, Pt2>(StringComparer.OrdinalIgnoreCase);
            _obstacles = obstacles ?? new List<Box2>();
        }

        private static bool IsFrameLayer(string layer)
        {
            return layer == "图框标题栏" || layer == "尺寸标注";
        }

        public void AddLine(double x1, double y1, double x2, double y2, string layer, short colorIndex)
        {
            CadLine ln = new CadLine
            {
                Start = new Pt2(x1, y1),
                End = new Pt2(x2, y2),
                Layer = layer,
                ColorIndex = colorIndex,
                IsProtectedTableItem = IsFrameLayer(layer)
            };
            _cv.Add(ln);
        }

        public void AddPolyline(IList<Pt2> pts, bool closed, string layer, double globalWidth, short colorIndex)
        {
            if (pts == null || pts.Count < 2) return;
            CadPolyline pl = new CadPolyline
            {
                Closed = closed,
                ConstantWidth = globalWidth,
                Layer = layer,
                ColorIndex = colorIndex,
                IsProtectedTableItem = IsFrameLayer(layer)
            };
            for (int i = 0; i < pts.Count; i++)
                pl.Vertices.Add(pts[i]);
            _cv.Add(pl);
        }

        public void AddRect(double minX, double minY, double maxX, double maxY, string layer, double globalWidth, short colorIndex)
        {
            CadPolyline pl = new CadPolyline
            {
                Closed = true,
                ConstantWidth = globalWidth,
                Layer = layer,
                ColorIndex = colorIndex,
                IsProtectedTableItem = IsFrameLayer(layer)
            };
            pl.Vertices.Add(new Pt2(minX, minY));
            pl.Vertices.Add(new Pt2(maxX, minY));
            pl.Vertices.Add(new Pt2(maxX, maxY));
            pl.Vertices.Add(new Pt2(minX, maxY));
            _cv.Add(pl);
        }

        public void AddCircle(double cx, double cy, double radius, string layer, short colorIndex)
        {
            _cv.Add(new CadCircle
            {
                Center = new Pt2(cx, cy),
                Radius = Math.Max(0.05, radius),
                Layer = layer,
                ColorIndex = colorIndex
            });
        }

        public void AddArc(double cx, double cy, double radius, double startDeg, double endDeg, string layer, short colorIndex)
        {
            _cv.Add(new CadArc
            {
                Center = new Pt2(cx, cy),
                Radius = Math.Max(0.05, radius),
                StartRad = startDeg * Math.PI / 180.0,
                EndRad = endDeg * Math.PI / 180.0,
                Layer = layer,
                ColorIndex = colorIndex
            });
        }

        public void AddEllipse(double cx, double cy, double rx, double ry, double rotDeg, string layer, short colorIndex)
        {
            double rad = rotDeg * Math.PI / 180.0;
            double cs = Math.Cos(rad);
            double sn = Math.Sin(rad);
            int n = 40;
            CadPolyline pl = new CadPolyline
            {
                Closed = true,
                Layer = layer,
                ColorIndex = colorIndex
            };
            for (int i = 0; i < n; i++)
            {
                double t = 2.0 * Math.PI * i / n;
                double lx = rx * Math.Cos(t);
                double ly = ry * Math.Sin(t);
                pl.Vertices.Add(new Pt2(cx + lx * cs - ly * sn, cy + lx * sn + ly * cs));
            }
            _cv.Add(pl);
        }

        public void AddSolidTriangle(Pt2 tip, Pt2 b1, Pt2 b2, string layer, short colorIndex)
        {
            Pt2 baseMid = new Pt2((b1.X + b2.X) * 0.5, (b1.Y + b2.Y) * 0.5);
            _cv.Add(new CadSolidArrow
            {
                Tip = tip,
                BaseCenter = baseMid,
                HalfWidth = b1.DistanceTo(b2) * 0.5,
                Layer = layer,
                ColorIndex = colorIndex
            });
        }

        public void AddText(string text, double x, double y, double height, string align, string layer, double rotDeg, short colorIndex, bool protectedTableText)
        {
            if (string.IsNullOrEmpty(text)) return;
            string al = (align ?? "center").ToLowerInvariant();
            string mappedAlign = (al == "center" || al == "middle") ? "center" : (al == "right" ? "right" : "left");
            _cv.Add(new CadText
            {
                Content = text,
                Position = new Pt2(x, y),
                Height = Math.Max(1.0, height),
                Layer = string.IsNullOrEmpty(layer) ? "文字说明" : layer,
                Align = mappedAlign,
                RotationRad = rotDeg * Math.PI / 180.0,
                ColorIndex = colorIndex,
                IsProtectedTableItem = protectedTableText
            });
        }

        public void AddLinearDim(Pt2 p1, Pt2 p2, double offset, string direction, string overrideText)
        {
            string dir = (direction ?? "auto").ToLowerInvariant();
            bool horiz = dir == "horizontal" || (dir == "auto" && Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y));
            double gap = 1.5 * _scale;
            double extOver = 2.0 * _scale;
            double arrowLen = 2.6 * _scale;

            if (horiz)
            {
                double yDim = (offset >= 0 ? Math.Max(p1.Y, p2.Y) : Math.Min(p1.Y, p2.Y)) + offset;
                double s1 = yDim >= p1.Y ? 1.0 : -1.0;
                double s2 = yDim >= p2.Y ? 1.0 : -1.0;
                _cv.AddLine(p1.X, p1.Y + s1 * gap, p1.X, yDim + s1 * extOver, "尺寸标注", true);
                _cv.AddLine(p2.X, p2.Y + s2 * gap, p2.X, yDim + s2 * extOver, "尺寸标注", true);
                _cv.AddLine(p1.X, yDim, p2.X, yDim, "尺寸标注", true);

                double span = Math.Abs(p2.X - p1.X);
                Pt2 left = p1.X <= p2.X ? new Pt2(p1.X, yDim) : new Pt2(p2.X, yDim);
                Pt2 right = p1.X <= p2.X ? new Pt2(p2.X, yDim) : new Pt2(p1.X, yDim);
                if (span >= arrowLen * 2.4)
                {
                    _cv.AddArrow(right, left, arrowLen, "尺寸标注");
                    _cv.AddArrow(left, right, arrowLen, "尺寸标注");
                }
                string label = !string.IsNullOrEmpty(overrideText) ? overrideText.Replace("%%c", "Φ") : Math.Round(span, 1).ToString("0.#");
                _cv.AddText(label, (left.X + right.X) * 0.5, yDim + 2.0 * _scale, 2.5 * _scale, "尺寸标注", "center", 0, true);
            }
            else
            {
                double xDim = (offset >= 0 ? Math.Max(p1.X, p2.X) : Math.Min(p1.X, p2.X)) + offset;
                double s1 = xDim >= p1.X ? 1.0 : -1.0;
                double s2 = xDim >= p2.X ? 1.0 : -1.0;
                _cv.AddLine(p1.X + s1 * gap, p1.Y, xDim + s1 * extOver, p1.Y, "尺寸标注", true);
                _cv.AddLine(p2.X + s2 * gap, p2.Y, xDim + s2 * extOver, p2.Y, "尺寸标注", true);
                _cv.AddLine(xDim, p1.Y, xDim, p2.Y, "尺寸标注", true);

                double span = Math.Abs(p2.Y - p1.Y);
                Pt2 bot = p1.Y <= p2.Y ? new Pt2(xDim, p1.Y) : new Pt2(xDim, p2.Y);
                Pt2 top = p1.Y <= p2.Y ? new Pt2(xDim, p2.Y) : new Pt2(xDim, p1.Y);
                if (span >= arrowLen * 2.4)
                {
                    _cv.AddArrow(top, bot, arrowLen, "尺寸标注");
                    _cv.AddArrow(bot, top, arrowLen, "尺寸标注");
                }
                string label = !string.IsNullOrEmpty(overrideText) ? overrideText.Replace("%%c", "Φ") : Math.Round(span, 1).ToString("0.#");
                _cv.AddText(label, xDim - 2.2 * _scale, (bot.Y + top.Y) * 0.5, 2.5 * _scale, "尺寸标注", "center", Math.PI * 0.5, true);
            }
        }

        public void RegisterProtectedZone(Box2 zone)
        {
            _cv.ProtectedZones.Add(zone);
        }

        public void RegisterAnchor(string key, Pt2 pt)
        {
            if (!string.IsNullOrEmpty(key))
                _anchors[key] = pt;
        }

        public void RegisterObstacle(Box2 box)
        {
            _obstacles.Add(box);
            _cv.Obstacles.Add(box);
        }
    }
}
