using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.DatabaseServices;

namespace C3DProTools.Features.Standards
{
    /// <summary>The style names tool's settings: the rule, and for a batch the drawings and the output folder. Also its remembered settings.</summary>
    internal sealed class StyleNamesSettings
    {
        public StyleNameRule Rule { get; set; } = new StyleNameRule();
        /// <summary>False: report only (prefixes and the plan). True: change the drawing (or save the batch copies).</summary>
        public bool Apply { get; set; }
        /// <summary>Batch: drawings to process. Empty with no folder: the current drawing.</summary>
        public List<string> Files { get; set; } = new List<string>();
        public string Folder { get; set; } = "";
        public bool IncludeSubfolders { get; set; }
        /// <summary>Batch: where the renamed copies are saved; the drawings themselves are never changed.</summary>
        public string OutputFolder { get; set; } = "";
        public int WindowWidth { get; set; } = 1100;
        public int WindowHeight { get; set; } = 760;

        [JsonIgnore] public bool IsBatch => (Files?.Count ?? 0) > 0 || !string.IsNullOrWhiteSpace(Folder);

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static StyleNamesSettings Load(string path)
        {
            StyleNamesSettings s = JsonSerializer.Deserialize<StyleNamesSettings>(File.ReadAllText(path), Json) ?? new StyleNamesSettings();
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            string Full(string p) => string.IsNullOrWhiteSpace(p) ? "" : Path.GetFullPath(p, dir);
            s.Files = (s.Files ?? new List<string>()).Select(Full).Where(p => p.Length > 0).ToList();
            s.Folder = Full(s.Folder);
            s.OutputFolder = Full(s.OutputFolder);
            s.Rule ??= new StyleNameRule();
            return s;
        }

        private static string RememberedPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "C3DProTools", "StyleNames.json");

        /// <summary>The window's last settings; a file that cannot be read gives the defaults.</summary>
        public static StyleNamesSettings Remembered()
        {
            try { if (File.Exists(RememberedPath)) return Load(RememberedPath); }
            catch (Exception ex) { C3DProLogger.Warn("Style names: the remembered settings could not be read", ex); }
            return new StyleNamesSettings();
        }

