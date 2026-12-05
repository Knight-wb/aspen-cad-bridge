using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.Engine
{
    /// <summary>
    /// ObjectARX 数据库图元接收器适配器。
    /// </summary>
    public class AcDbPrimitiveSink : ICadPrimitiveSink
    {
        private readonly Database _db;
        private readonly Transaction _tr;
        private readonly BlockTableRecord _btr;
        private readonly ObjectId _textStyleId;
        private readonly double _scale;
        private readonly string _domainStyle;
        private readonly List<ObjectId> _createdIds;
        private readonly Dictionary<string, Pt2> _anchors;
        private readonly List<Box2> _obstacles;
        private readonly List<Box2> _protectedZones;

        public double Scale { get { return _scale; } }
        public string DomainStyle { get { return _domainStyle; } }

        public AcDbPrimitiveSink(
            Database db,
            Transaction tr,
            BlockTableRecord btr,
            double scale,
            string domainStyle,
            List<ObjectId> createdIds,
            Dictionary<string, Pt2> anchors,
            List<Box2> obstacles,
            List<Box2> protectedZones)
        {
            _db = db;
            _tr = tr;
            _btr = btr;
            _textStyleId = GbStandardManager.EnsureTextStyle(db, tr);
            _scale = Math.Max(0.01, scale);
            _domainStyle = domainStyle ?? "mechanical";
            _createdIds = createdIds ?? new List<ObjectId>();
            _anchors = anchors ?? new Dictionary<string, Pt2>(StringComparer.OrdinalIgnoreCase);
            _obstacles = obstacles ?? new List<Box2>();
            _protectedZones = protectedZones ?? new List<Box2>();
        }

        private string EnsureLayer(string layer)
        {
            string resolved = GbStandardManager.ResolveLayerName(layer);
            GbStandardManager.EnsureLayer(_db, _tr, resolved);
            return resolved;
        }

        private static void ApplyColor(Entity ent, short colorIndex)
        {
            if (colorIndex > 0 && colorIndex <= 255)
                ent.Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex);
        }

        public void AddLine(double x1, double y1, double x2, double y2, string layer, short colorIndex)
        {
            Line ln = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            ln.Layer = EnsureLayer(layer);
            ApplyColor(ln, colorIndex);
            _createdIds.Add(_btr.AppendEntity(ln));
            _tr.AddNewlyCreatedDBObject(ln, true);
        }

        public void AddPolyline(IList<Pt2> pts, bool closed, string layer, double globalWidth, short colorIndex)
        {
            if (pts == null || pts.Count < 2) return;
            Polyline pl = new Polyline(pts.Count);
            pl.Layer = EnsureLayer(layer);
            ApplyColor(pl, colorIndex);
            for (int i = 0; i < pts.Count; i++)
                pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, globalWidth, globalWidth);
            pl.Closed = closed;
            _createdIds.Add(_btr.AppendEntity(pl));
            _tr.AddNewlyCreatedDBObject(pl, true);
        }

        public void AddRect(double minX, double minY, double maxX, double maxY, string layer, double globalWidth, short colorIndex)
        {
            Polyline pl = new Polyline(4);
            pl.Layer = EnsureLayer(layer);
            ApplyColor(pl, colorIndex);
            pl.AddVertexAt(0, new Point2d(minX, minY), 0, globalWidth, globalWidth);
            pl.AddVertexAt(1, new Point2d(maxX, minY), 0, globalWidth, globalWidth);
            pl.AddVertexAt(2, new Point2d(maxX, maxY), 0, globalWidth, globalWidth);
            pl.AddVertexAt(3, new Point2d(minX, maxY), 0, globalWidth, globalWidth);
            pl.Closed = true;
            _createdIds.Add(_btr.AppendEntity(pl));
            _tr.AddNewlyCreatedDBObject(pl, true);
        }

        public void AddCircle(double cx, double cy, double radius, string layer, short colorIndex)
        {
            Circle c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, Math.Max(0.05, radius));
            c.Layer = EnsureLayer(layer);
            ApplyColor(c, colorIndex);
            _createdIds.Add(_btr.AppendEntity(c));
            _tr.AddNewlyCreatedDBObject(c, true);
        }

        public void AddArc(double cx, double cy, double radius, double startDeg, double endDeg, string layer, short colorIndex)
        {
            double sRad = startDeg * Math.PI / 180.0;
            double eRad = endDeg * Math.PI / 180.0;
            Arc a = new Arc(new Point3d(cx, cy, 0), Math.Max(0.05, radius), sRad, eRad);
            a.Layer = EnsureLayer(layer);
            ApplyColor(a, colorIndex);
            _createdIds.Add(_btr.AppendEntity(a));
            _tr.AddNewlyCreatedDBObject(a, true);
        }

        public void AddEllipse(double cx, double cy, double rx, double ry, double rotDeg, string layer, short colorIndex)
        {
            double a = Math.Max(0.1, rx);
            double b = Math.Max(0.05, ry);
            double r = rotDeg * Math.PI / 180.0;
            if (b > a)
            {
                double tmp = a; a = b; b = tmp;
                r += Math.PI * 0.5;
            }
            Vector3d major = new Vector3d(a * Math.Cos(r), a * Math.Sin(r), 0);
            Ellipse el = new Ellipse(new Point3d(cx, cy, 0), Vector3d.ZAxis, major, Math.Max(0.02, b / a), 0.0, 2.0 * Math.PI);
            el.Layer = EnsureLayer(layer);
            ApplyColor(el, colorIndex);
            _createdIds.Add(_btr.AppendEntity(el));
            _tr.AddNewlyCreatedDBObject(el, true);
        }

        public void AddSolidTriangle(Pt2 tip, Pt2 b1, Pt2 b2, string layer, short colorIndex)
        {
            Solid s = new Solid(
                new Point3d(tip.X, tip.Y, 0),
                new Point3d(b1.X, b1.Y, 0),
                new Point3d(b2.X, b2.Y, 0),
                new Point3d(b2.X, b2.Y, 0));
            s.Layer = EnsureLayer(layer);
            ApplyColor(s, colorIndex);
            _createdIds.Add(_btr.AppendEntity(s));
            _tr.AddNewlyCreatedDBObject(s, true);
        }

        public void AddText(string text, double x, double y, double height, string align, string layer, double rotDeg, short colorIndex, bool protectedTableText)
        {
            if (string.IsNullOrEmpty(text)) return;
            DBText txt = new DBText();
            txt.TextStyleId = _textStyleId;
            txt.Layer = EnsureLayer(string.IsNullOrEmpty(layer) ? "文字说明" : layer);
            ApplyColor(txt, colorIndex);
            txt.Height = Math.Max(1.0, height);
            txt.WidthFactor = 0.72;
            txt.Rotation = rotDeg * Math.PI / 180.0;
            txt.TextString = text;

            Point3d pt = new Point3d(x, y, 0);
            txt.Position = pt;
            string al = (align ?? "center").ToLowerInvariant();
            if (al == "center" || al == "middle")
            {
                txt.HorizontalMode = TextHorizontalMode.TextCenter;
                txt.VerticalMode = TextVerticalMode.TextVerticalMid;
                txt.AlignmentPoint = pt;
                txt.AdjustAlignment(_db);
            }
            else if (al == "right")
            {
                txt.HorizontalMode = TextHorizontalMode.TextRight;
                txt.VerticalMode = TextVerticalMode.TextVerticalMid;
                txt.AlignmentPoint = pt;
                txt.AdjustAlignment(_db);
            }
            else if (al == "left_mid")
            {
                txt.HorizontalMode = TextHorizontalMode.TextLeft;
                txt.VerticalMode = TextVerticalMode.TextVerticalMid;
                txt.AlignmentPoint = pt;
                txt.AdjustAlignment(_db);
            }
            _createdIds.Add(_btr.AppendEntity(txt));
            _tr.AddNewlyCreatedDBObject(txt, true);
        }

        public void AddLinearDim(Pt2 p1, Pt2 p2, double offset, string direction, string overrideText)
        {
            string dir = (direction ?? "auto").ToLowerInvariant();
            bool isHoriz = dir == "horizontal" || (dir == "auto" && Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y));
            double rot = isHoriz ? 0.0 : Math.PI * 0.5;
            Point3d dimLinePt = isHoriz
                ? new Point3d((p1.X + p2.X) * 0.5, (offset >= 0 ? Math.Max(p1.Y, p2.Y) : Math.Min(p1.Y, p2.Y)) + offset, 0)
                : new Point3d((offset >= 0 ? Math.Max(p1.X, p2.X) : Math.Min(p1.X, p2.X)) + offset, (p1.Y + p2.Y) * 0.5, 0);
            string label = !string.IsNullOrEmpty(overrideText) ? overrideText.Replace("%%c", "Φ") : "<>";
            RotatedDimension rd = new RotatedDimension(
                rot,
                new Point3d(p1.X, p1.Y, 0),
                new Point3d(p2.X, p2.Y, 0),
                dimLinePt,
                label,
                _db.Dimstyle);
            rd.Layer = EnsureLayer("尺寸标注");
            _createdIds.Add(_btr.AppendEntity(rd));
            _tr.AddNewlyCreatedDBObject(rd, true);
        }

        public void RegisterProtectedZone(Box2 zone)
        {
            _protectedZones.Add(zone);
        }

        public void RegisterAnchor(string key, Pt2 pt)
        {
            if (!string.IsNullOrEmpty(key))
                _anchors[key] = pt;
        }

        public void RegisterObstacle(Box2 box)
        {
            _obstacles.Add(box);
        }
    }
}
