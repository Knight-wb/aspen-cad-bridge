using System;
using System.Collections.Generic;
using System.Globalization;
using CadPilot.Core.Models;

namespace CadPilot.Standalone.Canvas
{
    public class LayerSpec
    {
        public string Name;
        public int ColorIndex;
        public string Linetype;
        public int LineweightMm100; // e.g., 50 = 0.50mm
    }

    public abstract class CadEntity
    {
        public string Handle = "";
        public string Layer = "粗实线";
        public int ColorIndex = 0; // 0 = ByLayer
        public bool IsProtectedTableItem = false;

        public abstract string EntityType { get; }
        public abstract Box2 GetBounds();
        public abstract void Translate(double dx, double dy);
        public abstract void Rotate(Pt2 center, double rad);
        public abstract void Scale(Pt2 center, double factor);
        public abstract CadEntity Clone();

        protected static Pt2 RotPt(Pt2 p, Pt2 c, double rad)
        {
            double dx = p.X - c.X, dy = p.Y - c.Y;
            double cs = Math.Cos(rad), sn = Math.Sin(rad);
            return new Pt2(c.X + dx * cs - dy * sn, c.Y + dx * sn + dy * cs);
        }

        protected static Pt2 ScalePt(Pt2 p, Pt2 c, double f)
        {
            return new Pt2(c.X + (p.X - c.X) * f, c.Y + (p.Y - c.Y) * f);
        }
    }

    public class CadLine : CadEntity
    {
        public Pt2 Start;
        public Pt2 End;

        public override string EntityType { get { return "Line"; } }

        public override Box2 GetBounds()
        {
            return new Box2(Start.X, Start.Y, End.X, End.Y);
        }

        public override void Translate(double dx, double dy)
        {
            Start = Start.Offset(dx, dy);
            End = End.Offset(dx, dy);
        }

        public override void Rotate(Pt2 c, double rad)
        {
            Start = RotPt(Start, c, rad);
            End = RotPt(End, c, rad);
        }

        public override void Scale(Pt2 c, double f)
        {
            Start = ScalePt(Start, c, f);
            End = ScalePt(End, c, f);
        }

        public override CadEntity Clone()
        {
            return new CadLine { Layer = Layer, ColorIndex = ColorIndex, Start = Start, End = End, IsProtectedTableItem = IsProtectedTableItem };
        }
    }

    public class CadPolyline : CadEntity
    {
        public List<Pt2> Vertices = new List<Pt2>();
        public bool Closed;
        public double ConstantWidth;

        public override string EntityType { get { return "Polyline"; } }

        public override Box2 GetBounds()
        {
            if (Vertices.Count == 0) return new Box2(0, 0, 0, 0);
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i < Vertices.Count; i++)
            {
                Pt2 p = Vertices[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return new Box2(minX, minY, maxX, maxY);
        }

        public override void Translate(double dx, double dy)
        {
            for (int i = 0; i < Vertices.Count; i++)
                Vertices[i] = Vertices[i].Offset(dx, dy);
        }

        public override void Rotate(Pt2 c, double rad)
        {
            for (int i = 0; i < Vertices.Count; i++)
                Vertices[i] = RotPt(Vertices[i], c, rad);
        }

        public override void Scale(Pt2 c, double f)
        {
            for (int i = 0; i < Vertices.Count; i++)
                Vertices[i] = ScalePt(Vertices[i], c, f);
            ConstantWidth *= f;
        }

        public override CadEntity Clone()
        {
            CadPolyline cp = new CadPolyline { Layer = Layer, ColorIndex = ColorIndex, Closed = Closed, ConstantWidth = ConstantWidth, IsProtectedTableItem = IsProtectedTableItem };
            cp.Vertices.AddRange(Vertices);
            return cp;
        }
    }

    public class CadCircle : CadEntity
    {
        public Pt2 Center;
        public double Radius;

        public override string EntityType { get { return "Circle"; } }

        public override Box2 GetBounds()
        {
            return new Box2(Center.X - Radius, Center.Y - Radius, Center.X + Radius, Center.Y + Radius);
        }

        public override void Translate(double dx, double dy)
        {
            Center = Center.Offset(dx, dy);
        }

        public override void Rotate(Pt2 c, double rad)
        {
            Center = RotPt(Center, c, rad);
        }

        public override void Scale(Pt2 c, double f)
        {
            Center = ScalePt(Center, c, f);
            Radius *= Math.Abs(f);
        }

        public override CadEntity Clone()
        {
            return new CadCircle { Layer = Layer, ColorIndex = ColorIndex, Center = Center, Radius = Radius };
        }
    }

