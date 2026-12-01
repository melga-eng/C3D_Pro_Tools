using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Color = System.Drawing.Color;
using NavisApp = Autodesk.Navisworks.Api.Application;
using PartnerKind = C3DProTools.Shared.PartnerKind;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>
    /// Run Clash Tests (2026-11-27, your request: "I want to run clash tests, and everything to be clear"): tick networks and
    /// test types, Run, see the clash counts, review in Clash Detective. Runs the tests already in the model; no Excel. Making
    /// the tests from the clash matrix is a one-time set-up link at the bottom.
    /// </summary>
    internal sealed class FormClashRun : Form
    {
        private static readonly Color Ink = Color.FromArgb(15, 23, 42), Muted = Color.FromArgb(100, 116, 139), Line = Color.FromArgb(226, 232, 240);
        private static readonly Color Band = Color.FromArgb(30, 41, 59), Accent = Color.FromArgb(37, 99, 235), Page = Color.FromArgb(248, 250, 252);
        private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "C3DProTools", "ClashRun.xml");

        private readonly CheckedListBox _networks = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        private readonly CheckBox _hard = new CheckBox { Text = "Hard", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly CheckBox _clearance = new CheckBox { Text = "Clearance", AutoSize = true, Checked = true, Margin = new Padding(0) };
        // Partners by kind (2026-12-01, your request), read from the test name as NWC Organizer does: wet utilities, dry, other.
        private readonly CheckBox _wet = new CheckBox { Text = "Wet", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly CheckBox _dry = new CheckBox { Text = "Dry", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly CheckBox _otherKind = new CheckBox { Text = "Other", AutoSize = true, Checked = true, Margin = new Padding(0) };
        // Areas from NWC Organizer test names ("... [North]"); the row shows only when the model has more than one.
        private readonly FlowLayoutPanel _areas = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        private readonly Label _areasLabel = new Label { Text = "Areas", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 12, 0, 4) };
        private HashSet<string> _savedAreas;
        // Latest (FCC) or IFC (JCB) proposed-utility models (2026-11-30, your request); shown only when the model has [IFC] tests.
        private readonly RadioButton _latest = new RadioButton { Text = "Latest (FCC)", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 12, 0) };
        private readonly RadioButton _ifc = new RadioButton { Text = "IFC (JCB)", AutoSize = true, Margin = new Padding(0) };
        private readonly Label _modelsLabel = new Label { Text = "Proposed utility models", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 12, 0, 4) };
        private readonly ToolTip _tip = new ToolTip();
        private FlowLayoutPanel _modelsRow;
        private readonly Label _count = new Label { AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 12, 0, 0) };
        private readonly Label _model = new Label { AutoSize = true, ForeColor = Color.FromArgb(203, 213, 225), Margin = new Padding(0, 4, 0, 0) };
        private readonly DataGridView _results = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle, AutoGenerateColumns = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize, EnableHeadersVisualStyles = false,
        };
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoSize = false, ForeColor = Ink, Padding = new Padding(10, 6, 10, 6), BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        private Button _run;
        private List<ClashTest> _tests = new List<ClashTest>();
        // Model files in the project folders the NWF does not load (2026-11-27: the LV model was added to its folder only).
        private readonly TableLayoutPanel _banner = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, BackColor = Color.FromArgb(254, 243, 199), Padding = new Padding(14, 8, 14, 8), Margin = new Padding(12, 10, 12, 0), Visible = false };
        private readonly Label _bannerText = new Label { AutoSize = true, ForeColor = Color.FromArgb(120, 53, 15), Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) };
        private List<string> _missing = new List<string>();
        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill, Margin = new Padding(8, 8, 8, 0), Padding = new Point(14, 5) };
        // The Sets page: each search set, what it looks for (editable) and which models it finds.
        private readonly DataGridView _sets = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle, AutoGenerateColumns = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize, EnableHeadersVisualStyles = false, EditMode = DataGridViewEditMode.EditOnEnter,
        };
        private List<MatrixEngine.SetRow> _setRows = new List<MatrixEngine.SetRow>();
        private bool _setsLoaded;
        private string _setsFile = "";   // the model the Sets table was read from (review finding: never save it into another one)
        private bool _busy;

        private sealed class NetworkItem
        {
            public string Name; public int Tests;
            public override string ToString() => $"{Name}   ({Tests} tests)";
        }

        public FormClashRun()
        {
            Text = "Run Clash Tests";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9f);
            BackColor = Page;
            ClientSize = new Size(1100, 820);
            MinimumSize = new Size(900, 680);
            StartPosition = FormStartPosition.CenterScreen;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            root.Controls.Add(Header(), 0, 0);
            root.Controls.Add(Banner(), 0, 1);

            var runPage = new TabPage("Run tests") { BackColor = Page };
            var run = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            run.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            run.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
            run.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            run.Controls.Add(ChooseStep(), 0, 0);
            run.Controls.Add(ResultsStep(), 1, 0);
            runPage.Controls.Add(run);
            var setsPage = new TabPage("Search sets") { BackColor = Page };
            setsPage.Controls.Add(SetsStep());
            _tabs.TabPages.Add(runPage);
            _tabs.TabPages.Add(setsPage);
            _tabs.SelectedIndexChanged += (s, e) => { if (_tabs.SelectedIndex == 1 && !_setsLoaded) LoadSets(); };
            root.Controls.Add(_tabs, 0, 2);

            var foot = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 10) };
            foot.Controls.Add(_status);
            root.Controls.Add(foot, 0, 3);
            Controls.Add(root);

            _networks.ItemCheck += (s, e) => BeginInvoke((Action)ShowCount);
            _hard.CheckedChanged += (s, e) => ShowCount();
            _clearance.CheckedChanged += (s, e) => ShowCount();
            foreach (var k in new[] { _wet, _dry, _otherKind }) k.CheckedChanged += (s, e) => ShowCount();
            _ifc.CheckedChanged += (s, e) => ShowCount();
            Activated += (s, e) =>
            {
                if (_busy || NavisApp.ActiveDocument == null) return;
                try
                {
                    Fill(false);
                    if (_setsLoaded && !string.Equals(_setsFile, NavisApp.ActiveDocument.FileName ?? "", StringComparison.OrdinalIgnoreCase))
                    { _setsLoaded = false; if (_tabs.SelectedIndex == 1) LoadSets(); }
                }
                catch (Exception) { }
            };
            FormClosing += (s, e) => { if (_busy) e.Cancel = true; else SaveSettings(); };
        }

        // ---------- layout ----------

        private Control Header()
        {
            var band = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Band, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0) };
            band.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            band.Controls.Add(new Label { Text = "Run Clash Tests", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 14f), Margin = new Padding(0) });
            band.Controls.Add(_model);
            return band;
        }

        private static TableLayoutPanel Card(string number, string title, string hint, Padding margin, out TableLayoutPanel body)
        {
            var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.White, Margin = margin, Padding = new Padding(14, 12, 14, 12) };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.Paint += (s, e) => { using (var p = new Pen(Line)) e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1); };
            card.Controls.Add(new Label { Text = number.Length > 0 ? $"{number}   {title}" : title, AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 11.5f), Margin = new Padding(0) }, 0, 0);
            var hintLabel = new Label { Text = hint, AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 2, 0, 8) };
            card.Resize += (s, e) => hintLabel.MaximumSize = new Size(Math.Max(100, card.ClientSize.Width - card.Padding.Horizontal), 0);
            card.Controls.Add(hintLabel, 0, 1);
            body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.Controls.Add(body, 0, 2);
            return card;
        }

        private static LinkLabel Link(string text, Action click, Padding margin)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, LinkColor = Accent, Margin = margin };
            l.LinkClicked += (s, e) => click();
            return l;
        }

        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var f = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            f.Controls.AddRange(controls);
            return f;
        }

        private Control ChooseStep()
        {
            TableLayoutPanel card = Card("1", "Choose and run", "Tick the networks you changed. Each network runs its tests against everything else.", new Padding(12, 12, 6, 6), out TableLayoutPanel t);
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 10; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 4) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.Controls.Add(new Label { Text = "Networks", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0) }, 0, 0);
            head.Controls.Add(Row(Link("All", () => TickAll(true), new Padding(0, 0, 12, 0)), Link("None", () => TickAll(false), new Padding(0))), 1, 0);
            t.Controls.Add(head);
            t.Controls.Add(_networks);
            t.Controls.Add(_areasLabel);
            t.Controls.Add(_areas);
            // One line each (label, then choices), so the network list keeps its height with the models choice shown.
            _modelsLabel.Text = "Models"; _modelsLabel.Margin = new Padding(0, 1, 12, 0);
            _modelsRow = Row(_modelsLabel, _latest, _ifc);
            _modelsRow.Margin = new Padding(0, 10, 0, 0);
            t.Controls.Add(_modelsRow);
            _tip.SetToolTip(_latest, "Shop drawing models (FCC). A JCB model is used only in areas with no FCC model of it.");
            _tip.SetToolTip(_ifc, "IFC models (JCB) where they exist, FCC otherwise. Runs the tests marked [IFC].");

            var types = Row(new Label { Text = "Tests", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 1, 12, 0) }, _hard, _clearance);
            types.Margin = new Padding(0, 10, 0, 0);
            t.Controls.Add(types);
            var kinds = Row(new Label { Text = "Partners", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 1, 12, 0) }, _wet, _dry, _otherKind);
            kinds.Margin = new Padding(0, 8, 0, 0);
            t.Controls.Add(kinds);
            _tip.SetToolTip(_wet, "Storm, drainage, sewer, fire fighting, water, fuel");
            _tip.SetToolTip(_dry, "Dry networks, AGL, MET systems, electric, telecom");
            _tip.SetToolTip(_otherKind, "Pavement, roads, enabling works, unknown utilities, and tests without a partner in the name");
            t.Controls.Add(_count);
            _run = new Button { Text = "Run tests", AutoSize = true, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(16, 6, 16, 6), Margin = new Padding(0, 10, 0, 0), Font = new Font("Segoe UI Semibold", 10.5f) };
            _run.FlatAppearance.BorderSize = 0;
            _run.Click += (s, e) => RunChosen();
            // Model check (2026-11-30): chosen models through a network's tests, beside Run.
            var check = new Button { Text = "Check models…", AutoSize = true, BackColor = Color.White, ForeColor = Accent, FlatStyle = FlatStyle.Flat, Padding = new Padding(4, 7, 4, 7), Margin = new Padding(8, 10, 0, 0), Font = new Font("Segoe UI Semibold", 9f) };
            check.FlatAppearance.BorderColor = Accent;
            check.Click += (s, e) => CheckModels();
            _tip.SetToolTip(check, "Tick models in this NWF (or add a file from anywhere) and run them through a network's tests, against everything it is tested against.");
            t.Controls.Add(Row(_run, check));
            _removeCheck = Link("Remove the model check", RemoveCheck, new Padding(0, 8, 0, 0));
            t.Controls.Add(_removeCheck);   // shown only while the model has check tests
            t.Controls.Add(Link("Set up the tests from the clash matrix (once per model)…", SetUp, new Padding(0, 16, 0, 0)));
            return card;
        }

        private Control ResultsStep()
        {
            TableLayoutPanel card = Card("2", "Results", "Clash counts per test after the run. Review the clashes in Clash Detective; save the model (Ctrl+S) to keep them.", new Padding(6, 12, 12, 6), out TableLayoutPanel t);
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _results.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(241, 245, 249), ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f) };
            _results.DefaultCellStyle = new DataGridViewCellStyle { SelectionBackColor = Color.FromArgb(219, 234, 254), SelectionForeColor = Ink };
            // Few columns, so whole test names show: statuses are reviewed in Clash Detective.
            void Col(string prop, string header, int width, bool number = false, float fill = 0)
            {
                var c = new DataGridViewTextBoxColumn { DataPropertyName = prop, HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.Automatic };
                if (number) c.DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight };
                if (fill > 0) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.FillWeight = fill; c.MinimumWidth = 120; }
                _results.Columns.Add(c);
            }
            Col("Test", "Test", 300, fill: 3);
            Col("Total", "Clashes", 64, true);
            Col("New", "New", 50, true);
            Col("Error", "Problem", 160, fill: 2);
            _results.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _results.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            _results.DataBindingComplete += (s, e) => _results.ClearSelection();
            _results.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || !(_results.Rows[e.RowIndex].DataBoundItem is MatrixRunRow r)) return;
                if (r.Error.Length > 0) e.CellStyle.ForeColor = Color.FromArgb(185, 28, 28);
                else if (r.New > 0) e.CellStyle.Font = new Font(_results.Font, FontStyle.Bold);
            };
            t.Controls.Add(_results);
            return card;
        }

        private Control Banner()
        {
            _banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _banner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _banner.Resize += (s, e) => _bannerText.MaximumSize = new Size(Math.Max(200, _banner.ClientSize.Width - 200), 0);
            var append = new Button { Text = "Append them", AutoSize = true, BackColor = Color.White, ForeColor = Ink, FlatStyle = FlatStyle.Flat, Padding = new Padding(8, 2, 8, 2), Anchor = AnchorStyles.Right, Margin = new Padding(0) };
            append.FlatAppearance.BorderColor = Color.FromArgb(217, 119, 6);
            append.Click += (s, e) => AppendMissing();
            _banner.Controls.Add(_bannerText, 0, 0);
            _banner.Controls.Add(append, 1, 0);
            return _banner;
        }

        private Control SetsStep()
        {
            TableLayoutPanel card = Card("", "Search sets", "Each set picks the model items whose Source file (or layer, or name) contains the text in \"Looks for\". " +
                "Several texts: separate them with ;   Leave layers out: add |! and the layer names.   Model file sets (from NWC Organizer) list whole model files: delete a file name to leave that model out.   Change a text, check what it finds, then press Save changes. Red rows find nothing.",
                new Padding(12, 12, 12, 6), out TableLayoutPanel t);
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _sets.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(241, 245, 249), ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f) };
            _sets.DefaultCellStyle = new DataGridViewCellStyle { SelectionBackColor = Color.FromArgb(219, 234, 254), SelectionForeColor = Ink, WrapMode = DataGridViewTriState.True };
            void Col(string prop, string header, int width, float fill, bool edit = false)
            {
                var c = new DataGridViewTextBoxColumn { DataPropertyName = prop, HeaderText = header, Width = width, ReadOnly = !edit, SortMode = DataGridViewColumnSortMode.NotSortable };
                if (fill > 0) { c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; c.FillWeight = fill; c.MinimumWidth = 90; }
                if (edit) c.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(255, 251, 235), Font = new Font("Consolas", 9f), WrapMode = DataGridViewTriState.True };
                _sets.Columns.Add(c);
            }
            Col("Folder", "Folder", 130, 0.9f);
            Col("Set", "Set", 170, 1.4f);
            Col("LooksIn", "Looks in", 85, 0);
            Col("LooksFor", "Looks for (edit here)", 220, 2f, edit: true);
            Col("Items", "Finds (items)", 70, 0);
            Col("Models", "Finds (models)", 160, 1.6f);
            _sets.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            _sets.CellBeginEdit += (s, e) => { if (_sets.Rows[e.RowIndex].DataBoundItem is MatrixEngine.SetRow r && !r.Editable) e.Cancel = true; };
            _sets.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || !(_sets.Rows[e.RowIndex].DataBoundItem is MatrixEngine.SetRow r)) return;
                if (r.Items == 0) e.CellStyle.ForeColor = Color.FromArgb(185, 28, 28);
                if (r.LooksFor != r.Original) e.CellStyle.Font = new Font(_sets.Font, FontStyle.Bold);
                if (!r.Editable && _sets.Columns[e.ColumnIndex].DataPropertyName == "LooksFor") e.CellStyle.BackColor = Color.FromArgb(248, 250, 252);
            };
            _sets.CellEndEdit += (s, e) => { int r = e.RowIndex; BeginInvoke((Action)(() => SetEdited(r))); };
            t.Controls.Add(_sets);

            var save = new Button { Text = "Save changes", AutoSize = true, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(12, 4, 12, 4), Margin = new Padding(0, 10, 8, 0), Font = new Font("Segoe UI Semibold", 9.5f) };
            save.FlatAppearance.BorderSize = 0;
            save.Click += (s, e) => SaveSets();
            var reload = new Button { Text = "Undo my edits / refresh", AutoSize = true, BackColor = Color.White, ForeColor = Ink, FlatStyle = FlatStyle.Flat, Padding = new Padding(8, 4, 8, 4), Margin = new Padding(0, 10, 8, 0) };
            reload.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            reload.Click += (s, e) => LoadSets();
            t.Controls.Add(Row(save, reload, new Label { Text = "Saving changes the sets in the model (Ctrl+Z undoes it); save the model (Ctrl+S) to keep them.", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 16, 0, 0) }));
            return card;
        }

        private void Say(string text, bool warn = false)
        {
            _status.Text = text;
            _status.ForeColor = warn ? Color.FromArgb(185, 28, 28) : Ink;
            _status.Refresh();
        }

        // ---------- data ----------

        private static Document Doc => NavisApp.ActiveDocument;

        /// <summary>Reads the model's clash tests and lists their networks (ticks kept, or remembered from last time).</summary>
        public void Fill() => Fill(true);

        private void Fill(bool say)
        {
            var ticked = new HashSet<string>(_networks.CheckedItems.Cast<NetworkItem>().Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
            if (ticked.Count == 0) ticked = ReadSettings();
            _tests = MatrixEngine.AllTests(Doc);
            _model.Text = "Model: " + (string.IsNullOrEmpty(Doc.FileName) ? "(not saved)" : Path.GetFileName(Doc.FileName)) + $"   ·   {_tests.Count} clash tests";
            _networks.Items.Clear();
            foreach (var g in _tests.GroupBy(t => TestNames.NetworkOf(t.DisplayName), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key == TestNames.Other ? 1 : 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                _networks.Items.Add(new NetworkItem { Name = g.Key, Tests = g.Count(t => !TestNames.IsIfc(t.DisplayName)) }, ticked.Contains(g.Key));
            FillAreas();
            bool anyIfc = _tests.Any(t => TestNames.IsIfc(t.DisplayName));
            _modelsRow.Visible = anyIfc;
            if (_removeCheck != null) _removeCheck.Visible = _tests.Any(t => ModelCheck.IsCheck(t.DisplayName));
            ShowCount();
            ShowMissing();
            if (say) Say(_tests.Count == 0
                ? "This model has no clash tests yet. Use \"Set up the tests from the clash matrix\" at the bottom left (once)."
                : "Tick the networks and press Run tests.");
        }

        /// <summary>One box per area found in the test names, ticks kept (or remembered); hidden when there is only one.</summary>
        private void FillAreas()
        {
            // Boxes already shown: keep exactly the user's ticks, even none (a refresh before Run must not re-tick every area).
            // First fill: the remembered areas, or all when nothing was remembered.
            // Another model with other areas (Central NWF -> all-areas NWF) starts again from all ticked.
            List<string> areas = TestNames.AreasInOrder(_tests.Select(t => TestNames.AreaOf(t.DisplayName)));
            var before = _areas.Controls.OfType<CheckBox>().Select(c => c.Text).ToList();
            bool shown = before.Count > 0 && before.SequenceEqual(areas, StringComparer.OrdinalIgnoreCase);
            var ticked = shown
                ? new HashSet<string>(_areas.Controls.OfType<CheckBox>().Where(c => c.Checked).Select(c => c.Text), StringComparer.OrdinalIgnoreCase)
                : before.Count > 0 ? null : _savedAreas;
            _areas.SuspendLayout();
            _areas.Controls.Clear();
            foreach (string a in areas)
            {
                var box = new CheckBox { Text = a, AutoSize = true, Checked = shown ? ticked.Contains(a) : ticked == null || ticked.Count == 0 || ticked.Contains(a), Margin = new Padding(0, 0, 16, 0) };
                box.CheckedChanged += (s, e) => ShowCount();
                _areas.Controls.Add(box);
            }
            _areas.ResumeLayout();
            _areas.Visible = _areasLabel.Visible = areas.Count > 1;
        }

        /// <summary>The areas to run: every area when the row is hidden (one area only).</summary>
        private bool AreaChosen(ClashTest t) => !_areas.Visible ||
            _areas.Controls.OfType<CheckBox>().Any(c => c.Checked && c.Text.Equals(TestNames.AreaOf(t.DisplayName), StringComparison.OrdinalIgnoreCase));

        private List<ClashTest> Chosen() => Pick(new HashSet<string>(_networks.CheckedItems.Cast<NetworkItem>().Select(n => n.Name), StringComparer.OrdinalIgnoreCase));

        private bool KindChosen(string name)
        {
            string kind = PartnerKind.Of(name);
            return kind == PartnerKind.Wet ? _wet.Checked : kind == PartnerKind.Dry ? _dry.Checked : _otherKind.Checked;
        }

        /// <summary>The tests of these networks for the ticked areas, test types and models choice.</summary>
        private List<ClashTest> Pick(HashSet<string> nets)
        {
            var picked = _tests.Where(t => nets.Contains(TestNames.NetworkOf(t.DisplayName)) && AreaChosen(t) && t.TestType != ClashTestType.Duplicate &&
                                           (t.TestType == ClashTestType.Clearance ? _clearance.Checked : _hard.Checked) && KindChosen(t.DisplayName));
            return TestNames.ForModels(picked, t => t.DisplayName, IfcChosen);
        }

        /// <summary>Duplicates tests of the ticked networks: never run here (review finding), only counted.</summary>
        private int DuplicatesLeftOut()
        {
            var nets = new HashSet<string>(_networks.CheckedItems.Cast<NetworkItem>().Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
            return TestNames.ForModels(_tests.Where(t => nets.Contains(TestNames.NetworkOf(t.DisplayName)) && AreaChosen(t) && t.TestType == ClashTestType.Duplicate),
                t => t.DisplayName, IfcChosen).Count;
        }

        /// <summary>IFC models chosen; false when the model has no [IFC] tests (the choice is hidden then).</summary>
        private bool IfcChosen => _ifc.Checked && _modelsRow != null && _modelsRow.Visible;

        private void ShowCount()
        {
            int n = Chosen().Count;
            int dup = DuplicatesLeftOut();
            _count.Text = (n == 0 ? "No tests chosen" : $"{n} test(s) will run" + (_modelsRow != null && _modelsRow.Visible ? (IfcChosen ? " on IFC models" : " on latest models") : "")) + (dup > 0 ? $"  ({dup} Duplicates test(s) left out: run them in Clash Detective)" : "");
            if (_run != null) _run.Enabled = n > 0 && !_busy;
        }

        private void TickAll(bool on) { for (int i = 0; i < _networks.Items.Count; i++) _networks.SetItemChecked(i, on); ShowCount(); }

        private void RunChosen()
        {
            if (_busy) return;
            Fill(false);   // the model may have changed since the window was filled (review finding): choose from the active one
            List<ClashTest> chosen = Chosen();
            if (chosen.Count == 0) { Say(_areas.Visible ? "Tick at least one network, one area, one test type and one partner kind." : "Tick at least one network, one test type and one partner kind.", true); return; }
            RunList(chosen);
        }

        private string _lastCheckNetwork = "";
        private LinkLabel _removeCheck;

        /// <summary>
        /// Model check (2026-11-30, your request): the ticked models go through one network's tests (for the ticked areas, test
        /// types and Latest / IFC choice) against everything that network is tested against, then run at once.
        /// </summary>
        private void CheckModels()
        {
            if (_busy) return;
            Fill(false);
            var networks = _tests.Select(t => TestNames.NetworkOf(t.DisplayName)).Where(n => n != TestNames.Other && n != ModelCheck.Network)
                                 .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (networks.Count == 0) { Say("This model has no network tests to copy. Set up the tests first (link at the bottom left), or create the NWF in NWC Organizer.", true); return; }
            using (var pick = new FormModelCheck(Doc, networks, _lastCheckNetwork))
            {
                if (pick.ShowDialog(this) != DialogResult.OK) { Fill(false); return; }
                _lastCheckNetwork = pick.NetworkName;
                var templates = Pick(new HashSet<string>(new[] { pick.NetworkName }, StringComparer.OrdinalIgnoreCase));
                if (templates.Count == 0) { Fill(false); Say($"{pick.NetworkName} has no tests for the ticked areas and test types. Tick them on the left, then Check models again.", true); return; }
                string label = ModelCheck.Label(pick.Chosen.Select(m => m.FileName));
                int previous = MatrixEngine.AllTests(Doc).Count(t => ModelCheck.IsCheck(t.DisplayName));
                if (previous > 0 && MessageBox.Show(this, $"The model already has a model check ({previous} \"{ModelCheck.Network} | …\" tests). It is replaced by this one; its results go. Continue?",
                        "Check models", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) { Fill(false); return; }
                List<Guid> ids;
                try { ids = MatrixEngine.AddCheck(Doc, pick.Chosen.Select(m => m.RootItem).ToList(), label, templates); }
                catch (Exception ex) { C3DProLogger.Error("Run Clash Tests: model check failed", ex); Say("The check could not be set up: " + ex.Message, true); return; }
                Fill(false);
                for (int i = 0; i < _networks.Items.Count; i++) _networks.SetItemChecked(i, ((NetworkItem)_networks.Items[i]).Name == ModelCheck.Network);
                RunList(_tests.Where(t => ids.Contains(t.Guid)).ToList(), $"Checked {label} like {pick.NetworkName}: ");
            }
        }

        private void RemoveCheck()
        {
            if (_busy) return;
            int count = MatrixEngine.AllTests(Doc).Count(t => ModelCheck.IsCheck(t.DisplayName));
            if (count > 0 && MessageBox.Show(this, $"Remove the {count} \"{ModelCheck.Network} | …\" test(s) and their results? Other tests are not touched.",
                    "Remove the model check", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            int n = MatrixEngine.RemoveCheck(Doc);
            Fill(false);
            Say(n == 0 ? "There is no model check in this model." : $"Removed the {n} check test(s). A model added with Browse stays in the model: right-click it in the Selection Tree > Delete to take it out. Save the model (Ctrl+S) to keep the change.");
        }

        private void RunList(List<ClashTest> chosen, string lead = "")
        {
            if (chosen.Count == 0) { Say("No tests to run.", true); return; }
            if (_missing.Count > 0 && MessageBox.Show(this, $"{_missing.Count} model file(s) in the project folders are not in this model, so their clashes are not checked:\n\n  " +
                    string.Join("\n  ", _missing.Take(8)) + (_missing.Count > 8 ? "\n  …" : "") + "\n\nRun anyway? (No: press \"Append them\" first.)",
                    "Run Clash Tests", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            SaveSettings();
            _busy = true; _run.Enabled = false; UseWaitCursor = true;
            Progress progress = null;
            List<MatrixRunRow> rows = new List<MatrixRunRow>();
            DateTime start = DateTime.Now;
            try
            {
                progress = NavisApp.BeginProgress("Run Clash Tests", $"Running {chosen.Count} clash test(s)");
                rows = MatrixEngine.RunTests(Doc, chosen.Select(t => t.Guid).ToList(),
                    (i, n, name) => { Say($"Running {Math.Min(i + 1, n)} of {n}: {name}"); if (n > 0) progress.Update((double)i / n); },
                    () => progress.IsCanceled);
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Run Clash Tests failed", ex);
                Say("The run stopped: " + ex.Message, true);
            }
            finally
            {
                bool stopped = progress != null && progress.IsCanceled;
                try { if (progress != null) NavisApp.EndProgress(); } catch (Exception) { }
                _busy = false; UseWaitCursor = false;
                _results.DataSource = rows.OrderByDescending(r => r.Error.Length > 0).ThenByDescending(r => r.Total).ThenBy(r => r.Test).ToList();
                Fill(false);
                if (rows.Count > 0)
                {
                    int problems = rows.Count(r => r.Error.Length > 0);
                    TimeSpan took = DateTime.Now - start;
                    Say(lead + $"{(stopped ? "Stopped after" : "Ran")} {rows.Count} test(s) in {(took.TotalMinutes >= 1 ? $"{took.TotalMinutes:0} min" : $"{took.TotalSeconds:0} s")}: " +
                        $"{rows.Sum(r => r.Total)} clashes, {rows.Sum(r => r.New)} new." +
                        (problems > 0 ? $"  {problems} test(s) could not run (red rows)." : "") +
                        (rows.Any(r => r.ShownForRun > 0) ? $"  {rows.Count(r => r.ShownForRun > 0)} test(s) use hidden models: shown for the run, hidden again." : "") +
                        "  Review them in Clash Detective; save the model (Ctrl+S) to keep the results.", problems > 0);
                }
            }
        }

        /// <summary>
        /// One-time set-up: adds the clash matrix's search sets and tests that the model does not have yet (existing ones and their
        /// results are kept). Uses the edited ClashMatrix.xlsx in the project's "00-Clash Matrix" folder when there is one,
        /// otherwise the KSIA matrix built into the add-in.
        /// </summary>
        private void SetUp()
        {
            if (_busy) return;
            Document doc = Doc;
            if (string.IsNullOrEmpty(doc.FileName) || !string.Equals(Path.GetExtension(doc.FileName), ".nwf", StringComparison.OrdinalIgnoreCase) || !File.Exists(doc.FileName))
            { Say("Save the model as an NWF first (File > Save As), then set up the tests.", true); return; }
            // NWC Organizer's tests end in [North]/[Central]/[South]: the matrix set-up would not recognise them and would add a
            // second copy of every test (2026-11-28).
            if (MatrixEngine.AllTests(doc).Any(t => TestNames.AreaOf(t.DisplayName) != TestNames.NoArea))
            {
                MessageBox.Show(this, "This model's clash tests were made by NWC Organizer (their names end in [North], [Central] or [South]).\n\n" +
                    "Setting them up from the clash matrix here would add a second copy of every test. To change these tests, create a new NWF in NWC Organizer.",
                    "Run Clash Tests", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                string project = Path.GetDirectoryName(doc.FileName);
                string workbook = Path.Combine(ProjectFiles.DataFolder(project), "ClashMatrix.xlsx");
                MatrixDefinition matrix = File.Exists(workbook) ? MatrixWorkbook.Read(workbook) : MatrixOperations.DefaultDefinition();
                string source = File.Exists(workbook) ? "your matrix " + workbook : "the KSIA clash matrix built into C3D Pro";
                var state = MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName));
                var plan = MatrixEngine.Preview(doc, matrix, state);
                // Remember which existing tests are which matrix test, even with nothing to change (review finding): a later
                // set-up then updates them instead of adding copies.
                state.Write(MatrixBindings.PathFor(project, doc.FileName));
                // Add only (2026-11-27): sets changed on the Search sets page are never put back to the matrix.
                int add = plan.Count(c => c.Action == "Add"), update = 0;
                int tests = matrix.Generate().Count;
                if (add + update == 0) { Say($"All {tests} tests of {source} are already in this model. Nothing to set up.", false); return; }
                string what = $"From {source}:\n\n" +
                              (add > 0 ? $"  • {add} search set(s) / test(s) will be added\n" : "") +
                              (update > 0 ? $"  • {update} search set(s) / test(s) will be updated to the matrix\n" : "") +
                              "\nExisting results, statuses and comments are kept. A copy of the NWF is saved first. Continue?";
                if (MessageBox.Show(this, what, "Set up the clash tests", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                UseWaitCursor = true;
                var done = MatrixEngine.Apply(doc, matrix, project, addOnly: true);
                Fill();
                Say($"Set up done: {add} added. Tick the networks and press Run tests; save the model (Ctrl+S) to keep the tests.");
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Clash test set-up failed", ex);
                Say("Set-up stopped, nothing was changed after the error: " + ex.Message, true);
            }
            finally { UseWaitCursor = false; }
        }

        // ---------- missing models ----------

        private void ShowMissing()
        {
            try { _missing = MatrixEngine.MissingModels(Doc); }
            catch (Exception ex) { C3DProLogger.Error("Run Clash Tests: model folder scan failed", ex); _missing = new List<string>(); }
            _banner.Visible = _missing.Count > 0;
            if (_missing.Count == 0) return;
            _bannerText.Text = $"{_missing.Count} model file(s) in the project folders are not in this model, so nothing clashes with them:  " +
                               string.Join(",  ", _missing.Take(4).Select(Path.GetFileName)) + (_missing.Count > 4 ? $"  and {_missing.Count - 4} more" : "");
        }

        private void AppendMissing()
        {
            if (_busy || _missing.Count == 0) return;
            var files = _missing.ToList();
            try
            {
                UseWaitCursor = true;
                MatrixEngine.AppendModels(Doc, files);
                _setsLoaded = false;
                Fill(false);
                Say($"Appended {files.Count} model file(s): {string.Join(", ", files.Select(Path.GetFileName))}. Save the model (Ctrl+S) to keep them.");
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Run Clash Tests: append failed", ex);
                Say("Appending stopped: " + ex.Message + "  Use Home > Append in Navisworks instead.", true);
            }
            finally { UseWaitCursor = false; }
        }

        // ---------- search sets ----------

        private void LoadSets()
        {
            if (_busy) return;
            try
            {
                UseWaitCursor = true;
                Say("Reading the search sets and what they find…");
                _setRows = MatrixEngine.ReadSets(Doc);
                _setsFile = Doc.FileName ?? "";
                _sets.DataSource = null;
                _sets.DataSource = _setRows;
                _setsLoaded = true;
                int empty = _setRows.Count(r => r.Items == 0);
                Say($"{_setRows.Count} search sets" + (empty > 0 ? $"; {empty} find nothing (red): their tests cannot run." : "; every set finds something."), empty > 0);
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Run Clash Tests: reading sets failed", ex);
                Say("Reading the sets stopped: " + ex.Message, true);
            }
            finally { UseWaitCursor = false; }
        }

        /// <summary>After an edit: checks the text and says what it would find (nothing in the model changes yet).</summary>
        private void SetEdited(int index)
        {
            if (index < 0 || index >= _setRows.Count) return;
            var r = _setRows[index];
            r.LooksFor = (r.LooksFor ?? "").Trim();
            if (r.LooksFor == r.Original) { _sets.InvalidateRow(index); return; }
            try
            {
                if (r.Property != "FILE") SearchPatterns.Parse(r.LooksFor);
                var search = MatrixEngine.SearchFor(r, r.LooksFor);
                int n = search.FindAll(Doc, false).Count;
                Say(r.Property == "FILE"
                    ? $"{r.Set}: would pick {n} model file(s). Press Save changes to change the set."
                    : $"{r.Set}: would find {n} item(s) with \"{r.LooksFor}\". Press Save changes to change the set.", n == 0);
            }
            catch (Exception ex)
            {
                Say($"{r.Set}: {ex.Message}  Example: " + (r.Property == "FILE" ? "SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc;SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460203.nwc" : "FCC-ZZ-MOD-EL-XX-4503;FCC-ZZ-MOD-EL-XX-MVDB|!SwdrPipe"), true);
            }
            _sets.InvalidateRow(index);
        }

        private void SaveSets()
        {
            if (_busy) return;
            _sets.EndEdit();
            if (!string.Equals(_setsFile, Doc.FileName ?? "", StringComparison.OrdinalIgnoreCase))
            { LoadSets(); Say("Another model is open now: the sets were read again from it and nothing was saved. Make the change again.", true); return; }
            var changed = _setRows.Where(r => r.Editable && r.LooksFor != r.Original).ToList();
            if (changed.Count == 0) { Say("No set text was changed."); return; }
            foreach (var r in changed)
                try { MatrixEngine.SearchFor(r, r.LooksFor); }   // checks the text as its kind of set (file names or patterns)
                catch (Exception ex) { Say($"{r.Set}: {ex.Message} Nothing was saved.", true); return; }
            try
            {
                MatrixEngine.EditSets(Doc, changed);
                string names = string.Join(", ", changed.Select(r => r.Set));
                LoadSets();
                Fill(false);
                Say($"Changed {changed.Count} set(s): {names}. Run their tests again; save the model (Ctrl+S) to keep the change.");
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Run Clash Tests: editing sets failed", ex);
                Say("Saving the sets stopped: " + ex.Message, true);
            }
        }

        // ---------- remembered choices ----------

        private HashSet<string> ReadSettings()
        {
            var nets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(SettingsPath)) return nets;
                XElement x = XDocument.Load(SettingsPath).Root;
                _hard.Checked = (bool?)x.Attribute("Hard") ?? true;
                _clearance.Checked = (bool?)x.Attribute("Clearance") ?? true;
                _wet.Checked = (bool?)x.Attribute("Wet") ?? true; _dry.Checked = (bool?)x.Attribute("Dry") ?? true; _otherKind.Checked = (bool?)x.Attribute("OtherKind") ?? true;
                if ((string)x.Attribute("Models") == "IFC") _ifc.Checked = true;
                foreach (string n in ((string)x.Attribute("Networks") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) nets.Add(n);
                _savedAreas = new HashSet<string>(((string)x.Attribute("Areas") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception) { }
            return nets;
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                new XDocument(new XElement("ClashRun", new XAttribute("Hard", _hard.Checked), new XAttribute("Clearance", _clearance.Checked), new XAttribute("Wet", _wet.Checked), new XAttribute("Dry", _dry.Checked), new XAttribute("OtherKind", _otherKind.Checked), new XAttribute("Models", _ifc.Checked ? "IFC" : "Latest"),
                    new XAttribute("Networks", string.Join(";", _networks.CheckedItems.Cast<NetworkItem>().Select(n => n.Name))),
                    new XAttribute("Areas", string.Join(";", _areas.Controls.OfType<CheckBox>().Where(c => c.Checked).Select(c => c.Text))))).Save(SettingsPath);
            }
            catch (Exception) { }
        }
    }
}
