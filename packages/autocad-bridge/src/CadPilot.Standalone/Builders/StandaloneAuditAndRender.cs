using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using CadPilot.Core.Models;
using CadPilot.Standalone.Canvas;

namespace CadPilot.Standalone.Builders
{
    /// <summary>
    /// 独立画布几何拓扑审计器与高分辨率白底工程矢量渲染器。
    /// </summary>
    public static class StandaloneAuditAndRender
    {
        public static List<AuditIssue> AuditCanvas(CadCanvas cv, double scale, bool autoFix, out int fixedCount)
        {
            fixedCount = 0;
            if (scale <= 0.01) scale = 1.0;
            List<AuditIssue> issues = new List<AuditIssue>();
            List<CadText> texts = new List<CadText>();
            List<CadLine> contours = new List<CadLine>();
            List<CadLine> pipeSegs = new List<CadLine>();

            Box2? inner = cv.InnerFrameBounds;
            if (!inner.HasValue)
                inner = DetectInnerFrame(cv);

            for (int i = 0; i < cv.Entities.Count; i++)
            {
                CadEntity e = cv.Entities[i];
                if (e.Layer == "0")
                {
                    issues.Add(new AuditIssue
                    {
                        Severity = "warning",
                        Category = "layer_standard",
                        Message = string.Format("图元 {0} 位于默认图层 '0'。", e.Handle),
                        EntityHandle = e.Handle
                    });
                }

                if (inner.HasValue && !e.IsProtectedTableItem && e.Layer != "图框标题栏")
                {
                    Box2 eb = e.GetBounds();
                    if (eb.Contains(inner.Value, 1.0 * scale))
                    {
                        // 外图框边界包围内框，跳过越界误报
                    }
                    else if (Box2.IsInProtectedZones(eb, cv.ProtectedZones, 1.5 * scale))
                    {
                        // 会签栏及表内登记元素跳过越界误报
                    }
                    else if (!inner.Value.Contains(eb, 2.5 * scale))
                    {
                        Pt2 c = eb.Center;
                        issues.Add(new AuditIssue
                        {
                            Severity = "error",
                            Category = "frame_overflow",
                            Message = string.Format("图元 {0} ({1}) 超出内图框边界。", e.Handle, e.EntityType),
                            EntityHandle = e.Handle,
                            X = c.X,
                            Y = c.Y
                        });
                    }
                }

                // 保护图框标题栏、明细表、右上管口表及登记表格/流股盒区域内的回读文本
                if (inner.HasValue)
                {
                    Box2 f = inner.Value;
                    Box2 tbZone = new Box2(f.MaxX - 185.0 * scale, f.MinY - 2.0 * scale, f.MaxX + 2.0 * scale, f.MinY + 138.0 * scale);
                    Box2 nzZone = new Box2(f.MaxX - 170.0 * scale, f.MaxY - 98.0 * scale, f.MaxX + 2.0 * scale, f.MaxY + 2.0 * scale);
                    Box2 eb = e.GetBounds();
                    if (tbZone.Contains(eb, 1.0 * scale) || nzZone.Contains(eb, 1.0 * scale) || e.Layer == "尺寸标注" ||
                        Box2.IsInProtectedZones(eb, cv.ProtectedZones, 1.0 * scale))
                        e.IsProtectedTableItem = true;
                }

                CadText ct = e as CadText;
                if (ct != null && !string.IsNullOrEmpty(ct.Content))
                {
                    texts.Add(ct);
                    continue;
                }

                CadLine ln = e as CadLine;
                if (ln != null && (ln.Layer == "粗实线" || ln.Layer == "墙体线" || ln.Layer == "工艺主物料线"))
                    contours.Add(ln);
                if (ln != null && (ln.Layer == "工艺主物料线" || ln.Layer == "辅物料管线"))
                    pipeSegs.Add(ln);
            }

            for (int i = 0; i < texts.Count; i++)
            {
                CadText ti = texts[i];
                if (ti.IsProtectedTableItem) continue;
                Box2 bi = ti.GetBounds();

                string hitH = null, hitCat = null;
                for (int j = 0; j < i; j++)
                {
                    if (texts[j].GetBounds().Intersects(bi, -0.35 * scale))
                    {
                        hitH = texts[j].Handle;
                        hitCat = "text_overlap";
                        break;
                    }
                }

                if (hitCat == null)
                {
                    for (int c = 0; c < contours.Count; c++)
                    {
                        if (SegHitsBox(contours[c].Start, contours[c].End, bi.Expand(-0.2 * scale)))
                        {
                            hitH = contours[c].Handle;
                            hitCat = "text_cross_contour";
                            break;
                        }
                    }
                }

                if (hitCat != null)
                {
                    bool fixedOk = false;
                    if (autoFix)
                    {
                        fixedOk = TryRelocate(ti, texts, contours, inner, scale);
                        if (fixedOk) fixedCount++;
                    }
                    Pt2 center = ti.GetBounds().Center;
                    issues.Add(new AuditIssue
                    {
                        Severity = fixedOk ? "info" : "warning",
                        Category = hitCat,
                        Message = string.Format("文本 '{0}' ({1}) 与 {2} 冲突{3}。", ti.Content, ti.Handle, hitH, fixedOk ? "（已自动避让微调）" : ""),
                        EntityHandle = ti.Handle,
                        SecondaryHandle = hitH,
                        X = center.X,
                        Y = center.Y,
                        AutoFixed = fixedOk
                    });
                }
            }

            if (cv.Obstacles != null && cv.Obstacles.Count > 0)
            {
                for (int p = 0; p < pipeSegs.Count; p++)
                {
                    CadLine seg = pipeSegs[p];
                    if (seg.Start.DistanceTo(seg.End) < 3.6 * scale) continue;
                    for (int o = 0; o < cv.Obstacles.Count; o++)
                    {
                        Box2 shrunk = cv.Obstacles[o].Expand(-1.5 * scale);
                        if (shrunk.Width <= 0.1 || shrunk.Height <= 0.1) continue;
                        if (SegHitsBox(seg.Start, seg.End, shrunk))
                        {
                            Pt2 mid = new Pt2((seg.Start.X + seg.End.X) * 0.5, (seg.Start.Y + seg.End.Y) * 0.5);
                            issues.Add(new AuditIssue
                            {
                                Severity = "error",
                                Category = "pipe_cross_equipment",
                                Message = string.Format("工艺管线 ({0}) 穿过设备包络区域。", seg.Handle),
                                EntityHandle = seg.Handle,
                                SecondaryHandle = "OBSTACLE_" + (o + 1),
                                X = mid.X,
                                Y = mid.Y,
                                AutoFixed = false
                            });
                            break;
                        }
                    }
                }
            }

            return issues;
        }