    public class CadArc : CadEntity
    {
        public Pt2 Center;
        public double Radius;
        public double StartRad; // CCW radians
        public double EndRad;

        public override string EntityType { get { return "Arc"; } }

        public override Box2 GetBounds()
        {
            int n = 24;
            double sweep = EndRad - StartRad;
            while (sweep <= 0) sweep += 2.0 * Math.PI;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i <= n; i++)
            {
                double a = StartRad + sweep * i / n;
                double x = Center.X + Radius * Math.Cos(a);
                double y = Center.Y + Radius * Math.Sin(a);
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
            return new Box2(minX, minY, maxX, maxY);
        }

        public override void Translate(double dx, double dy)
        {
            Center = Center.Offset(dx, dy);
        }

        public override void Rotate(Pt2 c, double rad)
        {
            Center = RotPt(Center, c, rad);
            StartRad += rad;
            EndRad += rad;
        }

        public override void Scale(Pt2 c, double f)
        {
            Center = ScalePt(Center, c, f);
            Radius *= Math.Abs(f);
        }

        public override CadEntity Clone()
        {
            return new CadArc { Layer = Layer, ColorIndex = ColorIndex, Center = Center, Radius = Radius, StartRad = StartRad, EndRad = EndRad };
        }
    }

    public class CadSolidArrow : CadEntity
    {
        public Pt2 Tip;
        public Pt2 BaseCenter;
        public double HalfWidth;

        public override string EntityType { get { return "SolidArrow"; } }

        public override Box2 GetBounds()
        {
            return new Box2(
                Math.Min(Tip.X, BaseCenter.X) - HalfWidth,
                Math.Min(Tip.Y, BaseCenter.Y) - HalfWidth,
                Math.Max(Tip.X, BaseCenter.X) + HalfWidth,
                Math.Max(Tip.Y, BaseCenter.Y) + HalfWidth);
        }

        public override void Translate(double dx, double dy)
        {
            Tip = Tip.Offset(dx, dy);
            BaseCenter = BaseCenter.Offset(dx, dy);
        }

        public override void Rotate(Pt2 c, double rad)
        {
            Tip = RotPt(Tip, c, rad);
            BaseCenter = RotPt(BaseCenter, c, rad);
        }

        public override void Scale(Pt2 c, double f)
        {
            Tip = ScalePt(Tip, c, f);
            BaseCenter = ScalePt(BaseCenter, c, f);
            HalfWidth *= Math.Abs(f);
        }

        public override CadEntity Clone()
        {
            return new CadSolidArrow { Layer = Layer, ColorIndex = ColorIndex, Tip = Tip, BaseCenter = BaseCenter, HalfWidth = HalfWidth };
        }
    }

    public class CadText : CadEntity
    {
        public Pt2 Position;
        public string Content = "";
        public double Height = 3.5;
        public double RotationRad = 0.0;
        public string Align = "center"; // left | center | right
        public double WidthFactor = 0.72;

        public override string EntityType { get { return "DBText"; } }

        public override Box2 GetBounds()
        {
            int charUnits = 0;
            if (!string.IsNullOrEmpty(Content))
            {
                for (int i = 0; i < Content.Length; i++)
                    charUnits += Content[i] > 127 ? 2 : 1;
            }
            double w = Math.Max(Height * 0.8, charUnits * Height * 0.44);
            double h = Math.Max(1.2, Height * 1.05);

            if (Math.Abs(Math.Sin(RotationRad)) > 0.7)
            {
                double tmp = w; w = h; h = tmp;
            }

            if (Align == "center")
                return new Box2(Position.X - w * 0.5, Position.Y - h * 0.5, Position.X + w * 0.5, Position.Y + h * 0.5);
            if (Align == "right")
                return new Box2(Position.X - w, Position.Y - h * 0.2, Position.X, Position.Y + h * 0.8);
            return new Box2(Position.X, Position.Y - h * 0.15, Position.X + w, Position.Y + h * 0.85);
        }

        public override void Translate(double dx, double dy)
        {
            Position = Position.Offset(dx, dy);
        }

        public override void Rotate(Pt2 c, double rad)
        {
            Position = RotPt(Position, c, rad);
            RotationRad += rad;
        }

        public override void Scale(Pt2 c, double f)
        {
            Position = ScalePt(Position, c, f);
            Height *= Math.Abs(f);
        }

        public override CadEntity Clone()
        {
            return new CadText
            {
                Layer = Layer,
                ColorIndex = ColorIndex,
                Position = Position,
                Content = Content,
                Height = Height,
                RotationRad = RotationRad,
                Align = Align,
                WidthFactor = WidthFactor,
                IsProtectedTableItem = IsProtectedTableItem
            };
        }
    }

