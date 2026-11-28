using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Civil.ApplicationServices;

namespace C3DProTools.ProfileTool
{
    /// <summary>Flat editable list. Drawing access stays in the scanner/operations. Changes are previewed in the window.</summary>
    public sealed class ProfileManagerForm : Form
    {
        private const string All = "(all)", NoSurface = "(no surface / not EG)", Keep = "(leave unchanged)";
        private readonly Document _doc;
        private readonly CivilDocument _civil;
        private ScanResult _scan;
        private bool _filling, _running;
        private readonly Preferences _saved = Preferences.Load();
        private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ProfileEdit> _edits = new(StringComparer.OrdinalIgnoreCase);
        private ProfileManageSettings _preview;
        private readonly ComboBox _filter = Combo(210), _alignment = Combo(220), _type = Combo(130);
        private readonly TextBox _search = Box("Search: words, -exclude, * wildcard", 270);
        private readonly DataGridView _grid = new ProfileGrid();
        private readonly TextBox _report = new() { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both,
            Dock = DockStyle.Fill, Font = StyleUi.Mono, BackColor = StyleUi.Panel, AccessibleName = "Per-profile report and preview" };
        private readonly Label _status = new() { AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(3, 7, 3, 3) };
        private readonly TextBox _find = Box("Find", 120), _replace = Box("Replace", 120), _prefix = Box("Prefix", 120), _suffix = Box("Suffix", 120);
        private readonly TextBox _pattern = Box("Pattern, e.g. {alignment}-{type}-{name}", 390);
        private readonly ComboBox _bStyle = Combo(240), _bLabels = Combo(240), _bLayer = Combo(240);
        private readonly ComboBox _cSurface = Combo(250), _cStyle = Combo(250), _cLabels = Combo(250), _cLayer = Combo(250);
        private readonly TextBox _cName = Box("{alignment}_{surface}", 250);
        private readonly CheckBox _cSkip = new() { Text = "Skip alignments already using this surface", Checked = true, AutoSize = true };
        private readonly Button _apply;
        private readonly Button _table;

        private sealed class ProfileGrid : DataGridView { public ProfileGrid() { DoubleBuffered = true; } }

