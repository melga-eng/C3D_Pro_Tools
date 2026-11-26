using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Color = System.Drawing.Color;
using Application = System.Windows.Forms.Application;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>One modal project window; Navisworks API work always stays on its UI thread.</summary>
    public sealed class FormClashMatrix : Form
    {
        readonly Document doc;
        readonly string project;
        readonly string settingsPath;
        readonly TextBox workbook = new TextBox { Dock = DockStyle.Fill };
        readonly TextBox sourceRoot = new TextBox { Width = 500 };
        readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        readonly TableLayoutPanel settings = PanelLayout(3);
        readonly DataGridView changes = Grid();
        readonly DataGridView candidates = Grid();
        readonly DataGridView results = Grid();
        readonly DataGridView health = Grid();
        readonly DataGridView history = Grid();
        readonly CheckedListBox networks = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        readonly CheckBox hard = new CheckBox { Text = "Hard", Checked = true, AutoSize = true };
        readonly CheckBox clearance = new CheckBox { Text = "Clearance", Checked = true, AutoSize = true };
        readonly CheckBox pa = new CheckBox { Text = "A", Checked = true, AutoSize = true }, pb = new CheckBox { Text = "B", Checked = true, AutoSize = true }, pc = new CheckBox { Text = "C", Checked = true, AutoSize = true };
        readonly Button apply;
        MatrixDefinition matrix;
        ScanResult scan;
        List<MatrixRunRow> lastRun = new List<MatrixRunRow>();
        bool busy, previewed;
        string lastCsv = "";
        string[] rememberedNetworks = new string[0];

        public FormClashMatrix(Document document)
        {
            doc = document; project = Path.GetDirectoryName(doc.FileName);
            settingsPath = Path.Combine(ProjectFiles.DataFolder(project), "State", Path.GetFileName(doc.FileName) + ".settings.xml");
            Text = "C3D Pro · Clash Matrix"; Name = "FormClashMatrix";
            Font = new Font("Segoe UI", 9f); AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(1220, 820); MinimumSize = new Size(980, 700); StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(247, 246, 241); ForeColor = Color.FromArgb(38, 52, 61);
            var root = PanelLayout(1); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); root.Padding = new Padding(16); root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var heading = new Label { Text = "CLASH MATRIX   /   " + Path.GetFileNameWithoutExtension(doc.FileName), AutoSize = true, Font = new Font(Font.FontFamily, 13f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 12) }; root.Controls.Add(heading, 0, 0);
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115)); settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            settings.Controls.Add(new Label { Text = "Excel definition", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0); settings.Controls.Add(workbook, 1, 0);
            var fileActions = Buttons(Button("Browse…", BrowseWorkbook), Button("Open Excel", () => Open(workbook.Text)), Button("Save NWF", SaveNwf)); fileActions.WrapContents = false; fileActions.MinimumSize = new Size(355, 45);
            settings.Controls.Add(fileActions, 2, 0); root.Controls.Add(settings, 0, 1);
            var matrixPage = Page("1  Matrix");
            apply = Button("Apply updates", ApplyMatrix); apply.Enabled = false;
            var matrixBar = Buttons(Button("Create editable matrix", CreateMatrix), Button("Load / Preview", Preview), apply, Button("Export fresh matrix…", ExportMatrix));
            Populate(matrixPage, "The Excel inputs own the rules. Preview changes, then Apply. Existing results stay; tests removed from Excel are retained as orphans. Applying does not rerun tests or save the NWF.\nClearance values from the prototype remain PROVISIONAL until you approve the project separation rules.", matrixBar, changes);
            var modelPage = Page("2  Models");
            var modelBar = Buttons(new Label { Text = "Source folders", AutoSize = true, Anchor = AnchorStyles.Left }, sourceRoot, Button("Browse…", BrowseRoot), AsyncButton("Scan", ScanModels), AsyncButton("Inspect checked / selected", InspectModels), Button("Match to existing model…", MatchExistingModel), Button("Save, close & Sync checked", SyncModels));
            Populate(modelPage, "Scan compares document numbers, dates and file contents. Inspect candidates, then match a renamed / renumbered export to its existing model slot, or give a new split model its own Destination.\nSync backs up and saves this NWF, closes it to release file locks, archives and replaces the checked files, then reopens it. Source files are kept. Preview the matrix and check health next.", modelBar, candidates);
            var runPage = Page("3  Run tests");
            var runBody = PanelLayout(2); runBody.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 225)); runBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); runBody.Controls.Add(networks, 0, 0); runBody.Controls.Add(results, 1, 0);
            Populate(runPage, "Choose the network(s) you changed. If a model from another party changed, use All networks. Runs keep existing review information; save the NWF to retain the new results.\nThe report compares present clash GUIDs with the previous successful run of each test. Changed tolerances start a new comparison baseline.",
                Buttons(Button("All networks", () => CheckNetworks(true)), Button("None", () => CheckNetworks(false)), hard, clearance, new Label { Text = "Priority", AutoSize = true }, pa, pb, pc, Button("Run selected", RunSelected), Button("Export report…", ExportReport)), runBody);
            var healthPage = Page("4  Health & history");
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 7 };
            split.Panel1.Controls.Add(health); split.Panel2.Controls.Add(history);
            Populate(healthPage, "Health checks missing / empty sets, empty test sides, unrepresented models and duplicate sources. Scan the source folders first to include stale-export checks.\nThe lower table lists saved runs for this NWF. Select a run to load or export its report.", Buttons(Button("Check health", Health), Button("Refresh history", LoadHistory), Button("Load selected run", LoadSelectedHistory), Button("Open reports folder", () => Open(RunHistory.Folder(project, doc.FileName)))), split);
            root.Controls.Add(tabs, 0, 2); root.Controls.Add(status, 0, 3); Controls.Add(root);
            results.DataBindingComplete += (s, e) => ConfigureRunGrid();
            workbook.Text = Path.Combine(ProjectFiles.DataFolder(project), "ClashMatrix.xlsx"); sourceRoot.Text = DefaultSourceRoot(project);
            ReadSettings(); workbook.TextChanged += (s, e) => { previewed = false; apply.Enabled = false; };
            Shown += (s, e) => { if (File.Exists(workbook.Text)) Guard(Preview); else Status("Create the editable matrix to begin. Your existing generated workbook is kept."); Guard(LoadHistory); };
            FormClosing += (s, e) => { if (busy) e.Cancel = true; else Guard(SaveSettings); };
        }
        static string DefaultSourceRoot(string path)
        {
            var parent = Directory.GetParent(path); if (parent != null && parent.Name.Equals("_General Files", StringComparison.OrdinalIgnoreCase)) return parent.Parent.FullName;
            return Directory.GetParent(path)?.FullName ?? path;
        }
        static TableLayoutPanel PanelLayout(int columns) => new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, AutoSize = false, Margin = new Padding(0), GrowStyle = TableLayoutPanelGrowStyle.AddRows };
        static DataGridView Grid() => new DataGridView { Dock = DockStyle.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle, AutoGenerateColumns = true, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = true, ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText, DefaultCellStyle = new DataGridViewCellStyle { SelectionBackColor = Color.FromArgb(217, 229, 233), SelectionForeColor = Color.Black }, ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(38, 63, 80), ForeColor = Color.White, WrapMode = DataGridViewTriState.True }, EnableHeadersVisualStyles = false };
        TabPage Page(string title) { var page = new TabPage(title) { Padding = new Padding(10), BackColor = BackColor }; tabs.TabPages.Add(page); return page; }
        static FlowLayoutPanel Buttons(params Control[] controls)
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(0, 5, 0, 7), Margin = new Padding(0) }; panel.Controls.AddRange(controls); return panel;
        }
        Button Button(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(9, 5, 9, 5), Margin = new Padding(0, 0, 8, 4), FlatStyle = FlatStyle.Flat, BackColor = Color.White }; b.FlatAppearance.BorderColor = Color.FromArgb(190, 187, 177);
            b.Click += (s, e) => { if (!busy) Guard(action); }; return b;
        }
        Button AsyncButton(string text, Func<Task> action)
        {
            var button = new Button { Text = text, AutoSize = true, Padding = new Padding(9, 5, 9, 5), Margin = new Padding(0, 0, 8, 4), BackColor = Color.White };
            button.Click += async (s, e) => { if (busy) return; try { await action(); } catch (Exception ex) { Guard(() => throw ex); } };
            return button;
        }
        static void Populate(TabPage page, string text, Control bar, Control body)
        {
            var layout = PanelLayout(1); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.RowCount = 3; layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var note = new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, 8), MaximumSize = new Size(1800, 0) };
            layout.Controls.Add(note, 0, 0); layout.Controls.Add(bar, 0, 1); layout.Controls.Add(body, 0, 2); page.Controls.Add(layout);
        }
        void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) { Status(ex.Message); MessageBox.Show(this, ex.Message, "Clash Matrix", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        void Status(string text) { status.Text = text; status.Refresh(); }
        void Busy(bool value) { busy = value; tabs.Enabled = settings.Enabled = !value; UseWaitCursor = value; }
        void LoadMatrix()
        {
            MatrixEngine.RequireProject(doc, project); matrix = MatrixWorkbook.Read(workbook.Text);
            var chosen = new HashSet<string>(networks.CheckedItems.Cast<string>().Concat(rememberedNetworks)); networks.Items.Clear();
            foreach (var n in matrix.Networks) networks.Items.Add(n.Label, chosen.Contains(n.Label)); rememberedNetworks = new string[0];
        }
        void Preview()
        {
            LoadMatrix(); var state = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName)); var plan = MatrixEngine.Preview(doc, matrix, state);
            // Adopt matching prototype items even when there is nothing to Apply, before the engineer renames them in Excel.
            state.Write(MatrixBindings.PathFor(project, doc.FileName));
            changes.DataSource = new BindingList<MatrixChange>(plan); previewed = true; apply.Enabled = plan.Any(c => c.Action == "Add" || c.Action == "Update");
            Status(matrix.Sets.Count + " sets · " + matrix.Generate().Count + " active tests · " + plan.Count(c => c.Action != "Keep orphan") + " changes · " + plan.Count(c => c.Action == "Keep orphan") + " retained orphans"); SaveSettings();
        }
        void ApplyMatrix()
        {
            if (!previewed) { Preview(); return; }
            // Re-read Excel and recompute against the document at the time of Apply.
            LoadMatrix(); Busy(true);
            try { var done = MatrixEngine.Apply(doc, matrix, project); changes.DataSource = new BindingList<MatrixChange>(done); Status("Applied " + done.Count(c => c.Action != "Keep orphan") + " changes. Existing review data retained. Run the tests, then Save NWF."); }
            finally { Busy(false); apply.Enabled = false; previewed = false; }
        }
        void CreateMatrix()
        {
            string path = ChooseWorkbook("Create editable matrix", "ClashMatrix.xlsx"); if (path == null) return;
            if (File.Exists(path)) throw new IOException("Choose a new filename; creating the template must not overwrite an existing workbook.");
            MatrixWorkbook.Write(path, MatrixOperations.DefaultDefinition()); workbook.Text = path; Preview();
        }
        void ExportMatrix()
        {
            LoadMatrix(); string path = ChooseWorkbook("Export refreshed matrix and test list", "ClashMatrix-refreshed.xlsx"); if (path == null) return;
            MatrixWorkbook.Write(path, matrix); workbook.Text = path; Preview(); Status("Exported refreshed inputs, matrix and test list: " + path);
        }
        string ChooseWorkbook(string title, string file)
        {
            Directory.CreateDirectory(ProjectFiles.DataFolder(project));
            using (var dialog = new SaveFileDialog { Title = title, Filter = "Excel workbook (*.xlsx)|*.xlsx", InitialDirectory = ProjectFiles.DataFolder(project), FileName = file, OverwritePrompt = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                if (!ProjectFiles.Inside(dialog.FileName, project)) throw new InvalidDataException("Save this workbook inside the clash project folder.");
                return dialog.FileName;
            }
        }
        void BrowseWorkbook() { using (var d = new OpenFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", InitialDirectory = ProjectFiles.DataFolder(project) }) if (d.ShowDialog(this) == DialogResult.OK) { workbook.Text = d.FileName; Preview(); } }
        void BrowseRoot() { using (var d = new FolderBrowserDialog { SelectedPath = sourceRoot.Text, Description = "Folder containing source exports and DWGs" }) if (d.ShowDialog(this) == DialogResult.OK) sourceRoot.Text = d.SelectedPath; }
        void SaveNwf() { MatrixEngine.RequireProject(doc, project); ProjectFiles.Backup(doc.FileName); if (!doc.TrySaveFile(doc.FileName)) throw new IOException("Navisworks could not save the NWF."); Status("Saved NWF; timestamped backup retained."); }
        static void Open(string path) { if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("Not found", path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        async Task ScanModels()
        {
            string root = sourceRoot.Text; MatrixEngine.RequireProject(doc, project); Busy(true);
            try
            {
                Status("Scanning source folders and comparing model contents…");
                scan = await Task.Run(() => ModelScanner.Scan(root, project)); candidates.DataSource = new BindingList<ModelCandidate>(scan.Candidates);
                candidates.ReadOnly = false; foreach (DataGridViewColumn column in candidates.Columns) column.ReadOnly = column.DataPropertyName != "Use" && column.DataPropertyName != "Destination";
                foreach (string name in new[] { "CandidateHash", "CurrentHash", "Inspected", "Blocked" }) candidates.Columns[name].Visible = false;
                Status(scan.Candidates.Count + " candidate rows · " + scan.Issues.Count + " source issues. Check rows, inspect, then Sync."); SaveSettings();
            }
            catch (Exception ex) { Guard(() => throw ex); }
            finally { Busy(false); }
        }
        List<ModelCandidate> ChosenCandidates()
        {
            candidates.EndEdit(); var chosen = scan?.Candidates.Where(c => c.Use).ToList() ?? new List<ModelCandidate>();
            if (chosen.Count == 0) chosen = candidates.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem as ModelCandidate).Where(r => r != null).ToList();
            if (chosen.Count == 0) throw new InvalidOperationException("Check or select the candidate rows to inspect."); return chosen;
        }
        async Task InspectModels()
        {
            var chosen = ChosenCandidates(); var current = MatrixEngine.Profile(doc); Busy(true);
            try
            {
                string folder = Path.Combine(ProjectFiles.DataFolder(project), "Scan Reports"); Directory.CreateDirectory(folder);
                string input = Path.Combine(folder, "Candidates-" + ProjectFiles.Stamp() + ".xml"), output = input.Replace(".xml", "-profiles.xml");
                new XDocument(new XElement("Files", chosen.Select(c => c.Candidate).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => new XElement("File", p)))).Save(input);
                Status("Inspecting " + chosen.Count + " candidates in a separate Navisworks process…");
                await Task.Run(() => InspectProcess(input, output));
                ModelScanner.ApplyProfiles(scan, ModelProfile.Read(output), current); candidates.Refresh();
                Status("Inspection finished. Review internal sources, notes and destinations before Sync.");
            }
            catch (Exception ex) { Guard(() => throw ex); }
            finally { Busy(false); }
        }
        void MatchExistingModel()
        {
            candidates.EndEdit(); var selected = candidates.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem as ModelCandidate).Where(r => r != null).ToList();
            if (selected.Count != 1) throw new InvalidOperationException("Select one candidate row to match to its existing model.");
            var entries = RegisterEntry.Read(project); if (entries.Count == 0) throw new InvalidOperationException("This project has no model register yet. Enter a new relative Destination instead.");
            using (var dialog = new Form { Text = "Match renamed export to existing model", ClientSize = new Size(900, 170), MinimumSize = new Size(650, 210), StartPosition = FormStartPosition.CenterParent, Font = Font, AutoScaleMode = AutoScaleMode.Dpi })
            {
                var panel = PanelLayout(1); panel.Padding = new Padding(12); panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var label = new Label { Text = "The selected export will replace this fixed model slot. The old file is archived, the NWF link stays stable, and future scans follow the new source document number.", Dock = DockStyle.Fill, AutoSize = true };
                var list = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DataSource = entries, DisplayMember = "RelativePath" };
                var ok = new Button { Text = "Use this model slot", AutoSize = true, DialogResult = DialogResult.OK }; var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                panel.Controls.Add(label, 0, 0); panel.Controls.Add(list, 0, 1); panel.Controls.Add(Buttons(ok, cancel), 0, 2); dialog.Controls.Add(panel); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var entry = (RegisterEntry)list.SelectedItem; selected[0].Destination = entry.RelativePath; selected[0].Current = ProjectFiles.SafeDestination(project, entry.RelativePath); selected[0].Use = true; candidates.Refresh();
            }
        }
        static void InspectProcess(string input, string output)
        {
            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), exe = Path.Combine(dir, "ClashMatrix.Automation.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("The background inspection host is missing; install the complete dev bundle.", exe);
            string Q(string s) => "\"" + s + "\"";
            using (var p = Process.Start(new ProcessStartInfo(exe, "inspect " + Q(input) + " - C3DProTools.ClashMatrix.C3DPro " + Q(output)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true }))
            {
                var error = p.StandardError.ReadToEndAsync(); var text = p.StandardOutput.ReadToEndAsync(); p.WaitForExit();
                if (!File.Exists(output)) throw new IOException("Background model inspection failed: " + error.GetAwaiter().GetResult());
                Task.WaitAll(error, text);
            }
        }
        void SyncModels()
        {
            candidates.EndEdit(); if (scan == null || !scan.Candidates.Any(r => r.Use)) throw new InvalidOperationException("Check the inspected candidates to copy.");
            MatrixEngine.RequireProject(doc, project); Busy(true);
            try
            {
                var selected = scan.Candidates.Where(c => c.Use).ToList(); Status("Saving and closing the NWF, applying checked model updates, then reopening…"); var done = MatrixEngine.Sync(doc, project, selected);
                foreach (var row in selected) row.Use = false;
                candidates.Refresh(); previewed = false; apply.Enabled = false;
                Status("Synced " + done.Count + " model(s); old files archived, NWF reopened. Preview the matrix and check health next.");
                File.WriteAllLines(Path.Combine(ProjectFiles.DataFolder(project), "Scan Reports", "Sync-" + ProjectFiles.Stamp() + ".txt"), done);
            }
            finally { Busy(false); }
        }
        void CheckNetworks(bool value) { for (int i = 0; i < networks.Items.Count; i++) networks.SetItemChecked(i, value); }
        void RunSelected()
        {
            LoadMatrix(); var options = new MatrixRunOptions { Networks = networks.CheckedItems.Cast<string>().ToList(), Hard = hard.Checked, Clearance = clearance.Checked, Priorities = (pa.Checked ? "A" : "") + (pb.Checked ? "B" : "") + (pc.Checked ? "C" : "") }; SaveSettings();
            Busy(true); Autodesk.Navisworks.Api.Progress progress = null;
            try
            {
                progress = Autodesk.Navisworks.Api.Application.BeginProgress("Clash Matrix", "Running selected network tests");
                lastRun = MatrixEngine.Run(doc, matrix, project, options, (i, n, name) => { Status((i + 1) + "/" + n + " · " + name); if (n > 0) progress.Update((double)i / n); }, () => progress.IsCanceled);
                lastCsv = RunHistory.Write(RunHistory.Folder(project, doc.FileName), lastRun); results.DataSource = new BindingList<MatrixRunRow>(lastRun);
                results.Columns["PresentResultIds"].Visible = false;
                Status(lastRun.Count + " tests · " + lastRun.Count(r => r.Error.Length > 0) + " errors · " + (progress.IsCanceled ? "Cancelled between tests. " : "") + "CSV saved. Save NWF to keep results.");
                LoadHistory();
            }
            finally { try { if (progress != null) Autodesk.Navisworks.Api.Application.EndProgress(); } finally { Busy(false); } }
        }
        void ExportReport()
        {
            if (lastRun.Count == 0) throw new InvalidOperationException("Run tests or load a saved run first.");
            string path = ChooseWorkbook("Export run report", "Clash-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".xlsx"); if (path != null) { RunHistory.Export(path, lastRun); Status("Exported " + path); }
        }
        void ConfigureRunGrid()
        {
            foreach (string name in new[] { "TestId", "PresentResultIds" }) if (results.Columns.Contains(name)) results.Columns[name].Visible = false;
            int index = 0;
            foreach (string name in new[] { "Network", "Test", "Total", "NewSincePrevious", "ResolvedSincePrevious", "New", "Active", "Reviewed", "Approved", "Resolved", "Error", "Type", "ToleranceMm", "Seconds", "Comparison", "PreviousRun" })
                if (results.Columns.Contains(name)) results.Columns[name].DisplayIndex = index++;
            if (results.Columns.Contains("Test")) { results.Columns["Test"].AutoSizeMode = DataGridViewAutoSizeColumnMode.None; results.Columns["Test"].Width = 280; }
            if (results.Columns.Contains("NewSincePrevious")) results.Columns["NewSincePrevious"].HeaderText = "Added since previous";
            if (results.Columns.Contains("ResolvedSincePrevious")) results.Columns["ResolvedSincePrevious"].HeaderText = "Resolved since previous";
        }
        void Health()
        {
            LoadMatrix(); Busy(true);
            try { var issues = MatrixEngine.Health(doc, matrix, project, scan); health.DataSource = new BindingList<MatrixIssue>(issues); Status(issues.Count + " health findings. Stale DWGs " + (scan == null ? "not checked — scan source folders first." : "included.")); }
            finally { Busy(false); }
        }
        public sealed class HistoryFile { public string Run { get; set; } public string Path { get; set; } }
        void LoadHistory()
        {
            string folder = RunHistory.Folder(project, doc.FileName);
            history.DataSource = new BindingList<HistoryFile>((Directory.Exists(folder) ? Directory.GetFiles(folder, "Clash Run_*.csv") : new string[0]).OrderByDescending(p => p).Select(p => new HistoryFile { Run = Path.GetFileNameWithoutExtension(p), Path = p }).ToList());
        }
        void LoadSelectedHistory()
        {
            if (!(history.CurrentRow?.DataBoundItem is HistoryFile file)) throw new InvalidOperationException("Select a run from the lower table.");
            lastCsv = file.Path; lastRun = RunHistory.Read(file.Path); results.DataSource = new BindingList<MatrixRunRow>(lastRun); results.Columns["PresentResultIds"].Visible = false; tabs.SelectedIndex = 2; Status("Loaded " + file.Run);
        }
        void ReadSettings()
        {
            if (!File.Exists(settingsPath)) return;
            var xml = XDocument.Load(settingsPath).Root; workbook.Text = (string)xml.Attribute("Workbook") ?? workbook.Text; sourceRoot.Text = (string)xml.Attribute("SourceRoot") ?? sourceRoot.Text;
            hard.Checked = (bool?)xml.Attribute("Hard") ?? true; clearance.Checked = (bool?)xml.Attribute("Clearance") ?? true;
            string p = (string)xml.Attribute("Priorities") ?? "ABC"; pa.Checked = p.Contains("A"); pb.Checked = p.Contains("B"); pc.Checked = p.Contains("C");
            rememberedNetworks = MatrixDefinition.Keys((string)xml.Attribute("Networks"));
        }
        void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            new XDocument(new XElement("Settings", new XAttribute("Workbook", workbook.Text), new XAttribute("SourceRoot", sourceRoot.Text), new XAttribute("Hard", hard.Checked), new XAttribute("Clearance", clearance.Checked), new XAttribute("Priorities", (pa.Checked ? "A" : "") + (pb.Checked ? "B" : "") + (pc.Checked ? "C" : "")), new XAttribute("Networks", string.Join(";", networks.CheckedItems.Cast<string>())))).Save(settingsPath);
        }
    }
}