    public class CadBlockInsert : CadEntity
    {
        public string BlockName = "";
        public Pt2 Position;
        public double ScaleFactor = 1.0;
        public double RotationRad = 0.0;

        public override string EntityType { get { return "BlockReference"; } }

        public override Box2 GetBounds()
        {
            return new Box2(Position.X - 5, Position.Y - 5, Position.X + 5, Position.Y + 5);
        }

        public override void Translate(double dx, double dy) { Position = Position.Offset(dx, dy); }
        public override void Rotate(Pt2 c, double rad) { Position = RotPt(Position, c, rad); RotationRad += rad; }
        public override void Scale(Pt2 c, double f) { Position = ScalePt(Position, c, f); ScaleFactor *= Math.Abs(f); }
        public override CadEntity Clone()
        {
            return new CadBlockInsert { Layer = Layer, BlockName = BlockName, Position = Position, ScaleFactor = ScaleFactor, RotationRad = RotationRad };
        }
    }

    public class CadBlockDef
    {
        public string Name = "";
        public List<CadEntity> Entities = new List<CadEntity>();
    }

    /// <summary>
    /// 内存矢量图面数据库：维护国标图层表、块定义字典、有序图元集合及十六进制句柄分配。
    /// </summary>
    public class CadCanvas
    {
        public List<CadEntity> Entities = new List<CadEntity>();
        public Dictionary<string, LayerSpec> Layers = new Dictionary<string, LayerSpec>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CadBlockDef> Blocks = new Dictionary<string, CadBlockDef>(StringComparer.OrdinalIgnoreCase);
        public double LtScale = 1.0;
        public string DomainStyle = "mechanical";
        public Box2? InnerFrameBounds = null;
        public List<Box2> ProtectedZones = new List<Box2>();
        public List<Box2> Obstacles = new List<Box2>();
        private long _nextHandle = 0x200;

        private static readonly Dictionary<string, string> LayerAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "contour", "粗实线" }, { "visible", "粗实线" }, { "thick", "粗实线" }, { "01-轮廓线", "粗实线" },
            { "thin", "细实线" }, { "fine", "细实线" },
            { "hidden", "虚线" }, { "dashed", "虚线" },
            { "center", "细点画线" }, { "centerline", "细点画线" }, { "中心线", "细点画线" },
            { "phantom", "双点画线" },
            { "dim", "尺寸标注" }, { "dimension", "尺寸标注" },
            { "hatch", "剖面线" }, { "section", "剖面线" },
            { "text", "文字说明" }, { "note", "文字说明" },
            { "frame", "图框标题栏" }, { "border", "图框标题栏" }, { "title", "图框标题栏" },
            { "process_main", "工艺主物料线" }, { "pipe_main", "工艺主物料线" },
            { "process_aux", "辅物料管线" }, { "pipe_aux", "辅物料管线" },
            { "instrument", "仪表控制线" }, { "signal", "仪表控制线" },
            { "wall", "墙体线" },
            { "opening", "门窗构件" }, { "door_window", "门窗构件" },
            { "axis", "定位轴线" }, { "grid", "定位轴线" }
        };

        public CadCanvas()
        {
            InitStandardLayers();
        }

        public void InitStandardLayers()
        {
            RegisterLayer("粗实线", 7, "CONTINUOUS", 50);
            RegisterLayer("细实线", 7, "CONTINUOUS", 25);
            RegisterLayer("虚线", 2, "DASHED", 25);
            RegisterLayer("细点画线", 1, "CENTER", 18);
            RegisterLayer("双点画线", 6, "PHANTOM", 18);
            RegisterLayer("尺寸标注", 3, "CONTINUOUS", 25);
            RegisterLayer("剖面线", 8, "CONTINUOUS", 18);
            RegisterLayer("文字说明", 7, "CONTINUOUS", 25);
            RegisterLayer("图框标题栏", 7, "CONTINUOUS", 50);
            RegisterLayer("工艺主物料线", 5, "CONTINUOUS", 70);
            RegisterLayer("辅物料管线", 4, "CONTINUOUS", 40);
            RegisterLayer("仪表控制线", 2, "DASHED", 18);
            RegisterLayer("墙体线", 7, "CONTINUOUS", 50);
            RegisterLayer("门窗构件", 4, "CONTINUOUS", 25);
            RegisterLayer("定位轴线", 1, "CENTER", 18);
        }

