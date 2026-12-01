using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Plugins;
using C3DProTools.Navis.ClashMatrix;
using System.Xml.Linq;
using C3DProTools.Organizer.Protocol;

namespace C3DProTools.NavisOrganizer
{
    /// <summary>
    /// NWC Organizer's work inside a background Navisworks (no window). Run by ClashMatrix.Automation:
    /// build &lt;request&gt; &lt;report&gt; after the host appended the models; verify &lt;request&gt; &lt;report&gt; after the host saved
    /// and reopened the NWF; results &lt;unused&gt; &lt;report&gt; on an opened NWF.
    /// </summary>
    [Plugin("C3DProTools.NwcOrganizer", "C3DPro", DisplayName = "NWC Organizer")]
    [AddInPlugin(AddInLocation.None)]
    public sealed class OrganizerCommand : AddInPlugin
    {
        public override int Execute(params string[] args)
        {
            string reportPath = args != null && args.Length >= 3 ? args[2] : null;
            try
            {
                // The host's inspect: what is inside the opened model (source files, layers).
                if (args != null && args.Length == 2 && args[0] == "profile") { Profile(Autodesk.Navisworks.Api.Application.ActiveDocument, args[1]); return 0; }
                if (args == null || args.Length != 3) throw new ArgumentException("Expected build|verify|results <request.xml> <report.xml>.");
                var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
                Report report;
                switch (args[0])
                {
                    case "build": report = Build(doc, BuildRequest.Load(args[1])); break;
                    case "verify": report = Verify(doc, BuildRequest.Load(args[1])); break;
                    case "results": report = Results(doc); break;
                    default: throw new ArgumentException("Unknown operation " + args[0]);
                }
                report.Save(reportPath);
                return report.Ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                if (reportPath != null) new Report { Ok = false, Error = ex.ToString() }.Save(reportPath);
                return 1;
            }
        }

        static void Progress(BuildRequest r, string text) { if (!string.IsNullOrEmpty(r.Progress)) try { File.WriteAllText(r.Progress, text); } catch (IOException) { } }

        /// <summary>The top item of each loaded model file, by full path and by file name.</summary>
        static Dictionary<string, ModelItem> Roots(Document doc)
        {
            var roots = new Dictionary<string, ModelItem>(StringComparer.OrdinalIgnoreCase);
            foreach (Model model in doc.Models)
            {
                if (model.RootItem.Parent != null) continue;
                roots[model.FileName] = model.RootItem;
                string name = Path.GetFileName(model.FileName);
                if (!roots.ContainsKey(name)) roots[name] = model.RootItem;
            }
            return roots;
        }