        public void Remember()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RememberedPath));
                File.WriteAllText(RememberedPath, JsonSerializer.Serialize(this, Json));
            }
            catch (Exception ex) { C3DProLogger.Warn("Style names: the settings could not be remembered", ex); }
        }

        public List<string> DrawingFiles()
        {
            List<string> files = new List<string>(Files ?? new List<string>());
            if (!string.IsNullOrWhiteSpace(Folder) && Directory.Exists(Folder))
                files.AddRange(Directory.EnumerateFiles(Folder, "*.dwg", IncludeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                    .Where(f => !Path.GetFileName(f).StartsWith(".c3dpro-", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            return files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>A drawing's styles, their plan and the way back from a plan line to the drawing's style.</summary>
    internal sealed class StyleNamesPlan
    {
        public StyleSession Session;
        public List<StyleNameEntry> Entries = new List<StyleNameEntry>();
        public Dictionary<StyleNameEntry, StyleItem> Items = new Dictionary<StyleNameEntry, StyleItem>();
        public List<StyleNameDecision> Decisions = new List<StyleNameDecision>();
        public StyleNameRule Rule;

        public int Count(StyleNameAct act) => Decisions.Count(d => d.Act == act);
        public int LooksDifferent => Decisions.Count(d => d.LooksDifferent);
    }

    /// <summary>
    /// Style names on a drawing (the current one, or one read in the background for a batch): the prefixes, the plan and the
    /// change. Merges go first (each moves its users to the kept style, then removes the emptied one), then every rename and
    /// suffix in one all-or-nothing step.
    /// </summary>
    internal static class StyleNames
    {
        /// <summary>Every style of the session as the name rules see it (no look yet).</summary>
        public static List<StyleNameEntry> Entries(StyleSession session, Dictionary<StyleNameEntry, StyleItem> map = null)
        {
            List<StyleNameEntry> entries = new List<StyleNameEntry>();
            foreach (StyleItem i in session.Items)
            {
                StyleNameEntry e = new StyleNameEntry
                {
                    Id = i.Id.Handle.ToString(),
                    Collection = i.CollectionKey,
                    Category = i.FullCategory,
                    Kind = i.TypeName,
                    Name = i.Name,
                    Uses = i.Uses,
                    Child = i.IsChild,
                    Parent = i.IsChild ? i.ParentId.Handle.ToString() : "",
                    // A name with "|" belongs to an attached xref: it comes from that drawing and cannot be renamed here.
                    Protected = i.Protected || i.Name.IndexOf('|') >= 0
                };
                entries.Add(e);
                if (map != null) map[e] = i;
            }
            return entries;
        }

        /// <summary>The plan for a drawing whose session is loaded (styles and references scanned). Looks are compared for clash groups only.</summary>
        public static StyleNamesPlan Plan(StyleSession session, StyleNameRule rule)
        {
            CheckRule(rule);
            StyleNamesPlan plan = new StyleNamesPlan { Session = session, Rule = rule };
            plan.Entries = Entries(session, plan.Items);
            List<StyleNameDecision> first = StyleNameRules.Plan(plan.Entries, rule);
            HashSet<StyleNameEntry> grouped = new HashSet<StyleNameEntry>();
            foreach (StyleNameDecision d in first.Where(d => d.Group.Length > 0))
            {
                grouped.Add(d.Item);
                if (d.Into != null) grouped.Add(d.Into);
            }
            if (grouped.Count > 0)
            {
                using (Transaction tr = session.Db.TransactionManager.StartTransaction())
                {
                    foreach (StyleNameEntry e in grouped)
                    {
                        try { e.Look = StyleLook.Of(tr, tr.GetObject(plan.Items[e].Id, OpenMode.ForRead)); }
                        catch (Exception ex) { C3DProLogger.Warn($"Style names: the look of {e.Name} could not be read", ex); e.Look = null; }
                    }
                    tr.Commit();
                }
            }
            plan.Decisions = StyleNameRules.Plan(plan.Entries, rule);
            return plan;
        }

        /// <summary>
        /// Refuses a new prefix or suffix that no style name can hold (AutoCAD's name rules), before anything changes: a failed
        /// rename after the merges would leave the change half done (review finding 1).
        /// </summary>
        public static void CheckRule(StyleNameRule rule)
        {
            foreach (var (what, text) in new[] { ("prefix", rule.NewPrefix), ("suffix", rule.WhenDifferent == DifferentLook.KeepWithSuffix ? rule.Suffix : "") })
            {
                if (string.IsNullOrEmpty(text)) continue;
                try { SymbolUtilityServices.ValidateSymbolName("A" + text + "A", false); }
                catch (Exception) { throw new ArgumentException($"The {what} '{text}' has characters a style name cannot hold."); }
            }
        }

        /// <summary>Changes the drawing as the plan says. The caller locks the document (current drawing) or owns the database (batch).</summary>
        public static OpResult Apply(StyleNamesPlan plan, Action<string> status = null)
        {
            status ??= _ => { };
            StyleSession session = plan.Session;
            OpResult result = new OpResult("Style names");
            List<StyleNameDecision> merges = plan.Decisions.Where(d => d.Act == StyleNameAct.Merge).ToList();
            HashSet<StyleNameEntry> withParent = new HashSet<StyleNameEntry>(StyleNameRules.GoneWithParent(plan.Entries, plan.Decisions));
            List<(string from, string to)> dimFamilies = new List<(string, string)>();
            List<string> mergedDims = merges.Where(d => d.Item.Kind == nameof(DimStyleTableRecord)).Select(d => d.Item.Name).ToList();
            HashSet<ObjectId> notMerged = new HashSet<ObjectId>();
            if (merges.Count > 0)
            {
                status($"Merging {merges.Count} style(s)...");
                List<KeyValuePair<StyleItem, StyleItem>> pairs = merges
                    .Select(d => new KeyValuePair<StyleItem, StyleItem>(plan.Items[d.Item], plan.Items[d.Into])).ToList();
                OpResult merged = StyleOperations.Merge(session, pairs);
                session.Reload();
                bool dimRemoved = false;
                foreach (StyleNameDecision d in merges)
                {
                    StyleItem still = session.Find(plan.Items[d.Item].Id);
                    // AutoCAD keeps a dimension style while its family members ("NAME$0"...) exist: those go first, then the style.
                    if (still != null && d.Item.Kind == nameof(DimStyleTableRecord) && still.EntityUsers.Count == 0
                        && RemoveDimStyle(session.Db, still.Id, d.Item.Name, result))
                    {
                        still = null;
                        dimRemoved = true;
                    }
                    if (still == null) { result.Changed++; result.Log.Add($"Merged: {d.Item.Category} | {d.Item.Name} -> {d.Into.Name} ({d.Why})"); }
                    else
                    {
                        // Its objects moved; it stays because something the tool cannot change still names it (a Civil 3D setting).
                        notMerged.Add(still.Id);
                        result.Skipped++;
                        result.Log.Add($"Not removed: {d.Item.Category} | {d.Item.Name}: its objects moved to {d.Into.Name}, but it is still named by " +
                                       $"{StyleOperations.Describe(still)}; it keeps its name");
                    }
                }
                if (dimRemoved) session.Reload();
                if (merged.Failed > 0) result.Log.AddRange(merged.Log.Where(l => l.Contains("rolled back")));
                foreach (StyleNameEntry c in withParent)
                    if (session.Find(plan.Items[c].Id) == null) result.Log.Add($"Removed with its parent: {c.Category} | {c.Name}");
            }

            // Renames and suffixes, against the styles as they are now. A group whose merge did not happen keeps its other
            // names as they were, and a rename that would clash with a style still there is skipped, not forced.
            List<KeyValuePair<StyleItem, string>> names = new List<KeyValuePair<StyleItem, string>>();
            foreach (StyleNameDecision d in plan.Decisions.Where(d => d.Act != StyleNameAct.Merge))
            {
                StyleItem now = session.Find(plan.Items[d.Item].Id);
                if (now == null)
                {
                    if (withParent.Contains(d.Item)) continue;
                    result.Failed++;
                    result.Log.Add($"Not renamed: {d.Item.Name} is no longer in the drawing");
                    continue;
                }
                names.Add(new KeyValuePair<StyleItem, string>(now, d.NewName));
                if (d.Item.Kind == nameof(DimStyleTableRecord)) dimFamilies.Add((d.Item.Name, d.NewName));
            }
            if (names.Count > 0)
            {
                status($"Renaming {names.Count} style(s)...");
                List<PlannedRename> renames = StyleOperations.PlanNames(session.Items, names);
                foreach (PlannedRename p in renames.Where(p => p.Problem.Length > 0))
                    result.Log.Add($"Not renamed: {p.Item.FullCategory} | {p.OldValue} -> {p.NewValue}: {p.Problem}");
                result.Skipped += renames.Count(p => p.Problem.Length > 0);
                OpResult renamed = StyleOperations.ApplyRenames(session.Db, renames, false);
                if (renamed.Changed > 0)
                    foreach (PlannedRename p in renames.Where(p => p.Problem.Length == 0))
                        result.Log.Add($"Renamed: {p.Item.FullCategory} | {p.OldValue} -> {p.NewValue}");
                result.Changed += renamed.Changed;
                result.Failed += renamed.Failed;
                if (renamed.Failed > 0) result.Log.AddRange(renamed.Log);
                if (renamed.Failed == 0) DimFamilies(session.Db, renamed.Changed > 0 ? dimFamilies : new List<(string, string)>(), mergedDims, result);
                session.Reload();
            }
            else if (mergedDims.Count > 0) DimFamilies(session.Db, dimFamilies, mergedDims, result);
            return result;
        }

        /// <summary>A merged dimension style that stayed only for its family members: they and it are removed when Purge agrees.</summary>
        private static bool RemoveDimStyle(Database db, ObjectId style, string name, OpResult result)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DimStyleTable table = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                ObjectIdCollection members = new ObjectIdCollection();
                foreach (ObjectId id in table)
                    if (((DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name.StartsWith(name + "$", StringComparison.OrdinalIgnoreCase)) members.Add(id);
                int count = members.Count;
                db.Purge(members);
                if (members.Count != count) { tr.Abort(); return false; }
                foreach (ObjectId id in members)
                {
                    DimStyleTableRecord r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                    result.Log.Add($"Removed with its dimension style: {r.Name}");
                    r.Erase();
                }
                ObjectIdCollection parent = new ObjectIdCollection { style };
                db.Purge(parent);
                if (parent.Count == 0) { tr.Abort(); return false; }
                tr.GetObject(style, OpenMode.ForWrite).Erase();
                tr.Commit();
                return true;
            }
        }

        /// <summary>
        /// A dimension style's family members ("NAME$0" linear, "$2" angular, "$3" diameter, "$4" radius, "$6" ordinate, "$7"
        /// leader) are separate records named after it (review finding 4): renamed with it, and removed with a merged one when
        /// Purge says nothing uses them.
        /// </summary>
        private static void DimFamilies(Database db, List<(string from, string to)> renamed, List<string> merged, OpResult result)
        {
            if (renamed.Count == 0 && merged.Count == 0) return;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DimStyleTable table = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                List<(DimStyleTableRecord rec, string name)> all = new List<(DimStyleTableRecord, string)>();
                foreach (ObjectId id in table)
                {
                    DimStyleTableRecord r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    all.Add((r, r.Name));
                }
                foreach (var (from, to) in renamed)
                    foreach (var (rec, name) in all.Where(a => a.name.StartsWith(from + "$", StringComparison.OrdinalIgnoreCase)))
                    {
                        string member = to + name.Substring(from.Length);
                        if (table.Has(member)) { result.Log.Add($"Dimension family member {name} not renamed: {member} exists"); continue; }
                        rec.UpgradeOpen();
                        rec.Name = member;
                        result.Log.Add($"Renamed with its dimension style: {name} -> {member}");
                    }
                ObjectIdCollection orphans = new ObjectIdCollection();
                foreach (string m in merged)
                    foreach (var (rec, _) in all.Where(a => a.name.StartsWith(m + "$", StringComparison.OrdinalIgnoreCase))) orphans.Add(rec.ObjectId);
                if (orphans.Count > 0)
                {
                    db.Purge(orphans);
                    foreach (ObjectId id in orphans)
                    {
                        DimStyleTableRecord r = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                        result.Log.Add($"Removed with its dimension style: {r.Name}");
                        r.Erase();
                    }
                }
                tr.Commit();
            }
        }

        /// <summary>One line per decision for the report and the drawing test.</summary>
        public static string Line(StyleNameDecision d) =>
            $"{d.Act} | {d.Item.Category} | {d.Item.Name} -> " + (d.Act == StyleNameAct.Merge ? $"into {d.Into.Name} as {d.NewName}" : d.NewName)
            + $" | uses {d.Item.Uses}" + (d.LooksDifferent ? " | LOOKS DIFFERENT" : "") + (d.Why.Length > 0 ? " | " + d.Why : "");

        /// <summary>The styles of a drawing that is not open, read for their names only (no references scanned): fast, for the batch's prefix step.</summary>
        public static List<StyleNameEntry> ReadNames(string path)
        {
            Database previous = HostApplicationServices.WorkingDatabase;
            using (Database db = new Database(false, true))
            {
                try
                {
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase = db;
                    _ = Autodesk.Civil.ApplicationServices.CivilDocument.GetCivilDocument(db).Styles;
                    StyleSession session = new StyleSession(db);
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        session.Items = StyleCatalog.Build(db, tr);
                        tr.Commit();
                    }
                    return Entries(session);
                }
                finally { HostApplicationServices.WorkingDatabase = previous; }
            }
        }
    }

    /// <summary>What one drawing of a batch got.</summary>
    internal sealed class StyleNamesFileResult
    {
        public string File = "", Output = "", Status = "";
        public int Renamed, Merged, Suffixed, LooksDifferent, NotDone, StylesBefore, StylesAfter;
        public List<string> Lines = new List<string>();
        public string Summary() =>
            $"{Path.GetFileName(File)} | {Status} | renamed {Renamed} | merged {Merged} | suffixed {Suffixed} | looks different {LooksDifferent} | not done {NotDone} | styles {StylesBefore} -> {StylesAfter}"
            + (Output.Length > 0 ? " | " + Output : "");
    }

    /// <summary>The batch: each drawing read in the background, changed by the same rule, saved as a copy in the output folder.</summary>
    internal static class StyleNamesBatch
    {
        public static IEnumerable<StyleNamesFileResult> Run(StyleNamesSettings settings, Action<string> status = null, Func<bool> stop = null)
        {
            List<string> files = settings.DrawingFiles();
            if (files.Count == 0) throw new ArgumentException("Choose at least one drawing.");
            if (string.IsNullOrWhiteSpace(settings.OutputFolder)) throw new ArgumentException("Choose the output folder.");
            BatchTargetPlan targets = BatchTargets.Plan(files, settings.OutputFolder);
            if (!targets.Ok) throw new ArgumentException(string.Join(Environment.NewLine, targets.Problems));
            foreach (string path in files)
            {
                if (stop?.Invoke() == true) yield break;
                bool open = Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager
                    .Cast<Autodesk.AutoCAD.ApplicationServices.Document>()
                    .Any(d => string.Equals(Path.GetFullPath(d.Name), path, StringComparison.OrdinalIgnoreCase));
                yield return open
                    ? new StyleNamesFileResult { File = path, Status = "Skipped: open in Civil 3D (close it first)" }
                    : Process(path, targets.Targets[path], settings.Rule, settings.Apply, status);
            }
        }

        /// <summary>One drawing: read, plan, change, check, save the copy. A drawing is never saved when a step failed.</summary>
        public static StyleNamesFileResult Process(string path, string target, StyleNameRule rule, bool apply, Action<string> status)
        {
            StyleNamesFileResult r = new StyleNamesFileResult { File = path };
            status ??= _ => { };
            string staging = null;
            Database previous = HostApplicationServices.WorkingDatabase;
            using (Database db = new Database(false, true))
            {
                try
                {
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase = db;
                    _ = Autodesk.Civil.ApplicationServices.CivilDocument.GetCivilDocument(db).Styles;
                    StyleBatchIntegrity before = StyleBatchIntegrity.Read(db);
                    StyleSession session = new StyleSession(db);
                    status($"{Path.GetFileName(path)}: reading styles...");
                    session.Reload();
                    r.StylesBefore = session.Items.Count;
                    StyleNamesPlan plan = StyleNames.Plan(session, rule);
                    r.LooksDifferent = plan.LooksDifferent;
                    r.Lines.AddRange(plan.Decisions.Select(StyleNames.Line));
                    if (!apply)
                    {
                        r.Renamed = plan.Count(StyleNameAct.Rename);
                        r.Merged = plan.Count(StyleNameAct.Merge);
                        r.Suffixed = plan.Count(StyleNameAct.Suffix);
                        r.StylesAfter = r.StylesBefore;
                        r.Status = "Planned (nothing saved)";
                        return r;
                    }
                    OpResult done = StyleNames.Apply(plan, s => status($"{Path.GetFileName(path)}: {s}"));
                    r.Lines.Add("--- result");
                    r.Lines.AddRange(done.Log);
                    r.Merged = done.Log.Count(l => l.StartsWith("Merged:", StringComparison.Ordinal));
                    r.Renamed = done.Log.Count(l => l.StartsWith("Renamed:", StringComparison.Ordinal));
                    r.Suffixed = plan.Decisions.Count(d => d.Act == StyleNameAct.Suffix
                        && done.Log.Any(l => l.StartsWith("Renamed:", StringComparison.Ordinal) && l.EndsWith("-> " + d.NewName, StringComparison.Ordinal)));
                    r.Renamed -= r.Suffixed;
                    r.NotDone = done.Failed + done.Skipped;
                    r.StylesAfter = session.Items.Count;
                    if (done.Failed > 0)
                        throw new InvalidOperationException("a change failed, so the copy is not saved: " + string.Join("; ",
                            done.Log.Where(l => l.StartsWith("Not renamed", StringComparison.Ordinal) || l.Contains("rolled back") || l.Contains("failed")).Take(3)));
                    int withParent = done.Log.Count(l => l.StartsWith("Removed with its parent:", StringComparison.Ordinal));
                    if (r.StylesBefore - r.Merged - withParent != r.StylesAfter)
                        throw new InvalidOperationException($"Style count {r.StylesAfter} is not {r.StylesBefore} less {r.Merged} merged and {withParent} removed with a parent; copy not saved.");
                    before.RequirePreserved(StyleBatchIntegrity.Read(db));

                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)), ".c3dpro-" + Guid.NewGuid().ToString("N") + ".dwg");
                    status($"{Path.GetFileName(path)}: saving the copy...");
                    db.SaveAs(staging, DwgVersion.Current);
                    File.Move(staging, target, true);
                    staging = null;
                    r.Output = target;
                    r.Status = r.NotDone > 0 ? "Done, some not done" : "Done";
                }
                catch (Exception ex)
                {
                    r.Status = "Failed: " + ex.Message;
                    r.Output = "";
                }
                finally
                {
                    HostApplicationServices.WorkingDatabase = previous;
                    if (staging != null)
                    {
                        try { File.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
            return r;
        }
    }
}

namespace C3DProTools
{
    internal static partial class StyleOperations
    {
        /// <summary>Renames to set names, checked together (empty, invalid, or a name its collection would hold twice).</summary>
        public static List<PlannedRename> PlanNames(List<StyleItem> all, IEnumerable<KeyValuePair<StyleItem, string>> names)
        {
            List<PlannedRename> plans = names
                .Where(n => !string.Equals(n.Key.Name, n.Value, StringComparison.Ordinal))
                .Select(n => new PlannedRename { Item = n.Key, OldValue = n.Key.Name, NewValue = n.Value }).ToList();
            Validate(all, plans, false);
            return plans;
        }
    }
}
