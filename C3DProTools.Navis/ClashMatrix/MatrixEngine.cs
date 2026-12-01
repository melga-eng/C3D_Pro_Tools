using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace C3DProTools.Navis.ClashMatrix
{
    public sealed class MatrixChange
    {
        public string Action { get; set; }
        public string Kind { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
    }
    public sealed class MatrixIssue
    {
        public string Severity { get; set; }
        public string Item { get; set; }
        public string Message { get; set; }
    }
    public sealed class MatrixBindings
    {
        public Dictionary<string, Guid> Sets { get; } = new Dictionary<string, Guid>(StringComparer.Ordinal);
        public Dictionary<string, Guid> Tests { get; } = new Dictionary<string, Guid>(StringComparer.Ordinal);
        public static string PathFor(string project, string nwf) => Path.Combine(ProjectFiles.DataFolder(project), "State", Path.GetFileName(nwf) + ".xml");
        public static MatrixBindings Read(string path)
        {
            var state = new MatrixBindings(); if (!File.Exists(path)) return state;
            var xml = XDocument.Load(path);
            foreach (var e in xml.Root.Elements())
            {
                var map = e.Name == "Set" ? state.Sets : e.Name == "Test" ? state.Tests : null;
                if (map != null) map.Add((string)e.Attribute("Key"), Guid.Parse((string)e.Attribute("Guid")));
            }
            return state;
        }
        public void Write(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            new XDocument(new XElement("Bindings", Sets.Select(k => new XElement("Set", new XAttribute("Key", k.Key), new XAttribute("Guid", k.Value))), Tests.Select(k => new XElement("Test", new XAttribute("Key", k.Key), new XAttribute("Guid", k.Value))))).Save(temp);
            if (!File.Exists(path)) File.Move(temp, path);
            else
            {
                // Windows indexing can briefly hold this small state file after a preceding Apply.
                for (int attempt = 0; ; attempt++)
                {
                    try { File.Replace(temp, path, null); break; }
                    catch (IOException) when (attempt < 4) { System.Threading.Thread.Sleep(75); }
                }
            }
        }
    }
    public static class MatrixEngine
    {
        public static IEnumerable<ClashTest> Tests(GroupItem group)
        {
            foreach (SavedItem item in group.Children)
                if (item is ClashTest test) yield return test;
                else if (item is GroupItem child) foreach (var t in Tests(child)) yield return t;
        }
        public static IEnumerable<SelectionSet> Sets(GroupItem group)
        {
            foreach (SavedItem item in group.Children)
                if (item is SelectionSet set) yield return set;
                else if (item is GroupItem child) foreach (var s in Sets(child)) yield return s;
        }
        public static Search Search(MatrixSet definition)
        {
            var parsed = SearchPatterns.Parse(definition.Patterns); var search = new Search();
            search.Selection.SelectAll(); search.Locations = SearchLocations.DescendantsAndSelf; search.PruneBelowMatch = true;
            bool first = true;
            foreach (string include in parsed.Includes)
            {
                var group = new List<SearchCondition> { Condition(definition.Property, include) };
                group.AddRange(parsed.ExcludedLayers.Select(p => Condition("LAYER", p).Negate()));
                if (first) { search.SearchConditions.AddRange(group); first = false; } else search.SearchConditions.AddGroup(group);
            }
            return search;
        }
        static SearchCondition Condition(string prop, string pattern)
        {
            string name = prop == "LAYER" ? "LcOaNodeLayer" : prop == "NAME" ? "LcOaSceneBaseUserName" : "LcOaNodeSourceFile";
            return SearchCondition.HasPropertyByName("LcOaNode", name).DisplayStringContains(pattern).IgnoreStringValueCase();
        }
        static T One<T>(IEnumerable<T> values, string label) where T : class
        {
            var list = values.ToList(); if (list.Count > 1) throw new InvalidDataException("Ambiguous existing " + label + ". Rename the duplicate before applying the matrix."); return list.SingleOrDefault();
        }
        static SelectionSet FindSet(Document doc, MatrixSet s, MatrixBindings state)
        {
            if (state.Sets.TryGetValue(s.Key, out Guid guid) && doc.SelectionSets.ResolveGuid(guid) is SelectionSet bound) return bound;
            var parent = SetFolder(doc, s.Folder, false);
            var exact = parent == null ? null : One(parent.Children.OfType<SelectionSet>().Where(x => MatrixDefinition.Stem(x.DisplayName) == MatrixDefinition.Stem(s.Name)), "set " + s.Name);
            if (exact != null) state.Sets[s.Key] = exact.Guid;
            return exact;
        }
        static ClashTest FindTest(Document doc, MatrixTest t, MatrixBindings state)
        {
            var data = doc.GetClash().TestsData;
            if (state.Tests.TryGetValue(t.Id, out Guid guid) && data.ResolveGuid(guid) is ClashTest bound) return bound;
            var test = One(Tests(data.Value.TestsRoot).Where(x => MatrixDefinition.TestStem(x.DisplayName) == MatrixDefinition.TestStem(t.Name)), "test " + t.Name);
            if (test != null) state.Tests[t.Id] = test.Guid;
            return test;
        }
        static SelectionSourceCollection Sources(Document doc, IEnumerable<string> keys, MatrixBindings state)
        {
            var result = new SelectionSourceCollection();
            foreach (string key in keys)
            {
                if (!state.Sets.TryGetValue(key, out Guid guid) || !(doc.SelectionSets.ResolveGuid(guid) is SelectionSet set)) return null;
                result.Add(doc.SelectionSets.CreateSelectionSource(set));
            }
            return result;
        }
        static string FolderPath(Document doc, Guid guid)
        {
            string Walk(GroupItem group, string path)
            {
                foreach (SavedItem child in group.Children)
                {
                    if (child.Guid == guid) return path;
                    if (child is GroupItem folder && !(child is SelectionSet)) { string hit = Walk(folder, path.Length == 0 ? child.DisplayName : path + "/" + child.DisplayName); if (hit != null) return hit; }
                }
                return null;
            }
            return Walk(doc.SelectionSets.RootItem, "");
        }
        static Tuple<GroupItem, int> SetLocation(Document doc, Guid guid)
        {
            Tuple<GroupItem, int> Walk(GroupItem parent)
            {
                for (int i = 0; i < parent.Children.Count; i++)
                {
                    var item = parent.Children[i]; if (item.Guid == guid) return Tuple.Create(parent, i);
                    if (item is GroupItem folder && !(item is SelectionSet)) { var hit = Walk(folder); if (hit != null) return hit; }
                }
                return null;
            }
            return Walk(doc.SelectionSets.RootItem);
        }
        static GroupItem SetFolder(Document doc, string path, bool create)
        {
            GroupItem parent = doc.SelectionSets.RootItem;
            foreach (string part in path.Split('/'))
            {
                if (part.Trim().Length == 0) throw new InvalidDataException("Empty search set folder segment: " + path);
                var next = One(parent.Children.OfType<GroupItem>().Where(g => g.DisplayName == part), "search set folder " + path);
                if (next == null)
                {
                    if (!create) return null;
                    doc.SelectionSets.AddCopy(parent, new FolderItem { DisplayName = part }); next = (GroupItem)parent.Children[parent.Children.Count - 1];
                }
                parent = next;
            }
            return parent;
        }
        public static List<MatrixChange> Preview(Document doc, MatrixDefinition matrix, MatrixBindings state)
        {
            var tests = matrix.Generate(); var changes = new List<MatrixChange>();
            // Bind every existing item first. Preview does not mutate the document or write bindings.
            foreach (var s in matrix.Sets) FindSet(doc, s, state);
            foreach (var t in tests) FindTest(doc, t, state);
            var activeIds = new HashSet<string>(tests.Select(t => t.Id));
            if (state.Tests.Where(k => activeIds.Contains(k.Key)).GroupBy(k => k.Value).Any(g => g.Count() > 1)) throw new InvalidDataException("Two matrix definitions refer to the same existing test. Keep stable keys and unique logical test names.");
            foreach (var s in matrix.Sets)
            {
                var old = FindSet(doc, s, state);
                if (old == null) changes.Add(new MatrixChange { Action = "Add", Kind = "Set", Key = s.Key, Name = s.Name, Detail = s.Patterns });
                else if (!old.HasSearch || !old.Search.ValueEquals(Search(s)) || old.DisplayName != s.Name || FolderPath(doc, old.Guid) != s.Folder)
                    changes.Add(new MatrixChange { Action = "Update", Kind = "Set", Key = s.Key, Name = s.Name, Detail = "Search / name / folder; existing GUID and results retained" });
            }
            foreach (var t in tests)
            {
                var old = FindTest(doc, t, state); var a = Sources(doc, t.SideA, state); var b = Sources(doc, t.SideB, state);
                if (old == null) changes.Add(new MatrixChange { Action = "Add", Kind = "Test", Key = t.Id, Name = t.Name, Detail = (t.Clearance ? "Clearance " : "Hard ") + t.ValueMm + " mm; " + t.Note });
                else if (Different(doc, old, t, a, b)) changes.Add(new MatrixChange { Action = "Update", Kind = "Test", Key = t.Id, Name = t.Name, Detail = "Settings only; results, comments, statuses and groups retained" });
            }
            var desiredTestIds = new HashSet<string>(tests.Select(t => t.Id)); var desiredSetKeys = new HashSet<string>(matrix.Sets.Select(s => s.Key));
            foreach (var kv in state.Tests.Where(k => !desiredTestIds.Contains(k.Key))) if (doc.GetClash().TestsData.ResolveGuid(kv.Value) is ClashTest test) changes.Add(new MatrixChange { Action = "Keep orphan", Kind = "Test", Key = kv.Key, Name = test.DisplayName, Detail = "Removed or disabled in Excel; retained with its review history. It remains runnable in Clash Detective." });
            foreach (var kv in state.Sets.Where(k => !desiredSetKeys.Contains(k.Key))) if (doc.SelectionSets.ResolveGuid(kv.Value) is SelectionSet set) changes.Add(new MatrixChange { Action = "Keep orphan", Kind = "Set", Key = kv.Key, Name = set.DisplayName, Detail = "No longer defined; retained" });
            return changes;
        }
        static bool Different(Document doc, ClashTest old, MatrixTest wanted, SelectionSourceCollection a, SelectionSourceCollection b) => old.DisplayName != wanted.Name || old.TestType != (wanted.Clearance ? ClashTestType.Clearance : ClashTestType.Hard) || Math.Abs(old.Tolerance * UnitConversion.ScaleFactor(doc.Units, Units.Millimeters) - wanted.ValueMm) > .000001 || a == null || b == null || !old.SelectionA.Selection.HasSelectionSources || !old.SelectionB.Selection.HasSelectionSources || !old.SelectionA.Selection.SelectionSources.ValueEquals(a) || !old.SelectionB.Selection.SelectionSources.ValueEquals(b);

        /// <param name="addOnly">Only add what is missing; existing sets and tests stay as they are (the one-time set-up, so a set
        /// edited on the Sets page is never put back).</param>
        public static List<MatrixChange> Apply(Document doc, MatrixDefinition matrix, string project, bool addOnly = false)
        {
            RequireProject(doc, project);
            var state = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName));
            var plan = Preview(doc, matrix, state); // fail preflight on ambiguous identities before any edits.
            var desired = matrix.Generate();
            if (plan.Any(c => c.Action == "Add" || c.Action == "Update"))
            {
                ProjectFiles.Backup(doc.FileName);
                using (var transaction = doc.BeginTransaction("Update Clash Matrix"))
                {
                    foreach (var s in matrix.Sets)
                    {
                        var old = FindSet(doc, s, state);
                        var change = plan.FirstOrDefault(c => c.Kind == "Set" && c.Key == s.Key && c.Action != "Keep orphan");
                        if (change == null || (addOnly && old != null)) continue;
                        var copy = old == null ? new SelectionSet(Search(s)) : (SelectionSet)old.CreateCopy();
                        if (old != null) copy.CopyFrom(Search(s)); copy.DisplayName = s.Name;
                        if (old == null)
                        {
                            var folder = SetFolder(doc, s.Folder, true); doc.SelectionSets.AddCopy(folder, copy);
                            state.Sets[s.Key] = folder.Children[folder.Children.Count - 1].Guid;
                        }
                        else
                        {
                            Guid guid = old.Guid; copy.Guid = guid;
                            var location = SetLocation(doc, guid); doc.SelectionSets.ReplaceWithCopy(location.Item1, location.Item2, copy);
                            if (FolderPath(doc, guid) != s.Folder)
                            {
                                var folder = SetFolder(doc, s.Folder, true); location = SetLocation(doc, guid);
                                doc.SelectionSets.Move(location.Item1, location.Item2, folder, folder.Children.Count);
                            }
                            state.Sets[s.Key] = guid;
                        }
                    }
                    foreach (var t in desired)
                    {
                        var old = FindTest(doc, t, state); var a = Sources(doc, t.SideA, state); var b = Sources(doc, t.SideB, state);
                        if (a == null || b == null) throw new InvalidOperationException("A test selection could not be resolved: " + t.Name);
                        if (old != null && (addOnly || !Different(doc, old, t, a, b))) continue;
                        var copy = old == null ? new ClashTest { MergeComposites = true } : (ClashTest)old.CreateCopy();
                        copy.DisplayName = t.Name; copy.TestType = t.Clearance ? ClashTestType.Clearance : ClashTestType.Hard;
                        copy.Tolerance = t.ValueMm * UnitConversion.ScaleFactor(Units.Millimeters, doc.Units);
                        copy.SelectionA.Selection.CopyFrom(a); copy.SelectionB.Selection.CopyFrom(b);
                        var data = doc.GetClash().TestsData;
                        if (old == null) { data.TestsAddCopy(copy); state.Tests[t.Id] = data.Tests[data.Tests.Count - 1].Guid; }
                        else { Guid guid = old.Guid; data.TestsEditTestFromCopy(old, copy); state.Tests[t.Id] = guid; }
                    }
                    transaction.Commit();
                }
            }
            state.Write(MatrixBindings.PathFor(project, doc.FileName));
            return plan;
        }
        public static void RequireProject(Document doc, string project)
        {
            if (doc == null || doc.IsClear || !string.Equals(Path.GetExtension(doc.FileName), ".nwf", StringComparison.OrdinalIgnoreCase) || !File.Exists(doc.FileName)) throw new InvalidOperationException("Open and save a project NWF first.");
            if (!ProjectFiles.Inside(doc.FileName, project)) throw new InvalidOperationException("The open NWF is outside the chosen clash project folder.");
        }
        public static List<string> Sync(Document doc, string project, IEnumerable<ModelCandidate> source)
        {
            RequireProject(doc, project); var rows = ModelSync.Validate(project, source);
            if (rows.Count == 0) throw new InvalidOperationException("Check the inspected models to update first.");
            string nwf = doc.FileName;
            ProjectFiles.Backup(nwf);
            if (!doc.TrySaveFile(nwf)) throw new IOException("The NWF could not be saved. Model files have not been changed.");
            doc.Clear(); // Navisworks holds NWC/NWD file locks until the document closes.
            List<string> done = null; Exception failure = null;
            try { done = ModelSync.Apply(project, rows); } catch (Exception ex) { failure = ex; }
            try { if (!doc.TryOpenFile(nwf)) throw new IOException("The saved NWF could not be reopened. Open it manually: " + nwf); }
            catch (Exception ex) { failure = failure == null ? ex : new AggregateException("Sync stopped and reopening also failed.", failure, ex); }
            string logFolder = Path.Combine(ProjectFiles.DataFolder(project), "Scan Reports"); Directory.CreateDirectory(logFolder);
            string logPath = Path.Combine(logFolder, "Sync-" + ProjectFiles.Stamp() + ".txt");
            var completed = done ?? (failure as ModelSyncFailure)?.Completed ?? (failure as AggregateException)?.InnerExceptions.OfType<ModelSyncFailure>().FirstOrDefault()?.Completed ?? new List<string>();
            File.WriteAllLines(logPath, completed.Concat(failure == null ? new[] { "NWF reopened." } : new[] { "ERROR: " + failure }));
            if (failure != null) throw new IOException(failure.Message + Environment.NewLine + "Sync report: " + logPath, failure);
            var loaded = new HashSet<string>(doc.Models.Where(m => m.RootItem.Parent == null).Select(m => Path.GetFullPath(m.FileName)), StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                string path = ProjectFiles.SafeDestination(project, row.Destination);
                if (!loaded.Contains(path) && !doc.TryAppendFile(path)) throw new IOException("Copied but could not append the new model: " + path);
            }
            return done;
        }
        public static List<MatrixRunRow> Run(Document doc, MatrixDefinition matrix, string project, MatrixRunOptions options, Action<int, int, string> progress = null, Func<bool> cancelled = null)
        {
            RequireProject(doc, project);
            if ((!options.Hard && !options.Clearance) || options.Priorities.Length == 0 || options.Networks.Count == 0) throw new InvalidDataException("Choose networks, a test type and at least one priority.");
            var state = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName)); var definitions = matrix.Generate();
            var jobs = new List<Tuple<Guid, MatrixTest>>();
            // Only active matrix definitions: removed/disabled orphans are kept but never silently included in a run.
            foreach (var def in definitions)
            {
                var t = FindTest(doc, def, state);
                if (t != null && options.Matches(t.DisplayName, t.TestType == ClashTestType.Clearance)) jobs.Add(Tuple.Create(t.Guid, def));
            }
            if (jobs.Count == 0) throw new InvalidOperationException("No matching tests. Preview / Apply the matrix first, or change the filters.");
            var pending = Preview(doc, matrix, state).Where(c => c.Action == "Add" || c.Action == "Update").ToList();
            if (pending.Count > 0) throw new InvalidOperationException("The workbook and NWF differ. Preview / Apply matrix changes before running.");
            var rows = new List<MatrixRunRow>(); var data = doc.GetClash().TestsData;
            foreach (var job in jobs)
            {
                if (cancelled?.Invoke() == true) break;
                progress?.Invoke(rows.Count, jobs.Count, job.Item2.Name);
                var row = new MatrixRunRow { TestId = job.Item2.Id, Test = job.Item2.Name, Network = job.Item2.Network, Type = job.Item2.Clearance ? "Clearance" : "Hard", ToleranceMm = job.Item2.ValueMm };
                var watch = Stopwatch.StartNew();
                try
                {
                    var test = data.ResolveGuid(job.Item1) as ClashTest ?? throw new InvalidOperationException("Test GUID no longer resolves.");
                    if (test.SelectionA.Selection.GetSelectedItems(doc).Count == 0 || test.SelectionB.Selection.GetSelectedItems(doc).Count == 0) throw new InvalidOperationException("Empty selection side; run Health check.");
                    data.TestsRunTest(test);
                    test = data.ResolveGuid(job.Item1) as ClashTest ?? throw new InvalidOperationException("Test GUID did not resolve after running.");
                    var present = new List<string>();
                    foreach (var r in Results(test))
                    {
                        row.Total++;
                        switch (r.Status) { case ClashResultStatus.New: row.New++; break; case ClashResultStatus.Active: row.Active++; break; case ClashResultStatus.Reviewed: row.Reviewed++; break; case ClashResultStatus.Approved: row.Approved++; break; case ClashResultStatus.Resolved: row.Resolved++; break; }
                        if (r.Status != ClashResultStatus.Resolved) present.Add(r.Guid.ToString("D"));
                    }
                    row.PresentResultIds = string.Join(";", present);
                }
                catch (Exception ex) { row.Error = ex.Message; }
                row.Seconds = watch.Elapsed.TotalSeconds; rows.Add(row);
            }
            progress?.Invoke(rows.Count, jobs.Count, rows.Count == jobs.Count ? "Finished" : "Cancelled between tests");
            return rows;
        }
        // ---------- Run Clash Tests: missing models and the Sets page (2026-11-27, your request) ----------

        /// <summary>Model files in the NWF's folder tree that the NWF does not load (paths relative to that folder).</summary>
        public static List<string> MissingModels(Document doc)
        {
            if (string.IsNullOrEmpty(doc.FileName) || !File.Exists(doc.FileName)) return new List<string>();
            string project = Path.GetDirectoryName(doc.FileName);
            var onDisk = Directory.EnumerateFiles(project, "*.nw?", SearchOption.AllDirectories)
                .Where(p => !p.Equals(doc.FileName, StringComparison.OrdinalIgnoreCase))
                .Select(p => ProjectFiles.Relative(p, project)).Where(ModelFiles.IsModelFile).ToList();
            var loaded = doc.Models.SelectMany(m => new[] { m.FileName, m.SourceFileName });
            return ModelFiles.Missing(project, onDisk, loaded);
        }

        /// <summary>Appends model files (relative to the NWF's folder) to the open model.</summary>
        public static void AppendModels(Document doc, IEnumerable<string> relative)
        {
            string project = Path.GetDirectoryName(doc.FileName);
            doc.AppendFiles(relative.Select(r => Path.Combine(project, r)).ToList());
        }

        /// <summary>One search set as the Sets page shows it.</summary>
        public sealed class SetRow
        {
            public Guid Id { get; set; }
            public string Folder { get; set; } = "";
            public string Set { get; set; } = "";
            /// <summary>SRC (Source file), LAYER or NAME; empty when the set is not a simple search (edit it in Find Items).</summary>
            public string Property { get; set; } = "";
            public string LooksIn { get; set; } = "";
            public string LooksFor { get; set; } = "";
            public string Original { get; set; } = "";
            public bool Editable { get; set; }
            public int Items { get; set; }
            public string Models { get; set; } = "";
            /// <summary>FILE sets (whole model files, NWC Organizer): the exact original values and where the search looks.</summary>
            public List<string> FileValues { get; set; } = new List<string>();
            public SearchLocations Locations { get; set; } = SearchLocations.DescendantsAndSelf;
            /// <summary>
            /// The models a search looks in when it is limited to some (NWC Organizer's area test sides, 2026-12-01): kept
            /// when the text is edited, so a set for North stays in North's models. Null = every model.
            /// </summary>
            public ModelItemCollection Scope { get; set; }
        }

        /// <summary>
        /// A whole-model-file search as NWC Organizer makes it: every item, one OR group per file on the partition file name,
        /// pruned below a match. 2026-11-28: the user wants to drop MV 460203 from the Central MV set.
        /// </summary>
        static Search FileSearch(IList<string> values, SearchLocations locations)
        {
            var search = new Search(); search.Selection.SelectAll(); search.Locations = locations; search.PruneBelowMatch = true;
            bool first = true;
            foreach (string value in values)
            {
                var condition = SearchCondition.HasPropertyByName("LcOaNode", "LcOaPartitionFilename").DisplayStringContains(value).IgnoreStringValueCase();
                if (first) { search.SearchConditions.Add(condition); first = false; } else search.SearchConditions.AddGroup(new[] { condition });
            }
            return search;
        }

        /// <summary>The search a Sets-page row would have with this text (the live count and Save use the same).</summary>
        public static Search SearchFor(SetRow row, string text)
        {
            if (row.Property == "FILE") return FileSearch(ModelFiles.FileSetValues(text, row.FileValues), row.Locations);
            var search = Search(new MatrixSet { Key = row.Set, Name = row.Set, Property = row.Property, Patterns = text });
            if (row.Scope != null) { search.Selection.Clear(); search.Selection.CopyFrom(row.Scope); }
            return search;
        }

        /// <summary>Every search set: what it looks for and which loaded models it finds.</summary>
        public static List<SetRow> ReadSets(Document doc)
        {
            var roots = new Dictionary<ModelItem, string>();
            foreach (Model m in doc.Models) if (m.RootItem != null && !roots.ContainsKey(m.RootItem)) roots[m.RootItem] = m.FileName;
            var rows = new List<SetRow>();
            void Walk(GroupItem g, string folder)
            {
                foreach (SavedItem item in g.Children)
                {
                    if (!(item is SelectionSet s))
                    {
                        if (item is GroupItem child) Walk(child, folder.Length == 0 ? child.DisplayName : folder + "/" + child.DisplayName);
                        continue;
                    }
                    var row = new SetRow { Id = s.Guid, Folder = folder, Set = s.DisplayName };
                    if (s.HasSearch)
                    {
                        Describe(s.Search, row);
                        try
                        {
                            ModelItemCollection found = s.Search.FindAll(doc, false);
                            row.Items = found.Count;
                            var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (ModelItem i in found)
                                foreach (ModelItem a in i.AncestorsAndSelf)
                                    if (roots.TryGetValue(a, out string file)) { models.Add(ModelFiles.Short(file)); break; }
                            row.Models = string.Join(", ", models.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                        }
                        catch (Exception ex) { row.Models = "could not search: " + ex.Message; }
                    }
                    else
                    {
                        row.LooksIn = "picked items"; row.LooksFor = "(not a search)"; row.Items = s.HasExplicitModelItems ? s.ExplicitModelItems.Count : 0;
                    }
                    row.Original = row.LooksFor;
                    rows.Add(row);
                }
            }
            Walk(doc.SelectionSets.RootItem, "");
            return rows;
        }

        /// <summary>Reads a search back into the matrix's text form when it is one this tool makes (contains, one property, excluded layers).</summary>
        static void Describe(Search search, SetRow row)
        {
            // Whole-model-file sets (NWC Organizer): editable as a list of file names when they rebuild exactly.
            var conditions = search.SearchConditions.Cast<SearchCondition>().ToList();
            if (conditions.Count > 0 && conditions.All(c => (c.PropertyCombinedName?.Name ?? "") == "LcOaPartitionFilename" &&
                    c.Comparison == SearchConditionComparison.DisplayStringContains && (c.Options & SearchConditionOptions.NegateCondition) == 0 &&
                    c.Value != null && c.Value.ToDisplayString().Length > 0))
            {
                var values = conditions.Select(c => c.Value.ToDisplayString()).ToList();
                bool sameFiles = false;
                try { sameFiles = search.ValueEquals(FileSearch(values, search.Locations)); } catch (Exception) { }
                if (sameFiles)
                {
                    row.Property = "FILE"; row.Editable = true; row.LooksIn = "Model file"; row.FileValues = values; row.Locations = search.Locations;
                    row.LooksFor = ModelFiles.FileSetText(values);
                    return;
                }
            }
            var includes = new List<string>(); var excluded = new List<string>(); string prop = null; bool simple = true; var all = new List<string>();
            foreach (SearchCondition c in search.SearchConditions)
            {
                string name = c.PropertyCombinedName?.Name ?? "", value = c.Value == null ? "" : c.Value.ToDisplayString();
                bool negate = (c.Options & SearchConditionOptions.NegateCondition) != 0;
                all.Add((negate ? "not " : "") + (c.PropertyCombinedName?.DisplayName ?? name) + " " + c.Comparison + " " + value);
                string p = name == "LcOaNodeSourceFile" ? "SRC" : name == "LcOaNodeLayer" ? "LAYER" : name == "LcOaSceneBaseUserName" ? "NAME" : null;
                if (c.Comparison != SearchConditionComparison.DisplayStringContains || p == null || value.Length == 0) { simple = false; continue; }
                if (negate) { if (p == "LAYER") excluded.Add(value); else simple = false; continue; }
                if (prop != null && prop != p) simple = false;
                prop = p; includes.Add(value);
            }
            if (simple && includes.Count > 0)
            {
                string text = ModelFiles.SetText(includes, excluded);
                // Editable only when rebuilding from the text gives exactly this search (review finding: AND groups, a search
                // limited to one model or other options would otherwise change meaning on Save).
                bool same = false; ModelItemCollection scope = null;
                try { same = search.ValueEquals(Search(new MatrixSet { Key = "check", Name = "check", Property = prop, Patterns = text })); } catch (Exception) { }
                // A search limited to some models (NWC Organizer's area sets): the same search in the same models.
                if (!same && search.Selection.HasExplicitSelection)
                    try
                    {
                        var scoped = Search(new MatrixSet { Key = "check", Name = "check", Property = prop, Patterns = text });
                        scoped.Selection.Clear(); scoped.Selection.CopyFrom(search.Selection.ExplicitSelection);
                        if (search.ValueEquals(scoped)) { same = true; scope = new ModelItemCollection(); scope.CopyFrom(search.Selection.ExplicitSelection); }
                    }
                    catch (Exception) { }
                if (same)
                {
                    row.Property = prop; row.Editable = true; row.Scope = scope;
                    row.LooksIn = (prop == "SRC" ? "Source file" : prop == "LAYER" ? "Layer" : "Name") + (scope == null ? "" : ", in " + scope.Count + (scope.Count == 1 ? " model" : " models"));
                    row.LooksFor = text;
                    return;
                }
                simple = false;
            }
            row.LooksIn = "made in Find Items (edit it there)"; row.LooksFor = string.Join("; ", all);
        }

        /// <summary>Saves edited set texts: each set's search is rebuilt from its text, same set (Guid, folder, name). One undo step.</summary>
        public static void EditSets(Document doc, IEnumerable<SetRow> edited)
        {
            using (var transaction = doc.BeginTransaction("Edit clash search sets"))
            {
                foreach (SetRow r in edited)
                {
                    if (!r.Editable) continue;
                    var old = doc.SelectionSets.ResolveGuid(r.Id) as SelectionSet ?? throw new InvalidOperationException("The set " + r.Set + " is no longer in the model.");
                    var copy = (SelectionSet)old.CreateCopy();
                    copy.CopyFrom(SearchFor(r, r.LooksFor));
                    copy.Guid = old.Guid;
                    var location = SetLocation(doc, old.Guid); doc.SelectionSets.ReplaceWithCopy(location.Item1, location.Item2, copy);
                }
                transaction.Commit();
            }
        }

        /// <summary>Every clash test in the model, in folders too.</summary>
        public static List<ClashTest> AllTests(Document doc) => Tests(doc.GetClash().TestsData.Value.TestsRoot).ToList();

        /// <summary>
        /// Runs the given clash tests as they are in the model (the simple Run window, 2026-11-27: no Excel, no matrix check).
        /// Reviewed statuses and comments are kept by Navisworks; nothing is saved.
        /// </summary>
        public static List<MatrixRunRow> RunTests(Document doc, IList<Guid> ids, Action<int, int, string> progress = null, Func<bool> cancelled = null)
        {
            var rows = new List<MatrixRunRow>(); var data = doc.GetClash().TestsData;
            foreach (Guid id in ids)
            {
                if (cancelled?.Invoke() == true) break;
                var row = new MatrixRunRow();
                var watch = Stopwatch.StartNew();
                try
                {
                    var test = data.ResolveGuid(id) as ClashTest ?? throw new InvalidOperationException("The test is no longer in the model.");
                    row.Test = test.DisplayName; row.Network = TestNames.NetworkOf(test.DisplayName);
                    row.Type = test.TestType == ClashTestType.Clearance ? "Clearance" : test.TestType == ClashTestType.Duplicate ? "Duplicates" : "Hard"; row.ToleranceMm = Math.Round(test.Tolerance * 1000, 1);
                    progress?.Invoke(rows.Count, ids.Count, test.DisplayName);
                    if (test.SelectionA.Selection.GetSelectedItems(doc).Count == 0) throw new InvalidOperationException("Side A finds nothing: its search set is empty or missing.");
                    if (test.SelectionB.Selection.GetSelectedItems(doc).Count == 0) throw new InvalidOperationException("Side B finds nothing: its search set is empty or missing.");
                    // Clash Detective leaves hidden items out (Autodesk: "Hidden items are not included in a clash test"). A model in
                    // the HIDE set is still in its tests (JCB models for the IFC tests, 2026-11-30 review): shown for the run, hidden again.
                    var hidden = test.SelectionA.Selection.GetSelectedItems(doc).Concat(test.SelectionB.Selection.GetSelectedItems(doc))
                        .SelectMany(i => i.AncestorsAndSelf).Where(i => i.IsHidden).Distinct().ToList();
                    if (hidden.Count > 0) doc.Models.SetHidden(hidden, false);
                    try { data.TestsRunTest(test); }
                    finally { if (hidden.Count > 0) doc.Models.SetHidden(hidden, true); }
                    row.ShownForRun = hidden.Count;
                    test = data.ResolveGuid(id) as ClashTest ?? throw new InvalidOperationException("The test could not be read back after running.");
                    foreach (var r in Results(test))
                    {
                        row.Total++;
                        switch (r.Status) { case ClashResultStatus.New: row.New++; break; case ClashResultStatus.Active: row.Active++; break; case ClashResultStatus.Reviewed: row.Reviewed++; break; case ClashResultStatus.Approved: row.Approved++; break; case ClashResultStatus.Resolved: row.Resolved++; break; }
                    }
                }
                catch (Exception ex) { row.Error = ex.Message; }
                row.Seconds = watch.Elapsed.TotalSeconds; rows.Add(row);
            }
            progress?.Invoke(rows.Count, ids.Count, rows.Count == ids.Count ? "Finished" : "Stopped");
            return rows;
        }

        /// <summary>
        /// Model check (2026-11-30): copies of <paramref name="templates"/> (a network's tests) with the chosen models on side A.
        /// Side B stays as in the template (everything that network is tested against), without the chosen models themselves.
        /// Earlier check tests are removed first. Returns the new tests' ids, in the templates' order.
        /// </summary>
        public static List<Guid> AddCheck(Document doc, IList<ModelItem> roots, string label, IEnumerable<ClashTest> templates)
        {
            RemoveCheck(doc);
            var data = doc.GetClash().TestsData;
            var chosen = new HashSet<ModelItem>(roots);
            bool Mine(ModelItem i) => i.AncestorsAndSelf.Any(chosen.Contains);
            var a = new ModelItemCollection(); a.AddRange(roots);
            var ids = new List<Guid>();
            foreach (ClashTest t in templates.ToList())
            {
                var copy = (ClashTest)t.CreateCopy();
                copy.Children.Clear();
                copy.Guid = Guid.NewGuid();   // a copy keeps its template's id, which Navisworks refuses twice (background test)
                copy.DisplayName = ModelCheck.Name(t.DisplayName, label);
                copy.SelectionA.Selection.CopyFrom(new Selection(a));
                ModelItemCollection b = t.SelectionB.Selection.GetSelectedItems(doc);
                if (b.Any(Mine))
                {
                    var keep = new ModelItemCollection(); keep.AddRange(b.Where(i => !Mine(i)));
                    if (keep.Count == 0) continue;   // the other side was only the chosen models
                    copy.SelectionB.Selection.CopyFrom(new Selection(keep));
                }
                data.TestsAddCopy(copy);
                ids.Add(data.Tests[data.Tests.Count - 1].Guid);
            }
            return ids;
        }

        /// <summary>Removes the model check's tests (and their results). Appended model files stay in the model.</summary>
        public static int RemoveCheck(Document doc)
        {
            var data = doc.GetClash().TestsData;
            var old = AllTests(doc).Where(t => ModelCheck.IsCheck(t.DisplayName)).ToList();
            foreach (ClashTest t in old) data.TestsRemove(t);
            return old.Count;
        }

        /// <summary>The model files in the NWF (top-level models), by file name.</summary>
        public static List<Model> TopModels(Document doc) => doc.Models.Where(m => m.RootItem != null && m.RootItem.Parent == null)
            .OrderBy(m => Path.GetFileName(m.FileName ?? ""), StringComparer.OrdinalIgnoreCase).ToList();

        public static IEnumerable<ClashResult> Results(GroupItem group)
        {
            foreach (SavedItem item in group.Children)
                if (item is ClashResult r) yield return r;
                else if (item is GroupItem g) foreach (var child in Results(g)) yield return child;
        }
        public static List<ModelProfile> Profile(Document doc)
        {
            var profiles = new List<ModelProfile>();
            foreach (Model model in doc.Models)
            {
                if (model.RootItem.Parent != null) continue;
                var p = new ModelProfile { Path = model.FileName }; var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in model.RootItem.DescendantsAndSelf)
                {
                    if (!item.HasGeometry) continue; p.Geometry++;
                    var source = item.PropertyCategories.FindPropertyByName("LcOaNode", "LcOaNodeSourceFile");
                    var layer = item.PropertyCategories.FindPropertyByName("LcOaNode", "LcOaNodeLayer");
                    if (source != null) sources.Add(source.Value.ToDisplayString()); if (layer != null) layers.Add(layer.Value.ToDisplayString());
                }
                p.Sources = sources.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(); p.Layers = layers.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(); profiles.Add(p);
            }
            return profiles;
        }
        public static List<MatrixIssue> Health(Document doc, MatrixDefinition matrix, string project, ScanResult scan = null)
        {
            var issues = new List<MatrixIssue>(); var state = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName));
            foreach (var s in matrix.Sets)
            {
                var set = FindSet(doc, s, state);
                if (set == null) issues.Add(new MatrixIssue { Severity = "Error", Item = s.Name, Message = "Missing search set. Preview / Apply the matrix." });
                else if (set.GetSelectedItems(doc).Count == 0) issues.Add(new MatrixIssue { Severity = "Warning", Item = s.Name, Message = "Search set is empty" });
            }
            foreach (var test in Tests(doc.GetClash().TestsData.Value.TestsRoot))
                if (test.SelectionA.Selection.GetSelectedItems(doc).Count == 0 || test.SelectionB.Selection.GetSelectedItems(doc).Count == 0) issues.Add(new MatrixIssue { Severity = "Error", Item = test.DisplayName, Message = "Test has an empty side; zero clashes would not establish that it is clear." });
            foreach (var entry in RegisterEntry.Read(project))
            {
                string path = ProjectFiles.SafeDestination(project, entry.RelativePath);
                if (!File.Exists(path)) issues.Add(new MatrixIssue { Severity = "Error", Item = entry.File, Message = "Registered model file is missing" });
                if (scan != null && File.Exists(path))
                {
                    var drawings = scan.Drawings.Where(d => ModelScanner.Key(d) == entry.DocumentKey).ToList();
                    if (drawings.Any(d => File.GetLastWriteTimeUtc(d) > File.GetLastWriteTimeUtc(path))) issues.Add(new MatrixIssue { Severity = "Warning", Item = entry.File, Message = "Re-export needed: a source DWG is newer than the model in this project." });
                }
            }
            // Coverage is computed from actual search roots, including their descendants, not model filenames.
            var selected = new HashSet<ModelItem>();
            foreach (var s in matrix.Sets) foreach (var item in Search(s).FindAll(doc, false)) selected.Add(item);
            var profile = Profile(doc);
            foreach (Model model in doc.Models)
            {
                if (model.RootItem.Parent != null) continue;
                bool covered = false;
                foreach (var geometry in model.RootItem.DescendantsAndSelf.Where(i => i.HasGeometry))
                {
                    for (var item = geometry; item != null; item = item.Parent) if (selected.Contains(item)) { covered = true; break; }
                    if (covered) break;
                }
                if (!covered) issues.Add(new MatrixIssue { Severity = "Warning", Item = model.FileName, Message = "Loaded model is not represented in any matrix set" });
            }
            foreach (var g in profile.SelectMany(p => p.Sources.Select(s => new { Source = s, p.Path })).GroupBy(x => x.Source, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
                issues.Add(new MatrixIssue { Severity = "Warning", Item = g.Key, Message = "Internal source appears in multiple loaded files (possible overlap): " + string.Join("; ", g.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase)) });
            foreach (var g in profile.Where(p => File.Exists(p.Path)).GroupBy(p => ProjectFiles.Hash(p.Path)).Where(g => g.Count() > 1)) issues.Add(new MatrixIssue { Severity = "Warning", Item = Path.GetFileName(g.First().Path), Message = "Duplicate file content: " + string.Join("; ", g.Select(p => p.Path)) });
            if (matrix.Targets.Any(t => t.ClearanceStatus == "Provisional") || matrix.PowerTelecomStatus == "Provisional") issues.Add(new MatrixIssue { Severity = "Note", Item = "Clearance rules", Message = "Provisional clearances are in use. Confirm against the approved project separation table." });
            if (scan != null) issues.AddRange(scan.Issues.Select(i => new MatrixIssue { Severity = "Warning", Item = "Source scan", Message = i }));
            return issues;
        }
    }
}