        private static bool TryRelocate(CadText target, List<CadText> allTexts, List<CadLine> contours, Box2? inner, double scale)
        {
            double step = Math.Max(2.2 * scale, target.Height * 0.85);
            double[,] dirs = new double[,] { { 0, 1 }, { 0, -1 }, { 1, 0 }, { -1, 0 }, { 1, 1 }, { -1, 1 }, { 1, -1 }, { -1, -1 } };
            Pt2 origPos = target.Position;

            for (int ring = 1; ring <= 4; ring++)
            {
                for (int d = 0; d < 8; d++)
                {
                    target.Position = origPos.Offset(dirs[d, 0] * step * ring, dirs[d, 1] * step * ring);
                    Box2 cand = target.GetBounds();
                    if (inner.HasValue && !inner.Value.Contains(cand, 0.5)) continue;

                    bool hit = false;
                    for (int k = 0; k < allTexts.Count; k++)
                    {
                        if (ReferenceEquals(allTexts[k], target)) continue;
                        if (allTexts[k].GetBounds().Intersects(cand, -0.15 * scale)) { hit = true; break; }
                    }
                    if (hit) continue;

                    for (int c = 0; c < contours.Count; c++)
                    {
                        if (SegHitsBox(contours[c].Start, contours[c].End, cand)) { hit = true; break; }
                    }
                    if (!hit) return true;
                }
            }

            target.Position = origPos;
            return false;
        }

