using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;

namespace CadPilot.Core.Engine
{
    /// <summary>
    /// 存量复杂图纸分层空间语义场景树提取器：将上万图元压缩为「全局概要 -> 图层与图块字典 -> 4x4 空间网格摘要 -> 按需局部/句柄级详情」。
    /// </summary>
    public static class SceneGraphExtractor
    {
        public static Dictionary<string, object> ExtractOverview(Database db, List<string> selectedHandles = null)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            Dictionary<string, int> byLayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> byType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<object> keyTexts = new List<object>();
            List<object> blockDefs = new List<object>();

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            int totalEntities = 0;

            List<EntityRecord> records = new List<EntityRecord>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId bId in bt)
                {
                    BlockTableRecord btrDef = (BlockTableRecord)tr.GetObject(bId, OpenMode.ForRead);
                    if (!btrDef.IsLayout && !btrDef.IsAnonymous && !btrDef.Name.StartsWith("*"))
                    {
                        blockDefs.Add(btrDef.Name);
                    }
                }

                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId oid in ms)
                {
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    totalEntities++;

                    string tName = ent.GetType().Name;
                    int tc;
                    byType[tName] = byType.TryGetValue(tName, out tc) ? tc + 1 : 1;

                    int lc;
                    byLayer[ent.Layer] = byLayer.TryGetValue(ent.Layer, out lc) ? lc + 1 : 1;

                    string textVal = ExtractEntityText(ent);
                    if (!string.IsNullOrEmpty(textVal) && keyTexts.Count < 60)
                    {
                        Dictionary<string, object> ti = new Dictionary<string, object>();
                        ti["handle"] = ent.Handle.ToString();
                        ti["text"] = textVal;
                        ti["layer"] = ent.Layer;
                        keyTexts.Add(ti);
                    }

                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        Box2 b = new Box2(ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y);
                        if (b.MinX < minX) minX = b.MinX;
                        if (b.MinY < minY) minY = b.MinY;
                        if (b.MaxX > maxX) maxX = b.MaxX;
                        if (b.MaxY > maxY) maxY = b.MaxY;
                        records.Add(new EntityRecord
                        {
                            Handle = ent.Handle.ToString(),
                            TypeName = tName,
                            Layer = ent.Layer,
                            Bounds = b,
                            Text = textVal
                        });
                    }
                    catch
                    {
                    }
                }

                // 若当前用户已在 AutoCAD 中框选了图元，直接附带精确详情
                if (selectedHandles != null && selectedHandles.Count > 0)
                {
                    root["activeSelection"] = InspectEntitiesInternal(db, tr, ms, selectedHandles, null, 100);
                }

                tr.Commit();
            }

            if (totalEntities == 0 || maxX <= minX)
            {
                minX = 0; minY = 0; maxX = 420; maxY = 297;
            }

            root["totalEntities"] = totalEntities;
            root["extents"] = new List<object> { Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(maxX, 2), Math.Round(maxY, 2) };
            root["width"] = Math.Round(maxX - minX, 2);
            root["height"] = Math.Round(maxY - minY, 2);

            Dictionary<string, object> layerObj = new Dictionary<string, object>();
            foreach (KeyValuePair<string, int> kv in byLayer) layerObj[kv.Key] = kv.Value;
            root["layers"] = layerObj;

            Dictionary<string, object> typeObj = new Dictionary<string, object>();
            foreach (KeyValuePair<string, int> kv in byType) typeObj[kv.Key] = kv.Value;
            root["entityTypes"] = typeObj;

            root["blockDefinitions"] = blockDefs;
            root["keyTexts"] = keyTexts;

            // 构建 4x4 空间分区摘要
            List<object> sectors = new List<object>();
            double cellW = Math.Max(1.0, (maxX - minX) / 4.0);
            double cellH = Math.Max(1.0, (maxY - minY) / 4.0);
            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    Box2 sBox = new Box2(minX + c * cellW, minY + r * cellH, minX + (c + 1) * cellW, minY + (r + 1) * cellH);
                    int count = 0;
                    List<object> sampleTexts = new List<object>();
                    List<object> sampleHandles = new List<object>();
                    for (int k = 0; k < records.Count; k++)
                    {
                        if (sBox.Intersects(records[k].Bounds))
                        {
                            count++;
                            if (!string.IsNullOrEmpty(records[k].Text) && sampleTexts.Count < 6)
                                sampleTexts.Add(records[k].Text);
                            if (sampleHandles.Count < 8)
                                sampleHandles.Add(records[k].Handle);
                        }
                    }
                    if (count > 0)
                    {
                        Dictionary<string, object> sec = new Dictionary<string, object>();
                        sec["sector"] = string.Format("R{0}C{1}", r + 1, c + 1);
                        sec["bounds"] = new List<object> { Math.Round(sBox.MinX, 1), Math.Round(sBox.MinY, 1), Math.Round(sBox.MaxX, 1), Math.Round(sBox.MaxY, 1) };
                        sec["entityCount"] = count;
                        sec["texts"] = sampleTexts;
                        sec["sampleHandles"] = sampleHandles;
                        sectors.Add(sec);
                    }
                }
            }
            root["spatialSectors"] = sectors;
            return root;
        }

        public static Dictionary<string, object> InspectRegionOrHandles(Database db, Dictionary<string, object> query)
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            List<object> rawHandles = JsonAccessor.Arr(query, "handles");
            List<string> handles = new List<string>();
            for (int i = 0; i < rawHandles.Count; i++)
                handles.Add(Convert.ToString(rawHandles[i], CultureInfo.InvariantCulture));

            Box2? window = null;
            Dictionary<string, object> winObj = JsonAccessor.Obj(query, "window");
            if (winObj != null)
            {
                window = new Box2(
                    JsonAccessor.Num(winObj, "minX", -1e9),
                    JsonAccessor.Num(winObj, "minY", -1e9),
                    JsonAccessor.Num(winObj, "maxX", 1e9),
                    JsonAccessor.Num(winObj, "maxY", 1e9));
            }

            int maxItems = Math.Max(10, Math.Min(500, JsonAccessor.Int(query, "limit", 150)));
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                res["entities"] = InspectEntitiesInternal(db, tr, ms, handles, window, maxItems);
                tr.Commit();
            }
            res["success"] = true;
            return res;
        }

        private static List<object> InspectEntitiesInternal(
            Database db,
            Transaction tr,
            BlockTableRecord ms,
            List<string> handles,
            Box2? window,
            int limit)
        {
            List<object> list = new List<object>();

            if (handles != null && handles.Count > 0)
            {
                for (int i = 0; i < handles.Count && list.Count < limit; i++)
                {
                    long hv;
                    if (!long.TryParse(handles[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hv))
                        continue;
                    ObjectId oid;
                    if (db.TryGetObjectId(new Handle(hv), out oid) && !oid.IsNull && !oid.IsErased)
                    {
                        Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                        if (ent != null) list.Add(SerializeEntityDetail(ent, tr));
                    }
                }
                return list;
            }

            foreach (ObjectId oid in ms)
            {
                if (list.Count >= limit) break;
                Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (window.HasValue)
                {
                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        Box2 eb = new Box2(ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y);
                        if (!window.Value.Intersects(eb)) continue;
                    }
                    catch { continue; }
                }
                list.Add(SerializeEntityDetail(ent, tr));
            }
            return list;
        }

        private static Dictionary<string, object> SerializeEntityDetail(Entity ent, Transaction tr)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["handle"] = ent.Handle.ToString();
            d["type"] = ent.GetType().Name;
            d["layer"] = ent.Layer;

            try
            {
                Extents3d ext = ent.GeometricExtents;
                d["bounds"] = new List<object>
                {
                    Math.Round(ext.MinPoint.X, 2), Math.Round(ext.MinPoint.Y, 2),
                    Math.Round(ext.MaxPoint.X, 2), Math.Round(ext.MaxPoint.Y, 2)
                };
            }
            catch { }

            Line ln = ent as Line;
            if (ln != null)
            {
                d["start"] = new List<object> { Math.Round(ln.StartPoint.X, 2), Math.Round(ln.StartPoint.Y, 2) };
                d["end"] = new List<object> { Math.Round(ln.EndPoint.X, 2), Math.Round(ln.EndPoint.Y, 2) };
                d["length"] = Math.Round(ln.Length, 2);
                return d;
            }

            Circle cir = ent as Circle;
            if (cir != null)
            {
                d["center"] = new List<object> { Math.Round(cir.Center.X, 2), Math.Round(cir.Center.Y, 2) };
                d["radius"] = Math.Round(cir.Radius, 2);
                return d;
            }

            Arc arc = ent as Arc;
            if (arc != null)
            {
                d["center"] = new List<object> { Math.Round(arc.Center.X, 2), Math.Round(arc.Center.Y, 2) };
                d["radius"] = Math.Round(arc.Radius, 2);
                d["startAngleDeg"] = Math.Round(arc.StartAngle * 180.0 / Math.PI, 1);
                d["endAngleDeg"] = Math.Round(arc.EndAngle * 180.0 / Math.PI, 1);
                return d;
            }

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                d["vertexCount"] = pl.NumberOfVertices;
                d["closed"] = pl.Closed;
                List<object> vpts = new List<object>();
                int cap = Math.Min(pl.NumberOfVertices, 16);
                for (int i = 0; i < cap; i++)
                {
                    Point2d p = pl.GetPoint2dAt(i);
                    vpts.Add(new List<object> { Math.Round(p.X, 2), Math.Round(p.Y, 2) });
                }
                d["sampleVertices"] = vpts;
                return d;
            }

            BlockReference br = ent as BlockReference;
            if (br != null)
            {
                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                d["blockName"] = btr != null ? btr.Name : "";
                d["position"] = new List<object> { Math.Round(br.Position.X, 2), Math.Round(br.Position.Y, 2) };
                return d;
            }

            string txt = ExtractEntityText(ent);
            if (!string.IsNullOrEmpty(txt))
                d["text"] = txt;

            return d;
        }

        private static string ExtractEntityText(Entity ent)
        {
            DBText dbt = ent as DBText;
            if (dbt != null) return dbt.TextString;
            MText mt = ent as MText;
            if (mt != null) return mt.Text;
            Dimension dim = ent as Dimension;
            if (dim != null)
            {
                return !string.IsNullOrEmpty(dim.DimensionText) && dim.DimensionText != "<>"
                    ? dim.DimensionText
                    : Math.Round(dim.Measurement, 2).ToString(CultureInfo.InvariantCulture);
            }
            return null;
        }

        private struct EntityRecord
        {
            public string Handle;
            public string TypeName;
            public string Layer;
            public Box2 Bounds;
            public string Text;
        }
    }
}
