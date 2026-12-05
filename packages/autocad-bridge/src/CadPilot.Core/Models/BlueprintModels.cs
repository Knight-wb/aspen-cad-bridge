using System;
using System.Collections.Generic;

namespace CadPilot.Core.Models
{
    /// <summary>
    /// 轻量级二维几何点结构，用于跨模块参数传递与包围盒计算。
    /// </summary>
    public struct Pt2
    {
        public double X;
        public double Y;

        public Pt2(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double DistanceTo(Pt2 other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public Pt2 Offset(double dx, double dy)
        {
            return new Pt2(X + dx, Y + dy);
        }
    }

    /// <summary>
    /// 二维轴对齐包围盒，支撑空间碰撞检测、自动排版与图框越界判定。
    /// </summary>
    public struct Box2
    {
        public double MinX;
        public double MinY;
        public double MaxX;
        public double MaxY;

        public Box2(double minX, double minY, double maxX, double maxY)
        {
            MinX = Math.Min(minX, maxX);
            MinY = Math.Min(minY, maxY);
            MaxX = Math.Max(minX, maxX);
            MaxY = Math.Max(minY, maxY);
        }

        public double Width { get { return Math.Max(0.0, MaxX - MinX); } }
        public double Height { get { return Math.Max(0.0, MaxY - MinY); } }
        public Pt2 Center { get { return new Pt2((MinX + MaxX) * 0.5, (MinY + MaxY) * 0.5); } }

        public bool Intersects(Box2 other, double margin = 0.0)
        {
            return !(MaxX + margin < other.MinX ||
                     other.MaxX + margin < MinX ||
                     MaxY + margin < other.MinY ||
                     other.MaxY + margin < MinY);
        }

        public bool Contains(Box2 inner, double tolerance = 0.5)
        {
            return inner.MinX >= MinX - tolerance &&
                   inner.MinY >= MinY - tolerance &&
                   inner.MaxX <= MaxX + tolerance &&
                   inner.MaxY <= MaxY + tolerance;
        }

        public Box2 Expand(double delta)
        {
            return new Box2(MinX - delta, MinY - delta, MaxX + delta, MaxY + delta);
        }

        public static bool IsInProtectedZones(Box2 target, IList<Box2> zones, double tol)
        {
            if (zones == null || zones.Count == 0) return false;
            for (int i = 0; i < zones.Count; i++)
            {
                if (zones[i].Contains(target, tol))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 图幅与国标图框配置。
    /// </summary>
    public class SheetSetup
    {
        public string Format { get; set; }
        public string Orientation { get; set; }
        public double Scale { get; set; }
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public bool IncludeFrame { get; set; }
        public bool IncludeTitleBlock { get; set; }
        public bool ClearModelSpace { get; set; }
        public bool AutoAuditAndFix { get; set; }
        public string DomainStyle { get; set; } // mechanical | chemical | architectural | chem_pfd | chem_pid | chem_layout | chem_master_plan | chem_equipment
        public string FrameStyle { get; set; }  // standard | competition_grid
        public string DwgVersionCode { get; set; } // 2004 | 2007 | 2010 | 2013 | current
        public Pt2? NotesOrigin { get; set; }

        public SheetSetup()
        {
            Format = "A3";
            Orientation = "landscape";
            Scale = 1.0;
            OriginX = 0.0;
            OriginY = 0.0;
            IncludeFrame = true;
            IncludeTitleBlock = true;
            ClearModelSpace = false;
            AutoAuditAndFix = true;
            DomainStyle = "mechanical";
            FrameStyle = "standard";
            DwgVersionCode = "current";
        }

        public static SheetSetup FromJson(Dictionary<string, object> d)
        {
            SheetSetup s = new SheetSetup();
            if (d == null) return s;
            s.Format = JsonAccessor.Str(d, "format", "A3").ToUpperInvariant();
            s.Orientation = JsonAccessor.Str(d, "orientation", "landscape").ToLowerInvariant();
            s.Scale = Math.Max(0.01, JsonAccessor.Num(d, "scale", 1.0));
            s.OriginX = JsonAccessor.Num(d, "originX", 0.0);
            s.OriginY = JsonAccessor.Num(d, "originY", 0.0);
            s.IncludeFrame = JsonAccessor.Bool(d, "includeFrame", true);
            s.IncludeTitleBlock = JsonAccessor.Bool(d, "includeTitleBlock", true);
            s.ClearModelSpace = JsonAccessor.Bool(d, "clearModelSpace", false);
            s.AutoAuditAndFix = JsonAccessor.Bool(d, "autoAuditAndFix", true);
            s.DomainStyle = JsonAccessor.Str(d, "domainStyle", "mechanical").ToLowerInvariant();
            s.FrameStyle = JsonAccessor.Str(d, "frameStyle", "").ToLowerInvariant();
            bool isChemComp = s.DomainStyle.StartsWith("chem_") || s.DomainStyle == "competition";
            if (string.IsNullOrEmpty(s.FrameStyle))
                s.FrameStyle = isChemComp ? "competition_grid" : "standard";
            s.DwgVersionCode = JsonAccessor.Str(d, "dwgVersion", "").ToLowerInvariant();
            if (string.IsNullOrEmpty(s.DwgVersionCode))
                s.DwgVersionCode = isChemComp ? "2004" : "current";
            if (d.ContainsKey("notesOrigin"))
                s.NotesOrigin = JsonAccessor.Pt(d, "notesOrigin", 0, 0);
            return s;
        }

        public Box2 GetOuterBounds()
        {
            double w = 420.0;
            double h = 297.0;
            switch (Format)
            {
                case "A0": w = 1189.0; h = 841.0; break;
                case "A1": w = 841.0; h = 594.0; break;
                case "A2": w = 594.0; h = 420.0; break;
                case "A3": w = 420.0; h = 297.0; break;
                case "A4": w = 297.0; h = 210.0; break;
            }
            if (Orientation == "portrait" && w > h)
            {
                double tmp = w; w = h; h = tmp;
            }
            else if (Orientation == "landscape" && h > w)
            {
                double tmp = w; w = h; h = tmp;
            }
            return new Box2(OriginX, OriginY, OriginX + w * Scale, OriginY + h * Scale);
        }

        public Box2 GetInnerFrameBounds()
        {
            Box2 outer = GetOuterBounds();
            // GB/T 14689-2008 留装订边 a=25mm，其余边 c=10mm(A0-A2) / 5mm(A3-A4)
            double a = 25.0 * Scale;
            double c = (Format == "A0" || Format == "A1" || Format == "A2") ? 10.0 * Scale : 5.0 * Scale;
            return new Box2(outer.MinX + a, outer.MinY + c, outer.MaxX - c, outer.MaxY - c);
        }
    }

    public class TitleBlockInfo
    {
        public string DrawingTitle { get; set; }
        public string SubTitle { get; set; }
        public string DrawingNumber { get; set; }
        public string ProjectName { get; set; }
        public string Organization { get; set; }
        public string Material { get; set; }
        public string ScaleText { get; set; }
        public string Weight { get; set; }
        public string StageMark { get; set; }
        public string SheetInfo { get; set; }
        public string DrawnBy { get; set; }
        public string CheckedBy { get; set; }
        public string ProcessBy { get; set; }
        public string ApprovedBy { get; set; }
        public string DateText { get; set; }

        public TitleBlockInfo()
        {
            DrawingTitle = "工程制图";
            SubTitle = "";
            DrawingNumber = "JG-2026-01";
            ProjectName = "";
            Organization = "";
            Material = "";
            ScaleText = "1:1";
            Weight = "";
            StageMark = "S";
            SheetInfo = "共 1 张 第 1 张";
            DrawnBy = "";
            CheckedBy = "";
            ProcessBy = "";
            ApprovedBy = "";
            DateText = DateTime.Now.ToString("yyyy.MM");
        }

        public static TitleBlockInfo FromJson(Dictionary<string, object> d, double defaultScale)
        {
            TitleBlockInfo t = new TitleBlockInfo();
            t.ScaleText = defaultScale >= 1.0
                ? string.Format("1:{0:0.##}", defaultScale)
                : string.Format("{0:0.##}:1", 1.0 / defaultScale);
            if (d == null) return t;
            t.DrawingTitle = JsonAccessor.Str(d, "drawingTitle", t.DrawingTitle);
            t.SubTitle = JsonAccessor.Str(d, "subTitle", t.SubTitle);
            t.DrawingNumber = JsonAccessor.Str(d, "drawingNumber", t.DrawingNumber);
            t.ProjectName = JsonAccessor.Str(d, "projectName", t.ProjectName);
            t.Organization = JsonAccessor.Str(d, "organization", t.Organization);
            string teamName = JsonAccessor.Str(d, "teamName", "");
            if (!string.IsNullOrEmpty(teamName))
            {
                if (string.IsNullOrEmpty(t.Organization))
                    t.Organization = teamName;
                else if (t.Organization.IndexOf(teamName, StringComparison.OrdinalIgnoreCase) < 0)
                    t.Organization = t.Organization + " · " + teamName;
            }
            t.Material = JsonAccessor.Str(d, "material", t.Material);
            t.ScaleText = JsonAccessor.Str(d, "scaleText", t.ScaleText);
            t.Weight = JsonAccessor.Str(d, "weight", t.Weight);
            t.StageMark = JsonAccessor.Str(d, "stageMark", t.StageMark);
            t.SheetInfo = JsonAccessor.Str(d, "sheetInfo", t.SheetInfo);
            t.DrawnBy = JsonAccessor.Str(d, "drawnBy", t.DrawnBy);
            t.CheckedBy = JsonAccessor.Str(d, "checkedBy", t.CheckedBy);
            t.ProcessBy = JsonAccessor.Str(d, "processBy", t.ProcessBy);
            t.ApprovedBy = JsonAccessor.Str(d, "approvedBy", t.ApprovedBy);
            t.DateText = JsonAccessor.Str(d, "dateText", t.DateText);
            return t;
        }
    }

    public class BomRow
    {
        public string Index { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Quantity { get; set; }
        public string Material { get; set; }
        public string Weight { get; set; }
        public string Remark { get; set; }

        public static BomRow FromJson(Dictionary<string, object> d, int fallbackIndex)
        {
            BomRow r = new BomRow();
            r.Index = JsonAccessor.Str(d, "index", fallbackIndex.ToString());
            r.Code = JsonAccessor.Str(d, "code", "");
            r.Name = JsonAccessor.Str(d, "name", "");
            r.Quantity = JsonAccessor.Str(d, "quantity", "1");
            r.Material = JsonAccessor.Str(d, "material", "");
            r.Weight = JsonAccessor.Str(d, "weight", "");
            r.Remark = JsonAccessor.Str(d, "remark", "");
            return r;
        }
    }

    public class NozzleRow
    {
        public string Symbol { get; set; }
        public string SizeDN { get; set; }
        public string PressurePN { get; set; }
        public string FlangeStd { get; set; }
        public string Service { get; set; }
        public string Remark { get; set; }

        public static NozzleRow FromJson(Dictionary<string, object> d)
        {
            NozzleRow r = new NozzleRow();
            r.Symbol = JsonAccessor.Str(d, "symbol", "N1");
            r.SizeDN = JsonAccessor.Str(d, "dn", "50");
            r.PressurePN = JsonAccessor.Str(d, "pn", "1.6");
            r.FlangeStd = JsonAccessor.Str(d, "flange", "PL/RF");
            r.Service = JsonAccessor.Str(d, "service", "");
            r.Remark = JsonAccessor.Str(d, "remark", "");
            return r;
        }
    }

    /// <summary>
    /// 声明式工程蓝图总装对象。
    /// </summary>
    public class BlueprintDocument
    {
        public SheetSetup Sheet { get; set; }
        public TitleBlockInfo TitleBlock { get; set; }
        public List<BomRow> BomItems { get; set; }
        public List<NozzleRow> NozzleSchedule { get; set; }
        public List<string> TechnicalNotes { get; set; }
        public List<Dictionary<string, object>> Components { get; set; }
        public List<Dictionary<string, object>> Entities { get; set; }
        public List<Dictionary<string, object>> Routes { get; set; }
        public List<Dictionary<string, object>> Annotations { get; set; }
        public List<Box2> ProtectedZones { get; set; }

        public BlueprintDocument()
        {
            Sheet = new SheetSetup();
            TitleBlock = new TitleBlockInfo();
            BomItems = new List<BomRow>();
            NozzleSchedule = new List<NozzleRow>();
            TechnicalNotes = new List<string>();
            Components = new List<Dictionary<string, object>>();
            Entities = new List<Dictionary<string, object>>();
            Routes = new List<Dictionary<string, object>>();
            Annotations = new List<Dictionary<string, object>>();
            ProtectedZones = new List<Box2>();
        }

        public static BlueprintDocument FromJson(Dictionary<string, object> root)
        {
            BlueprintDocument doc = new BlueprintDocument();
            if (root == null) return doc;

            doc.Sheet = SheetSetup.FromJson(JsonAccessor.Obj(root, "sheet"));
            doc.TitleBlock = TitleBlockInfo.FromJson(JsonAccessor.Obj(root, "titleBlock"), doc.Sheet.Scale);

            List<Dictionary<string, object>> rawBom = JsonAccessor.ObjArr(root, "bom");
            for (int i = 0; i < rawBom.Count; i++)
                doc.BomItems.Add(BomRow.FromJson(rawBom[i], i + 1));

            List<Dictionary<string, object>> rawNozzles = JsonAccessor.ObjArr(root, "nozzleSchedule");
            for (int i = 0; i < rawNozzles.Count; i++)
                doc.NozzleSchedule.Add(NozzleRow.FromJson(rawNozzles[i]));

            List<object> rawNotes = JsonAccessor.Arr(root, "technicalNotes");
            for (int i = 0; i < rawNotes.Count; i++)
            {
                if (rawNotes[i] != null)
                    doc.TechnicalNotes.Add(rawNotes[i].ToString());
            }

            doc.Components = JsonAccessor.ObjArr(root, "components");
            doc.Entities = JsonAccessor.ObjArr(root, "entities");
            doc.Routes = JsonAccessor.ObjArr(root, "routes");
            doc.Annotations = JsonAccessor.ObjArr(root, "annotations");
            return doc;
        }
    }

    /// <summary>
    /// 确定性几何与国标合规审计问题条目。
    /// </summary>
    public class AuditIssue
    {
        public string Severity { get; set; }   // error | warning | info
        public string Category { get; set; }   // text_overlap | text_cross_contour | dangling_endpoint | frame_overflow | layer_standard
        public string Message { get; set; }
        public string EntityHandle { get; set; }
        public string SecondaryHandle { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public bool AutoFixed { get; set; }

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["severity"] = Severity ?? "warning";
            d["category"] = Category ?? "";
            d["message"] = Message ?? "";
            d["entityHandle"] = EntityHandle ?? "";
            if (!string.IsNullOrEmpty(SecondaryHandle))
                d["secondaryHandle"] = SecondaryHandle;
            d["x"] = Math.Round(X, 2);
            d["y"] = Math.Round(Y, 2);
            d["autoFixed"] = AutoFixed;
            return d;
        }
    }

    public class ExecutionSummary
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int CreatedEntityCount { get; set; }
        public int AutoFixedCollisions { get; set; }
        public List<string> CreatedHandles { get; set; }
        public Dictionary<string, Pt2> NamedAnchors { get; set; }
        public List<AuditIssue> AuditIssues { get; set; }

        public ExecutionSummary()
        {
            CreatedHandles = new List<string>();
            NamedAnchors = new Dictionary<string, Pt2>(StringComparer.OrdinalIgnoreCase);
            AuditIssues = new List<AuditIssue>();
        }

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["success"] = Success;
            d["message"] = Message ?? "";
            d["createdEntityCount"] = CreatedEntityCount;
            d["autoFixedCollisions"] = AutoFixedCollisions;

            List<object> sampleHandles = new List<object>();
            int limit = Math.Min(CreatedHandles.Count, 120);
            for (int i = 0; i < limit; i++) sampleHandles.Add(CreatedHandles[i]);
            d["sampleHandles"] = sampleHandles;

            Dictionary<string, object> anchors = new Dictionary<string, object>();
            foreach (KeyValuePair<string, Pt2> kv in NamedAnchors)
            {
                anchors[kv.Key] = new List<object> { Math.Round(kv.Value.X, 2), Math.Round(kv.Value.Y, 2) };
            }
            d["namedAnchors"] = anchors;

            List<object> issues = new List<object>();
            int unresolvedErr = 0, unresolvedWarn = 0;
            for (int i = 0; i < AuditIssues.Count; i++)
            {
                issues.Add(AuditIssues[i].ToDict());
                if (!AuditIssues[i].AutoFixed)
                {
                    if (string.Equals(AuditIssues[i].Severity, "error", StringComparison.OrdinalIgnoreCase)) unresolvedErr++;
                    else if (string.Equals(AuditIssues[i].Severity, "warning", StringComparison.OrdinalIgnoreCase)) unresolvedWarn++;
                }
            }
            d["auditIssues"] = issues;
            d["unresolvedErrorCount"] = unresolvedErr;
            d["unresolvedWarnCount"] = unresolvedWarn;
            return d;
        }
    }
}