        private static Box2? DetectInnerFrame(CadCanvas cv)
        {
            Box2? best = null;
            double maxA = 0;
            for (int i = 0; i < cv.Entities.Count; i++)
            {
                CadPolyline pl = cv.Entities[i] as CadPolyline;
                if (pl != null && pl.Layer == "图框标题栏" && pl.Closed && pl.Vertices.Count == 4)
                {
                    Box2 b = pl.GetBounds();
                    double a = b.Width * b.Height;
                    if (a > maxA) { maxA = a; best = b; }
                }
            }
            return best;
        }

        public static Dictionary<string, object> RenderToPng(
            CadCanvas cv,
            string outputPath,
            int imgW = 2600,
            int imgH = 1840,
            bool drawGrid = false)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            Box2 wb = cv.ComputeExtents();
            double pad = drawGrid ? 0.08 : 0.035;
            double availW = imgW * (1.0 - 2.0 * pad);
            double availH = imgH * (1.0 - 2.0 * pad);
            double pxPerUnit = Math.Min(availW / Math.Max(1.0, wb.Width), availH / Math.Max(1.0, wb.Height));
            double offX = (imgW - wb.Width * pxPerUnit) * 0.5 - wb.MinX * pxPerUnit;
            double offY = (imgH - wb.Height * pxPerUnit) * 0.5;

            Func<double, double, PointF> toScreen = delegate(double wx, double wy)
            {
                return new PointF(
                    (float)(wx * pxPerUnit + offX),
                    (float)(imgH - ((wy - wb.MinY) * pxPerUnit + offY)));
            };

