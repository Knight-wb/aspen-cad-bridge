using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;

namespace CadPilot.Core.Audit
{
    /// <summary>
    /// 高清白底工程图纸矢量光栅化渲染器：兼容 GUI 与无头 accoreconsole 模式，支持国标真线宽、点画线/虚线、块与标注递归展开及多模态审图坐标标尺网格。
    /// </summary>
    public static class DrawingRenderer
    {
        public static Dictionary<string, object> RenderToPng(
            Database db,
            string outputPath,
            int imageWidth = 2400,
            int imageHeight = 1700,
            bool drawCoordinateGrid = false,
            Box2? cropWindow = null)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            if (imageWidth < 400) imageWidth = 2400;
            if (imageHeight < 300) imageHeight = 1700;

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                // 先刷新所有标注对象的几何块，确保在无头模式下 RotatedDimension/DiametricDimension 生成完整箭头与尺寸线
                foreach (ObjectId oid in ms)
                {
                    Dimension dim = tr.GetObject(oid, OpenMode.ForRead) as Dimension;
                    if (dim != null && !dim.IsErased)
                    {
                        try
                        {
                            dim.UpgradeOpen();
                            dim.RecomputeDimensionBlock(true);
                        }
                        catch { }
                    }
                }

                Box2 worldBounds = cropWindow.HasValue ? cropWindow.Value : ComputeDatabaseBounds(tr, ms);
                double padFrac = drawCoordinateGrid ? 0.085 : 0.035;

                using (Bitmap bmp = new Bitmap(imageWidth, imageHeight, PixelFormat.Format24bppRgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.White);

                    double availW = imageWidth * (1.0 - 2.0 * padFrac);
                    double availH = imageHeight * (1.0 - 2.0 * padFrac);
                    double wSpan = Math.Max(1.0, worldBounds.Width);
                    double hSpan = Math.Max(1.0, worldBounds.Height);
                    double pxPerUnit = Math.Min(availW / wSpan, availH / hSpan);

                    double offsetX = (imageWidth - wSpan * pxPerUnit) * 0.5 - worldBounds.MinX * pxPerUnit;
                    double offsetY = (imageHeight - hSpan * pxPerUnit) * 0.5;

                    RenderContext ctx = new RenderContext
                    {
                        G = g,
                        Tr = tr,
                        WorldBounds = worldBounds,
                        PxPerUnit = pxPerUnit,
                        OffsetX = offsetX,
                        OffsetY = offsetY,
                        ImgWidth = imageWidth,
                        ImgHeight = imageHeight
                    };

                    if (drawCoordinateGrid)
                        DrawCalibrationGrid(ctx);

                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        DrawEntityRecursive(ctx, ent, Matrix3d.Identity, ent.Layer, 0);
                    }

                    bmp.Save(outputPath, ImageFormat.Png);
                }

                tr.Commit();

