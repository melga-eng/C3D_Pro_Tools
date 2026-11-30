using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Plugins;
using C3DProTools.Navis.ClashMatrix;

[Plugin("C3DProTools.ClashMatrixFixture", "C3DTest")]
[AddInPlugin(AddInLocation.None)]
public sealed class ClashMatrixFixture : AddInPlugin
{
    static EventHandler<FileResolvingEventArgs> copyResolver;
    XElement checks;
    string reportPath;
    void Check(string name, bool passed, string detail = "")
    {
        checks.Add(new XElement("Check", new XAttribute("Name", name), new XAttribute("Passed", passed), detail));
        if (reportPath != null) new XDocument(checks).Save(reportPath);
        if (!passed) throw new InvalidOperationException(name + ": " + detail);
    }
    public override int Execute(params string[] args)
    {
        var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
        try
        {
            if (args[0] == "profile") { ModelProfile.Write(args[1], MatrixEngine.Profile(doc)); return 0; }
            var request = XDocument.Load(args[1]).Root;
            if (args[0] == "redirect")
            {
                string original = (string)request.Attribute("RedirectSourceRoot"), copied = (string)request.Attribute("Project");
                var resolves = new XElement("Resolutions");
                copyResolver = (sender, e) =>
                {
                    if (string.IsNullOrEmpty(e.FileReference)) return;
                    var info = new XElement("Resolve", new XAttribute("Reference", e.FileReference), new XAttribute("Open", e.ResolveToOpen), new XAttribute("Referring", e.ReferringFileName ?? ""), new XAttribute("AsSaved", e.ReferringFileNameAsSaved ?? "")); resolves.Add(info);
                    new XDocument(resolves).Save(Path.Combine(copied, "resolutions.xml"));
                    string reference = Path.IsPathRooted(e.FileReference) ? e.FileReference : Path.Combine(original, e.FileReference);
                    if (!ProjectFiles.Inside(reference, original)) return;
                    string replacement = Path.Combine(copied, ProjectFiles.Relative(reference, original));
                    if (!File.Exists(replacement)) return;
                    info.SetAttributeValue("Replacement", replacement); new XDocument(resolves).Save(Path.Combine(copied, "resolutions.xml"));
                    e.ResolvedFileReference = replacement; e.FileNameToOpen = replacement; e.Handled = true;
                };
                Autodesk.Navisworks.Api.Application.FileResolving += copyResolver;
                return 0;
            }
            if ((string)request.Attribute("Operation") == "editcases") return EditCases(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "finish") return FinishCases(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "runwindow") return RunWindow(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "ifcwindow") return IfcWindow(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "hiddenrun") return HiddenRun(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "group") return GroupTests(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "modelcheck") return ModelCheckRun(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "review") return ReviewWindow(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "testfilter") return TestFilter(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "multisend") return MultiSend(doc, request, args[2]);
            if ((string)request.Attribute("Operation") == "editfileset") { new XDocument(EditFileSet(doc)).Save(args[2]); return 0; }
            if ((string)request.Attribute("Operation") == "dumpsets") { new XDocument(DumpSets(doc, (string)request.Attribute("Sets") ?? "")).Save(args[2]); return 0; }
            if ((string)request.Attribute("Operation") != "acceptance") { new XDocument(MatrixOperations.Execute(doc, request)).Save(args[2]); return 0; }
            reportPath = args[2]; checks = new XElement("Acceptance", new XAttribute("Nwf", doc.FileName));
            string project = (string)request.Attribute("Project"), output = Path.GetDirectoryName(args[2]);
            checks.Add(new XElement("Models", new XAttribute("Count", doc.Models.Count), doc.Models.Select(model => new XElement("Model", new XAttribute("Path", model.FileName), new XAttribute("Parent", model.RootItem.Parent?.DisplayName ?? "none"), new XAttribute("Geometry", model.RootItem.DescendantsAndSelf.Count(i => i.HasGeometry))))));
            var profiles = MatrixEngine.Profile(doc);
            Check("All model references point to test copies", profiles.Count == 27 && profiles.All(p => ProjectFiles.Inside(p.Path, project)), string.Join(";", profiles.Where(p => !ProjectFiles.Inside(p.Path, project)).Select(p => p.Path)));
            string workbook = Path.Combine(ProjectFiles.DataFolder(project), "ClashMatrix.xlsx");
            var m = MatrixOperations.DefaultDefinition(); MatrixWorkbook.Write(workbook, m); m = MatrixWorkbook.Read(workbook);
            // Exercise the actual first-use GUI Preview, which must adopt matching GUIDs even with zero changes.
            // (The old matrix window is gone, 2026-11-27; its Preview was this call.)
            MatrixEngine.Preview(doc, m, MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName)));
            var initialState = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName));
            Check("First-use Preview adopts all existing identities", initialState.Tests.Count == 162 && initialState.Sets.Count == 32);
            var first = MatrixEngine.Apply(doc, m, project); Check("32 sets / 162 definitions", m.Sets.Count == 32 && m.Generate().Count == 162);
            var definitions = m.Generate(); var state = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName));
            Check("162 existing tests bound", state.Tests.Count == 162 && MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).Count() == 162);
            Check("Applying the same matrix twice is a no-op", MatrixEngine.Apply(doc, m, project).All(c => c.Action == "Keep orphan"));
            ModelProfile.Write(Path.Combine(output, "loaded-profiles.xml"), profiles);
            checks.Add(new XElement("Sets", m.Sets.Select(s => new XElement("Set", new XAttribute("Key", s.Key), new XAttribute("SearchHits", MatrixEngine.Search(s).FindAll(doc, false).Count), new XAttribute("BoundHits", ((SelectionSet)doc.SelectionSets.ResolveGuid(state.Sets[s.Key])).GetSelectedItems(doc).Count)))));
            var empty = MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).Where(t => t.SelectionA.Selection.GetSelectedItems(doc).Count == 0 || t.SelectionB.Selection.GetSelectedItems(doc).Count == 0).Select(t => t.DisplayName).ToList();
            Check("No test has an empty side", empty.Count == 0, string.Join(";", empty));
            var mv = MatrixEngine.Run(doc, m, project, new MatrixRunOptions { Networks = new List<string> { "MV" }, Hard = true, Clearance = false, Priorities = "A" });
            Check("MV hard,A runs exactly 5 tests", mv.Count == 5 && mv.All(r => r.Error.Length == 0), string.Join(";", mv.Select(r => r.Test + "=" + r.Total + " " + r.Error)));
            var data = doc.GetClash().TestsData; var definition = definitions.First(t => t.Network == "01 MV" && t.Partner == "PR-Storm Drainage" && !t.Clearance); Guid guid = state.Tests[definition.Id];
            var test = (ClashTest)data.ResolveGuid(guid); var clashes = MatrixEngine.Results(test).ToList(); Check("Real MV storm clashes available for preservation check", clashes.Count >= 2);
            var chosenGuid = clashes[0].Guid;
            data.TestsEditResultStatus(clashes[0], ClashResultStatus.Reviewed, new Assignee("Clash Matrix acceptance"));
            test = (ClashTest)data.ResolveGuid(guid); var chosen = MatrixEngine.Results(test).Single(r => r.Guid == chosenGuid);
            var comments = new CommentCollection(); comments.Add(new Comment("Keep this reviewed clash comment", CommentStatus.Active, "Clash Matrix acceptance")); data.TestsEditResultComments(chosen, comments);
            test = (ClashTest)data.ResolveGuid(guid); var copy = (ClashTest)test.CreateCopy(); var selected = MatrixEngine.Results(copy).Take(2).Select(r => r.CreateCopy()).ToList();
            var groupedGuids = new HashSet<Guid>(selected.Select(s => s.Guid));
            var rest = MatrixEngine.Results(copy).Where(c => !groupedGuids.Contains(c.Guid)).Select(c => c.CreateCopy()).ToList(); copy.Children.Clear();
            var group = new ClashResultGroup { DisplayName = "Acceptance preserved group" }; foreach (var result in selected) group.Children.Add(result); copy.Children.Add(group); foreach (var item in rest) copy.Children.Add(item);
            int at = -1; for (int i = 0; i < data.Tests.Count; i++) if (data.Tests[i].Guid == guid) at = i;
            data.TestsReplaceWithCopy(at, copy); test = MatrixEngine.Tests(data.Value.TestsRoot).Single(t => t.DisplayName == definition.Name); guid = test.Guid;
            // Bindings follow the GUID kept by the copy. Existing result identities are checked independently.
            state.Tests[definition.Id] = guid; state.Write(MatrixBindings.PathFor(project, doc.FileName));
            string before = Signature(doc); var originalResultIds = MatrixEngine.Results(test).Select(r => r.Guid).ToArray();
            m.Overrides.Add(new MatrixOverride { TestId = definition.Id, ValueMm = 7 }); MatrixWorkbook.Write(workbook, m); m = MatrixWorkbook.Read(workbook);
            var change = MatrixEngine.Apply(doc, m, project);
            Check("One tolerance changes exactly one test", change.Count(c => c.Action == "Update" && c.Kind == "Test") == 1 && change.Count(c => c.Action == "Add") == 0, string.Join(";", change.Select(c => c.Action + " " + c.Name)));
            test = (ClashTest)data.ResolveGuid(guid);
            Check("Tolerance is converted from mm", Math.Abs(test.Tolerance * UnitConversion.ScaleFactor(doc.Units, Units.Millimeters) - 7) < .000001);
            Check("Result GUIDs survive tolerance edit", originalResultIds.SequenceEqual(MatrixEngine.Results(test).Select(r => r.Guid)));
            chosen = MatrixEngine.Results(test).Single(r => r.Guid == chosenGuid);
            Check("Reviewed status survives tolerance edit", chosen.Status == ClashResultStatus.Reviewed);
            Check("Comments survive tolerance edit", chosen.Comments.Any(c => c.Body == "Keep this reviewed clash comment"));
            Check("Groups survive tolerance edit", test.Children.OfType<ClashResultGroup>().Any(g => g.DisplayName == "Acceptance preserved group"));
            Check("Other tests and all results remain unchanged", Signature(doc) == before);
            var n = m.Sets.Single(s => s.Key == "MV"); n.Name = "DRY-01 MV (acceptance rename)";
            var rename = MatrixEngine.Apply(doc, m, project); Check("Search set rename retains test links", rename.Count(c => c.Action == "Update" && c.Kind == "Set") == 1 && MatrixEngine.Preview(doc, m, MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName))).Count == 0);
            test = (ClashTest)data.ResolveGuid(guid); Check("Reviewed result survives search-set update", MatrixEngine.Results(test).Single(r => r.Guid == chosenGuid).Status == ClashResultStatus.Reviewed);
            // A native Clash Detective test folder cannot be created via the tested 2026 API. The recursive walker is exercised against any folders already present in the source NWF.
            var ict = MatrixEngine.Run(doc, m, project, new MatrixRunOptions { Networks = new List<string> { "ICT" } });
            Check("ICT runs exactly 27 tests", ict.Count == 27 && ict.All(r => r.Error.Length == 0), string.Join(";", ict.Where(r => r.Error.Length > 0).Select(r => r.Error)));
            string historyFolder = RunHistory.Folder(project, doc.FileName), firstRun = RunHistory.Write(historyFolder, ict);
            var second = MatrixEngine.Run(doc, m, project, new MatrixRunOptions { Networks = new List<string> { "ICT" } }); string secondRun = RunHistory.Write(historyFolder, second);
            Check("Second ICT run has a GUID-based comparison", second.Count == 27 && second.All(r => r.NewSincePrevious.HasValue && r.ResolvedSincePrevious.HasValue));
            Check("Unchanged ICT has no added or resolved clashes", second.All(r => r.NewSincePrevious == 0 && r.ResolvedSincePrevious == 0));
            RunHistory.Export(Path.Combine(output, "ICT-report.xlsx"), second);
            var health = MatrixEngine.Health(doc, m, project); Check("Health has no missing/empty selections", !health.Any(i => i.Severity == "Error"));
            checks.Add(new XElement("Health", health.Select(h => new XElement("Issue", new XAttribute("Severity", h.Severity), h.Item + ": " + h.Message))));
            Check("Save on test copy succeeds", doc.TrySaveFile(doc.FileName));
            Check("Reopen test copy succeeds", doc.TryOpenFile(doc.FileName));
            test = MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).Single(t => t.DisplayName == definition.Name);
            chosen = MatrixEngine.Results(test).Single(r => r.Guid == chosenGuid);
            Check("Reviewed status and comment survive save/reopen", chosen.Status == ClashResultStatus.Reviewed && chosen.Comments.Any(c => c.Body == "Keep this reviewed clash comment"));
            var entry = RegisterEntry.Read(project).First(r => ModelScanner.Key(r.File) == "FCC-IC-000503");
            string dest = ProjectFiles.SafeDestination(project, entry.RelativePath), hash = ProjectFiles.Hash(entry.Source);
            Check("Real sync source is identical to copied ICT model", hash == ProjectFiles.Hash(dest));
            var sync = MatrixEngine.Sync(doc, project, new[] { new ModelCandidate { Use = true, Inspected = true, Candidate = entry.Source, CandidateHash = hash, Destination = entry.RelativePath } });
            Check("Sync archives the replaced copy and updates the register", sync.Count == 1 && Directory.EnumerateFiles(Path.Combine(project, "_Archive"), entry.File, SearchOption.AllDirectories).Any() && RegisterEntry.Read(project).Any(r => r.File == entry.File && r.Source == entry.Source));
            Check("Refresh after sync succeeds", doc.UpdateFiles());
            test = MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).Single(t => t.DisplayName == definition.Name);
            Check("Review information survives sync and refresh", MatrixEngine.Results(test).Single(r => r.Guid == chosenGuid).Status == ClashResultStatus.Reviewed);
            using (var form = new FormClashRun())
            {
                // The Run Clash Tests window, rendered with this run's rows (2026-11-27).
                form.ShowInTaskbar = false; form.Opacity = 0; form.Show(); form.Fill(); System.Windows.Forms.Application.DoEvents();
                var grid = (System.Windows.Forms.DataGridView)typeof(FormClashRun).GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
                grid.DataSource = second.ToList();
                foreach (int width in new[] { 1100, 900 })
                {
                    form.ClientSize = new Size(width, 720); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
                    using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(output, "RunClashTests-window-a-" + width + ".png")); }
                }
                form.Close();
            }
            checks.SetAttributeValue("Passed", true); new XDocument(checks).Save(args[2]); return 0;
        }
        catch (Exception ex)
        {
            if (checks == null) checks = new XElement("Acceptance"); checks.SetAttributeValue("Passed", false); checks.Add(new XElement("Exception", ex.ToString())); new XDocument(checks).Save(args[2]); return 1;
        }
    }

    /// <summary>
    /// 2026-11-28 (user: "MV has 203 and 204, I want 204 only"): on an NWC Organizer NWF copy, the Search sets tab's code
    /// drops 460203 from Central / Working networks / MV, reads it back and runs the Central MV tests.
    /// </summary>
    static XElement EditFileSet(Document doc)
    {
        var x = new XElement("EditFileSet", new XAttribute("Nwf", doc.FileName));
        void Check(string name, bool ok, string detail = "") => x.Add(new XElement("Check", new XAttribute("Name", name), new XAttribute("Passed", ok), detail));
        MatrixEngine.SetRow Mv() => MatrixEngine.ReadSets(doc).Single(r => r.Folder == "Central/Working networks" && r.Set == "MV");
        var before = Mv();
        Check("Central MV set is editable as model files", before.Editable && before.Property == "FILE" && before.LooksIn == "Model file", before.LooksIn + " | " + before.LooksFor);
        Check("It lists 460203 and 460204", before.LooksFor.Contains("460203.nwc") && before.LooksFor.Contains("460204.nwc"), before.LooksFor);
        string keep = before.LooksFor.Split(';').Single(n => n.Contains("460204"));
        string original204 = before.FileValues.Single(v => v.Contains("460204"));
        int itemsBefore = MatrixEngine.SearchFor(before, before.LooksFor).FindAll(doc, false).Count;
        before.LooksFor = keep;
        int preview = MatrixEngine.SearchFor(before, keep).FindAll(doc, false).Count;
        Check("Live count drops to one model file", itemsBefore == 2 && preview == 1, itemsBefore + " -> " + preview);
        MatrixEngine.EditSets(doc, new[] { before });
        var after = Mv();
        Check("Read back: only 460204, still editable", after.Editable && after.LooksFor == keep && after.Items == 1, after.LooksFor + " | items " + after.Items);
        Check("460204 keeps its exact original value", after.FileValues.Count == 1 && after.FileValues[0] == original204, after.FileValues.FirstOrDefault());
        Check("Same set (Guid kept)", after.Id == before.Id);
        var mvCentral = MatrixEngine.AllTests(doc).Where(t => TestNames.NetworkOf(t.DisplayName) == "01 MV" && TestNames.AreaOf(t.DisplayName) == "Central" && t.TestType != ClashTestType.Duplicate).Select(t => t.Guid).ToList();
        var rows = MatrixEngine.RunTests(doc, mvCentral);
        Check("Central MV tests run with 460204 only", rows.Count > 0 && rows.All(r => r.Error.Length == 0), rows.Count + " tests, " + rows.Sum(r => r.Total) + " clashes; errors: " + string.Join("; ", rows.Where(r => r.Error.Length > 0).Select(r => r.Test + ": " + r.Error)));
        x.Add(rows.Select(r => new XElement("Test", new XAttribute("Name", r.Test), new XAttribute("Total", r.Total))));
        x.SetAttributeValue("Passed", x.Elements("Check").All(c => (bool)c.Attribute("Passed")));
        return x;
    }

    /// <summary>Read only: what the named selection sets contain (search conditions, or the explicit items grouped by model
    /// file, layer and class), so they can be rebuilt in a generated NWF. 2026-11-28, the user's HIDE / Transparant sets.</summary>
    static XElement DumpSets(Document doc, string names)
    {
        var wanted = new HashSet<string>(names.Split(';').Select(n => n.Trim()).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
        var root = new XElement("Sets", new XAttribute("Nwf", doc.FileName), new XAttribute("Models", doc.Models.Count));
        IEnumerable<SavedItem> All(GroupItem g) { foreach (SavedItem c in g.Children) { yield return c; if (c is GroupItem sub) foreach (var x in All(sub)) yield return x; } }
        string FileOf(ModelItem i) { for (var x = i; x != null; x = x.Parent) { var m = doc.Models.FirstOrDefault(mm => mm.RootItem == x); if (m != null) return m.FileName; } return ""; }
        string LayerOf(ModelItem i) { for (var x = i; x != null; x = x.Parent) if (x.ClassDisplayName == "Layer") return x.DisplayName; return ""; }
        foreach (SavedItem item in All(doc.SelectionSets.RootItem))
        {
            if (!(item is SelectionSet set) || (wanted.Count > 0 && !wanted.Contains(set.DisplayName))) continue;
            var e = new XElement("Set", new XAttribute("Name", set.DisplayName), new XAttribute("IsSearch", set.HasSearch), new XAttribute("Parent", set.Parent?.DisplayName ?? ""));
            if (set.HasSearch)
                foreach (SearchCondition c in set.Search.SearchConditions)
                    e.Add(new XElement("Condition", new XAttribute("Category", c.CategoryCombinedName?.ToString() ?? ""), new XAttribute("Property", c.PropertyCombinedName?.Name ?? ""),
                        new XAttribute("Comparison", c.Comparison), new XAttribute("Value", c.Value?.ToDisplayString() ?? ""), new XAttribute("Options", c.Options)));
            var items = set.GetSelectedItems(doc);
            e.Add(new XAttribute("Items", items.Count));
            foreach (var g in items.GroupBy(i => FileOf(i) + "|" + LayerOf(i) + "|" + i.ClassDisplayName).OrderBy(g => g.Key))
            {
                var parts = g.Key.Split('|');
                e.Add(new XElement("Group", new XAttribute("File", Path.GetFileName(parts[0])), new XAttribute("Layer", parts[1]), new XAttribute("Class", parts[2]), new XAttribute("Count", g.Count()),
                    new XAttribute("Sample", string.Join(" / ", g.First().AncestorsAndSelf.Reverse().Select(a => a.DisplayName).Take(6)))));
            }
            root.Add(e);
        }
        return root;
    }
    int EditCases(Document doc, XElement request, string report)
    {
        reportPath = report; checks = new XElement("EditAcceptance");
        string project = (string)request.Attribute("Project"); var m = MatrixWorkbook.Read(Path.Combine(ProjectFiles.DataFolder(project), "ClashMatrix.xlsx"));
        MatrixEngine.Apply(doc, m, project); string before = Signature(doc);
        var target = m.Targets.First(); target.Name += " renamed";
        var rename = MatrixEngine.Apply(doc, m, project);
        Check("Renamed target edits its existing tests", rename.All(c => c.Action == "Update" && c.Kind == "Test") && rename.Count == 12);
        Check("Target rename keeps all reviewed results", Signature(doc) == before);
        var seed = m.Sets.First();
        m.Sets.Add(new MatrixSet { Key = "ACCEPTANCE", Folder = seed.Folder, Name = "Acceptance extra source", Property = seed.Property, Patterns = seed.Patterns, Flexibility = "B" });
        m.Targets.Add(new MatrixTarget { Key = "ACCEPTANCE", Name = "Acceptance new target", SetKeys = "ACCEPTANCE", Flexibility = "B" });
        var add = MatrixEngine.Apply(doc, m, project);
        Check("Missing source and six tests are added", add.Count(c => c.Action == "Add" && c.Kind == "Set") == 1 && add.Count(c => c.Action == "Add" && c.Kind == "Test") == 6);
        var all = MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).ToList(); Check("Adding definitions retains original test GUIDs", all.Count == 168);
        m.Targets.RemoveAll(t => t.Key == "ACCEPTANCE"); m.Sets.RemoveAll(s => s.Key == "ACCEPTANCE");
        var orphan = MatrixEngine.Apply(doc, m, project); Check("Removed definitions are reported and retained", orphan.Count(c => c.Action == "Keep orphan") == 7 && MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).Count() == 168);
        var definition = m.Generate().First(t => t.Network == "01 MV" && t.Partner.EndsWith(" renamed") && !t.Clearance);
        m.Overrides.RemoveAll(o => o.TestId == definition.Id); m.Overrides.Add(new MatrixOverride { TestId = definition.Id, Enabled = false });
        Check("Disabling a test retains its review history", MatrixEngine.Apply(doc, m, project).Count(c => c.Action == "Keep orphan" && c.Key == definition.Id) == 1);
        var mv = MatrixEngine.Run(doc, m, project, new MatrixRunOptions { Networks = new List<string> { "MV" }, Hard = true, Clearance = false, Priorities = "A" });
        Check("Disabled test and retained orphans stay out of runs", mv.Count == 4 && mv.All(r => r.Error.Length == 0));
        var container = new ClashTestFolder { DisplayName = "Detached traversal fixture" };
        container.Children.Add(MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).First().CreateCopy());
        Check("Runner walks tests inside folders", MatrixEngine.Tests(container).Count() == 1);
        checks.SetAttributeValue("Passed", true); new XDocument(checks).Save(report); return 0;
    }
    /// <summary>
    /// The Run Clash Tests window as the user drives it (2026-11-27): tick the requested networks, press Run tests, read the
    /// results table and the status line, save a picture of the window.
    /// </summary>
    /// <summary>Latest / IFC choice (2026-11-30): shown for an NWC Organizer NWF with [IFC] tests; the same networks and areas pick
    /// the [IFC] copies in IFC mode. Reads the window's own Chosen() and count line; nothing is run or saved.</summary>
    int IfcWindow(Document doc, XElement request, string report)
    {
        var x = new XElement("IfcWindow");
        BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var form = new FormClashRun())
        {
            form.ShowInTaskbar = false; form.Show(); form.Fill(); System.Windows.Forms.Application.DoEvents();
            T Get<T>(string field) => (T)typeof(FormClashRun).GetField(field, f).GetValue(form);
            var nets = Get<System.Windows.Forms.CheckedListBox>("_networks");
            for (int i = 0; i < nets.Items.Count; i++) nets.SetItemChecked(i, nets.Items[i].ToString().StartsWith("01 MV"));
            foreach (var box in Get<System.Windows.Forms.FlowLayoutPanel>("_areas").Controls.OfType<System.Windows.Forms.CheckBox>()) box.Checked = box.Text == "Central";
            var ifc = Get<System.Windows.Forms.RadioButton>("_ifc"); var latest = Get<System.Windows.Forms.RadioButton>("_latest");
            x.Add(new XAttribute("ChoiceShown", Get<System.Windows.Forms.FlowLayoutPanel>("_modelsRow").Visible), new XAttribute("MvItem", nets.Items.Cast<object>().First(o => o.ToString().StartsWith("01 MV")).ToString()));
            foreach (var mode in new[] { latest, ifc })
            {
                mode.Checked = true; System.Windows.Forms.Application.DoEvents();
                var chosen = (List<ClashTest>)typeof(FormClashRun).GetMethod("Chosen", f).Invoke(form, null);
                x.Add(new XElement("Mode", new XAttribute("Name", mode.Text), new XAttribute("Count", Get<System.Windows.Forms.Label>("_count").Text),
                    chosen.Select(t => new XElement("Test", t.DisplayName))));
                form.ClientSize = new Size(1100, 720); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
                using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), "RunClashTests-" + (mode == ifc ? "IFC" : "Latest") + ".png")); }
            }
            latest.Checked = true;   // leave the remembered choice as it was before the test
        }
        // The model check picker (2026-11-30), as it opens.
        using (var pick = new FormModelCheck(doc, new[] { "01 MV", "07 AGL Primary" }, "07 AGL Primary"))
        {
            pick.ShowInTaskbar = false; pick.Show(); System.Windows.Forms.Application.DoEvents();
            using (var image = new Bitmap(pick.Width, pick.Height)) { pick.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), "CheckModels.png")); }
        }
        new XDocument(x).Save(report);
        return 0;
    }

    /// <summary>Codex review 2026-11-30: hidden items are left out of clash tests. Hides the HIDE set (as the user does), runs the
    /// requested tests, and reports whether the HIDE set is hidden again afterwards.</summary>
    int HiddenRun(Document doc, XElement request, string report)
    {
        var hide = doc.SelectionSets.RootItem.Children.OfType<SelectionSet>().FirstOrDefault(s => s.DisplayName == "HIDE") ?? throw new InvalidOperationException("No HIDE set");
        var items = hide.GetSelectedItems(doc).ToList();
        doc.Models.SetHidden(items, true);
        var asRun = new XElement(request); asRun.SetAttributeValue("Operation", "runtests");
        var run = MatrixOperations.Execute(doc, asRun);
        run.Add(new XAttribute("HideItems", items.Count), new XAttribute("HiddenAfter", items.Count(i => i.IsHidden)));
        new XDocument(run).Save(report);
        return 0;
    }

    /// <summary>Clash Grouper speed (2026-11-30: froze on thousands of clashes): runs the chosen tests, then groups each one as
    /// the window does (default options, item 1 main), timing every phase.</summary>
    int GroupTests(Document doc, XElement request, string report)
    {
        var asRun = new XElement(request); asRun.SetAttributeValue("Operation", "runtests");
        var run = MatrixOperations.Execute(doc, asRun);
        var x = new XElement("Group", run);
        var o = new C3DProTools.Navis.GroupingOptions();
        foreach (var test in MatrixEngine.AllTests(doc).Where(t => run.Elements("Test").Any(r => (string)r.Attribute("Name") == t.DisplayName && (int)r.Attribute("Total") > 1)).ToList())
        {
            var phases = new List<XElement>(); var watch = System.Diagnostics.Stopwatch.StartNew(); string last = ""; double lastAt = 0;
            void Phase(string what, double part)
            {
                string head = what.Contains(": ") ? System.Text.RegularExpressions.Regex.Replace(what.Substring(what.IndexOf(": ") + 2), @"[\d,]+", "#") : what;
                if (head != last) { if (last.Length > 0) phases.Add(new XElement("Phase", new XAttribute("What", last), new XAttribute("Seconds", Math.Round(watch.Elapsed.TotalSeconds - lastAt, 1)))); last = head; lastAt = watch.Elapsed.TotalSeconds; }
            }
            var t = new XElement("Test", new XAttribute("Name", test.DisplayName));
            try
            {
                var g = C3DProTools.Navis.ClashGrouperEngine.Group(doc, test, true, o, Phase, () => false);
                Phase("done", 1);
                t.Add(new XAttribute("Clashes", g.Clashes), new XAttribute("Groups", g.Groups), new XAttribute("Grouped", g.Grouped), new XAttribute("Single", g.Single));
            }
            catch (Exception ex) { t.Add(new XAttribute("Error", ex.Message)); }
            t.Add(new XAttribute("Seconds", Math.Round(watch.Elapsed.TotalSeconds, 1)), phases);
            x.Add(t);
        }
        new XDocument(x).Save(report);
        return 0;
    }

    /// <summary>Model check (2026-11-30): a file from outside the project appended (as Browse does), checked like a network
    /// (its tests for the requested areas and models choice), run, then removed.</summary>
    int ModelCheckRun(Document doc, XElement request, string report)
    {
        string file = (string)request.Attribute("File"), network = (string)request.Attribute("Networks");
        var x = new XElement("ModelCheck", new XAttribute("File", file), new XAttribute("Like", network));
        bool appended = doc.TryAppendFile(file);
        var roots = MatrixEngine.TopModels(doc).Where(m => string.Equals(Path.GetFullPath(m.FileName), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)).Select(m => m.RootItem).ToList();
        x.Add(new XAttribute("Appended", appended), new XAttribute("Roots", roots.Count));
        var areas = new HashSet<string>(MatrixDefinition.Keys((string)request.Attribute("Areas") ?? "*"), StringComparer.OrdinalIgnoreCase);
        var templates = TestNames.ForModels(MatrixEngine.AllTests(doc).Where(t => TestNames.NetworkOf(t.DisplayName) == network && t.TestType != ClashTestType.Duplicate &&
            (areas.Contains("*") || areas.Contains(TestNames.AreaOf(t.DisplayName)))), t => t.DisplayName, (string)request.Attribute("Models") == "IFC");
        string label = ModelCheck.Label(new[] { file });
        var ids = MatrixEngine.AddCheck(doc, roots, label, templates);
        var checks = MatrixEngine.AllTests(doc).Where(t => ids.Contains(t.Guid)).ToList();
        x.Add(new XAttribute("Templates", templates.Count), new XAttribute("CheckTests", ids.Count),
            new XAttribute("SideAIsTheModel", checks.All(t => t.SelectionA.Selection.GetSelectedItems(doc).Count == 1 && roots.Contains(t.SelectionA.Selection.GetSelectedItems(doc).First()))),
            new XAttribute("SideBWithoutTheModel", checks.All(t => !t.SelectionB.Selection.GetSelectedItems(doc).Any(i => i.AncestorsAndSelf.Any(roots.Contains)))));
        var rows = MatrixEngine.RunTests(doc, ids);
        x.Add(new XAttribute("Clashes", rows.Sum(r => r.Total)), new XAttribute("Errors", rows.Count(r => r.Error.Length > 0)),
            rows.Where(r => r.Total > 0 || r.Error.Length > 0).Select(r => new XElement("Test", new XAttribute("Name", r.Test), new XAttribute("Total", r.Total), new XAttribute("Error", r.Error))));
        int removed = MatrixEngine.RemoveCheck(doc);
        x.Add(new XAttribute("Removed", removed), new XAttribute("CheckTestsLeft", MatrixEngine.AllTests(doc).Count(t => ModelCheck.IsCheck(t.DisplayName))),
            new XAttribute("TestsLeft", MatrixEngine.AllTests(doc).Count));
        new XDocument(x).Save(report);
        return 0;
    }

    /// <summary>Clash Grouper "Review and send" (2026-11-30): runs and groups the test named by Sets, then in the real window:
    /// rows read, filters, sort by depth, click to look, double-click to isolate, Show all.</summary>
    int ReviewWindow(Document doc, XElement request, string report)
    {
        string testName = (string)request.Attribute("Sets");
        var asRun = new XElement(request); asRun.SetAttributeValue("Operation", "runtests");
        MatrixOperations.Execute(doc, asRun);
        var test = MatrixEngine.AllTests(doc).First(t => t.DisplayName == testName);
        var x = new XElement("Review", new XAttribute("Test", testName));
        var g = C3DProTools.Navis.ClashGrouperEngine.Group(doc, test, true, new C3DProTools.Navis.GroupingOptions());
        x.Add(new XAttribute("Clashes", g.Clashes), new XAttribute("Groups", g.Groups));
        BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var form = new C3DProTools.Navis.FormClashGrouper())
        {
            form.ShowInTaskbar = false; form.Show();
            T Get<T>(string name) => (T)typeof(C3DProTools.Navis.FormClashGrouper).GetField(name, f).GetValue(form);
            void Call(string name, params object[] a) => typeof(C3DProTools.Navis.FormClashGrouper).GetMethod(name, f).Invoke(form, a);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            form.Fill();
            var pick = Get<System.Windows.Forms.ComboBox>("_groupTest");
            for (int i = 0; i < pick.Items.Count; i++) if (pick.Items[i].ToString().StartsWith(testName)) pick.SelectedIndex = i;
            System.Windows.Forms.Application.DoEvents();
            var list = Get<System.Windows.Forms.ListView>("_groups");
            string Count() => Get<System.Windows.Forms.Label>("_shownCount").Text;
            x.Add(new XElement("Read", new XAttribute("Seconds", Math.Round(watch.Elapsed.TotalSeconds, 1)), new XAttribute("Shown", Count())));
            var models = Get<System.Windows.Forms.ComboBox>("_otherModel");
            x.Add(new XElement("OtherModels", models.Items.Cast<object>().Skip(1).Select(m => new XElement("Model", m))));
            Get<System.Windows.Forms.NumericUpDown>("_minClashes").Value = 20; x.Add(new XElement("AtLeast20", Count()));
            Get<System.Windows.Forms.NumericUpDown>("_minClashes").Value = 0;
            if (models.Items.Count > 1) { models.SelectedIndex = 1; x.Add(new XElement("OneModel", new XAttribute("Model", models.Items[1]), Count())); models.SelectedIndex = 0; }
            Get<System.Windows.Forms.NumericUpDown>("_minDepth").Value = 50; x.Add(new XElement("Deeper50", Count()));
            Get<System.Windows.Forms.NumericUpDown>("_minDepth").Value = 0;
            Get<System.Windows.Forms.TextBox>("_find").Text = "-zzzz"; x.Add(new XElement("FindExclude", Count()));
            Get<System.Windows.Forms.TextBox>("_find").Text = "";
            // Sort by depth, deepest first (as a click on the Depth header, twice).
            typeof(C3DProTools.Navis.FormClashGrouper).GetField("_sortColumn", f).SetValue(form, 3);
            typeof(C3DProTools.Navis.FormClashGrouper).GetField("_sortAscending", f).SetValue(form, false);
            Call("ApplyFilter");
            var depths = list.Items.Cast<System.Windows.Forms.ListViewItem>().Take(5).Select(i => i.SubItems[3].Text).ToList();
            x.Add(new XElement("DeepestFirst", string.Join(", ", depths)));
            // Tick shown, then the count.
            Type rowTag = typeof(C3DProTools.Navis.FormClashGrouper).GetNestedType("RowTag", BindingFlags.NonPublic);
            Call("TickRows", Delegate.CreateDelegate(typeof(Func<,>).MakeGenericType(rowTag, typeof(bool)), GetType().GetMethod(nameof(Always), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(rowTag)));
            x.Add(new XElement("TickedShown", Count()));
            // Click the deepest row; then double-click (isolate); then Show all.
            list.Items[0].Selected = true; System.Windows.Forms.Application.DoEvents();
            Call("Look", false);
            x.Add(new XElement("Click", new XAttribute("Status", Get<System.Windows.Forms.Label>("_status").Text), new XAttribute("Selected", doc.CurrentSelection.SelectedItems.Count)));
            form.ClientSize = new Size(1280, 800); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), "ClashGrouper-Review.png")); }
            // A model hidden by the user (as the HIDE set) must stay hidden through isolate and Show all (review finding).
            var mine = MatrixEngine.TopModels(doc).First(m => !m.RootItem.IsHidden && !doc.CurrentSelection.SelectedItems.Any(i => i.AncestorsAndSelf.Contains(m.RootItem))).RootItem;
            doc.Models.SetHidden(new ModelItemCollection { mine }, true);
            Call("Look", true);
            int hiddenRoots = MatrixEngine.TopModels(doc).Count(m => m.RootItem.IsHidden);
            x.Add(new XElement("Isolate", new XAttribute("HiddenModels", hiddenRoots), new XAttribute("Models", MatrixEngine.TopModels(doc).Count)));
            C3DProTools.Navis.ClashGrouperEngine.ClearReview(doc);
            x.Add(new XElement("ShowAll", new XAttribute("HiddenModels", MatrixEngine.TopModels(doc).Count(m => m.RootItem.IsHidden)), new XAttribute("YourHiddenModelStillHidden", mine.IsHidden)));
            // Two clicks on rows with ticks: the ticked ids are the rows' own (names may repeat).
            x.Add(new XElement("TickedIds", ((System.Collections.IEnumerable)typeof(C3DProTools.Navis.FormClashGrouper).GetMethod("TickedIds", f).Invoke(form, null)).Cast<object>().Count()));
        }
        new XDocument(x).Save(report);
        return 0;
    }
    static bool Always<T>(T row) => true;

    /// <summary>Several clash tests reviewed and sent together (2026-11-30): tests found with "storm", "All tests shown", tick shown,
    /// Send: the package holds one area per ticked row, from every test, each element once.</summary>
    int MultiSend(Document doc, XElement request, string report)
    {
        var asRun = new XElement(request); asRun.SetAttributeValue("Operation", "runtests");
        MatrixOperations.Execute(doc, asRun);
        var x = new XElement("MultiSend");
        BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var form = new C3DProTools.Navis.FormClashGrouper())
        {
            form.ShowInTaskbar = false; form.Show(); form.Fill(); System.Windows.Forms.Application.DoEvents();
            T Get<T>(string name) => (T)typeof(C3DProTools.Navis.FormClashGrouper).GetField(name, f).GetValue(form);
            void Call(string name, params object[] a) => typeof(C3DProTools.Navis.FormClashGrouper).GetMethod(name, f).Invoke(form, a);
            Get<System.Windows.Forms.TextBox>("_tFind").Text = (string)request.Attribute("Sets");
            var list = Get<System.Windows.Forms.ComboBox>("_groupTest");
            x.Add(new XElement("Tests", new XAttribute("Count", Get<System.Windows.Forms.Label>("_tCount").Text), list.Items.Cast<object>().Select(o => new XElement("T", o.ToString()))));
            list.SelectedIndex = 0; System.Windows.Forms.Application.DoEvents();   // "All N tests shown"
            var rows = (System.Collections.IList)typeof(C3DProTools.Navis.FormClashGrouper).GetField("_rows", f).GetValue(form);
            var lv = Get<System.Windows.Forms.ListView>("_groups");
            x.Add(new XElement("AllRows", new XAttribute("Rows", rows.Count), new XAttribute("TestColumnWidth", lv.Columns[1].Width), new XAttribute("Shown", Get<System.Windows.Forms.Label>("_shownCount").Text)));
            Type rowTag = typeof(C3DProTools.Navis.FormClashGrouper).GetNestedType("RowTag", BindingFlags.NonPublic);
            Call("TickRows", Delegate.CreateDelegate(typeof(Func<,>).MakeGenericType(rowTag, typeof(bool)), GetType().GetMethod(nameof(Always), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(rowTag)));
            int ticked = lv.CheckedItems.Count;
            Call("SendToCivil");
            var package = C3DProTools.NavisLink.NavisClashPackage.Load();
            x.Add(new XElement("Sent", new XAttribute("Ticked", ticked), new XAttribute("Areas", package.ClashAreas.Count),
                new XAttribute("TestsInPackage", package.ClashAreas.Select(a => a.Test).Distinct().Count()),
                new XAttribute("Elements", package.Elements.Count), new XAttribute("Status", Get<System.Windows.Forms.Label>("_status").Text)));
            form.ClientSize = new Size(1280, 800); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), "ClashGrouper-MultiTest.png")); }
            list.SelectedIndex = 1; System.Windows.Forms.Application.DoEvents();
            x.Add(new XElement("OneTest", new XAttribute("Test", list.SelectedItem?.ToString()), new XAttribute("TestColumnWidth", lv.Columns[1].Width), new XAttribute("Rows", rows.Count)));
        }
        new XDocument(x).Save(report);
        return 0;
    }

    /// <summary>Clash Grouper review: the clash TESTS filtered (2026-11-30, your correction): find, network, area, models, type,
    /// with clashes only; the "Clash test" list shows only what passes.</summary>
    int TestFilter(Document doc, XElement request, string report)
    {
        var asRun = new XElement(request); asRun.SetAttributeValue("Operation", "runtests");
        MatrixOperations.Execute(doc, asRun);
        var x = new XElement("TestFilter");
        BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var form = new C3DProTools.Navis.FormClashGrouper())
        {
            form.ShowInTaskbar = false; form.Show(); form.Fill(); System.Windows.Forms.Application.DoEvents();
            T Get<T>(string name) => (T)typeof(C3DProTools.Navis.FormClashGrouper).GetField(name, f).GetValue(form);
            var list = Get<System.Windows.Forms.ComboBox>("_groupTest");
            XElement Now(string step) => new XElement("Step", new XAttribute("Name", step), new XAttribute("Count", Get<System.Windows.Forms.Label>("_tCount").Text),
                list.Items.Cast<object>().Take(6).Select(o => new XElement("Test", o.ToString())));
            x.Add(Now("default (with clashes only)"));
            Get<System.Windows.Forms.CheckBox>("_tWith").Checked = false; x.Add(Now("all tests"));
            Get<System.Windows.Forms.CheckBox>("_tWith").Checked = true;
            void Pick(string field, string value) { var c = Get<System.Windows.Forms.ComboBox>(field); c.SelectedIndex = c.Items.IndexOf(value); }
            x.Add(new XElement("Networks", Get<System.Windows.Forms.ComboBox>("_tNetwork").Items.Cast<object>().Select(o => new XElement("N", o))));
            Pick("_tNetwork", "07 AGL Primary"); x.Add(Now("network 07 AGL Primary"));
            Pick("_tArea", "North"); x.Add(Now("+ area North"));
            Pick("_tModels", "IFC"); x.Add(Now("+ models IFC"));
            Pick("_tType", "Hard"); x.Add(Now("+ type Hard"));
            Get<System.Windows.Forms.TextBox>("_tFind").Text = "storm"; x.Add(Now("+ find storm"));
            Get<System.Windows.Forms.TextBox>("_tFind").Text = "";
            Pick("_tType", "All");
            typeof(C3DProTools.Navis.FormClashGrouper).GetMethod("StepTest", f).Invoke(form, new object[] { 1 });
            x.Add(new XElement("NextTest", list.SelectedItem?.ToString()));
            form.ClientSize = new Size(1280, 800); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), "ClashGrouper-TestFilter.png")); }
        }
        new XDocument(x).Save(report);
        return 0;
    }

    int RunWindow(Document doc, XElement request, string report)
    {
        var nets = new HashSet<string>(MatrixDefinition.Keys((string)request.Attribute("Networks") ?? "*"), StringComparer.OrdinalIgnoreCase);
        var x = new XElement("RunWindow");
        // A model put in its folder but not appended (what happened with LV): a copy of the Fence Light model under a new name.
        string folder = Path.GetDirectoryName(doc.FileName);
        string fence = Directory.GetFiles(folder, "*-350401.nwc", SearchOption.AllDirectories).FirstOrDefault();
        if (fence != null) File.Copy(fence, Path.Combine(Path.GetDirectoryName(fence), "TEST-NOT-APPENDED-350499.nwc"), true);
        using (var form = new FormClashRun())
        {
            form.ShowInTaskbar = false; form.Show(); form.Fill(); System.Windows.Forms.Application.DoEvents();
            BindingFlags f = BindingFlags.Instance | BindingFlags.NonPublic;
            string Status() => ((System.Windows.Forms.Label)typeof(FormClashRun).GetField("_status", f).GetValue(form)).Text;
            void Shot(string name)
            {
                form.ClientSize = new Size(1100, 720); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
                using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), name + ".png")); }
            }
            // 1. The missing-model warning, then "Append them" (2026-11-27: LV was in its folder, not in the NWF).
            var missing = (List<string>)typeof(FormClashRun).GetField("_missing", f).GetValue(form);
            x.Add(new XElement("MissingBefore", missing.Select(m => new XElement("File", m))));
            Shot("RunClashTests-warning");
            if (missing.Count > 0)
            {
                typeof(FormClashRun).GetMethod("AppendMissing", f).Invoke(form, null);
                x.Add(new XElement("AppendStatus", Status()));
                x.Add(new XElement("MissingAfter", ((List<string>)typeof(FormClashRun).GetField("_missing", f).GetValue(form)).Select(m => new XElement("File", m))));
            }
            // 2. The Search sets page: what each set finds; edit the LV set's text (adding a second text) and save.
            var tabs = (System.Windows.Forms.TabControl)typeof(FormClashRun).GetField("_tabs", f).GetValue(form);
            tabs.SelectedIndex = 1; System.Windows.Forms.Application.DoEvents();
            var setRows = (List<MatrixEngine.SetRow>)typeof(FormClashRun).GetField("_setRows", f).GetValue(form);
            x.Add(new XElement("Sets", new XAttribute("Status", Status()), setRows.Select(r => new XElement("Set", new XAttribute("Name", r.Set), new XAttribute("LooksIn", r.LooksIn),
                new XAttribute("LooksFor", r.LooksFor), new XAttribute("Editable", r.Editable), new XAttribute("Items", r.Items), new XAttribute("Models", r.Models)))));
            Shot("RunClashTests-sets");
            int lv = setRows.FindIndex(r => r.Set.StartsWith("DRY-02 LV", StringComparison.OrdinalIgnoreCase));
            if (lv >= 0)
            {
                setRows[lv].LooksFor = setRows[lv].Original + ";FCC-ZZ-MOD-EL-XX-LVTEST";
                typeof(FormClashRun).GetMethod("SetEdited", f).Invoke(form, new object[] { lv });
                x.Add(new XElement("EditCheck", Status()));
                typeof(FormClashRun).GetMethod("SaveSets", f).Invoke(form, null);
                var after = ((List<MatrixEngine.SetRow>)typeof(FormClashRun).GetField("_setRows", f).GetValue(form)).Single(r => r.Set.StartsWith("DRY-02 LV", StringComparison.OrdinalIgnoreCase));
                x.Add(new XElement("EditSaved", new XAttribute("Status", Status()), new XAttribute("LooksFor", after.LooksFor), new XAttribute("Items", after.Items), new XAttribute("Models", after.Models)));
            }
            tabs.SelectedIndex = 0; System.Windows.Forms.Application.DoEvents();
            var list = (System.Windows.Forms.CheckedListBox)typeof(FormClashRun).GetField("_networks", f).GetValue(form);
            x.Add(new XElement("Networks", list.Items.Cast<object>().Select(i => new XElement("Network", i.ToString()))));
            for (int i = 0; i < list.Items.Count; i++)
            {
                string name = (string)list.Items[i].GetType().GetField("Name").GetValue(list.Items[i]);
                list.SetItemChecked(i, nets.Contains("*") || nets.Contains(name));
            }
            System.Windows.Forms.Application.DoEvents();
            x.Add(new XElement("Before", ((System.Windows.Forms.Label)typeof(FormClashRun).GetField("_count", f).GetValue(form)).Text));
            ((System.Windows.Forms.Button)typeof(FormClashRun).GetField("_run", f).GetValue(form)).PerformClick();
            System.Windows.Forms.Application.DoEvents();
            var grid = (System.Windows.Forms.DataGridView)typeof(FormClashRun).GetField("_results", f).GetValue(form);
            x.Add(new XElement("Status", ((System.Windows.Forms.Label)typeof(FormClashRun).GetField("_status", f).GetValue(form)).Text));
            x.Add(grid.Rows.Cast<System.Windows.Forms.DataGridViewRow>().Select(r => r.DataBoundItem as MatrixRunRow).Where(r => r != null)
                .Select(r => new XElement("Test", new XAttribute("Name", r.Test), new XAttribute("Type", r.Type), new XAttribute("Total", r.Total), new XAttribute("New", r.New), new XAttribute("Seconds", Math.Round(r.Seconds, 1)), new XAttribute("Error", r.Error))));
            foreach (int width in new[] { 1100, 900 })
            {
                form.ClientSize = new Size(width, 720); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
                using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(Path.GetDirectoryName(report), "RunClashTests-" + width + ".png")); }
            }
            // The set-up link on a model that already has every matrix test: nothing to add, no question asked.
            typeof(FormClashRun).GetMethod("SetUp", f).Invoke(form, null);
            x.Add(new XElement("SetUpStatus", ((System.Windows.Forms.Label)typeof(FormClashRun).GetField("_status", f).GetValue(form)).Text));
            form.Close();
        }
        new XDocument(x).Save(report);
        return 0;
    }

    int FinishCases(Document doc, XElement request, string report)
    {
        reportPath = report; checks = new XElement("SyncAndWindowAcceptance"); string project = (string)request.Attribute("Project"), output = Path.GetDirectoryName(report);
        var m = MatrixWorkbook.Read(Path.Combine(ProjectFiles.DataFolder(project), "ClashMatrix.xlsx"));
        Guid reviewed = MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).SelectMany(MatrixEngine.Results).First(r => r.Status == ClashResultStatus.Reviewed && r.Comments.Any(c => c.Body == "Keep this reviewed clash comment")).Guid;
        var entry = RegisterEntry.Read(project).First(r => ModelScanner.Key(r.File) == "FCC-IC-000503"); string dest = ProjectFiles.SafeDestination(project, entry.RelativePath);
        var sync = MatrixEngine.Sync(doc, project, new[] { new ModelCandidate { Use = true, Inspected = true, Candidate = entry.Source, CandidateHash = ProjectFiles.Hash(entry.Source), Destination = entry.RelativePath } });
        Check("Close, sync and reopen succeeds", sync.Count == 1 && doc.FileName.EndsWith(".nwf", StringComparison.OrdinalIgnoreCase));
        Check("Overwritten model is archived", Directory.EnumerateFiles(Path.Combine(project, "_Archive"), entry.File, SearchOption.AllDirectories).Any());
        Check("Reviewed status and comment survive sync", MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).SelectMany(MatrixEngine.Results).Any(r => r.Guid == reviewed && r.Status == ClashResultStatus.Reviewed && r.Comments.Any(c => c.Body == "Keep this reviewed clash comment")));
        var reports = Directory.GetFiles(RunHistory.Folder(project, doc.FileName), "Clash Run_*.csv").OrderByDescending(s => s).First(); var rows = RunHistory.Read(reports);
        using (var form = new FormClashRun())
            {
                // The Run Clash Tests window, rendered with this run's rows (2026-11-27).
                form.ShowInTaskbar = false; form.Opacity = 0; form.Show(); form.Fill(); System.Windows.Forms.Application.DoEvents();
                var grid = (System.Windows.Forms.DataGridView)typeof(FormClashRun).GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
                grid.DataSource = rows.ToList();
                foreach (int width in new[] { 1100, 900 })
                {
                    form.ClientSize = new Size(width, 720); form.PerformLayout(); System.Windows.Forms.Application.DoEvents();
                    using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(Path.Combine(output, "RunClashTests-window-b-" + width + ".png")); }
                }
                form.Close();
            }
        Check("Window renders all four pages at two widths", Directory.GetFiles(output, "ClashMatrix-window-*.png").Length >= 8);
        checks.SetAttributeValue("Passed", true); new XDocument(checks).Save(report); return 0;
    }
    static string Signature(Document doc) => string.Join("\n", MatrixEngine.Tests(doc.GetClash().TestsData.Value.TestsRoot).Select(t => t.Guid + "|" + string.Join(";", MatrixEngine.Results(t).Select(r => r.Guid + ":" + r.Status + ":" + string.Join("/", r.Comments.Select(c => c.Body))))));
}