        public void ApplyDomainLineweights(string domainStyle)
        {
            DomainStyle = string.IsNullOrEmpty(domainStyle) ? "mechanical" : domainStyle.ToLowerInvariant();
            bool thickEquipMode = (DomainStyle == "chem_layout" || DomainStyle == "chem_master_plan");
            if (Layers.ContainsKey("粗实线"))
                Layers["粗实线"].LineweightMm100 = thickEquipMode ? 70 : 50;
            if (Layers.ContainsKey("细实线"))
                Layers["细实线"].LineweightMm100 = 25;
            if (Layers.ContainsKey("工艺主物料线"))
                Layers["工艺主物料线"].LineweightMm100 = 70;
            if (Layers.ContainsKey("辅物料管线"))
                Layers["辅物料管线"].LineweightMm100 = 40;
        }

        public string ResolveLayer(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "粗实线";
            string mapped;
            if (LayerAliases.TryGetValue(raw.Trim(), out mapped))
                return mapped;
            string clean = raw.Trim();
            if (!Layers.ContainsKey(clean))
                RegisterLayer(clean, 7, "CONTINUOUS", 25);
            return clean;
        }

        public void RegisterLayer(string name, int colorIdx, string ltype, int lwMm100)
        {
            Layers[name] = new LayerSpec { Name = name, ColorIndex = colorIdx, Linetype = ltype, LineweightMm100 = lwMm100 };
        }

        public string AllocateHandle()
        {
            string h = _nextHandle.ToString("X", CultureInfo.InvariantCulture);
            _nextHandle++;
            return h;
        }

        public T Add<T>(T ent) where T : CadEntity
        {
            ent.Layer = ResolveLayer(ent.Layer);
            if (string.IsNullOrEmpty(ent.Handle))
                ent.Handle = AllocateHandle();
            else
            {
                long val;
                if (long.TryParse(ent.Handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val) && val >= _nextHandle)
                    _nextHandle = val + 1;
            }
            Entities.Add(ent);
            return ent;
        }

        public CadLine AddLine(double x1, double y1, double x2, double y2, string layer, bool tableItem = false)
        {
            return Add(new CadLine { Start = new Pt2(x1, y1), End = new Pt2(x2, y2), Layer = layer, IsProtectedTableItem = tableItem });
        }

        public CadPolyline AddRect(double minX, double minY, double maxX, double maxY, string layer, double width = 0.0, bool tableItem = false)
        {
            CadPolyline pl = new CadPolyline { Closed = true, ConstantWidth = width, Layer = layer, IsProtectedTableItem = tableItem };
            pl.Vertices.Add(new Pt2(minX, minY));
            pl.Vertices.Add(new Pt2(maxX, minY));
            pl.Vertices.Add(new Pt2(maxX, maxY));
            pl.Vertices.Add(new Pt2(minX, maxY));
            return Add(pl);
        }

        public CadCircle AddCircle(double cx, double cy, double r, string layer)
        {
            return Add(new CadCircle { Center = new Pt2(cx, cy), Radius = Math.Max(0.05, r), Layer = layer });
        }

        public CadArc AddArc(double cx, double cy, double r, double startRad, double endRad, string layer)
        {
            return Add(new CadArc { Center = new Pt2(cx, cy), Radius = Math.Max(0.05, r), StartRad = startRad, EndRad = endRad, Layer = layer });
        }

        public CadText AddText(string text, double x, double y, double height, string layer, string align = "center", double rotRad = 0.0, bool tableItem = false)
        {
            return Add(new CadText
            {
                Content = text ?? "",
                Position = new Pt2(x, y),
                Height = Math.Max(1.2, height),
                Layer = layer,
                Align = align,
                RotationRad = rotRad,
                IsProtectedTableItem = tableItem
            });
        }

        public CadSolidArrow AddArrow(Pt2 fromPt, Pt2 tipPt, double len, string layer)
        {
            double dx = tipPt.X - fromPt.X, dy = tipPt.Y - fromPt.Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1e-6) { dx = 1; dy = 0; d = 1; }
            Pt2 basePt = new Pt2(tipPt.X - (dx / d) * len, tipPt.Y - (dy / d) * len);
            return Add(new CadSolidArrow { Tip = tipPt, BaseCenter = basePt, HalfWidth = len * 0.18, Layer = layer });
        }

        public Box2 ComputeExtents()
        {
            if (Entities.Count == 0) return new Box2(0, 0, 420, 297);
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i < Entities.Count; i++)
            {
                Box2 b = Entities[i].GetBounds();
                if (b.MinX < minX) minX = b.MinX;
                if (b.MinY < minY) minY = b.MinY;
                if (b.MaxX > maxX) maxX = b.MaxX;
                if (b.MaxY > maxY) maxY = b.MaxY;
            }
            if (maxX <= minX || maxY <= minY) return new Box2(0, 0, 420, 297);
            return new Box2(minX, minY, maxX, maxY);
        }
    }
}
