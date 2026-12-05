using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPilot.Core.Models;
using CadPilot.Core.Standards;

namespace CadPilot.Core.Engine
{
    /// <summary>
    /// 存量图纸手术刀级微操与外部 DWG 图块库克隆导入引擎。
    /// </summary>
    public static class SurgicalEditor
    {
        public static Dictionary<string, object> ApplyOperations(Database db, Dictionary<string, object> request)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            List<Dictionary<string, object>> ops = JsonAccessor.ObjArr(request, "operations");
            int modifiedCount = 0;
            int createdCount = 0;
            int deletedCount = 0;
            List<object> opLogs = new List<object>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                for (int i = 0; i < ops.Count; i++)
                {
                    Dictionary<string, object> op = ops[i];
                    string action = JsonAccessor.Str(op, "action", "").ToLowerInvariant();
                    List<ObjectId> targets = ResolveTargets(db, tr, ms, op);

                    if (action == "move")
                    {
                        Pt2 delta = JsonAccessor.Pt(op, "delta", 0, 0);
                        Matrix3d mat = Matrix3d.Displacement(new Vector3d(delta.X, delta.Y, 0));
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForWrite) as Entity;
                            if (ent != null) { ent.TransformBy(mat); modifiedCount++; }
                        }
                        opLogs.Add(string.Format("move: {0} entities shifted by ({1},{2})", targets.Count, delta.X, delta.Y));
                    }
                    else if (action == "copy")
                    {
                        Pt2 delta = JsonAccessor.Pt(op, "delta", 20, 0);
                        Matrix3d mat = Matrix3d.Displacement(new Vector3d(delta.X, delta.Y, 0));
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForRead) as Entity;
                            if (ent == null) continue;
                            Entity clone = ent.GetTransformedCopy(mat);
                            ms.AppendEntity(clone);
                            tr.AddNewlyCreatedDBObject(clone, true);
                            createdCount++;
                        }
                        opLogs.Add(string.Format("copy: {0} entities duplicated", targets.Count));
                    }
                    else if (action == "rotate")
                    {
                        Pt2 basePt = JsonAccessor.Pt(op, "basePoint", 0, 0);
                        double angleRad = JsonAccessor.Num(op, "angle", 90.0) * Math.PI / 180.0;
                        Matrix3d mat = Matrix3d.Rotation(angleRad, Vector3d.ZAxis, new Point3d(basePt.X, basePt.Y, 0));
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForWrite) as Entity;
                            if (ent != null) { ent.TransformBy(mat); modifiedCount++; }
                        }
                        opLogs.Add(string.Format("rotate: {0} entities rotated", targets.Count));
                    }
                    else if (action == "scale")
                    {
                        Pt2 basePt = JsonAccessor.Pt(op, "basePoint", 0, 0);
                        double factor = Math.Max(0.001, JsonAccessor.Num(op, "factor", 1.0));
                        Matrix3d mat = Matrix3d.Scaling(factor, new Point3d(basePt.X, basePt.Y, 0));
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForWrite) as Entity;
                            if (ent != null) { ent.TransformBy(mat); modifiedCount++; }
                        }
                        opLogs.Add(string.Format("scale: {0} entities scaled by {1}", targets.Count, factor));
                    }
                    else if (action == "mirror")
                    {
                        Pt2 p1 = JsonAccessor.Pt(op, "axisStart", 0, 0);
                        Pt2 p2 = JsonAccessor.Pt(op, "axisEnd", 0, 100);
                        bool eraseSource = JsonAccessor.Bool(op, "eraseSource", false);
                        Line3d mirrorLine = new Line3d(new Point3d(p1.X, p1.Y, 0), new Point3d(p2.X, p2.Y, 0));
                        Matrix3d mat = Matrix3d.Mirroring(mirrorLine);
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], eraseSource ? OpenMode.ForWrite : OpenMode.ForRead) as Entity;
                            if (ent == null) continue;
                            if (eraseSource)
                            {
                                ent.TransformBy(mat);
                                modifiedCount++;
                            }
                            else
                            {
                                Entity clone = ent.GetTransformedCopy(mat);
                                ms.AppendEntity(clone);
                                tr.AddNewlyCreatedDBObject(clone, true);
                                createdCount++;
                            }
                        }
                        opLogs.Add(string.Format("mirror: {0} entities processed", targets.Count));
                    }
                    else if (action == "array_rect")
                    {
                        int rows = Math.Max(1, JsonAccessor.Int(op, "rows", 2));
                        int cols = Math.Max(1, JsonAccessor.Int(op, "columns", 2));
                        double rowSpacing = JsonAccessor.Num(op, "rowSpacing", 30.0);
                        double colSpacing = JsonAccessor.Num(op, "columnSpacing", 30.0);
                        for (int r = 0; r < rows; r++)
                        {
                            for (int c = 0; c < cols; c++)
                            {
                                if (r == 0 && c == 0) continue;
                                Matrix3d mat = Matrix3d.Displacement(new Vector3d(c * colSpacing, r * rowSpacing, 0));
                                for (int k = 0; k < targets.Count; k++)
                                {
                                    Entity ent = tr.GetObject(targets[k], OpenMode.ForRead) as Entity;
                                    if (ent == null) continue;
                                    Entity clone = ent.GetTransformedCopy(mat);
                                    ms.AppendEntity(clone);
                                    tr.AddNewlyCreatedDBObject(clone, true);
                                    createdCount++;
                                }
                            }
                        }
                        opLogs.Add(string.Format("array_rect: {0}x{1} generated", rows, cols));
                    }
                    else if (action == "array_polar")
                    {
                        Pt2 center = JsonAccessor.Pt(op, "center", 0, 0);
                        int count = Math.Max(2, JsonAccessor.Int(op, "count", 6));
                        double fillAngle = JsonAccessor.Num(op, "fillAngle", 360.0);
                        double stepRad = (fillAngle / count) * Math.PI / 180.0;
                        Point3d cpt = new Point3d(center.X, center.Y, 0);
                        for (int idx = 1; idx < count; idx++)
                        {
                            Matrix3d mat = Matrix3d.Rotation(idx * stepRad, Vector3d.ZAxis, cpt);
                            for (int k = 0; k < targets.Count; k++)
                            {
                                Entity ent = tr.GetObject(targets[k], OpenMode.ForRead) as Entity;
                                if (ent == null) continue;
                                Entity clone = ent.GetTransformedCopy(mat);
                                ms.AppendEntity(clone);
                                tr.AddNewlyCreatedDBObject(clone, true);
                                createdCount++;
                            }
                        }
                        opLogs.Add(string.Format("array_polar: {0} items generated", count));
                    }
                    else if (action == "offset")
                    {
                        double dist = JsonAccessor.Num(op, "distance", 5.0);
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Curve curve = tr.GetObject(targets[k], OpenMode.ForRead) as Curve;
                            if (curve == null) continue;
                            try
                            {
                                DBObjectCollection offsets = curve.GetOffsetCurves(dist);
                                foreach (DBObject obj in offsets)
                                {
                                    Entity newEnt = obj as Entity;
                                    if (newEnt != null)
                                    {
                                        ms.AppendEntity(newEnt);
                                        tr.AddNewlyCreatedDBObject(newEnt, true);
                                        createdCount++;
                                    }
                                }
                            }
                            catch
                            {
                            }
                        }
                        opLogs.Add(string.Format("offset: {0} curves offset by {1}", targets.Count, dist));
                    }
                    else if (action == "modify_properties")
                    {
                        string newLayer = JsonAccessor.Str(op, "layer", "");
                        int newColor = JsonAccessor.Int(op, "colorIndex", 0);
                        if (!string.IsNullOrEmpty(newLayer))
                        {
                            newLayer = GbStandardManager.ResolveLayerName(newLayer);
                            GbStandardManager.EnsureLayer(db, tr, newLayer);
                        }
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForWrite) as Entity;
                            if (ent == null) continue;
                            if (!string.IsNullOrEmpty(newLayer)) ent.Layer = newLayer;
                            if (newColor > 0 && newColor <= 255)
                                ent.Color = Color.FromColorIndex(ColorMethod.ByAci, (short)newColor);
                            modifiedCount++;
                        }
                        opLogs.Add(string.Format("modify_properties: {0} entities updated", targets.Count));
                    }
                    else if (action == "modify_text")
                    {
                        string findStr = JsonAccessor.Str(op, "find", "");
                        string replaceStr = JsonAccessor.Str(op, "replaceWith", "");
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForWrite) as Entity;
                            DBText dbt = ent as DBText;
                            if (dbt != null)
                            {
                                dbt.TextString = string.IsNullOrEmpty(findStr) ? replaceStr : dbt.TextString.Replace(findStr, replaceStr);
                                modifiedCount++;
                                continue;
                            }
                            MText mt = ent as MText;
                            if (mt != null)
                            {
                                mt.Contents = string.IsNullOrEmpty(findStr) ? replaceStr : mt.Contents.Replace(findStr, replaceStr);
                                modifiedCount++;
                                continue;
                            }
                            Dimension dim = ent as Dimension;
                            if (dim != null)
                            {
                                dim.DimensionText = replaceStr;
                                modifiedCount++;
                            }
                        }
                        opLogs.Add(string.Format("modify_text: {0} text entities updated", targets.Count));
                    }
                    else if (action == "delete" || action == "erase")
                    {
                        for (int k = 0; k < targets.Count; k++)
                        {
                            Entity ent = tr.GetObject(targets[k], OpenMode.ForWrite) as Entity;
                            if (ent != null && !ent.IsErased) { ent.Erase(true); deletedCount++; }
                        }
                        opLogs.Add(string.Format("delete: {0} entities erased", targets.Count));
                    }
                }

                tr.Commit();
            }

            result["success"] = true;
            result["modifiedCount"] = modifiedCount;
            result["createdCount"] = createdCount;
            result["deletedCount"] = deletedCount;
            result["operationLogs"] = opLogs;
            return result;
        }

        /// <summary>
        /// 从外部 .dwg 文件或图块文件夹无损克隆命名块（或将外部图纸整体作为新块定义）至当前图纸，并返回参数化索引清单。
        /// </summary>
        public static Dictionary<string, object> ImportBlockLibrary(Database targetDb, string sourcePath, string blockNameOverride = "")
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            List<object> imported = new List<object>();

            List<string> files = new List<string>();
            if (File.Exists(sourcePath) && sourcePath.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
            {
                files.Add(sourcePath);
            }
            else if (Directory.Exists(sourcePath))
            {
                files.AddRange(Directory.GetFiles(sourcePath, "*.dwg", SearchOption.TopDirectoryOnly));
            }
            else
            {
                res["success"] = false;
                res["error"] = "Source DWG path does not exist: " + sourcePath;
                return res;
            }

            for (int f = 0; f < files.Count; f++)
            {
                string dwgFile = files[f];
                try
                {
                    using (Database srcDb = new Database(false, true))
                    {
                        srcDb.ReadDwgFile(dwgFile, FileOpenMode.OpenForReadAndAllShare, true, null);
                        srcDb.CloseInput(true);

                        ObjectIdCollection userBlockIds = new ObjectIdCollection();
                        List<string> discoveredNames = new List<string>();

                        using (Transaction srcTr = srcDb.TransactionManager.StartTransaction())
                        {
                            BlockTable srcBt = (BlockTable)srcTr.GetObject(srcDb.BlockTableId, OpenMode.ForRead);
                            foreach (ObjectId bId in srcBt)
                            {
                                BlockTableRecord btr = (BlockTableRecord)srcTr.GetObject(bId, OpenMode.ForRead);
                                if (!btr.IsLayout && !btr.IsAnonymous && !btr.IsFromExternalReference && !btr.Name.StartsWith("*"))
                                {
                                    userBlockIds.Add(bId);
                                    discoveredNames.Add(btr.Name);
                                }
                            }
                            srcTr.Commit();
                        }

                        if (userBlockIds.Count > 0)
                        {
                            IdMapping mapping = new IdMapping();
                            srcDb.WblockCloneObjects(userBlockIds, targetDb.BlockTableId, mapping, DuplicateRecordCloning.Replace, false);
                            for (int b = 0; b < discoveredNames.Count; b++)
                                imported.Add(InspectBlockDefinition(targetDb, discoveredNames[b], dwgFile));
                        }
                        else
                        {
                            // 若外部 DWG 直接画在模型空间中，则整图作为图块插入定义表
                            string blkName = !string.IsNullOrEmpty(blockNameOverride) && files.Count == 1
                                ? blockNameOverride
                                : Path.GetFileNameWithoutExtension(dwgFile);
                            targetDb.Insert(blkName, srcDb, true);
                            imported.Add(InspectBlockDefinition(targetDb, blkName, dwgFile));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Dictionary<string, object> errItem = new Dictionary<string, object>();
                    errItem["sourceFile"] = dwgFile;
                    errItem["error"] = ex.Message;
                    imported.Add(errItem);
                }
            }

            res["success"] = true;
            res["importedCount"] = imported.Count;
            res["blocks"] = imported;
            return res;
        }

        private static Dictionary<string, object> InspectBlockDefinition(Database db, string blkName, string sourceFile)
        {
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["blockName"] = blkName;
            info["sourceFile"] = Path.GetFileName(sourceFile);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (bt.Has(blkName))
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bt[blkName], OpenMode.ForRead);
                    List<object> attrs = new List<object>();
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    int entCount = 0;

                    foreach (ObjectId eid in btr)
                    {
                        Entity ent = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        entCount++;
                        AttributeDefinition ad = ent as AttributeDefinition;
                        if (ad != null && !ad.Constant) attrs.Add(ad.Tag);
                        try
                        {
                            Extents3d ext = ent.GeometricExtents;
                            if (ext.MinPoint.X < minX) minX = ext.MinPoint.X;
                            if (ext.MinPoint.Y < minY) minY = ext.MinPoint.Y;
                            if (ext.MaxPoint.X > maxX) maxX = ext.MaxPoint.X;
                            if (ext.MaxPoint.Y > maxY) maxY = ext.MaxPoint.Y;
                        }
                        catch { }
                    }
                    info["entityCount"] = entCount;
                    info["attributeTags"] = attrs;
                    if (maxX > minX)
                    {
                        info["width"] = Math.Round(maxX - minX, 2);
                        info["height"] = Math.Round(maxY - minY, 2);
                    }
                }
                tr.Commit();
            }
            return info;
        }

        private static List<ObjectId> ResolveTargets(Database db, Transaction tr, BlockTableRecord ms, Dictionary<string, object> op)
        {
            List<ObjectId> ids = new List<ObjectId>();
            List<object> rawHandles = JsonAccessor.Arr(op, "handles");
            for (int i = 0; i < rawHandles.Count; i++)
            {
                string hStr = Convert.ToString(rawHandles[i], CultureInfo.InvariantCulture);
                long hVal;
                if (long.TryParse(hStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hVal))
                {
                    ObjectId oid;
                    if (db.TryGetObjectId(new Handle(hVal), out oid) && !oid.IsNull && !oid.IsErased)
                        ids.Add(oid);
                }
            }

            if (ids.Count > 0) return ids;

            // 支持按图层或空间窗口框选目标图元
            string layerFilter = JsonAccessor.Str(op, "layerFilter", "");
            Dictionary<string, object> window = JsonAccessor.Obj(op, "window");
            if (string.IsNullOrEmpty(layerFilter) && window == null)
                return ids;

            Box2 winBox = window != null
                ? new Box2(JsonAccessor.Num(window, "minX", -1e9), JsonAccessor.Num(window, "minY", -1e9),
                           JsonAccessor.Num(window, "maxX", 1e9), JsonAccessor.Num(window, "maxY", 1e9))
                : new Box2(-1e9, -1e9, 1e9, 1e9);

            foreach (ObjectId oid in ms)
            {
                Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (!string.IsNullOrEmpty(layerFilter) &&
                    !string.Equals(ent.Layer, layerFilter, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(ent.Layer, GbStandardManager.ResolveLayerName(layerFilter), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (window != null)
                {
                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        Box2 eb = new Box2(ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y);
                        if (!winBox.Contains(eb, 1.0)) continue;
                    }
                    catch { continue; }
                }
                ids.Add(oid);
            }

            return ids;
        }
    }
}