        public ProfileManagerForm(Document doc, CivilDocument civil)
        {
            _doc = doc; _civil = civil;
            Text = "Profile Manager"; StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1100, 760); MinimumSize = new Size(900, 650);
            Font = StyleUi.Base; BackColor = StyleUi.Surface; ForeColor = StyleUi.Text;
            AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96); ShowInTaskbar = false;
            BuildGrid();
            foreach (var pair in new[] { (_filter, "Filter by surface"), (_alignment, "Filter by alignment"), (_type, "Filter by profile type"),
                (_bStyle, "Batch profile style"), (_bLabels, "Batch profile label set"), (_bLayer, "Batch profile layer"),
                (_cSurface, "Create from surface"), (_cStyle, "Create profile style"), (_cLabels, "Create profile label set"), (_cLayer, "Create profile layer") })
                pair.Item1.AccessibleName = pair.Item2;
            _apply = StyleUi.Primary("Apply preview", (_, _) => ApplyPreview()); _apply.Enabled = false;
            _table = StyleUi.Secondary("Preview table edits", (_, _) => PrepareTable());
            Controls.Add(BuildLayout());
            foreach (var cb in new[] { _filter, _alignment, _type }) cb.SelectedIndexChanged += (_, _) => { if (!_filling) FillGrid(); };
            _search.TextChanged += (_, _) => { if (!_filling) FillGrid(); };
            foreach (var box in new[] { _find, _replace, _prefix, _suffix, _pattern, _cName }) box.TextChanged += (_, _) => InvalidatePreview();
            foreach (var combo in new[] { _bStyle, _bLabels, _bLayer, _cSurface, _cStyle, _cLabels, _cLayer }) combo.SelectedIndexChanged += (_, _) => InvalidatePreview();
            _cSkip.CheckedChanged += (_, _) => InvalidatePreview();
            _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.CurrentCell is DataGridViewCheckBoxCell && _grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _grid.CellValueChanged += GridChanged;
            _grid.DataError += (_, e) => { _report.Text = e.Exception.Message; e.ThrowException = false; };
            _grid.CellEndEdit += (_, _) => InvalidatePreview();
            FormClosing += (_, e) => { if (_running) e.Cancel = true; else SaveChoices(); };
            _filling = true;
            FillChoices(); RestoreChoices(); Rescan();
            _filling = false; FillGrid();
        }

        private static ComboBox Combo(int width) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(3, 4, 8, 4) };
        private static TextBox Box(string hint, int width) => new() { PlaceholderText = hint, Width = width, Margin = new Padding(3, 4, 8, 4), AccessibleName = hint };
        private static Label Caption(string text) => new() { Text = text, AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(3, 8, 2, 3) };
        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty };
            row.Controls.AddRange(controls); return row;
        }
        private static TableLayoutPanel Stack() => new() { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
        private void AddColumn(string name, string caption, int width, bool edit = false)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = caption, Width = width,
                ReadOnly = !edit, SortMode = DataGridViewColumnSortMode.Automatic });
        }
        private void BuildGrid()
        {
            _grid.Dock = DockStyle.Fill; _grid.BackgroundColor = StyleUi.Panel; _grid.BorderStyle = BorderStyle.None;
            _grid.AllowUserToAddRows = false; _grid.AllowUserToDeleteRows = false; _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            _grid.EnableHeadersVisualStyles = false; _grid.ColumnHeadersDefaultCellStyle.BackColor = StyleUi.Header;
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = StyleUi.HeaderText; _grid.DefaultCellStyle.SelectionBackColor = StyleUi.AccentSoft;
            _grid.DefaultCellStyle.SelectionForeColor = StyleUi.Text; _grid.GridColor = StyleUi.Border;
            _grid.AccessibleName = "Profiles; edit names and descriptions, tick rows for batch actions";
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "check", HeaderText = "Tick", Width = 42, SortMode = DataGridViewColumnSortMode.Automatic });
            AddColumn("profile", "Profile name (editable)", 225, true); AddColumn("alignment", "Alignment", 175);
            _grid.Columns["check"].Frozen = true; _grid.Columns["profile"].Frozen = true;
            _grid.SortCompare += (_, e) =>
            {
                if (e.Column.Name == "stations")
                {
                    var a = _grid.Rows[e.RowIndex1].Tag as ProfileRow; var b = _grid.Rows[e.RowIndex2].Tag as ProfileRow;
                    e.SortResult = Nullable.Compare(a?.Start, b?.Start); e.Handled = true;
                }
            };
            AddColumn("type", "Type", 100); AddColumn("surface", "Surface", 175); AddColumn("style", "Style", 175);
            AddColumn("labels", "Label set (per view)", 190); AddColumn("layer", "Layer", 210);
            AddColumn("description", "Description (editable)", 230, true); AddColumn("stations", "Station range", 160);
            AddColumn("views", "Shown in profile views", 210); AddColumn("reference", "Data reference", 100);
            AddColumn("readonly", "Read-only reason", 270); AddColumn("match", "Matched by", 110); AddColumn("note", "Note", 90);
        }
        private Control BuildLayout()
        {
            var root = Stack(); root.AutoSize = false; root.Padding = new Padding(12); root.RowCount = 7;
            root.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new(SizeType.AutoSize)); root.RowStyles.Add(new(SizeType.AutoSize));
            root.RowStyles.Add(new(SizeType.Percent, 70)); root.RowStyles.Add(new(SizeType.AutoSize));
            root.RowStyles.Add(new(SizeType.AutoSize)); root.RowStyles.Add(new(SizeType.Percent, 30)); root.RowStyles.Add(new(SizeType.AutoSize));
            root.Controls.Add(new Label { Text = "PROFILE MANAGER   |   " + System.IO.Path.GetFileName(_doc.Name), AutoSize = true,
                Font = StyleUi.Heading, ForeColor = StyleUi.Header, Margin = new Padding(3, 3, 3, 9) }, 0, 0);
            var filters = Stack();
            filters.Controls.Add(Row(Caption("Search"), _search, Caption("Alignment"), _alignment, Caption("Type"), _type));
            filters.Controls.Add(Row(Caption("Surface"), _filter, StyleUi.Secondary("Check shown", (_, _) => SetChecks(true)),
                StyleUi.Secondary("Uncheck all", (_, _) => SetChecks(false)),
                StyleUi.Secondary("Check empty + duplicates", (_, _) => CheckCleanup()), StyleUi.Secondary("Rescan", (_, _) => Safe(Rescan))));
            root.Controls.Add(filters, 0, 1); root.Controls.Add(_grid, 0, 2);
            root.Controls.Add(Row(_table, StyleUi.Secondary("Preview copy ticked", (_, _) => Prepare(ActionSettings(ProfileManageAction.Copy))),
                StyleUi.Secondary("Preview delete ticked", (_, _) => Prepare(ActionSettings(ProfileManageAction.Delete))), _status), 0, 3);
            var tabs = new TabControl { Dock = DockStyle.Fill, Height = 154, MinimumSize = new Size(0, 154), AccessibleName = "Batch actions and create profiles" };
            var rename = new TabPage("Rename ticked") { BackColor = StyleUi.Panel, AutoScroll = true };
            var ren = Stack();
            ren.Controls.Add(Row(_find, _replace, _prefix, _suffix));
            ren.Controls.Add(Row(Caption("Or pattern"), _pattern, StyleUi.Secondary("Preview rename", (_, _) => PreviewRename())));
            ren.Controls.Add(Caption("Tokens: {name} {alignment} {type} {surface}. A pattern replaces the whole name; otherwise find/replace and prefix/suffix apply."));
            rename.Controls.Add(ren); tabs.TabPages.Add(rename);
            var props = new TabPage("Style / labels / layer") { BackColor = StyleUi.Panel, AutoScroll = true };
            var batch = Stack(); batch.Controls.Add(Row(Caption("Style"), _bStyle, Caption("Label set"), _bLabels, Caption("Layer"), _bLayer));
            batch.Controls.Add(Row(StyleUi.Secondary("Preview changes to ticked", (_, _) => PreviewProperties()),
                Caption("Label sets replace profile label groups in every view of the alignment.")));
            props.Controls.Add(batch); tabs.TabPages.Add(props);
            var create = new TabPage("Create on all alignments") { BackColor = StyleUi.Panel, AutoScroll = true };
            var c = Stack();
            c.Controls.Add(Row(Caption("Surface"), _cSurface, Caption("Style"), _cStyle, Caption("Label set"), _cLabels));
            c.Controls.Add(Row(Caption("Layer"), _cLayer, Caption("Name"), _cName, _cSkip));
            c.Controls.Add(Row(StyleUi.Secondary("Preview create on all alignments", (_, _) => PreviewCreate()), Caption("Tokens: {alignment} {surface}. Empty profiles are removed.")));
            create.Controls.Add(c); tabs.TabPages.Add(create); root.Controls.Add(tabs, 0, 4);
            root.Controls.Add(_report, 0, 5);
            var close = StyleUi.Secondary("Close", (_, _) => Close()); close.DialogResult = DialogResult.Cancel; CancelButton = close;
            root.Controls.Add(Row(_apply, close, Caption("Review the full report before applying. Each run is grouped for Undo; verify on a drawing copy.")), 0, 6);
            return root;
        }

        private void Safe(Action action)
        {
            if (_running) return;
            try { action(); } catch (Exception ex) { _report.Text = ex.Message; _apply.Enabled = false; }
        }
        private static string Pick(ComboBox c) => c.SelectedItem?.ToString() ?? "";
        private static string Optional(ComboBox c) => Pick(c) == Keep ? null : Pick(c);
        private void FillChoices()
        {
            var choices = ProfileScanner.Choices(_doc.Database, _civil);
            foreach (var pair in new[] { (_bStyle, _cStyle, choices.Styles), (_bLabels, _cLabels, choices.LabelSets), (_bLayer, _cLayer, choices.Layers) })
            {
                pair.Item1.Items.Add(Keep); pair.Item1.Items.AddRange(pair.Item3.ToArray()); pair.Item1.SelectedIndex = 0;
                pair.Item2.Items.AddRange(pair.Item3.ToArray()); if (pair.Item2.Items.Count > 0) pair.Item2.SelectedIndex = 0;
            }
            Select(_cStyle, choices.DefaultStyle); Select(_cLabels, choices.EmptyLabelSet); Select(_cLayer, choices.CurrentLayer);
        }
        private static void Select(ComboBox c, string value)
        {
            int i = c.FindStringExact(value ?? ""); c.SelectedIndex = i >= 0 ? i : c.Items.Count > 0 ? 0 : -1;
        }
        private void Rescan()
        {
            bool filling = _filling; _filling = true;
            try
            {
                var surface = Pick(_filter); var alignment = Pick(_alignment); var type = Pick(_type); var createSurface = Pick(_cSurface);
                _scan = ProfileScanner.Scan(_doc.Database, _civil);
                foreach (var p in new[] { (_filter, _scan.Surfaces.Select(s => s.Name).Append(NoSurface)),
                    (_alignment, _scan.Rows.Select(r => r.Alignment).Distinct().OrderBy(n => n)), (_type, _scan.Rows.Select(r => r.Type.ToString()).Distinct().OrderBy(n => n)) })
                { p.Item1.Items.Clear(); p.Item1.Items.Add(All); p.Item1.Items.AddRange(p.Item2.ToArray()); }
                Select(_filter, surface.Length > 0 ? surface : _saved.SurfaceFilter); Select(_alignment, alignment.Length > 0 ? alignment : _saved.AlignmentFilter);
                Select(_type, type.Length > 0 ? type : _saved.TypeFilter);
                _cSurface.Items.Clear(); _cSurface.Items.AddRange(_scan.Surfaces.Select(s => s.Name).ToArray());
                Select(_cSurface, createSurface.Length > 0 ? createSurface : _saved.CreateSurface);
                _checked.IntersectWith(_scan.Rows.Select(r => r.Handle));
                foreach (string h in _edits.Keys.Where(h => !_scan.Rows.Any(r => r.Handle == h)).ToList()) _edits.Remove(h);
            }
            finally { _filling = filling; }
            FillGrid();
        }
        private void FillGrid()
        {
            if (_scan == null) return;
            bool filling = _filling; _filling = true;
            var sorted = _grid.SortedColumn ?? (_grid.Columns.Contains(_saved.SortColumn) ? _grid.Columns[_saved.SortColumn] : null);
            var direction = _grid.SortedColumn != null ? _grid.SortOrder : _saved.SortDescending ? SortOrder.Descending : SortOrder.Ascending;
            _grid.Rows.Clear();
            string surface = Pick(_filter), alignment = Pick(_alignment), type = Pick(_type);
            foreach (var r in _scan.Rows.OrderBy(r => r.Alignment).ThenBy(r => r.Profile))
            {
                if (!ProfileManageRules.Matches(r.NameInfo(), _search.Text, alignment == All ? "" : alignment, type == All ? "" : type, "")) continue;
                if (surface == NoSurface ? r.Surface != "" : surface != All && !r.IsFrom(surface, true)) continue;
                _edits.TryGetValue(r.Handle, out var edit);
                var row = _grid.Rows[_grid.Rows.Add(_checked.Contains(r.Handle), edit?.Name ?? r.Profile, r.Alignment, r.Type.ToString(), r.Surface,
                    r.Style, r.LabelSet, r.Layer, edit?.Description ?? r.Description, r.Stations, r.Views, r.IsReference ? "Yes" : "No", r.ReadOnlyReason, r.Match, r.Note)];
                row.Tag = r;
                if (r.ReadOnlyReason.Length > 0)
                {
                    row.ReadOnly = true; row.DefaultCellStyle.ForeColor = StyleUi.Muted; row.DefaultCellStyle.BackColor = StyleUi.Surface;
                    row.Cells["readonly"].ToolTipText = r.ReadOnlyReason;
                }
                else if (r.IsAmbiguous) row.DefaultCellStyle.BackColor = Color.LightYellow;
                else if (r.IsEmpty || r.IsDuplicate) row.DefaultCellStyle.BackColor = Color.MistyRose;
            }
            if (sorted != null && direction != SortOrder.None) _grid.Sort(sorted, direction == SortOrder.Ascending ? System.ComponentModel.ListSortDirection.Ascending : System.ComponentModel.ListSortDirection.Descending);
            _filling = filling; UpdateStatus();
        }
        private void GridChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_filling || e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not ProfileRow r) return;
            var row = _grid.Rows[e.RowIndex];
            if (_grid.Columns[e.ColumnIndex].Name == "check")
            { if (row.Cells["check"].Value is true) _checked.Add(r.Handle); else _checked.Remove(r.Handle); }
            else
            {
                string name = Convert.ToString(row.Cells["profile"].Value), desc = Convert.ToString(row.Cells["description"].Value);
                if (name == r.Profile && desc == r.Description) _edits.Remove(r.Handle);
                else _edits[r.Handle] = new ProfileEdit { Handle = r.Handle, Name = name == r.Profile ? null : name, Description = desc == r.Description ? null : desc };
            }
            InvalidatePreview(); UpdateStatus();
        }
        private void UpdateStatus()
        {
            _status.Text = $"{_grid.Rows.Count}/{_scan?.Rows.Count ?? 0} shown; {_checked.Count} ticked; {_edits.Count} table edits";
            _table.Enabled = _edits.Count > 0;
        }
        private void InvalidatePreview() { _preview = null; _apply.Enabled = false; }
        private void SetChecks(bool value)
        {
            if (!value) _checked.Clear();
            else foreach (DataGridViewRow row in _grid.Rows)
                if (row.Tag is ProfileRow r && r.ReadOnlyReason.Length == 0 && !r.IsAmbiguous) _checked.Add(r.Handle);
            FillGrid(); InvalidatePreview();
        }
        private void CheckCleanup()
        {
            foreach (DataGridViewRow row in _grid.Rows)
                if (row.Tag is ProfileRow r && r.ReadOnlyReason.Length == 0)
                { if ((r.IsEmpty || r.IsDuplicate) && !r.IsAmbiguous) _checked.Add(r.Handle); else _checked.Remove(r.Handle); }
            FillGrid(); InvalidatePreview();
        }
        private ProfileManageSettings ActionSettings(ProfileManageAction action) => new() { Drawing = _doc.Name, Action = action, Handles = _checked.ToList() };
        private void PrepareTable()
        {
            _grid.EndEdit();
            Prepare(new() { Drawing = _doc.Name, Action = ProfileManageAction.Edit, Edits = _edits.Values.ToList() });
        }
        private void PreviewRename()
        {
            var s = ActionSettings(ProfileManageAction.Rename);
            s.Rename = new() { Find = _find.Text, Replace = _replace.Text, Prefix = _prefix.Text, Suffix = _suffix.Text, Pattern = _pattern.Text };
            Prepare(s);
        }
        private void PreviewProperties()
        {
            var s = ActionSettings(ProfileManageAction.Rename); s.Style = Optional(_bStyle); s.LabelSet = Optional(_bLabels); s.Layer = Optional(_bLayer);
            Prepare(s);
        }
        private void PreviewCreate() => Prepare(new() { Drawing = _doc.Name, Action = ProfileManageAction.CreateSurface, Surface = Pick(_cSurface),
            Style = Pick(_cStyle), LabelSet = Pick(_cLabels), Layer = Pick(_cLayer), CreatePattern = _cName.Text, SkipExisting = _cSkip.Checked });
        private void Prepare(ProfileManageSettings s) => Safe(() =>
        {
            _grid.EndEdit(); InvalidatePreview();
            if (_edits.Count > 0 && s.Action != ProfileManageAction.Edit) { _report.Text = "Preview and apply the pending table edits first."; return; }
            var result = ProfileOperations.Manage(_doc, s, false);
            _report.Text = result.Items.Count == 0 ? "Tick at least one profile." : "PREVIEW - no changes applied.\r\n" + result.Text();
            _preview = s; _apply.Enabled = result.Items.Any(i => i.Status == "Planned");
        });
        private void ApplyPreview() => Safe(() =>
        {
            if (_preview == null) return;
            var s = _preview;
            if (s.Action == ProfileManageAction.Delete)
            {
                var latest = ProfileOperations.Manage(_doc, s, false);
                _report.Text = "DELETE PREVIEW\r\n" + latest.Text();
                if (!ConfirmDelete(latest)) return;
            }
            _running = true; Enabled = false; Cursor = Cursors.WaitCursor;
            try
            {
                s.AcceptNameWarnings = true;
                var result = ProfileOperations.Manage(_doc, s);
                if (s.Action == ProfileManageAction.Edit) foreach (var item in result.Items.Where(i => i.Status == "Done")) _edits.Remove(item.Handle);
                _report.Text = $"{result.Done} profile(s) changed.\r\n" + result.Text();
                try { Rescan(); }
                catch (Exception ex) { _report.AppendText("\r\nCould not refresh the list; the operation report above still applies: " + ex.Message); }
                InvalidatePreview();
            }
            finally { _running = false; Enabled = true; Cursor = Cursors.Default; }
        });
        private bool ConfirmDelete(ProfileManageResult plan)
        {
            using var confirm = new Form { Text = "Delete profiles - review where they are used", Size = new Size(900, 540),
                MinimumSize = new Size(640, 400), StartPosition = FormStartPosition.CenterParent, Font = StyleUi.Base,
                BackColor = StyleUi.Surface, ShowInTaskbar = false };
            var text = new TextBox { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill, Font = StyleUi.Mono, Text = "Deleting profiles can remove their view lines and affect bands, corridors and superimposed profiles. Civil 3D may refuse; a mutation failure rolls back the entire run. Alignments are retained.\r\n\r\n" + plan.Text() };
            var buttons = Row(StyleUi.Primary("Delete listed profiles", (_, _) => confirm.DialogResult = DialogResult.Yes),
                StyleUi.Secondary("Cancel", (_, _) => confirm.DialogResult = DialogResult.Cancel));
            buttons.Dock = DockStyle.Bottom; confirm.Controls.Add(text); confirm.Controls.Add(buttons);
            return confirm.ShowDialog(this) == DialogResult.Yes;
        }
        private void RestoreChoices()
        {
            _search.Text = _saved.Search;
            _find.Text = _saved.Find; _replace.Text = _saved.Replace; _prefix.Text = _saved.Prefix; _suffix.Text = _saved.Suffix; _pattern.Text = _saved.Pattern;
            _cName.Text = _saved.CreatePattern; _cSkip.Checked = _saved.SkipExisting;
            foreach (var p in new[] { (_cStyle, _saved.CreateStyle), (_cLabels, _saved.CreateLabels), (_cLayer, _saved.CreateLayer),
                (_bStyle, _saved.BatchStyle), (_bLabels, _saved.BatchLabels), (_bLayer, _saved.BatchLayer) })
                if (!string.IsNullOrEmpty(p.Item2)) Select(p.Item1, p.Item2);
        }
        private void SaveChoices()
        {
            _saved.Search = _search.Text; _saved.AlignmentFilter = Pick(_alignment); _saved.TypeFilter = Pick(_type); _saved.SurfaceFilter = Pick(_filter);
            _saved.Find = _find.Text; _saved.Replace = _replace.Text; _saved.Prefix = _prefix.Text; _saved.Suffix = _suffix.Text; _saved.Pattern = _pattern.Text;
            _saved.CreateSurface = Pick(_cSurface); _saved.CreateStyle = Pick(_cStyle); _saved.CreateLabels = Pick(_cLabels); _saved.CreateLayer = Pick(_cLayer);
            _saved.BatchStyle = Pick(_bStyle); _saved.BatchLabels = Pick(_bLabels); _saved.BatchLayer = Pick(_bLayer);
            _saved.CreatePattern = _cName.Text; _saved.SkipExisting = _cSkip.Checked;
            _saved.SortColumn = _grid.SortedColumn?.Name ?? "alignment"; _saved.SortDescending = _grid.SortOrder == SortOrder.Descending;
            _saved.Save();
        }
        private sealed class Preferences
        {
            public string Search { get; set; } = "";
            public string AlignmentFilter { get; set; } = All;
            public string TypeFilter { get; set; } = All;
            public string SurfaceFilter { get; set; } = All;
            public string Find { get; set; } = "";
            public string Replace { get; set; } = "";
            public string Prefix { get; set; } = "";
            public string Suffix { get; set; } = "";
            public string Pattern { get; set; } = "";
            public string CreatePattern { get; set; } = "{alignment}_{surface}";
            public string CreateSurface { get; set; } = "";
            public string CreateStyle { get; set; } = "";
            public string CreateLabels { get; set; } = "";
            public string CreateLayer { get; set; } = "";
            public string BatchStyle { get; set; } = Keep;
            public string BatchLabels { get; set; } = Keep;
            public string BatchLayer { get; set; } = Keep;
            public bool SkipExisting { get; set; } = true;
            public string SortColumn { get; set; } = "alignment";
            public bool SortDescending { get; set; }
            private static string Path => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "C3DProTools", "ProfileManager.json");
            public static Preferences Load()
            {
                try { return System.IO.File.Exists(Path) ? JsonSerializer.Deserialize<Preferences>(System.IO.File.ReadAllText(Path)) ?? new() : new(); }
                catch (Exception ex) { C3DProLogger.Warn("Profile Manager settings could not be read", ex); return new(); }
            }
            public void Save()
            {
                try { System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)); System.IO.File.WriteAllText(Path, JsonSerializer.Serialize(this)); }
                catch (Exception ex) { C3DProLogger.Warn("Profile Manager settings could not be saved", ex); }
            }
        }
    }
}