                result["success"] = true;
                result["imagePath"] = outputPath;
                result["width"] = imageWidth;
                result["height"] = imageHeight;
                result["worldBounds"] = new List<object>
                {
                    Math.Round(worldBounds.MinX, 2), Math.Round(worldBounds.MinY, 2),
                    Math.Round(worldBounds.MaxX, 2), Math.Round(worldBounds.MaxY, 2)
                };
            }

            return result;
        }

        public static Dictionary<string, object> RenderToPdf(
            Database db,
            string outputPdfPath,
            int imageWidth = 2600,
            int imageHeight = 1840,
            bool drawCoordinateGrid = false)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            if (imageWidth < 400) imageWidth = 2600;
            if (imageHeight < 300) imageHeight = 1840;

            string dir = Path.GetDirectoryName(outputPdfPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId oid in ms)
                {
                    Dimension dim = tr.GetObject(oid, OpenMode.ForRead) as Dimension;
                    if (dim != null && !dim.IsErased)
                    {
                        try { dim.UpgradeOpen(); dim.RecomputeDimensionBlock(true); }
                        catch { }
                    }
                }
                Box2 worldBounds = ComputeDatabaseBounds(tr, ms);
                double padFrac = drawCoordinateGrid ? 0.085 : 0.035;

                using (Bitmap bmp = new Bitmap(imageWidth, imageHeight, PixelFormat.Format24bppRgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.White);

                    double availW = imageWidth * (1.0 - 2.0 * padFrac);
                    double availH = imageHeight * (1.0 - 2.0 * padFrac);
                    double wSpan = Math.Max(1.0, worldBounds.Width);
                    double hSpan = Math.Max(1.0, worldBounds.Height);
                    double pxPerUnit = Math.Min(availW / wSpan, availH / hSpan);
                    double offsetX = (imageWidth - wSpan * pxPerUnit) * 0.5 - worldBounds.MinX * pxPerUnit;
                    double offsetY = (imageHeight - hSpan * pxPerUnit) * 0.5;

                    RenderContext ctx = new RenderContext
                    {
                        G = g,
                        Tr = tr,
                        WorldBounds = worldBounds,
                        PxPerUnit = pxPerUnit,
                        OffsetX = offsetX,
                        OffsetY = offsetY,
                        ImgWidth = imageWidth,
                        ImgHeight = imageHeight
                    };
                    if (drawCoordinateGrid)
                        DrawCalibrationGrid(ctx);
                    foreach (ObjectId oid in ms)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        DrawEntityRecursive(ctx, ent, Matrix3d.Identity, ent.Layer, 0);
                    }
                    WriteBitmapAsCleanPdf(bmp, outputPdfPath);
                }
                tr.Commit();
            }

            result["success"] = true;
            result["pdfPath"] = outputPdfPath;
            return result;
        }

        public static void WriteBitmapAsCleanPdf(Bitmap bmp, string pdfPath)
        {
            byte[] jpegBytes;
            using (MemoryStream ms = new MemoryStream())
            {
                ImageCodecInfo jpegCodec = null;
                ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
                for (int i = 0; i < codecs.Length; i++)
                {
                    if (codecs[i].FormatID == ImageFormat.Jpeg.Guid)
                    {
                        jpegCodec = codecs[i];
                        break;
                    }
                }
                if (jpegCodec != null)
                {
                    EncoderParameters ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
                    bmp.Save(ms, jpegCodec, ep);
                }
                else
                {
                    bmp.Save(ms, ImageFormat.Jpeg);
                }
                jpegBytes = ms.ToArray();
            }

            // A1 landscape points (841mm x 594mm)
            double pageW = 2383.94;
            double pageH = 1683.78;
            string contentStream = string.Format(CultureInfo.InvariantCulture,
                "q\n{0:0.##} 0 0 {1:0.##} 0 0 cm\n/Im0 Do\nQ\n", pageW, pageH);
            byte[] contentBytes = System.Text.Encoding.ASCII.GetBytes(contentStream);

            using (FileStream fs = new FileStream(pdfPath, FileMode.Create, FileAccess.Write))
            {
                List<long> offsets = new List<long>();
                byte[] hdr = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
                fs.Write(hdr, 0, hdr.Length);

                Action<string> writeStr = delegate(string s)
                {
                    byte[] b = System.Text.Encoding.ASCII.GetBytes(s);
                    fs.Write(b, 0, b.Length);
                };

                offsets.Add(fs.Position);
                writeStr("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

                offsets.Add(fs.Position);
                writeStr("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

                offsets.Add(fs.Position);
                writeStr(string.Format(CultureInfo.InvariantCulture,
                    "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {0:0.##} {1:0.##}] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n",
                    pageW, pageH));

                offsets.Add(fs.Position);
                writeStr(string.Format(CultureInfo.InvariantCulture,
                    "4 0 obj\n<< /Type /XObject /Subtype /Image /Width {0} /Height {1} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {2} >>\nstream\n",
                    bmp.Width, bmp.Height, jpegBytes.Length));
                fs.Write(jpegBytes, 0, jpegBytes.Length);
                writeStr("\nendstream\nendobj\n");

                offsets.Add(fs.Position);
                writeStr(string.Format(CultureInfo.InvariantCulture,
                    "5 0 obj\n<< /Length {0} >>\nstream\n", contentBytes.Length));
                fs.Write(contentBytes, 0, contentBytes.Length);
                writeStr("\nendstream\nendobj\n");

                long xrefPos = fs.Position;
                writeStr("xref\n0 6\n0000000000 65535 f \n");
                for (int i = 0; i < offsets.Count; i++)
                {
                    writeStr(string.Format(CultureInfo.InvariantCulture, "{0:D10} 00000 n \n", offsets[i]));
                }
                writeStr(string.Format(CultureInfo.InvariantCulture,
                    "trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{0}\n%%EOF\n", xrefPos));
            }
        }

        private class RenderContext
        {
            public Graphics G;
            public Transaction Tr;
            public Box2 WorldBounds;
            public double PxPerUnit;
            public double OffsetX;
            public double OffsetY;
            public int ImgWidth;
            public int ImgHeight;

            public PointF ToScreen(double wx, double wy)
            {
                float sx = (float)(wx * PxPerUnit + OffsetX);
                float sy = (float)(ImgHeight - ((wy - WorldBounds.MinY) * PxPerUnit + OffsetY));
                return new PointF(sx, sy);
            }
        }

        private static void DrawCalibrationGrid(RenderContext ctx)
        {
            double rawStep = Math.Max(ctx.WorldBounds.Width, ctx.WorldBounds.Height) / 10.0;
            double mag = Math.Pow(10.0, Math.Floor(Math.Log10(Math.Max(1.0, rawStep))));
            double norm = rawStep / mag;
            double step = (norm <= 2.0 ? 2.0 : (norm <= 5.0 ? 5.0 : 10.0)) * mag;

            using (Pen gridPen = new Pen(Color.FromArgb(228, 236, 245), 1.0f))
            using (SolidBrush labelBrush = new SolidBrush(Color.FromArgb(110, 128, 148)))
            using (System.Drawing.Font rulerFont = new System.Drawing.Font("Consolas", 9.5f, FontStyle.Regular))
            {
                double startX = Math.Ceiling(ctx.WorldBounds.MinX / step) * step;
                for (double x = startX; x <= ctx.WorldBounds.MaxX; x += step)
                {
                    PointF pTop = ctx.ToScreen(x, ctx.WorldBounds.MaxY);
                    PointF pBot = ctx.ToScreen(x, ctx.WorldBounds.MinY);
                    ctx.G.DrawLine(gridPen, pTop.X, pTop.Y, pBot.X, pBot.Y);
                    ctx.G.DrawString(string.Format("X={0:0.#}", x), rulerFont, labelBrush, pBot.X - 18, Math.Min(ctx.ImgHeight - 18, pBot.Y + 4));
                }

                double startY = Math.Ceiling(ctx.WorldBounds.MinY / step) * step;
                for (double y = startY; y <= ctx.WorldBounds.MaxY; y += step)
                {
                    PointF pLeft = ctx.ToScreen(ctx.WorldBounds.MinX, y);
                    PointF pRight = ctx.ToScreen(ctx.WorldBounds.MaxX, y);
                    ctx.G.DrawLine(gridPen, pLeft.X, pLeft.Y, pRight.X, pRight.Y);
                    ctx.G.DrawString(string.Format("Y={0:0.#}", y), rulerFont, labelBrush, Math.Max(2, pLeft.X - 54), pLeft.Y - 7);
                }
            }
        }

        private static void DrawEntityRecursive(RenderContext ctx, Entity ent, Matrix3d parentXform, string inheritedLayer, int depth)
        {
            if (depth > 6 || ent == null || ent.IsErased) return;
            string effLayer = (ent.Layer == "0" && !string.IsNullOrEmpty(inheritedLayer)) ? inheritedLayer : ent.Layer;

            Dimension dim = ent as Dimension;
            if (dim != null)
            {
                if (!dim.DimBlockId.IsNull && dim.DimBlockId.IsValid)
                {
                    BlockTableRecord dimBtr = ctx.Tr.GetObject(dim.DimBlockId, OpenMode.ForRead) as BlockTableRecord;
                    if (dimBtr != null)
                    {
                        Matrix3d dimMat = parentXform * Matrix3d.Displacement(dim.DimBlockPosition.GetAsVector());
                        foreach (ObjectId subId in dimBtr)
                        {
                            Entity subEnt = ctx.Tr.GetObject(subId, OpenMode.ForRead) as Entity;
                            DrawEntityRecursive(ctx, subEnt, dimMat, "尺寸标注", depth + 1);
                        }
                        return;
                    }
                }
                DrawFallbackDimension(ctx, dim, parentXform);
                return;
            }

            BlockReference br = ent as BlockReference;
            if (br != null)
            {
                BlockTableRecord btr = ctx.Tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (btr != null)
                {
                    Matrix3d nextMat = parentXform * br.BlockTransform;
                    foreach (ObjectId subId in btr)
                    {
                        Entity subEnt = ctx.Tr.GetObject(subId, OpenMode.ForRead) as Entity;
                        if (subEnt is AttributeDefinition) continue;
                        DrawEntityRecursive(ctx, subEnt, nextMat, effLayer, depth + 1);
                    }
                    foreach (ObjectId attId in br.AttributeCollection)
                    {
                        Entity attEnt = ctx.Tr.GetObject(attId, OpenMode.ForRead) as Entity;
                        DrawEntityRecursive(ctx, attEnt, parentXform, effLayer, depth + 1);
                    }
                }
                return;
            }

            using (Pen pen = CreateEngineeringPen(effLayer, ent, ctx.PxPerUnit))
            {
                Line ln = ent as Line;
                if (ln != null)
                {
                    Point3d p1 = ln.StartPoint.TransformBy(parentXform);
                    Point3d p2 = ln.EndPoint.TransformBy(parentXform);
                    ctx.G.DrawLine(pen, ctx.ToScreen(p1.X, p1.Y), ctx.ToScreen(p2.X, p2.Y));
                    return;
                }

                Polyline pl = ent as Polyline;
                if (pl != null && pl.NumberOfVertices >= 2)
                {
                    DrawPolylineEntity(ctx, pl, parentXform, effLayer, pen);
                    return;
                }

                Circle cir = ent as Circle;
                if (cir != null)
                {
                    Point3d c = cir.Center.TransformBy(parentXform);
                    double scaleX = parentXform.CoordinateSystem3d.Xaxis.Length;
                    float rPx = (float)(cir.Radius * scaleX * ctx.PxPerUnit);
                    if (rPx >= 0.4f)
                    {
                        PointF sc = ctx.ToScreen(c.X, c.Y);
                        ctx.G.DrawEllipse(pen, sc.X - rPx, sc.Y - rPx, rPx * 2.0f, rPx * 2.0f);
                    }
                    return;
                }

                Arc arc = ent as Arc;
                if (arc != null)
                {
                    DrawSampledCurve(ctx, arc, parentXform, pen, 32);
                    return;
                }

                Ellipse ell = ent as Ellipse;
                if (ell != null)
                {
                    DrawSampledCurve(ctx, ell, parentXform, pen, 64);
                    return;
                }

                Spline sp = ent as Spline;
                if (sp != null)
                {
                    DrawSampledCurve(ctx, sp, parentXform, pen, 80);
                    return;
                }

                Solid solid = ent as Solid;
                if (solid != null)
                {
                    Point3d p0 = solid.GetPointAt(0).TransformBy(parentXform);
                    Point3d p1 = solid.GetPointAt(1).TransformBy(parentXform);
                    Point3d p2 = solid.GetPointAt(2).TransformBy(parentXform);
                    Point3d p3 = solid.GetPointAt(3).TransformBy(parentXform);
                    // AutoCAD Solid 顶点顺序为 0-1-3-2
                    PointF[] poly = new PointF[]
                    {
                        ctx.ToScreen(p0.X, p0.Y),
                        ctx.ToScreen(p1.X, p1.Y),
                        ctx.ToScreen(p3.X, p3.Y),
                        ctx.ToScreen(p2.X, p2.Y)
                    };
                    using (SolidBrush brs = new SolidBrush(pen.Color))
                    {
                        ctx.G.FillPolygon(brs, poly);
                    }
                    return;
                }

                DBText dbt = ent as DBText;
                if (dbt != null)
                {
                    DrawDbTextEntity(ctx, dbt, parentXform, pen.Color);
                    return;
                }

                MText mt = ent as MText;
                if (mt != null)
                {
                    DrawMTextEntity(ctx, mt, parentXform, pen.Color);
                    return;
                }
            }
        }

        private static void DrawPolylineEntity(RenderContext ctx, Polyline pl, Matrix3d xform, string effLayer, Pen pen)
        {
            // 检测带起止宽度变化的实心箭头多段线
            if (pl.NumberOfVertices == 2 && !pl.Closed && (pl.GetStartWidthAt(0) > 0.01 || pl.GetEndWidthAt(0) > 0.01))
            {
                Point3d a = pl.GetPoint3dAt(0).TransformBy(xform);
                Point3d b = pl.GetPoint3dAt(1).TransformBy(xform);
                double w0 = pl.GetStartWidthAt(0);
                double w1 = pl.GetEndWidthAt(0);
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-6)
                {
                    double nx = -dy / len, ny = dx / len;
                    PointF[] quad = new PointF[]
                    {
                        ctx.ToScreen(a.X + nx * w0 * 0.5, a.Y + ny * w0 * 0.5),
                        ctx.ToScreen(b.X + nx * w1 * 0.5, b.Y + ny * w1 * 0.5),
                        ctx.ToScreen(b.X - nx * w1 * 0.5, b.Y - ny * w1 * 0.5),
                        ctx.ToScreen(a.X - nx * w0 * 0.5, a.Y - ny * w0 * 0.5)
                    };
                    using (SolidBrush sb = new SolidBrush(pen.Color))
                    {
                        ctx.G.FillPolygon(sb, quad);
                    }
                    return;
                }
            }

            List<PointF> screenPts = new List<PointF>(pl.NumberOfVertices + 2);
            int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
            for (int i = 0; i < segCount; i++)
            {
                int next = (i + 1) % pl.NumberOfVertices;
                double bulge = pl.GetBulgeAt(i);
                Point3d p0 = pl.GetPoint3dAt(i).TransformBy(xform);
                if (i == 0) screenPts.Add(ctx.ToScreen(p0.X, p0.Y));

                if (Math.Abs(bulge) > 1e-5)
                {
                    CircularArc2d arc2d = pl.GetArcSegment2dAt(i);
                    Point2d[] samples = arc2d.GetSamplePoints(16);
                    for (int s = 1; s < samples.Length; s++)
                    {
                        Point3d sp = new Point3d(samples[s].X, samples[s].Y, 0).TransformBy(xform);
                        screenPts.Add(ctx.ToScreen(sp.X, sp.Y));
                    }
                }
                else
                {
                    Point3d p1 = pl.GetPoint3dAt(next).TransformBy(xform);
                    screenPts.Add(ctx.ToScreen(p1.X, p1.Y));
                }
            }

            if (screenPts.Count >= 2)
            {
                float customWidth = 0f;
                if (pl.ConstantWidth > 0.01)
                    customWidth = Math.Max(pen.Width, (float)(pl.ConstantWidth * ctx.PxPerUnit));

                if (customWidth > pen.Width)
                {
                    using (Pen thickPen = new Pen(pen.Color, customWidth))
                    {
                        ctx.G.DrawLines(thickPen, screenPts.ToArray());
                    }
                }
                else
                {
                    ctx.G.DrawLines(pen, screenPts.ToArray());
                }
            }
        }

        private static void DrawSampledCurve(RenderContext ctx, Curve curve, Matrix3d xform, Pen pen, int steps)
        {
            try
            {
                double pStart = curve.StartParam;
                double pEnd = curve.EndParam;
                PointF[] pts = new PointF[steps + 1];
                for (int i = 0; i <= steps; i++)
                {
                    double param = pStart + (pEnd - pStart) * i / steps;
                    Point3d wp = curve.GetPointAtParameter(param).TransformBy(xform);
                    pts[i] = ctx.ToScreen(wp.X, wp.Y);
                }
                ctx.G.DrawLines(pen, pts);
            }
            catch { }
        }

        private static void DrawDbTextEntity(RenderContext ctx, DBText dbt, Matrix3d xform, Color color)
        {
            string str = dbt.TextString;
            if (string.IsNullOrEmpty(str)) return;
            str = str.Replace("%%c", "Φ").Replace("%%C", "Φ").Replace("%%p", "±").Replace("%%d", "°");

            double scaleLen = xform.CoordinateSystem3d.Xaxis.Length;
            float fontPx = (float)Math.Max(7.5, dbt.Height * scaleLen * ctx.PxPerUnit * 0.96);

            bool centered = dbt.HorizontalMode != TextHorizontalMode.TextLeft || dbt.VerticalMode != TextVerticalMode.TextBase;
            Point3d anchorWorld = (centered && (dbt.AlignmentPoint.X != 0 || dbt.AlignmentPoint.Y != 0))
                ? dbt.AlignmentPoint.TransformBy(xform)
                : dbt.Position.TransformBy(xform);

            PointF sp = ctx.ToScreen(anchorWorld.X, anchorWorld.Y);
            float rotDeg = (float)(-dbt.Rotation * 180.0 / Math.PI);

            using (System.Drawing.Font font = CreateEngineeringFont(fontPx))
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                if (dbt.HorizontalMode == TextHorizontalMode.TextCenter || dbt.HorizontalMode == TextHorizontalMode.TextMid)
                    sf.Alignment = StringAlignment.Center;
                else if (dbt.HorizontalMode == TextHorizontalMode.TextRight)
                    sf.Alignment = StringAlignment.Far;
                else
                    sf.Alignment = StringAlignment.Near;

                if (dbt.VerticalMode == TextVerticalMode.TextVerticalMid)
                    sf.LineAlignment = StringAlignment.Center;
                else
                    sf.LineAlignment = StringAlignment.Far;

                GraphicsState state = ctx.G.Save();
                ctx.G.TranslateTransform(sp.X, sp.Y);
                if (Math.Abs(rotDeg) > 0.1f)
                    ctx.G.RotateTransform(rotDeg);
                ctx.G.ScaleTransform(0.84f, 1.0f); // 贴合 GB/T 14691 长仿宋工程字窄体特征
                ctx.G.DrawString(str, font, brush, 0f, 0f, sf);
                ctx.G.Restore(state);
            }
        }

        private static void DrawMTextEntity(RenderContext ctx, MText mt, Matrix3d xform, Color color)
        {
            string str = mt.Text;
            if (string.IsNullOrEmpty(str)) return;
            float fontPx = (float)Math.Max(8.0, mt.TextHeight * ctx.PxPerUnit * 0.95);
            Point3d wp = mt.Location.TransformBy(xform);
            PointF sp = ctx.ToScreen(wp.X, wp.Y);

            using (System.Drawing.Font font = CreateEngineeringFont(fontPx))
            using (SolidBrush brush = new SolidBrush(color))
            {
                ctx.G.DrawString(str, font, brush, sp.X, sp.Y);
            }
        }

        private static void DrawFallbackDimension(RenderContext ctx, Dimension dim, Matrix3d xform)
        {
            using (Pen pen = CreateEngineeringPen("尺寸标注", dim, ctx.PxPerUnit))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(20, 110, 50)))
            using (System.Drawing.Font font = CreateEngineeringFont((float)Math.Max(9.0, 3.2 * ctx.PxPerUnit)))
            {
                Point3d tp = dim.TextPosition.TransformBy(xform);
                PointF st = ctx.ToScreen(tp.X, tp.Y);
                string label = (!string.IsNullOrEmpty(dim.DimensionText) && dim.DimensionText != "<>")
                    ? dim.DimensionText
                    : Math.Round(dim.Measurement, 1).ToString(CultureInfo.InvariantCulture);
                ctx.G.DrawString(label, font, brush, st.X - 12, st.Y - 8);
            }
        }

        private static Pen CreateEngineeringPen(string layer, Entity ent, double pxPerUnit)
        {
            Color col = Color.FromArgb(22, 24, 28);
            float width = Math.Max(1.2f, (float)(0.25 * pxPerUnit));
            float[] dashPattern = null;

            if (layer == "粗实线" || layer == "墙体线" || layer == "图框标题栏")
            {
                col = Color.FromArgb(15, 18, 22);
                width = Math.Max(2.3f, (float)(0.52 * pxPerUnit));
            }
            else if (layer == "工艺主物料线")
            {
                col = Color.FromArgb(12, 62, 128);
                width = Math.Max(2.6f, (float)(0.60 * pxPerUnit));
            }
            else if (layer == "辅物料管线" || layer == "门窗构件")
            {
                col = Color.FromArgb(14, 116, 144);
                width = Math.Max(1.4f, (float)(0.30 * pxPerUnit));
            }
            else if (layer == "细点画线" || layer == "定位轴线")
            {
                col = Color.FromArgb(185, 28, 28);
                width = Math.Max(1.0f, (float)(0.18 * pxPerUnit));
                dashPattern = new float[] { 12f, 4f, 2f, 4f };
            }
            else if (layer == "虚线" || layer == "仪表控制线")
            {
                col = layer == "仪表控制线" ? Color.FromArgb(161, 98, 7) : Color.FromArgb(146, 64, 14);
                width = Math.Max(1.1f, (float)(0.22 * pxPerUnit));
                dashPattern = new float[] { 6f, 3.5f };
            }
            else if (layer == "尺寸标注")
            {
                col = Color.FromArgb(21, 115, 55);
                width = Math.Max(1.1f, (float)(0.22 * pxPerUnit));
            }
            else if (layer == "剖面线")
            {
                col = Color.FromArgb(95, 102, 112);
                width = Math.Max(0.95f, (float)(0.16 * pxPerUnit));
            }

            width = Math.Min(width, 4.6f);
            Pen p = new Pen(col, width);
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            if (dashPattern != null)
                p.DashPattern = dashPattern;
            return p;
        }

        private static System.Drawing.Font CreateEngineeringFont(float pxSize)
        {
            try
            {
                return new System.Drawing.Font("FangSong", pxSize, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            catch
            {
                return new System.Drawing.Font("Microsoft YaHei", pxSize, FontStyle.Regular, GraphicsUnit.Pixel);
            }
        }

        private static Box2 ComputeDatabaseBounds(Transaction tr, BlockTableRecord ms)
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            bool any = false;

            foreach (ObjectId oid in ms)
            {
                Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                try
                {
                    Extents3d ext = ent.GeometricExtents;
                    if (ext.MinPoint.X < minX) minX = ext.MinPoint.X;
                    if (ext.MinPoint.Y < minY) minY = ext.MinPoint.Y;
                    if (ext.MaxPoint.X > maxX) maxX = ext.MaxPoint.X;
                    if (ext.MaxPoint.Y > maxY) maxY = ext.MaxPoint.Y;
                    any = true;
                }
                catch { }
            }

            if (!any || maxX <= minX || maxY <= minY)
                return new Box2(0, 0, 420, 297);
            return new Box2(minX, minY, maxX, maxY);
        }
    }
}
