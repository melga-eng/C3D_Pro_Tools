using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace C3DProTools.Features.Standards
{
    internal enum LayerMapScope { All, WholeLayers, ZeroGroups }

    /// <summary>One row of the layer names table: a whole non-standard layer, or one kind of object on layer 0 / Defpoints.</summary>
    internal sealed class LayerMapRow
    {
        public string Layer = "";
        /// <summary>Null for a whole layer; for layer 0 / Defpoints, the kind of object (DXF name) and where it is (model / sheets).</summary>
        public string Kind, Space;
        public int Objects;
        public bool FrozenInViewport, UsedInBlocks;
        public string Target = "", Why = "", CivilUse;
        public bool Tick;
        /// <summary>Remembered key: the layer, or "layer|kind|space" for a group on layer 0 / Defpoints.</summary>
        public string Key => Kind == null ? Layer : $"{Layer}|{Kind}|{Space}";
        public string What => Kind == null ? Layer : $"{Layer}: {Kind} ({Space})";
    }

    /// <summary>
    /// Layer names to the KSIA form: every own layer whose name is not standard, with a suggested layer (bound xref layers back to
    /// their own name; old names to a template layer), and the objects on layer 0 / Defpoints by kind. Only objects drawn in model
    /// and on sheets are moved; inside blocks too when you switch that on (2026-11-25, off by default). Layers frozen in a viewport are left as they are, with their objects (your rule,
    /// 2026-11-23). Choices are remembered for the next drawing.
    /// </summary>
    internal static class LayerMap
    {
        /// <summary>Drawing tests point this at their own file, so a test never reads or writes the user's choices.</summary>
        public const string TestFileVariable = "C3DPRO_LAYERMAP_FILE";

        private static string FilePath => Environment.GetEnvironmentVariable(TestFileVariable) is string t && t.Length > 0 ? t
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "C3DProTools", "LayerMap.json");

        /// <summary>The remembered switch "include objects inside blocks" (kept in the same file; "*" cannot start a layer name).</summary>
        private const string IncludeBlocksKey = "*include objects inside blocks";

        public static bool IncludeBlocks() => Remembered().TryGetValue(IncludeBlocksKey, out string v) && v == "yes";

        public static void SetIncludeBlocks(bool on)
        {
            try
            {
                Dictionary<string, string> map = Remembered();
                if (on) map[IncludeBlocksKey] = "yes"; else map.Remove(IncludeBlocksKey);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { C3DProLogger.Warn("Layer names: the switch could not be remembered", ex); }
        }

        /// <summary>
        /// Block definitions whose contents are taken when "inside blocks" is on: the drawing's own blocks and the copies of dynamic
        /// blocks (*U); never model or sheets, xrefs and their blocks, or the anonymous blocks AutoCAD makes for dimensions, tables
        /// and hatches (rebuilt from their own object).
        /// </summary>
        internal static bool IsOwnBlock(BlockTableRecord b) =>
            !b.IsLayout && !b.IsFromExternalReference && !b.IsDependent &&
            (!b.IsAnonymous || b.Name.StartsWith("*U", StringComparison.OrdinalIgnoreCase));

        public static Dictionary<string, string> Remembered()
        {
            try
            {
                if (File.Exists(FilePath))
                    return new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { C3DProLogger.Warn("Layer names: the remembered choices could not be read", ex); }
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Best effort: the choices applied, kept for the next drawing (a blank target forgets the row).</summary>
        public static void Remember(IEnumerable<LayerMapRow> rows)
        {
            try
            {
                Dictionary<string, string> map = Remembered();
                foreach (LayerMapRow r in rows) { if (string.IsNullOrWhiteSpace(r.Target)) map.Remove(r.Key); else map[r.Key] = r.Target.Trim(); }
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { C3DProLogger.Warn("Layer names: the choices could not be remembered", ex); }
        }

        /// <summary>The table for the drawing: remembered choices ticked, sure suggestions ticked, the rest left for you.</summary>
        public static List<LayerMapRow> Scan(Transaction tr, Database db, List<string> template, Dictionary<string, string> remembered, bool inBlocks = false, CivilStyleLayers civil = null, LayerMapScope scope = LayerMapScope.All)
        {
            if (scope != LayerMapScope.ZeroGroups) civil ??= CivilStyleLayers.Read(tr, db);
            var templateSet = new HashSet<string>(template, StringComparer.OrdinalIgnoreCase);
            LayerSuggest.TemplateIndex meanings = scope == LayerMapScope.ZeroGroups ? null : LayerSuggest.Prepare(template);
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var layers = lt.Cast<ObjectId>().Select(id => (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).ToList();
            var names = layers.Select(l => l.Name).ToList();

            // Objects in model and on sheets per layer (layer 0 / Defpoints by kind); layers used inside blocks; layers frozen in viewports.
            var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var zero = new Dictionary<(string layer, string kind, string space), int>();
            var usedInBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Objects inside the drawing's own blocks, per layer (counted for whole layers that take them: see WholeLayerTakesBlocks).
            var blockCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var frozen = new HashSet<ObjectId>();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId bid in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (btr.IsFromExternalReference || btr.IsDependent) continue;
                string space = !btr.IsLayout ? "blocks" : btr.Name.Equals(BlockTableRecord.ModelSpace, StringComparison.OrdinalIgnoreCase) ? "model" : "sheets";
                bool own = !btr.IsLayout && IsOwnBlock(btr);
                foreach ((ObjectId id, Entity e) in WithAttributes(tr, btr))
                {
                    if (!btr.IsLayout)
                    {
                        usedInBlocks.Add(e.Layer);
                        if (!own) continue;
                        blockCount[e.Layer] = blockCount.TryGetValue(e.Layer, out int b) ? b + 1 : 1;
                        if (!inBlocks) continue;
                    }
                    else if (e is Viewport vp)
                    {
                        try { foreach (ObjectId f in vp.GetFrozenLayers()) frozen.Add(f); } catch (Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                        if (SheetManager.IsPaperViewport(vp)) continue;
                    }
                    if (btr.IsLayout) count[e.Layer] = count.TryGetValue(e.Layer, out int n) ? n + 1 : 1;
                    if (scope != LayerMapScope.WholeLayers && IsZero(e.Layer) && !Regex.IsMatch(id.ObjectClass.DxfName, "^AECC_(NETWORK|PRESSURE_NETWORK|NETWORK_PART_CONNECTOR|GRAPH)", RegexOptions.IgnoreCase))
                    {
                        var k = (e.Layer, KindOf(e, id), space);
                        zero[k] = zero.TryGetValue(k, out int z) ? z + 1 : 1;
                    }
                }
            }

            var rows = new List<LayerMapRow>();
            foreach (LayerTableRecord l in layers)
            {
                if (scope == LayerMapScope.ZeroGroups) break;
                if (l.IsDependent || IsZero(l.Name) || LayerSuggest.IsStandard(l.Name, templateSet)) continue;
                bool withBlocks = WholeLayerTakesBlocks(l.Name, inBlocks);
                var row = new LayerMapRow
                {
                    Layer = l.Name, FrozenInViewport = frozen.Contains(l.ObjectId),
                    Objects = (count.TryGetValue(l.Name, out int n) ? n : 0) + (withBlocks && blockCount.TryGetValue(l.Name, out int b) ? b : 0),
                    UsedInBlocks = usedInBlocks.Contains(l.Name) && !withBlocks, CivilUse = civil.Reason(l.Name),
                };
                if (remembered.TryGetValue(row.Key, out string chosen)) { row.Target = chosen; row.Tick = true; row.Why = "your earlier choice"; }
                else
                {
                    LayerSuggest.Suggestion s = LayerSuggest.Suggest(l.Name, templateSet, names, meanings);
                    row.Target = s?.Target ?? ""; row.Tick = s != null && s.Sure && !string.IsNullOrEmpty(s.Target); row.Why = s?.Why ?? "";
                }
                if (row.FrozenInViewport) { row.Tick = false; row.Why = "frozen in a viewport: left as it is"; }
                if (row.CivilUse != null) row.Why = row.CivilUse + (row.Why.Length > 0 ? "; " + row.Why : "");
                rows.Add(row);
            }
            foreach (KeyValuePair<(string layer, string kind, string space), int> g in zero.OrderByDescending(x => x.Value))
            {
                var row = new LayerMapRow { Layer = g.Key.layer, Kind = g.Key.kind, Space = g.Key.space, Objects = g.Value };
                row.FrozenInViewport = lt.Has(g.Key.layer) && frozen.Contains(lt[g.Key.layer]);
                if (remembered.TryGetValue(row.Key, out string chosen)) { row.Target = chosen; row.Tick = true; row.Why = "your earlier choice"; }
                else if (g.Key.kind == RevisionClouds.Kind && CloudLayer(templateSet) is string cloud && g.Key.space != "blocks")
                { row.Target = cloud; row.Tick = true; row.Why = "revision clouds: the template's clouds layer"; }
                else row.Why = "on " + g.Key.layer + ": you choose" + (g.Key.space == "blocks" ? " (inside blocks, 0 takes the layer of each insert: often on purpose)" : "");
                // Layer 0 / Defpoints frozen in a viewport: its objects stay too (review finding).
                if (row.FrozenInViewport) { row.Tick = false; row.Why = "frozen in a viewport: left as it is"; }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// The entities of a block (model, a sheet or a block definition) and the attributes of the inserts in it: an attribute
        /// belongs to its insert, not to the block's list, and left behind it would keep an old layer alive (review finding).
        /// </summary>
        internal static IEnumerable<(ObjectId id, Entity e)> WithAttributes(Transaction tr, BlockTableRecord btr)
        {
            foreach (ObjectId id in btr)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                yield return (id, e);
                if (e is BlockReference br)
                    foreach (ObjectId a in br.AttributeCollection)
                        if (tr.GetObject(a, OpenMode.ForRead) is AttributeReference ar) yield return (a, ar);
            }
        }
        /// <summary>
        /// The kind a group on layer 0 / Defpoints is listed under: the DXF name, except that a revision cloud (a plain polyline
        /// to AutoCAD) is its own kind, so it can go to the clouds layer without moving other polylines (2026-11-28).
        /// </summary>
        internal static string KindOf(Entity e, ObjectId id)
        {
            if (e is Polyline p && p.NumberOfVertices >= 4)
            {
                try
                {
                    int n = p.NumberOfVertices;
                    var x = new double[n]; var y = new double[n]; var b = new double[n];
                    for (int i = 0; i < n; i++) { var pt = p.GetPoint2dAt(i); x[i] = pt.X; y[i] = pt.Y; b[i] = p.GetBulgeAt(i); }
                    if (RevisionClouds.IsCloud(x, y, b, p.Closed)) return RevisionClouds.Kind;
                }
                catch (Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
            }
            return id.ObjectClass.DxfName;
        }

        /// <summary>The template's layer for revision clouds (KSIA: Z-Zz_10_70_20-A-CloudsAndNotationsN2nil), or null.</summary>
        static string CloudLayer(IEnumerable<string> template) =>
            template.Where(t => t.IndexOf("CloudsAndNotation", StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(t => t.Length).FirstOrDefault()
            ?? template.Where(t => t.IndexOf("Cloud", StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(t => t.Length).FirstOrDefault();


        private static bool IsZero(string layer) => layer == "0" || layer.Equals("Defpoints", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A whole layer takes its objects inside blocks too when you switch that on, and always when it is a bound xref layer
        /// ("drawing$0$layer"): several xrefs often bring the same layer, all going to one XREF_ layer, and their objects sit
        /// inside the bound blocks, so leaving them would keep the old layers as duplicates (your report, 2026-11-25).
        /// </summary>
        private static bool WholeLayerTakesBlocks(string layer, bool inBlocks) => inBlocks || NamePrefix.XrefTarget(layer) != null;

        /// <summary>
        /// Moves the objects of each ticked row (model and sheets only) to its target, one transaction (one UNDO). The target comes
        /// from the drawing, else from the KSIA template; a whole layer whose target is in neither is renamed to it. An emptied old
        /// layer is deleted; one still used inside blocks is kept. Rows frozen in a viewport are never touched.
        /// </summary>
        public static string Apply(Document doc, List<LayerMapRow> chosen, bool inBlocks = false)
        {
            var log = new StringBuilder();
            Database db = doc.Database;
            int moved = 0, renamed = 0, deleted = 0, failed = 0;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CivilStyleLayers civil = CivilStyleLayers.Read(tr, db);
                var template = new HashSet<string>(LayerAudit.TemplateLayers(LayerAudit.TemplatePath()), StringComparer.OrdinalIgnoreCase);
                var emptied = new List<(ObjectId id, LayerMapRow row, int objects, string to)>();
                // The entities of model and sheets once, by layer.
                // With where each one is (model / sheets / blocks), read here: an attribute's owner is its insert, not a space.
                var byLayer = new Dictionary<string, List<(ObjectId id, string space)>>(StringComparer.OrdinalIgnoreCase);
                // And inside the drawing's own blocks (taken by the rows that take them: the switch, or a bound xref layer).
                var inBlockByLayer = new Dictionary<string, List<(ObjectId id, string space)>>(StringComparer.OrdinalIgnoreCase);
                var frozen = new HashSet<ObjectId>();
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId bid in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                    if (!btr.IsLayout && !IsOwnBlock(btr)) continue;
                    string space = !btr.IsLayout ? "blocks" : btr.Name.Equals(BlockTableRecord.ModelSpace, StringComparison.OrdinalIgnoreCase) ? "model" : "sheets";
                    foreach ((ObjectId id, Entity e) in WithAttributes(tr, btr))
                    {
                        if (e is Viewport vp && btr.IsLayout)
                        {
                            try { foreach (ObjectId f in vp.GetFrozenLayers()) frozen.Add(f); } catch (Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                            // A sheet's own viewports go with their layer too (review finding); AutoCAD's sheet viewport never moves.
                            if (SheetManager.IsPaperViewport(vp) || e.Layer == null) continue;
                        }
                        Dictionary<string, List<(ObjectId, string)>> into = btr.IsLayout ? byLayer : inBlockByLayer;
                        if (!into.TryGetValue(e.Layer, out List<(ObjectId, string)> list)) into[e.Layer] = list = new List<(ObjectId, string)>();
                        list.Add((id, space));
                    }
                }
                List<LayerMapRow> todo = chosen.Where(x => x.Tick && !x.FrozenInViewport && !string.IsNullOrWhiteSpace(x.Target)).ToList();
                // A layer that is both a target and moved / renamed itself in the same run: its rows are left (review finding).
                var sources = new HashSet<string>(todo.Where(x => x.Kind == null).Select(x => x.Layer), StringComparer.OrdinalIgnoreCase);
                var targets = new HashSet<string>(todo.Select(x => x.Target.Trim()), StringComparer.OrdinalIgnoreCase);
                foreach (LayerMapRow r in todo)
                {
                    string target = r.Target.Trim();
                    if (target.Equals(r.Layer, StringComparison.OrdinalIgnoreCase)) continue;
                    if (sources.Contains(target) || (r.Kind == null && targets.Contains(r.Layer)))
                    {
                        failed++;
                        log.AppendLine($"  {r.What}: not changed ({(sources.Contains(target) ? target + " is itself moved in this run" : r.Layer + " is also a target in this run")}; apply it on its own)");
                        continue;
                    }
                    // The source checked again here, as the drawing is now: a layer frozen in a viewport since the list was read
                    // would show its objects on that sheet once merged (review finding).
                    if (lt.Has(r.Layer) && frozen.Contains(lt[r.Layer]))
                    {
                        failed++;
                        log.AppendLine($"  {r.What}: not changed ({r.Layer} is frozen in a viewport: its objects would show there)");
                        continue;
                    }
                    if (lt.Has(target) && frozen.Contains(lt[target]))
                    {
                        failed++;
                        log.AppendLine($"  {r.What}: not changed ({target} is frozen in a viewport: its objects would disappear there)");
                        continue;
                    }
                    // One row at a time inside its own nested transaction: a failure leaves that row as it was.
                    using (Transaction one = tr.TransactionManager.StartTransaction())
                    {
                        try
                        {
                            if (!lt.Has(r.Layer)) throw new InvalidOperationException("the layer is no longer in the drawing");
                            var from = (LayerTableRecord)one.GetObject(lt[r.Layer], OpenMode.ForWrite);
                            if (from.IsDependent || r.Kind == null && IsZero(r.Layer))
                                throw new InvalidOperationException("an xref's layer or AutoCAD's own layer cannot be mapped as a whole");
                            bool wasLocked = from.IsLocked;
                            string civilUse = civil.Reason(r.Layer);
                            bool withBlocks = r.Kind == null ? WholeLayerTakesBlocks(r.Layer, inBlocks) : r.Space == "blocks";
                            bool hasObjects = byLayer.TryGetValue(r.Layer, out var onLayer) && onLayer.Count > 0 ||
                                withBlocks && inBlockByLayer.TryGetValue(r.Layer, out var inLayer) && inLayer.Count > 0;
                            if (r.Kind == null && civilUse != null && !hasObjects)
                            {
                                one.Commit();
                                log.AppendLine($"  {r.What}: 0 object(s); old layer kept ({civilUse})");
                                continue;
                            }
                            if (r.Kind == null && !lt.Has(target) && !template.Contains(target))
                            {
                                if (civilUse != null) throw new InvalidOperationException(civilUse + "; its layer name is kept");
                                // Not in the drawing or the template: the layer takes the new name (its objects, blocks and settings go with it).
                                SymbolUtilityServices.ValidateSymbolName(target, false);
                                from.Name = target;
                                one.Commit();
                                renamed++;
                                log.AppendLine($"  {r.What}: renamed to {target}");
                                continue;
                            }
                            var rowLog = new StringBuilder();
                            ObjectId to = lt.Has(target) ? lt[target] : LayerAudit.EnsureTemplateLayer(one, db, target, rowLog);
                            string toName = ((LayerTableRecord)one.GetObject(to, OpenMode.ForRead)).Name;
                            if (wasLocked) from.IsLocked = false;
                            int n = 0;
                            // Model and sheets; inside blocks for a whole layer that takes them, or a group found inside blocks.
                            var none = new List<(ObjectId, string)>();
                            IEnumerable<(ObjectId id, string space)> ids = (byLayer.TryGetValue(r.Layer, out var a) ? a : none)
                                .Concat(withBlocks && inBlockByLayer.TryGetValue(r.Layer, out var b) ? b : none);
                            foreach ((ObjectId id, string space) in ids)
                            {
                                if (r.Kind != null && space != r.Space) continue;
                                var moving = (Entity)one.GetObject(id, OpenMode.ForRead);
                                if (r.Kind != null && !KindOf(moving, id).Equals(r.Kind, StringComparison.OrdinalIgnoreCase)) continue;
                                moving.UpgradeOpen();
                                moving.Layer = toName;
                                n++;
                            }
                            if (wasLocked) from.IsLocked = true;
                            ObjectId sourceId = from.ObjectId;
                            one.Commit();
                            moved += n;
                            log.Append(rowLog);
                            if (r.Kind == null) emptied.Add((sourceId, r, n, toName));
                            else log.AppendLine($"  {r.What}: {n} object(s) to {toName}");
                        }
                        catch (Exception ex)
                        {
                            one.Abort();
                            failed++;
                            log.AppendLine($"  {r.What}: not changed ({ex.Message})");
                        }
                    }
                }
                // All moves have succeeded or rolled back per row. Search references once for all emptied sources,
                // after the moves (checking before them would keep every source that had entities).
                var candidates = new ObjectIdCollection();
                foreach (var item in emptied)
                    if (civil.Reason(item.row.Layer) == null && item.id != db.Clayer) candidates.Add(item.id);
                db.Purge(candidates);
                var purgeable = new HashSet<ObjectId>(candidates.Cast<ObjectId>());
                foreach (var item in emptied)
                {
                    string reason = civil.Reason(item.row.Layer) ?? (item.id == db.Clayer ? "the current layer" :
                        item.row.UsedInBlocks && !WholeLayerTakesBlocks(item.row.Layer, inBlocks) ? "used inside blocks" : "still in use");
                    bool erased = false;
                    if (purgeable.Contains(item.id))
                    {
                        using (Transaction one = db.TransactionManager.StartTransaction())
                        {
                            try
                            {
                                ((LayerTableRecord)one.GetObject(item.id, OpenMode.ForWrite)).Erase();
                                one.Commit();
                                erased = true;
                                deleted++;
                            }
                            catch (Exception ex)
                            {
                                one.Abort();
                                reason = "deletion failed: " + ex.Message;
                            }
                        }
                    }
                    log.AppendLine($"  {item.row.What}: {item.objects} object(s) to {item.to}; old layer " +
                        (erased ? "deleted" : "kept (" + reason + ")"));
                }
                tr.Commit();
            }
            return $"Layer names: {moved} object(s) moved, {renamed} layer(s) renamed, {deleted} old layer(s) deleted, {failed} row(s) failed. UNDO reverses it." +
                   Environment.NewLine + log;
        }
    }
}
