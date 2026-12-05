using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPilot.Core.Standards
{
    /// <summary>
    /// Native DWG hygiene sanitizer: cleans summary properties and third-party XData,
    /// normalizes layers to GB/T names, and centers the active viewport extents.
    /// </summary>
    public static class NativeSanitizer
    {
        public static Dictionary<string, object> SanitizeDatabase(Database db, string authorName = "", string titleText = "")
        {
            int normalizedLayers = 0;
            int cleanedXData = 0;
            double extMinX = 0, extMinY = 0, extMaxX = 420, extMaxY = 297;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // 1. 清洗文档摘要属性，消除任何非人工软件标记
                DatabaseSummaryInfoBuilder builder = new DatabaseSummaryInfoBuilder(db.SummaryInfo);
                builder.Comments = string.Empty;
                builder.Keywords = string.Empty;
                builder.HyperlinkBase = string.Empty;
                if (!string.IsNullOrEmpty(titleText))
                    builder.Title = titleText;
                if (!string.IsNullOrEmpty(authorName))
                {
                    builder.Author = authorName;
                    builder.LastSavedBy = authorName;
                }
                builder.CustomPropertyTable.Clear();
                db.SummaryInfo = builder.ToDatabaseSummaryInfo();

                // 2. 扫描模型空间图元：清理非 Autodesk 原生 XData 并计算真实几何包围盒
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                bool hasExt = false;
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;

                foreach (ObjectId id in ms)
                {
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;

                    string mappedLayer = GbStandardManager.ResolveLayerName(ent.Layer);
                    if (!string.Equals(mappedLayer, ent.Layer, StringComparison.Ordinal))
                    {
                        GbStandardManager.EnsureLayer(db, tr, mappedLayer);
                        ent.UpgradeOpen();
                        ent.Layer = mappedLayer;
                        normalizedLayers++;
                    }

                    // 保留 ACAD 内部注册应用，清除任何第三方脚本残留的 XData
                    if (ent.XData != null)
                    {
                        ResultBuffer rb = ent.XData;
                        TypedValue[] vals = rb.AsArray();
                        for (int i = 0; i < vals.Length; i++)
                        {
                            if (vals[i].TypeCode == (int)DxfCode.ExtendedDataRegAppName)
                            {
                                string app = Convert.ToString(vals[i].Value);
                                if (!string.IsNullOrEmpty(app) && !app.StartsWith("ACAD", StringComparison.OrdinalIgnoreCase))
                                {
                                    ent.UpgradeOpen();
                                    ent.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, app));
                                    cleanedXData++;
                                }
                            }
                        }
                    }

                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        if (ext.MinPoint.X < minX) minX = ext.MinPoint.X;
                        if (ext.MinPoint.Y < minY) minY = ext.MinPoint.Y;
                        if (ext.MaxPoint.X > maxX) maxX = ext.MaxPoint.X;
                        if (ext.MaxPoint.Y > maxY) maxY = ext.MaxPoint.Y;
                        hasExt = true;
                    }
                    catch
                    {
                        // 忽略空文本或无限构造线的包围盒异常
                    }
                }

                // 3. 更新主活动视口 (*Active) 使打开图纸时自动居中满屏显示
                if (hasExt && maxX > minX && maxY > minY)
                {
                    extMinX = minX; extMinY = minY; extMaxX = maxX; extMaxY = maxY;
                    ViewportTable vt = (ViewportTable)tr.GetObject(db.ViewportTableId, OpenMode.ForRead);
                    if (vt.Has("*Active"))
                    {
                        ViewportTableRecord vtr = (ViewportTableRecord)tr.GetObject(vt["*Active"], OpenMode.ForWrite);
                        double w = (maxX - minX) * 1.06;
                        double h = (maxY - minY) * 1.06;
                        vtr.CenterPoint = new Point2d((minX + maxX) * 0.5, (minY + maxY) * 0.5);
                        vtr.Height = Math.Max(10.0, h);
                        vtr.Width = Math.Max(10.0, w);
                    }
                }

                tr.Commit();
            }

            try
            {
                db.UpdateExt(true);
            }
            catch
            {
            }

            Dictionary<string, object> report = new Dictionary<string, object>();
            report["normalizedLayers"] = normalizedLayers;
            report["cleanedXDataCount"] = cleanedXData;
            report["extents"] = new List<object> { Math.Round(extMinX, 2), Math.Round(extMinY, 2), Math.Round(extMaxX, 2), Math.Round(extMaxY, 2) };
            return report;
        }
    }
}
