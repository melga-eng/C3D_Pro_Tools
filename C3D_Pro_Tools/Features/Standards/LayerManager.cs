using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

#if !PUBLIC   // full edition only (see Edition.cs)
[assembly: CommandClass(typeof(C3DProTools.Features.Standards.LayerManager))]
#endif

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// Layer Manager (2026-11-25): every layer with what is on it (model, sheets, inside blocks), whether anything uses it, its
    /// state and properties, its issues (KSIA name, XREF_ once, line weight, look-alike layers); delete unused, merge, rename,
    /// set properties, select the objects, KSIA names. Each change is one transaction (one UNDO). The window only fills the
    /// calls below; C3DPROLAYERMGR runs the same calls with no window (drawing tests).
    /// </summary>
    public sealed class LayerManager
    {
        [CommandMethod("C3DPRO", "LayerManager", CommandFlags.Modal)]
        public void Window() => FormLayerManager.ShowTool();

        /// <summary>
        /// C3DPROLAYERMGR Report | Purge (delete every unused layer) | Merge "a,b=>target" | Weights (nearest allowed width) |
        /// Names (KSIA names: remembered choices and sure suggestions, as Layer names did).
        /// </summary>
        [CommandMethod("C3DPRO", "C3DPROLAYERMGR", CommandFlags.Modal)]
        public void Run()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var kw = new PromptKeywordOptions("\nLayers") { AllowNone = true };
            foreach (string k in new[] { "Report", "Purge", "Merge", "Weights", "Names", "Parts" }) kw.Keywords.Add(k);
            kw.Keywords.Default = "Report";
            PromptResult kr = doc.Editor.GetKeywords(kw);
            if (kr.Status != PromptStatus.OK && kr.Status != PromptStatus.None) return;
            string mode = string.IsNullOrEmpty(kr.StringResult) ? "Report" : kr.StringResult;
            string arg = "";
            if (mode == "Merge" || mode == "Parts")
            {
                PromptResult ar = doc.Editor.GetString(new PromptStringOptions(mode == "Parts" ? "\nParts (search|role|code|presentation|find|replace): " : "\nMerge (layer,layer=>target): ") { AllowSpaces = true });
                if (ar.Status != PromptStatus.OK) return;
                arg = ar.StringResult.Trim();
            }
            var log = new StringBuilder();
            try
            {
                List<LayerFacts> facts = Read(doc);
                if (mode == "Purge") log.AppendLine(Delete(doc, facts.Where(f => LayerManagerRules.CannotDelete(f) == null).Select(f => f.Name).ToList()));
                else if (mode == "Weights") log.AppendLine(FixWeights(doc, facts.Where(f => !f.IsXref).Select(f => f.Name).ToList()));
                else if (mode == "Merge")
                {
                    string[] parts = arg.Split(new[] { "=>" }, StringSplitOptions.None);
                    if (parts.Length != 2) throw new InvalidOperationException($"\"{arg}\" is not layer,layer=>target");
                    log.AppendLine(Merge(doc, facts, parts[0].Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(), parts[1].Trim()));
                }
                else if (mode == "Parts")
                {
                    // Rename parts of the names the search finds (Layer Manager's Rename parts, for drawing tests).
                    string[] a = (arg + "|||||").Split('|');
                    var names = facts.Where(f => !f.IsXref && LayerNames.Matches(f.Name, a[0])).Select(f => f.Name).ToList();
                    var plan = LayerNames.PlanRenames(names, facts.Select(f => f.Name), x => LayerNames.RenamePart(x, a[1], a[2], a[3], a[4], a[5]));
                    foreach (var p in plan.Where(p => p.refused != null)) log.AppendLine($"  refused: {p.from} -> {p.to} ({p.refused})");
                    var go = plan.Where(p => p.refused == null).Select(p => (p.from, p.to)).ToList();
                    log.AppendLine(go.Count == 0 ? "Parts: nothing to rename." : RenameMany(doc, go));
                    foreach (var p in go.Take(10)) log.AppendLine($"  {p.from} -> {p.to}");
                }
                else if (mode == "Names")
                {
                    List<LayerMapRow> rows = DrawingStandards.ScanLayers(doc);
                    log.AppendLine(LayerMap.Apply(doc, rows.Where(r => r.Tick).ToList(), LayerMap.IncludeBlocks()));
                }
                if (mode != "Report") facts = Read(doc);
                Dictionary<string, List<string>> alike = LayerManagerRules.LookAlikes(facts.Where(f => !f.IsXref).Select(f => f.Name));
                log.AppendLine($"{facts.Count} layers: {facts.Count(f => f.Unused)} unused, {facts.Count(f => f.IsXref)} xref, {facts.Count(f => LayerManagerRules.Issues(f, alike).Count > 0)} with issues.");
                foreach (LayerFacts f in facts.Where(f => !f.IsXref))
                {
                    List<string> issues = LayerManagerRules.Issues(f, alike);
                    log.AppendLine($"  {f.Name}: model {f.Model}, sheets {f.Sheets}, blocks {f.InBlocks}{(f.Unused ? ", unused" : "")}, lw {f.LineWeight}" +
                                   (f.CivilUse != null ? ", " + f.CivilUse : "") +
                                   (issues.Count > 0 ? "  [" + string.Join("; ", issues) + "]" : ""));
                }
            }
            catch (System.Exception ex)
            {
                C3DProLogger.Error("C3DPROLAYERMGR failed", ex);
                log.AppendLine($"C3DPROLAYERMGR failed: {ex.Message}.");
            }
            doc.Editor.WriteMessage("\n" + RunReport.Write(log.ToString(), "C3DPROLAYERMGR", mode) + "\n");
        }

        // =====================================================================================
        // Reading
        // =====================================================================================

        internal static List<LayerFacts> Read(Document doc)
        {
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                List<LayerFacts> facts = Read(tr, doc.Database);
                tr.Commit();
                return facts;
            }
        }

        internal static List<LayerFacts> Read(Transaction tr, Database db, CivilStyleLayers civil = null)
        {
            civil ??= CivilStyleLayers.Read(tr, db);
            var template = new HashSet<string>(LayerAudit.TemplateLayers(LayerAudit.TemplatePath()), StringComparer.OrdinalIgnoreCase);
            var model = new Dictionary<ObjectId, int>(); var sheets = new Dictionary<ObjectId, int>(); var blocks = new Dictionary<ObjectId, int>();
            var frozenIn = new Dictionary<ObjectId, int>();
            void Add(Dictionary<ObjectId, int> d, ObjectId id) => d[id] = d.TryGetValue(id, out int n) ? n + 1 : 1;
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId bid in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (!btr.IsLayout && !LayerMap.IsOwnBlock(btr)) continue;
                bool isModel = btr.Name.Equals(BlockTableRecord.ModelSpace, StringComparison.OrdinalIgnoreCase);
                foreach ((ObjectId _, Entity e) in LayerMap.WithAttributes(tr, btr))
                {
                    if (e is Viewport vp && btr.IsLayout)
                    {
                        try { foreach (ObjectId f in vp.GetFrozenLayers()) Add(frozenIn, f); } catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                        // A sheet's own viewports count on their layer (review finding); AutoCAD's sheet viewport does not.
                        if (SheetManager.IsPaperViewport(vp)) continue;
                    }
                    Add(!btr.IsLayout ? blocks : isModel ? model : sheets, e.LayerId);
                }
            }
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var all = new ObjectIdCollection();
            foreach (ObjectId id in lt) all.Add(id);
            var purgeable = new ObjectIdCollection();
            foreach (ObjectId id in all) purgeable.Add(id);
            db.Purge(purgeable);   // what is left could be deleted: nothing uses it
            var unused = new HashSet<ObjectId>(purgeable.Cast<ObjectId>());

            var facts = new List<LayerFacts>();
            foreach (ObjectId id in all)
            {
                var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                string linetype = "";
                try { linetype = (tr.GetObject(l.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord)?.Name ?? ""; } catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                facts.Add(new LayerFacts
                {
                    Name = l.Name, IsXref = l.IsDependent, IsCurrent = db.Clayer == id, IsOff = l.IsOff, IsFrozen = l.IsFrozen, IsLocked = l.IsLocked, Plot = l.IsPlottable,
                    Model = model.TryGetValue(id, out int m) ? m : 0, Sheets = sheets.TryGetValue(id, out int s) ? s : 0, InBlocks = blocks.TryGetValue(id, out int b) ? b : 0,
                    FrozenInViewports = frozenIn.TryGetValue(id, out int fv) ? fv : 0, Unused = unused.Contains(id) && civil.Reason(l.Name) == null,
                    CivilUse = civil.Reason(l.Name),
                    Color = l.Color.IsByAci ? l.Color.ColorIndex.ToString() : l.Color.ColorNameForDisplay, Linetype = linetype, LineWeight = (int)l.LineWeight,
                    Standard = LayerSuggest.IsStandard(l.Name, template),
                });
            }
            return facts.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // =====================================================================================
        // Changes: each one transaction (one UNDO), a line per layer in the report
        // =====================================================================================

        /// <summary>Deletes the layers nothing uses (checked again inside the transaction); the others are listed with why.</summary>
        internal static string Delete(Document doc, List<string> names)
        {
            var log = new StringBuilder();
            var erased = new List<string>();
            Change(doc, (tr, db) =>
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CivilStyleLayers civil = CivilStyleLayers.Read(tr, db);
                var candidates = new ObjectIdCollection();
                var checkedLayers = new List<(ObjectId id, string name)>();
                foreach (string n in names.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!lt.Has(n)) continue;
                    ObjectId id = lt[n];
                    var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    string why = civil.Reason(n) ?? (l.IsDependent ? "an xref's layer" : id == db.Clayer ? "the current layer" :
                        n == "0" || n.Equals("Defpoints", StringComparison.OrdinalIgnoreCase) ? "AutoCAD's own layer" : null);
                    if (why != null) { log.AppendLine($"  {n}: kept ({why})"); continue; }
                    candidates.Add(id);
                    checkedLayers.Add((id, n));
                }
                // One reference search for the whole batch, inside the write transaction.
                db.Purge(candidates);
                var purgeable = new HashSet<ObjectId>(candidates.Cast<ObjectId>());
                foreach ((ObjectId id, string n) in checkedLayers)
                {
                    if (!purgeable.Contains(id))
                    {
                        log.AppendLine($"  {n}: kept (in use)");
                        continue;
                    }
                    var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    l.UpgradeOpen();
                    l.Erase();
                    erased.Add(n);
                    log.AppendLine($"  {n}: deleted");
                }
            });
            return $"Deleted {erased.Count} unused layer(s)." + Environment.NewLine + log;
        }

        /// <summary>
        /// Merges the layers into <paramref name="target"/>: every object (model, sheets, inside the drawing's own blocks,
        /// attributes) moves, and the emptied layers are deleted. The target is the drawing's layer, else the KSIA template's,
        /// else the first layer renamed. One UNDO (the Layer names engine).
        /// </summary>
        internal static string Merge(Document doc, List<LayerFacts> facts, List<string> names, string target)
        {
            target = (target ?? "").Trim();
            List<LayerFacts> sources = facts.Where(f => names.Contains(f.Name, StringComparer.OrdinalIgnoreCase) && !f.Name.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
            string why = LayerManagerRules.CannotMerge(sources, target);
            if (why != null) return "Merge: nothing changed: " + why + ".";
            List<LayerMapRow> rows = sources.Select(f => new LayerMapRow { Layer = f.Name, Target = target, Tick = true, Objects = f.Objects }).ToList();
            return LayerMap.Apply(doc, rows, true);
        }

        internal static string Rename(Document doc, string from, string to)
        {
            to = (to ?? "").Trim();
            string done = null;
            Change(doc, (tr, db) =>
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(from)) throw new InvalidOperationException($"{from} is no longer in the drawing");
                if (lt.Has(to) && !to.Equals(from, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{to} already exists: use Merge");
                SymbolUtilityServices.ValidateSymbolName(to, false);
                var l = (LayerTableRecord)tr.GetObject(lt[from], OpenMode.ForWrite);
                if (l.IsDependent || from == "0" || from.Equals("Defpoints", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{from} cannot be renamed");
                l.Name = to;
                done = $"Renamed {from} to {to}.";
            });
            return done;
        }

        /// <summary>
        /// Renames many layers in one step (one UNDO; all or nothing): first to temporary names, then to the new ones, so a
        /// layer may take a name another one in the list gives up.
        /// </summary>
        internal static string RenameMany(Document doc, IList<(string from, string to)> renames)
        {
            int done = 0;
            Change(doc, (tr, db) =>
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                var moving = new HashSet<string>(renames.Select(r => r.from), StringComparer.OrdinalIgnoreCase);
                var steps = new List<(LayerTableRecord l, string to)>();
                foreach ((string from, string to) in renames)
                {
                    if (!lt.Has(from)) throw new InvalidOperationException($"{from} is no longer in the drawing");
                    SymbolUtilityServices.ValidateSymbolName(to, false);
                    if (lt.Has(to) && !moving.Contains(to)) throw new InvalidOperationException($"{to} already exists: use Merge");
                    var l = (LayerTableRecord)tr.GetObject(lt[from], OpenMode.ForWrite);
                    if (l.IsDependent || from == "0" || from.Equals("Defpoints", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{from} cannot be renamed");
                    steps.Add((l, to));
                }
                int n = 0;
                foreach ((LayerTableRecord l, string _) in steps) l.Name = $"C3DPRO_TMP_{n++}_{Guid.NewGuid():N}".Substring(0, 40);
                foreach ((LayerTableRecord l, string to) in steps) { l.Name = to; done++; }
            });
            return $"Renamed {done} layer(s).";
        }

        /// <summary>Sets a property on each of the layers (xref layers are the other drawing's and are left).</summary>
        internal static string SetProperty(Document doc, List<string> names, string what, Action<LayerTableRecord, Database> set)
        {
            int done = 0;
            Change(doc, (tr, db) =>
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (string n in names.Where(lt.Has))
                {
                    var l = (LayerTableRecord)tr.GetObject(lt[n], OpenMode.ForWrite);
                    if (l.IsDependent) continue;
                    set(l, db);
                    done++;
                }
            });
            return $"{what}: {done} layer(s).";
        }

        /// <summary>Line weights to the nearest allowed width, a tie to the thinner (your rule, 2026-11-25).</summary>
        internal static string FixWeights(Document doc, List<string> names)
        {
            int changed = 0;
            string r = SetProperty(doc, names, "Line weights checked", (l, db) =>
            {
                int now = (int)l.LineWeight, to = StandardRules.NearestLineWeight(now);
                if (to != now) { l.LineWeight = (LineWeight)to; changed++; }
            });
            return $"{changed} line weight(s) set to the nearest allowed width ({r})";
        }

        /// <summary>The objects on these layers in the current space (for selecting them in the drawing).</summary>
        internal static ObjectId[] ObjectsInCurrentSpace(Document doc, List<string> names)
        {
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
                var space = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead);
                ObjectId[] ids = space.Cast<ObjectId>().Where(id => tr.GetObject(id, OpenMode.ForRead) is Entity e && !(e is Viewport vp && SheetManager.IsPaperViewport(vp)) && set.Contains(e.Layer)).ToArray();
                tr.Commit();
                return ids;
            }
        }

        private static void Change(Document doc, Action<Transaction, Database> work)
        {
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                work(tr, doc.Database);
                tr.Commit();
            }
        }
    }
}