            using (Bitmap bmp = new Bitmap(imgW, imgH, PixelFormat.Format24bppRgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.White);

                if (drawGrid)
                    DrawGridOverlay(g, wb, imgW, imgH, toScreen);

                for (int i = 0; i < cv.Entities.Count; i++)
                    DrawSingleEntity(g, cv, cv.Entities[i], pxPerUnit, toScreen);

                // 当模型空间仅为引用或含带块插图元时同步展开绘制
                bmp.Save(outputPath, ImageFormat.Png);
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "imagePath", outputPath },
                { "width", imgW },
                { "height", imgH },
                { "worldBounds", new List<object> { Math.Round(wb.MinX, 2), Math.Round(wb.MinY, 2), Math.Round(wb.MaxX, 2), Math.Round(wb.MaxY, 2) } }
            };
        }

        public static Dictionary<string, object> RenderToPdf(CadCanvas cv, string outputPdfPath, int imgW = 2600, int imgH = 1840, bool drawGrid = false)
        {
            if (imgW < 400) imgW = 2600;
            if (imgH < 300) imgH = 1840;
            string dir = Path.GetDirectoryName(outputPdfPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            Box2 wb = cv.ComputeExtents();
            double pad = drawGrid ? 0.08 : 0.035;
            double availW = imgW * (1.0 - 2.0 * pad);
            double availH = imgH * (1.0 - 2.0 * pad);
            double pxPerUnit = Math.Min(availW / Math.Max(1.0, wb.Width), availH / Math.Max(1.0, wb.Height));
            double offX = (imgW - wb.Width * pxPerUnit) * 0.5 - wb.MinX * pxPerUnit;
            double offY = (imgH - wb.Height * pxPerUnit) * 0.5;

            Func<double, double, PointF> toScreen = delegate(double wx, double wy)
            {
                return new PointF(
                    (float)(wx * pxPerUnit + offX),
                    (float)(imgH - ((wy - wb.MinY) * pxPerUnit + offY)));
            };

            using (Bitmap bmp = new Bitmap(imgW, imgH, PixelFormat.Format24bppRgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.White);

                if (drawGrid)
                    DrawGridOverlay(g, wb, imgW, imgH, toScreen);

                for (int i = 0; i < cv.Entities.Count; i++)
                    DrawSingleEntity(g, cv, cv.Entities[i], pxPerUnit, toScreen);

                WriteBitmapAsCleanPdf(bmp, outputPdfPath);
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "pdfPath", outputPdfPath },
                { "width", imgW },
                { "height", imgH }
            };
        }

        private static void WriteBitmapAsCleanPdf(Bitmap bmp, string pdfPath)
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
                writeStr(string.Format(CultureInfo.InvariantCulture, "xref\n0 {0}\n0000000000 65535 f \n", offsets.Count + 1));
                for (int i = 0; i < offsets.Count; i++)
                    writeStr(string.Format(CultureInfo.InvariantCulture, "{0:0000000000} 00000 n \n", offsets[i]));
                writeStr(string.Format(CultureInfo.InvariantCulture, "trailer\n<< /Size {0} /Root 1 0 R >>\nstartxref\n{1}\n%%EOF\n", offsets.Count + 1, xrefPos));
            }
        }

        private static void DrawGridOverlay(Graphics g, Box2 wb, int imgW, int imgH, Func<double, double, PointF> toScreen)
        {
            double rawStep = Math.Max(wb.Width, wb.Height) / 10.0;
            double mag = Math.Pow(10.0, Math.Floor(Math.Log10(Math.Max(1.0, rawStep))));
            double norm = rawStep / mag;
            double step = (norm <= 2.0 ? 2.0 : (norm <= 5.0 ? 5.0 : 10.0)) * mag;

            using (Pen gp = new Pen(Color.FromArgb(226, 234, 244), 1.0f))
            using (SolidBrush lb = new SolidBrush(Color.FromArgb(100, 116, 139)))
            using (Font rf = new Font("Consolas", 10.0f, FontStyle.Regular))
            {
                for (double x = Math.Ceiling(wb.MinX / step) * step; x <= wb.MaxX; x += step)
                {
                    PointF pt = toScreen(x, wb.MaxY), pb = toScreen(x, wb.MinY);
                    g.DrawLine(gp, pt.X, pt.Y, pb.X, pb.Y);
                    g.DrawString(string.Format("X={0:0.#}", x), rf, lb, pb.X - 22, Math.Min(imgH - 20, pb.Y + 5));
                }
                for (double y = Math.Ceiling(wb.MinY / step) * step; y <= wb.MaxY; y += step)
                {
                    PointF pl = toScreen(wb.MinX, y), pr = toScreen(wb.MaxX, y);
                    g.DrawLine(gp, pl.X, pl.Y, pr.X, pr.Y);
                    g.DrawString(string.Format("Y={0:0.#}", y), rf, lb, Math.Max(4, pl.X - 62), pl.Y - 8);
                }
            }
        }

        private static void DrawSingleEntity(Graphics g, CadCanvas cv, CadEntity ent, double pxPerUnit, Func<double, double, PointF> toScreen)
        {
            using (Pen pen = CreatePenForLayer(cv, ent.Layer, pxPerUnit))
            {
                CadLine ln = ent as CadLine;
                if (ln != null)
                {
                    g.DrawLine(pen, toScreen(ln.Start.X, ln.Start.Y), toScreen(ln.End.X, ln.End.Y));
                    return;
                }

                CadPolyline pl = ent as CadPolyline;
                if (pl != null && pl.Vertices.Count >= 2)
                {
                    int n = pl.Vertices.Count + (pl.Closed ? 1 : 0);
                    PointF[] pts = new PointF[n];
                    for (int i = 0; i < pl.Vertices.Count; i++)
                        pts[i] = toScreen(pl.Vertices[i].X, pl.Vertices[i].Y);
                    if (pl.Closed) pts[n - 1] = pts[0];

                    float cw = pl.ConstantWidth > 0.001 ? Math.Min(5.2f, Math.Max(pen.Width, (float)(pl.ConstantWidth * pxPerUnit))) : pen.Width;
                    if (cw > pen.Width + 0.2f)
                    {
                        using (Pen tp = new Pen(pen.Color, cw) { LineJoin = LineJoin.Miter })
                            g.DrawLines(tp, pts);
                    }
                    else
                    {
                        g.DrawLines(pen, pts);
                    }
                    return;
                }

                CadCircle cir = ent as CadCircle;
                if (cir != null)
                {
                    float rPx = (float)(cir.Radius * pxPerUnit);
                    if (rPx >= 0.4f)
                    {
                        PointF sc = toScreen(cir.Center.X, cir.Center.Y);
                        g.DrawEllipse(pen, sc.X - rPx, sc.Y - rPx, rPx * 2f, rPx * 2f);
                    }
                    return;
                }

                CadArc arc = ent as CadArc;
                if (arc != null)
                {
                    double sweep = arc.EndRad - arc.StartRad;
                    while (sweep <= 0) sweep += 2.0 * Math.PI;
                    int steps = 28;
                    PointF[] pts = new PointF[steps + 1];
                    for (int i = 0; i <= steps; i++)
                    {
                        double a = arc.StartRad + sweep * i / steps;
                        pts[i] = toScreen(arc.Center.X + arc.Radius * Math.Cos(a), arc.Center.Y + arc.Radius * Math.Sin(a));
                    }
                    g.DrawLines(pen, pts);
                    return;
                }

                CadSolidArrow arr = ent as CadSolidArrow;
                if (arr != null)
                {
                    double dx = arr.Tip.X - arr.BaseCenter.X, dy = arr.Tip.Y - arr.BaseCenter.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len > 1e-6)
                    {
                        double nx = -dy / len, ny = dx / len;
                        PointF[] tri = new PointF[]
                        {
                            toScreen(arr.Tip.X, arr.Tip.Y),
                            toScreen(arr.BaseCenter.X + nx * arr.HalfWidth, arr.BaseCenter.Y + ny * arr.HalfWidth),
                            toScreen(arr.BaseCenter.X - nx * arr.HalfWidth, arr.BaseCenter.Y - ny * arr.HalfWidth)
                        };
                        using (SolidBrush sb = new SolidBrush(pen.Color))
                            g.FillPolygon(sb, tri);
                    }
                    return;
                }

                CadBlockInsert ins = ent as CadBlockInsert;
                if (ins != null && !string.IsNullOrEmpty(ins.BlockName) && cv.Blocks.ContainsKey(ins.BlockName))
                {
                    CadBlockDef def = cv.Blocks[ins.BlockName];
                    double cs = Math.Cos(ins.RotationRad), sn = Math.Sin(ins.RotationRad);
                    for (int k = 0; k < def.Entities.Count; k++)
                    {
                        CadEntity child = def.Entities[k].Clone();
                        if (child.Layer == "0") child.Layer = ins.Layer;
                        child.Scale(new Pt2(0, 0), ins.ScaleFactor);
                        child.Rotate(new Pt2(0, 0), ins.RotationRad);
                        child.Translate(ins.Position.X, ins.Position.Y);
                        DrawSingleEntity(g, cv, child, pxPerUnit, toScreen);
                    }
                    return;
                }

                CadText txt = ent as CadText;
                if (txt != null && !string.IsNullOrEmpty(txt.Content))
                {
                    float fPx = (float)Math.Max(7.0, txt.Height * pxPerUnit * 0.96);
                    PointF sp = toScreen(txt.Position.X, txt.Position.Y);
                    float rotDeg = (float)(-txt.RotationRad * 180.0 / Math.PI);

                    using (Font font = CreateFont(fPx))
                    using (SolidBrush br = new SolidBrush(pen.Color))
                    using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                    {
                        sf.Alignment = txt.Align == "center" ? StringAlignment.Center : (txt.Align == "right" ? StringAlignment.Far : StringAlignment.Near);
                        sf.LineAlignment = txt.Align == "center" ? StringAlignment.Center : StringAlignment.Far;

                        GraphicsState st = g.Save();
                        g.TranslateTransform(sp.X, sp.Y);
                        if (Math.Abs(rotDeg) > 0.1f) g.RotateTransform(rotDeg);
                        g.ScaleTransform(0.84f, 1.0f);
                        g.DrawString(txt.Content, font, br, 0f, 0f, sf);
                        g.Restore(st);
                    }
                }
            }
        }

        private static Pen CreatePenForLayer(string layer, double pxPerUnit)
        {
            // 已保留向后兼容重负荷入口
            return CreatePenForLayer(null, layer, pxPerUnit);
        }

        private static Pen CreatePenForLayer(CadCanvas cv, string layer, double pxPerUnit)
        {
            double refUnit = pxPerUnit < 0.2 ? (pxPerUnit * 100.0) : pxPerUnit;
            Color col = Color.FromArgb(20, 24, 28);
            int lw100 = 25;
            if (cv != null && cv.Layers.ContainsKey(layer))
                lw100 = cv.Layers[layer].LineweightMm100;
            float w = Math.Max(1.05f, (float)((lw100 / 100.0) * refUnit * 1.15));
            float[] dash = null;

            if (layer == "粗实线" || layer == "墙体线" || layer == "图框标题栏")
            {
                col = Color.FromArgb(12, 15, 20);
                w = Math.Max(2.1f, (float)((lw100 / 100.0) * refUnit * 1.15));
            }
            else if (layer == "工艺主物料线")
            {
                col = Color.FromArgb(12, 62, 128);
                w = Math.Max(2.5f, (float)((lw100 / 100.0) * refUnit * 1.2));
            }
            else if (layer == "辅物料管线" || layer == "门窗构件")
            {
                col = Color.FromArgb(14, 116, 144);
                w = Math.Max(1.5f, (float)((lw100 / 100.0) * refUnit * 1.15));
            }
            else if (layer == "细点画线" || layer == "定位轴线")
            {
                col = Color.FromArgb(185, 28, 28);
                w = Math.Max(1.0f, (float)(0.18 * refUnit));
                dash = new float[] { 12f, 4f, 2f, 4f };
            }
            else if (layer == "虚线" || layer == "仪表控制线")
            {
                col = layer == "仪表控制线" ? Color.FromArgb(161, 98, 7) : Color.FromArgb(146, 64, 14);
                w = Math.Max(1.1f, (float)(0.22 * refUnit));
                dash = new float[] { 6f, 3.5f };
            }
            else if (layer == "尺寸标注")
            {
                col = Color.FromArgb(21, 115, 55);
                w = Math.Max(1.1f, (float)(0.22 * refUnit));
            }
            else if (layer == "剖面线")
            {
                col = Color.FromArgb(95, 102, 112);
                w = Math.Max(0.95f, (float)(0.16 * refUnit));
            }

            Pen p = new Pen(col, Math.Min(w, 4.6f));
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            if (dash != null) p.DashPattern = dash;
            return p;
        }

        private static Font CreateFont(float px)
        {
            try { return new Font("FangSong", px, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch { return new Font("Microsoft YaHei", px, FontStyle.Regular, GraphicsUnit.Pixel); }
        }

        private static bool SegHitsBox(Pt2 a, Pt2 b, Box2 box)
        {
            Box2 sb = new Box2(a.X, a.Y, b.X, b.Y);
            if (!sb.Intersects(box)) return false;
            if (a.X >= box.MinX && a.X <= box.MaxX && a.Y >= box.MinY && a.Y <= box.MaxY) return true;
            if (b.X >= box.MinX && b.X <= box.MaxX && b.Y >= box.MinY && b.Y <= box.MaxY) return true;

            Pt2 c00 = new Pt2(box.MinX, box.MinY), c10 = new Pt2(box.MaxX, box.MinY);
            Pt2 c11 = new Pt2(box.MaxX, box.MaxY), c01 = new Pt2(box.MinX, box.MaxY);
            return CrossSeg(a, b, c00, c10) || CrossSeg(a, b, c10, c11) || CrossSeg(a, b, c11, c01) || CrossSeg(a, b, c01, c00);
        }

        private static bool CrossSeg(Pt2 p1, Pt2 p2, Pt2 p3, Pt2 p4)
        {
            double d1 = Cr(p3, p4, p1), d2 = Cr(p3, p4, p2), d3 = Cr(p1, p2, p3), d4 = Cr(p1, p2, p4);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        private static double Cr(Pt2 a, Pt2 b, Pt2 c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }
    }
}