        static GroupItem Folder(Document doc, Dictionary<string, GroupItem> folders, string path)
        {
            GroupItem parent = doc.SelectionSets.RootItem; string key = "";
            foreach (string part in (path ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                key += "/" + part;
                if (!folders.TryGetValue(key, out GroupItem folder))
                {
                    doc.SelectionSets.AddCopy(parent, new FolderItem { DisplayName = part });
                    folder = (GroupItem)parent.Children[parent.Children.Count - 1]; folders[key] = folder;
                }
                parent = folder;
            }
            return parent;
        }

        /// <summary>Whole model files by name: the top item whose file name ends with \name (survives a moved project folder).</summary>
        static Search Files(IEnumerable<string> paths)
        {
            var search = new Search(); search.Selection.SelectAll(); search.Locations = SearchLocations.Self; search.PruneBelowMatch = true;
            bool first = true;
            foreach (string path in paths)
            {
                var c = SearchCondition.HasPropertyByName("LcOaNode", "LcOaPartitionFilename").DisplayStringContains("\\" + Path.GetFileName(path)).IgnoreStringValueCase();
                if (first) { search.SearchConditions.Add(c); first = false; } else search.SearchConditions.AddGroup(new[] { c });
            }
            return search;
        }

        /// <summary>A matrix search set, looking only inside the listed models (every model when none are listed).</summary>
        static Search Inside(SetSpec s, Dictionary<string, ModelItem> roots)
        {
            var search = MatrixSearch(s.Property, s.Patterns);
            if (s.Models.Count > 0)
            {
                var scope = new ModelItemCollection();
                foreach (string m in s.Models)
                {
                    if (!roots.TryGetValue(m, out ModelItem root) && !roots.TryGetValue(Path.GetFileName(m), out root)) throw new InvalidOperationException("Model not loaded: " + m);
                    scope.Add(root);
                }
                search.Selection.Clear(); search.Selection.CopyFrom(scope);
            }
            return search;
        }

        /// <summary>The matrix search: items whose source file (or layer, or name) contains a pattern, minus excluded layers (as Run Clash Tests).</summary>
        static Search MatrixSearch(string property, string patterns)
        {
            var parsed = SearchPatterns.Parse(patterns); var search = new Search();
            search.Selection.SelectAll(); search.Locations = SearchLocations.DescendantsAndSelf; search.PruneBelowMatch = true;
            bool first = true;
            foreach (string include in parsed.Includes)
            {
                var group = new List<SearchCondition> { Condition(property, include) };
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

        static IEnumerable<ClashTest> Tests(GroupItem group)
        {
            foreach (SavedItem item in group.Children)
                if (item is ClashTest t) yield return t;
                else if (item is GroupItem g) foreach (var x in Tests(g)) yield return x;
        }
        static List<ClashTest> AllTests(Document doc) => Tests(doc.GetClash().TestsData.Value.TestsRoot).ToList();
        static IEnumerable<ClashResult> ResultsOf(GroupItem group)
        {
            foreach (SavedItem item in group.Children)
                if (item is ClashResult r) yield return r;
                else if (item is GroupItem g) foreach (var x in ResultsOf(g)) yield return x;
        }

        /// <summary>Each loaded model's source files and layers (items with geometry), in the host's inspect format.</summary>
        static void Profile(Document doc, string path)
        {
            var models = new List<XElement>();
            foreach (Model model in doc.Models)
            {
                if (model.RootItem.Parent != null) continue;
                var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int geometry = 0;
                foreach (var item in model.RootItem.DescendantsAndSelf)
                {
                    if (!item.HasGeometry) continue; geometry++;
                    var source = item.PropertyCategories.FindPropertyByName("LcOaNode", "LcOaNodeSourceFile");
                    var layer = item.PropertyCategories.FindPropertyByName("LcOaNode", "LcOaNodeLayer");
                    if (source != null) sources.Add(source.Value.ToDisplayString());
                    if (layer != null) layers.Add(layer.Value.ToDisplayString());
                }
                models.Add(new XElement("Model", new XAttribute("Path", model.FileName), new XAttribute("Geometry", geometry), new XAttribute("Error", ""),
                    sources.OrderBy(x => x).Select(x => new XElement("Source", x)), layers.OrderBy(x => x).Select(x => new XElement("Layer", x))));
            }
            new XDocument(new XElement("Profiles", models)).Save(path);
        }

        static Report Build(Document doc, BuildRequest r)
        {
            doc.SelectionSets.Clear(); doc.GetClash().TestsData.TestsClear();
            var roots = Roots(doc);
            foreach (string m in r.Models) if (!roots.ContainsKey(m) && !roots.ContainsKey(Path.GetFileName(m))) throw new InvalidOperationException("Model not loaded: " + m);
            var folders = new Dictionary<string, GroupItem>(); var made = new Dictionary<string, SavedItem>();
            int n = 0;
            foreach (var s in r.Sets)
            {
                var parent = Folder(doc, folders, s.Folder);
                SelectionSet set = s.Property == "FILES"
                    ? (s.Models.Count == 0 ? new SelectionSet(new ModelItemCollection()) : new SelectionSet(Files(s.Models)))
                    : new SelectionSet(Inside(s, roots));
                set.DisplayName = s.Name;
                doc.SelectionSets.AddCopy(parent, set);
                made[s.Id] = parent.Children[parent.Children.Count - 1];
                if (++n % 25 == 0) Progress(r, "Making selection sets: " + n + " of " + r.Sets.Count);
            }
            double mm = UnitConversion.ScaleFactor(Units.Millimeters, doc.Units); n = 0;
            var data = doc.GetClash().TestsData;
            foreach (var t in r.Tests)
            {
                var test = new ClashTest { DisplayName = t.Name, TestType = t.Clearance ? ClashTestType.Clearance : ClashTestType.Hard, Tolerance = t.ValueMm * mm, MergeComposites = true };
                var a = new SelectionSourceCollection(); foreach (string id in t.SetsA) a.Add(doc.SelectionSets.CreateSelectionSource(made[id]));
                var b = new SelectionSourceCollection(); foreach (string id in t.SetsB) b.Add(doc.SelectionSets.CreateSelectionSource(made[id]));
                test.SelectionA.Selection.CopyFrom(a); test.SelectionB.Selection.CopyFrom(b);
                data.TestsAddCopy(test);
                if (++n % 50 == 0) Progress(r, "Making clash tests: " + n + " of " + r.Tests.Count);
            }
            // Viewpoint lighting off (2026-12-01, your request): the saved NWF opens with no lights.
            var view = doc.CurrentViewpoint.CreateCopy();
            view.Lighting = ViewpointLighting.None;
            doc.CurrentViewpoint.CopyFrom(view);
            Progress(r, "Saving the NWF");
            return new Report { Ok = true, Models = roots.Values.Distinct().Count(), Sets = made.Count, Tests = r.Tests.Count };
        }

        static IEnumerable<SelectionSet> AllSets(GroupItem group)
        {
            foreach (SavedItem item in group.Children)
                if (item is SelectionSet s) yield return s;
                else if (item is GroupItem g) foreach (var x in AllSets(g)) yield return x;
        }

        /// <summary>After saving and reopening: every test has something on both sides; empty search sets are listed.</summary>
        static Report Verify(Document doc, BuildRequest r)
        {
            Progress(r, "Checking the saved NWF");
            var report = new Report { Models = Roots(doc).Values.Distinct().Count() };
            var sets = AllSets(doc.SelectionSets.RootItem).ToList(); report.Sets = sets.Count;
            var wanted = new HashSet<string>(r.Sets.Where(s => s.Property != "FILES" || s.Models.Count > 0).Select(s => s.Name));
            foreach (var s in sets) if (wanted.Contains(s.DisplayName) && s.GetSelectedItems(doc).Count == 0) report.EmptySets.Add(s.DisplayName);
            var tests = AllTests(doc); report.Tests = tests.Count;
            int n = 0;
            foreach (var t in tests)
            {
                if (t.SelectionA.Selection.GetSelectedItems(doc).Count == 0) report.EmptyTests.Add(t.DisplayName + ": side A");
                else if (t.SelectionB.Selection.GetSelectedItems(doc).Count == 0) report.EmptyTests.Add(t.DisplayName + ": side B");
                if (++n % 50 == 0) Progress(r, "Checking clash tests: " + n + " of " + tests.Count);
            }
            report.ModelFiles = doc.Models.Where(m => m.RootItem.Parent == null).Select(m => m.FileName).ToList();
            var lighting = doc.CurrentViewpoint.Value.Lighting;
            report.Ok = tests.Count == r.Tests.Count && report.EmptyTests.Count == 0 && report.Models == r.Models.Count && lighting == ViewpointLighting.None;
            if (!report.Ok) report.Error = "Expected " + r.Models.Count + " models and " + r.Tests.Count + " tests with lighting off; found " + report.Models + " and " + tests.Count + ", " + report.EmptyTests.Count + " with an empty side, lighting " + lighting + ".";
            return report;
        }

        /// <summary>Every clash test: when it was last run, its clashes by status, and which model files its sides pick.</summary>
        static Report Results(Document doc)
        {
            var report = new Report { Ok = true };
            var fileOf = new Dictionary<ModelItem, string>();
            foreach (Model model in doc.Models) if (model.RootItem.Parent == null) { fileOf[model.RootItem] = Path.GetFileName(model.FileName); report.ModelFiles.Add(model.FileName); }
            report.Models = report.ModelFiles.Count;
            List<string> FilesOf(ModelItemCollection items)
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ModelItem item in items)
                {
                    var top = item; while (top.Parent != null) top = top.Parent;
                    if (fileOf.TryGetValue(top, out string name)) names.Add(name);
                }
                return names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            }
            foreach (var test in AllTests(doc))
            {
                var row = new TestResult { Name = test.DisplayName, LastRunUtc = test.LastRun?.ToUniversalTime() };
                foreach (var c in ResultsOf(test))
                    switch (c.Status)
                    {
                        case ClashResultStatus.New: row.New++; break;
                        case ClashResultStatus.Active: row.Active++; break;
                        case ClashResultStatus.Reviewed: row.Reviewed++; break;
                        case ClashResultStatus.Approved: row.Approved++; break;
                        case ClashResultStatus.Resolved: row.Resolved++; break;
                    }
                row.ModelsA = FilesOf(test.SelectionA.Selection.GetSelectedItems(doc));
                row.ModelsB = FilesOf(test.SelectionB.Selection.GetSelectedItems(doc));
                report.Results.Add(row);
            }
            report.Tests = report.Results.Count;
            return report;
        }
    }
}
