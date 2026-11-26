using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcCoreApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcUiApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Label = System.Windows.Forms.Label;

namespace C3DProTools.Features.PropertySets
{
    /// <summary>
    /// Property Sets window (2026-11-25). Files: the KSIADC template, BOQ, programme, Uniclass tables, plot boundary, the
    /// engineering area and the networks this drawing fills (all saved in the drawing). Rules: one row per part type, edited
    /// in place. Construction IDs: pick a programme segment, tick its steps, pick the parts. Check: what is missing, with the
    /// parts selectable. Every button runs the same calls as C3DPROPSET; each change is one UNDO.
    /// </summary>
    internal sealed class FormPropertySets : Form
    {
        private static FormPropertySets _instance;

        public static void ShowTool()
        {
            Document doc = AcCoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (_instance == null || _instance.IsDisposed) { _instance = new FormPropertySets(); AcUiApp.ShowModelessDialog(null, _instance, false); }
            else { if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal; _instance.Activate(); }
            _instance._doc = doc;
            _instance.Read();
        }

        private Document _doc;
        private PsetSettings _s = new PsetSettings();
        private PropertySetsOp.Sources _src = new PropertySetsOp.Sources();
        private List<PsetPart> _parts = new List<PsetPart>();
        private List<(string segment, List<Activity> activities)> _segments = new List<(string, List<Activity>)>();
        private bool _filling;

        private readonly TextBox _template = Path(), _boq = Path(), _programme = Path(), _uniclass = Path(), _boundary = Path(), _alignments = Path(), _delete = new TextBox { Width = 200 };
        private readonly ComboBox _area = ToolUi.Combo(260);
        private readonly CheckedListBox _networks = new CheckedListBox { Width = 560, Height = 190, CheckOnClick = true, IntegralHeight = false };
        private readonly Label _notes = ToolUi.Note("");
        private readonly DataGridView _rules = ToolUi.Grid(), _acts = ToolUi.Grid(), _check = ToolUi.Grid();
        private readonly ListBox _segList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        private readonly TextBox _segFind = new TextBox { Width = 320 };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(3, 8, 3, 3) };
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 20000 };

        private static TextBox Path() => new TextBox { Width = 560 };

        private FormPropertySets()
        {
            Text = "C3D Pro Tools - Property Sets";
            Font = StyleUi.Base;
            BackColor = StyleUi.Surface;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            MinimumSize = new Size(1000, 600);
            ClientSize = new Size(1320, 800);

            var tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(new TabPage("1  Files") { Controls = { BuildFiles() }, BackColor = StyleUi.Surface });
            tabs.TabPages.Add(new TabPage("2  Rules") { Controls = { BuildRules() }, BackColor = StyleUi.Surface });
            tabs.TabPages.Add(new TabPage("3  Construction IDs") { Controls = { BuildConstruction() }, BackColor = StyleUi.Surface });
            tabs.TabPages.Add(new TabPage("4  Check") { Controls = { BuildCheck() }, BackColor = StyleUi.Surface });
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedIndex == 3) RunCheck(); };

            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10, 2, 10, 6), BackColor = StyleUi.Panel };
            footer.Controls.Add(_status);
            Controls.Add(tabs);
            Controls.Add(footer);
            Controls.Add(ToolUi.Header("Property Sets", "KSIADC property sets: classification, BOQ, NRM and activity IDs on the network parts. One UNDO per change.",
                StyleUi.HeaderButton("Last log", (s, e) => ShowLog(_lastWhat, _lastLog)),
                StyleUi.HeaderButton("Read again", (s, e) => { _doc = AcCoreApp.DocumentManager.MdiActiveDocument ?? _doc; Read(); })));
            FormClosed += (s, e) => _instance = null;
        }

        // =====================================================================================
        // Page 1: files
        // =====================================================================================

        private Control BuildFiles()
        {
            (Panel host, TableLayoutPanel stack) = ToolUi.Page();
            TableLayoutPanel files = ToolUi.Card("Project files", "Read when the window opens and before every run. Attach a newer BOQ with \"New BOQ\" on the Rules page.");
            ToolUi.Field(files, "KSIADC template", Browse(_template, "Drawing (*.dwg)|*.dwg", false));
            ToolUi.Field(files, "BOQ (Excel)", Browse(_boq, "Excel (*.xlsx)|*.xlsx", false));
            ToolUi.Field(files, "Programme (Excel)", Browse(_programme, "Excel (*.xlsx)|*.xlsx", false));
            ToolUi.Field(files, "Uniclass tables folder", Browse(_uniclass, null, true));
            ToolUi.Field(files, "NCRD plot boundary", Browse(_boundary, "Drawing (*.dwg)|*.dwg", false));
            ToolUi.Field(files, "Taxiway alignments", Browse(_alignments, "Drawing (*.dwg)|*.dwg", false), _tips, "KSIA-NCR_ALIGNMENTS.dwg: used to place parts on programme segments automatically (page 3).");
            ToolUi.Wide(files, _notes);
            ToolUi.Add(stack, files);

            TableLayoutPanel scope = ToolUi.Card("This drawing", "The networks whose parts are filled and checked, and the engineering packages they belong to.");
            ToolUi.Field(scope, "Engineering area", _area, _tips, "The programme's engineering area of this drawing's shop drawing packages.");
            ToolUi.Field(scope, "Networks filled", _networks);
            ToolUi.Field(scope, "Delete definitions named", _delete, _tips, "Old property set definitions to delete on Bring in, e.g. 00?_* (comma between patterns). The KSIADC sets are never deleted.");
            ToolUi.Add(stack, scope);

            ToolUi.Add(stack, StyleUi.Row(StyleUi.Secondary("Save", (s, e) => SaveSettings(true)),
                StyleUi.Primary("Attach KSIADC sets to drawing", (s, e) => ImportAndAttach()),
                ToolUi.Note("Brings the 4 KSIADC definitions from the template (C&E and P&M on pipes too), deletes the old ones, attaches the sets by \"applies to\".")));
            return host;
        }

        private Control Browse(TextBox box, string filter, bool folder)
        {
            Button b = StyleUi.Secondary("Browse…", (s, e) =>
            {
                if (folder)
                    using (var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(box.Text) ? box.Text : "" })
                    { if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.SelectedPath; }
                else
                    using (var d = new OpenFileDialog { Filter = filter, FileName = File.Exists(box.Text) ? box.Text : "" })
                    { if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.FileName; }
            });
            return ToolUi.Inline(box, b);
        }

        // =====================================================================================
        // Page 2: rules
        // =====================================================================================

        private static readonly (string name, string header, int weight)[] RuleColumns =
        {
            ("key", "Part type", 30), ("parts", "Parts", 5), ("ef", "EF", 10), ("ss", "Ss", 12), ("pr", "Pr", 13),
            ("boqIn", "BOQ (inside plot)", 13), ("boqOut", "BOQ (outside plot)", 13), ("nrm", "NRM", 6), ("eng", "Engineering ID", 13),
        };

        private Control BuildRules()
        {
            foreach ((string n, string h, int w) in RuleColumns)
                _rules.Columns.Add(new DataGridViewTextBoxColumn { Name = n, HeaderText = h, FillWeight = w, ReadOnly = n == "key" || n == "parts" });
            _rules.ReadOnly = false;
            _rules.SelectionMode = DataGridViewSelectionMode.CellSelect;
            _rules.CellValidating += ValidateRuleCell;
            _rules.CellEndEdit += (s, e) => _rules.Rows[e.RowIndex].ErrorText = "";
            // After the grid has finished the edit: taking the rule may read the window again (Sheet Manager crash, 2026-11-26).
            _rules.CellValueChanged += (s, e) => { if (!_filling && e.RowIndex >= 0) { int r = e.RowIndex, c = e.ColumnIndex; BeginInvoke((Action)(() => TakeRuleCell(r, c))); } };
            _rules.CellToolTipTextNeeded += (s, e) =>
            {
                if (e.RowIndex < 0 || !(_rules.Rows[e.RowIndex].Tag is PsetRule r)) return;
                string col = _rules.Columns[e.ColumnIndex].Name;
                if (col == "ef" || col == "ss" || col == "pr") e.ToolTipText = Title(_rules.Rows[e.RowIndex].Cells[col].Value as string);
                else if (col == "boqIn") e.ToolTipText = string.Join("\n", r.BoqInside.Select(b => b.ToString()));
                else if (col == "boqOut") e.ToolTipText = string.Join("\n", r.BoqOutside.Select(b => b.ToString()));
                else if (col == "eng") e.ToolTipText = _src.Programme.FirstOrDefault(a => a.Id == r.Engineering)?.Name ?? "";
            };
            return Page(_rules,
                StyleUi.Row(StyleUi.Primary("Write rules to parts", (s, e) => Fill()), StyleUi.Secondary("Fill selected parts…", (s, e) => FillSelected()), StyleUi.Secondary("Suggest rules for new types", (s, e) => Suggest()),
                    StyleUi.Secondary("Update BOQ…", (s, e) => NewBoq()), StyleUi.DangerButton("Remove rule", (s, e) => RemoveRule())),
                ToolUi.Note("One row per part type of the filled networks. Edit a cell to change the rule; BOQ items as item numbers (6.1.01; 6.2.01). Hover a code to see its title."));
        }

        private string Title(string code) => !string.IsNullOrEmpty(code) && _src.Uniclass.TryGetValue(code, out string t) ? t : "";

        private void ValidateRuleCell(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (_filling || e.RowIndex < 0) return;
            string col = _rules.Columns[e.ColumnIndex].Name, v = (e.FormattedValue as string ?? "").Trim();
            string error = null;
            if ((col == "ef" || col == "ss" || col == "pr") && v.Length > 0 && _src.Uniclass.Count > 0 && !_src.Uniclass.ContainsKey(v)) error = $"{v} is not in the Uniclass tables.";
            if ((col == "boqIn" || col == "boqOut") && _src.Boq.Count > 0)
            {
                List<string> unknown = PsetLogic.SplitIds(v).Where(i => _src.Boq.All(b => b.Item != i)).ToList();
                if (unknown.Count > 0) error = $"Not in the BOQ: {string.Join(", ", unknown)}.";
            }
            if (col == "eng" && v.Length > 0 && _src.Programme.Count > 0 && _src.Programme.All(a => a.Id != v)) error = $"{v} is not in the programme.";
            if (error != null) { _rules.Rows[e.RowIndex].ErrorText = error; e.Cancel = true; }
        }

        private void TakeRuleCell(int row, int column)
        {
            if (!(_rules.Rows[row].Tag is PsetRule r)) return;
            // Another drawing active: the edit belonged to the other drawing's rules; nothing is saved (review finding).
            if (!Ready()) return;
            string v = (_rules.Rows[row].Cells[column].Value as string ?? "").Trim();
            List<BoqItem> Items() => PsetLogic.SplitIds(v).Select(i => _src.Boq.FirstOrDefault(b => b.Item == i) ?? new BoqItem { Item = i, Description = "", Cesmm = "" }).ToList();
            switch (_rules.Columns[column].Name)
            {
                case "ef": r.Ef = v; break;
                case "ss": r.Ss = v; break;
                case "pr": r.Pr = v; break;
                case "boqIn": r.BoqInside = Items(); break;
                case "boqOut": r.BoqOutside = Items(); break;
                case "nrm": r.Nrm = v; break;
                case "eng": r.Engineering = v; break;
            }
            SaveSettings(false);
            _status.Text = $"Rule saved: {r.Key}. \"Write rules to parts\" puts it on the parts.";
        }

        private void FillRules()
        {
            _filling = true;
            _rules.Rows.Clear();
            var counts = _parts.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (PsetRule r in _s.Rules.Where(r => counts.ContainsKey(r.Key)).OrderBy(r => r.Key))
            {
                int i = _rules.Rows.Add(r.Key, counts[r.Key], r.Ef, r.Ss, r.Pr, PsetLogic.BoqValue(r.BoqInside), PsetLogic.BoqValue(r.BoqOutside), r.Nrm, r.Engineering);
                _rules.Rows[i].Tag = r;
            }
            foreach (KeyValuePair<string, int> kv in counts.Where(c => _s.RuleFor(c.Key) == null).OrderBy(c => c.Key))
            {
                int i = _rules.Rows.Add(kv.Key, kv.Value, "", "", "", "", "", "", "");
                _rules.Rows[i].ReadOnly = true;
                _rules.Rows[i].DefaultCellStyle.ForeColor = StyleUi.Muted;
                _rules.Rows[i].Cells["ef"].Value = "(no rule: Suggest rules)";
            }
            _filling = false;
        }

        // =====================================================================================
        // Page 3: construction IDs
        // =====================================================================================

        private Control BuildConstruction()
        {
            _segFind.TextChanged += (s, e) => FillSegments();
            _segList.SelectedIndexChanged += (s, e) => FillActivities();
            _acts.ReadOnly = false;
            _acts.Columns.Add(new DataGridViewCheckBoxColumn { Name = "pipe", HeaderText = "Pipes", FillWeight = 6 });
            _acts.Columns.Add(new DataGridViewCheckBoxColumn { Name = "structure", HeaderText = "Structures", FillWeight = 8 });
            _acts.Columns.Add(new DataGridViewTextBoxColumn { Name = "id", HeaderText = "Activity ID", ReadOnly = true, FillWeight = 18 });
            _acts.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = "Activity", ReadOnly = true, FillWeight = 50 });
            _acts.Columns.Add(new DataGridViewTextBoxColumn { Name = "group", HeaderText = "Work group", ReadOnly = true, FillWeight = 18 });
            _acts.CurrentCellDirtyStateChanged += (s, e) => { if (_acts.IsCurrentCellDirty) _acts.CommitEdit(DataGridViewDataErrorContexts.Commit); };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 260, BackColor = StyleUi.Surface };
            split.Panel1.Controls.Add(_segList);
            split.Panel2.Controls.Add(_acts);
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10, 6, 10, 6), BackColor = StyleUi.Surface };
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(StyleUi.Row(new Label { Text = "Find segment", AutoSize = true, Margin = new Padding(0, 8, 3, 3) }, _segFind,
                StyleUi.Primary("Pick parts in drawing & assign", (s, e) => PickAndWrite()), StyleUi.Secondary("Highlight assigned parts", (s, e) => SelectWithIds()),
                StyleUi.Primary("Assign the rest automatically", (s, e) => AutoAssignRest())), 0, 0);
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(ToolUi.Note("Assign one run of each taxiway by hand: find its segment, check the ticked steps, pick its parts. Then \"Assign the rest automatically\" learns which alignment and chainage each programme taxiway is, and places every part without an ID; what it cannot place is listed for you."), 0, 1);
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(split, 0, 2);
            return page;
        }

        private void FillSegments()
        {
            string q = _segFind.Text.Trim();
            string[] words = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            _segList.BeginUpdate();
            _segList.Items.Clear();
            foreach ((string segment, _) in _segments)
                if (words.All(w => segment.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) _segList.Items.Add(segment.Replace("Construction > ", ""));
            _segList.EndUpdate();
            if (_segList.Items.Count == 1) _segList.SelectedIndex = 0;
        }

        private List<Activity> SelectedSegment()
        {
            if (!(_segList.SelectedItem is string shown)) return null;
            return _segments.FirstOrDefault(x => x.segment == "Construction > " + shown).activities;
        }

        private void FillActivities()
        {
            _acts.Rows.Clear();
            List<Activity> acts = SelectedSegment();
            if (acts == null) return;
            foreach (Activity a in acts)
            {
                int i = _acts.Rows.Add(PsetLogic.TakesByDefault(a, false), PsetLogic.TakesByDefault(a, true), a.Id, a.Name, a.Group);
                _acts.Rows[i].Tag = a;
            }
        }

        private void PickAndWrite()
        {
            if (!Ready()) return;
            List<Activity> acts = SelectedSegment();
            if (acts == null) { MessageBox.Show(this, "Pick a programme segment first.", Text); return; }
            List<string> Ticked(string col) => _acts.Rows.Cast<DataGridViewRow>().Where(r => r.Cells[col].Value is bool b && b).Select(r => ((Activity)r.Tag).Id).ToList();
            List<string> pipes = Ticked("pipe"), structures = Ticked("structure");
            if (pipes.Count == 0 && structures.Count == 0) { MessageBox.Show(this, "Tick at least one step.", Text); return; }
            ObjectId[] ids;
            using (EditorUserInteraction ui = _doc.Editor.StartUserInteraction(this))
            {
                PromptSelectionResult sel = _doc.Editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nPick the network parts of this segment: " });
                ui.End();
                if (sel.Status != PromptStatus.OK) return;
                ids = sel.Value.GetObjectIds();
            }
            Run("Construction IDs", () => PropertySetsOp.AssignConstruction(_doc, ids, p => p.Structure ? structures : pipes, _s, _src));
        }

        private void AutoAssignRest()
        {
            if (!Ready()) return;
            ReadSources();
            string preview;
            Cursor = Cursors.WaitCursor;
            try { preview = PropertySetsOp.AutoConstruction(_doc, _s, _src, apply: false); }
            catch (Exception ex) { C3DProLogger.Error("Property Sets: automatic preview failed", ex); ShowLog("Assign automatically", "Preview failed: " + ex.Message); return; }
            finally { Cursor = Cursors.Default; }
            PropertySetsOp.Save(_doc, _s);   // the learned key is kept even when you stop here
            ShowLog("Assign automatically: preview", preview);
            if (!preview.Contains(" placed ") || preview.Contains("placed 0;")) return;
            if (MessageBox.Show(this, "Write the Construction IDs on the placed parts? Parts you assigned by hand are not changed.", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            Run("Assign automatically", () => PropertySetsOp.AutoConstruction(_doc, _s, _src, apply: true));
        }

        private void SelectWithIds()
        {
            if (!Ready()) return;
            List<string> ids = _acts.Rows.Cast<DataGridViewRow>().Select(r => ((Activity)r.Tag).Id).ToList();
            if (ids.Count == 0) return;
            var hits = new List<ObjectId>();
            using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (PsetPart p in PropertySetsOp.ReadParts(tr, _doc.Database, _s.Networks))
                    if (PsetLogic.SplitIds(PropertySetsOp.Values(tr, _doc.Database, p.Id)[Ksi.Construction]).Intersect(ids).Any()) hits.Add(p.Id);
                tr.Commit();
            }
            SelectInDrawing(hits);
            _status.Text = $"{hits.Count} parts carry an activity of this segment.";
        }

        // =====================================================================================
        // Page 4: check
        // =====================================================================================

        private Control BuildCheck()
        {
            _check.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _check.MultiSelect = true;
            foreach ((string n, string h, int w) in new[] { ("type", "Part type", 30), ("part", "Part", 14), ("network", "Network", 20), ("problem", "What to fix", 46) })
                _check.Columns.Add(new DataGridViewTextBoxColumn { Name = n, HeaderText = h, FillWeight = w });
            return Page(_check, StyleUi.Row(StyleUi.Secondary("Check again", (s, e) => RunCheck()), StyleUi.Secondary("Select in drawing", (s, e) =>
            {
                if (!Ready()) return;
                SelectInDrawing(_check.SelectedRows.Cast<DataGridViewRow>().Select(r => ((PropertySetsOp.Finding)r.Tag).Part.Id).Distinct().ToList());
            }), ToolUi.Note("Missing sets, empty required fields (shop drawing stage), IDs not in the programme, items not in the BOQ.")));
        }

        private void RunCheck()
        {
            if (_doc == null || !Ready()) return;   // never the previous drawing's result (review finding)
            Cursor = Cursors.WaitCursor;
            try
            {
                List<PropertySetsOp.Finding> f = PropertySetsOp.Check(_doc.Database, _s, _src);
                _check.Rows.Clear();
                foreach (PropertySetsOp.Finding x in f.OrderBy(x => x.Part.Key).ThenBy(x => x.Part.Name))
                {
                    int i = _check.Rows.Add(x.Part.Key, x.Part.Name, x.Part.Network, x.Problem);
                    _check.Rows[i].Tag = x;
                }
                _status.Text = f.Count == 0 ? $"Check: no problems on {_parts.Count} parts." : $"Check: {f.Select(x => x.Part.Id).Distinct().Count()} of {_parts.Count} parts with problems." +
                               (PropertySetsOp.Unreadable > 0 ? $" {PropertySetsOp.Unreadable} could not be read." : "");
            }
            catch (Exception ex) { C3DProLogger.Error("Property Sets: check failed", ex); _status.Text = "Check failed: " + ex.Message; }
            finally { Cursor = Cursors.Default; }
        }

        // =====================================================================================
        // Reading, saving, running
        // =====================================================================================

        private bool Ready()
        {
            Document active = AcCoreApp.DocumentManager.MdiActiveDocument;
            if (active == null) { MessageBox.Show(this, "Open a drawing first.", Text); return false; }
            if (active != _doc)
            {
                _doc = active;
                Read();
                MessageBox.Show(this, "The active drawing changed: the window now shows " + System.IO.Path.GetFileName(_doc.Name) + ". Run the step again.", Text);
                return false;
            }
            return true;
        }

        private void Read()
        {
            if (_doc == null) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                _s = PropertySetsOp.Load(_doc.Database);
                _filling = true;
                _template.Text = _s.TemplatePath; _boq.Text = _s.BoqPath; _programme.Text = _s.ProgrammePath;
                _uniclass.Text = _s.UniclassFolder; _boundary.Text = _s.BoundaryPath; _alignments.Text = _s.AlignmentsPath; _delete.Text = string.Join(", ", _s.DeleteSets);
                _filling = false;
                ReadSources();
                _networks.Items.Clear();
                foreach ((string name, int parts) in PropertySetsOp.Networks(_doc.Database))
                    _networks.Items.Add(new NetworkItem(name, parts), _s.Networks.Contains(name, StringComparer.OrdinalIgnoreCase));
                ReadParts();
            }
            catch (Exception ex) { C3DProLogger.Error("Property Sets: reading failed", ex); _status.Text = "Reading failed: " + ex.Message; }
            finally { Cursor = Cursors.Default; }
        }

        private void ReadSources()
        {
            _src = PropertySetsOp.ReadSources(_s);
            _notes.Text = $"BOQ: {_src.Boq.Count} items · Programme: {_src.Programme.Count} activities · Uniclass: {_src.Uniclass.Count} codes · Plot boundary: {(_src.Boundary == null ? "none" : "read")}" +
                          (_src.Notes.Length > 0 ? "\n" + _src.Notes.TrimEnd() : "");
            _area.Items.Clear();
            foreach (string a in _src.Programme.Where(a => a.Wbs.StartsWith("Engineering > ", StringComparison.Ordinal))
                         .Select(a => a.Wbs.Split(new[] { " > " }, StringSplitOptions.None).ElementAtOrDefault(1) ?? "")
                         .Where(a => a.StartsWith("Engineering ", StringComparison.Ordinal)).Select(a => a.Substring(12).Trim()).Distinct().OrderBy(a => a))
                _area.Items.Add(a);
            if (_s.EngineeringArea.Length > 0 && !_area.Items.Contains(_s.EngineeringArea)) _area.Items.Add(_s.EngineeringArea);
            _area.SelectedItem = _s.EngineeringArea.Length > 0 ? _s.EngineeringArea : null;
            _segments = PsetLogic.Segments(_src.Programme);
            FillSegments();
        }

        private void ReadParts()
        {
            using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
            { _parts = PropertySetsOp.ReadParts(tr, _doc.Database, _s.Networks); tr.Commit(); }
            FillRules();
            _status.Text = $"{_parts.Count} parts in {_s.Networks.Count} networks, {_s.Rules.Count} rules." + (_s.Networks.Count == 0 ? " Tick the networks this drawing fills on page 1." : "");
        }

        /// <summary>Takes the page 1 fields into the settings and saves them in the drawing (one UNDO); false when nothing was saved.</summary>
        private bool SaveSettings(bool fromPage1)
        {
            if (fromPage1)
            {
                if (!Ready()) return false;
                string boq = _boq.Text.Trim();
                // A different BOQ goes through the same follow as "Update BOQ": never taken under old item numbers (review finding).
                if (!string.Equals(boq, _s.BoqPath, StringComparison.OrdinalIgnoreCase) && boq.Length > 0 && _s.Rules.Count > 0 && !TakeBoq(boq, refill: false))
                {
                    _boq.Text = _s.BoqPath;
                    return false;
                }
                _s.TemplatePath = _template.Text.Trim(); _s.BoqPath = boq; _s.ProgrammePath = _programme.Text.Trim();
                _s.UniclassFolder = _uniclass.Text.Trim(); _s.BoundaryPath = _boundary.Text.Trim(); _s.AlignmentsPath = _alignments.Text.Trim();
                _s.EngineeringArea = _area.SelectedItem as string ?? _area.Text.Trim();
                _s.Networks = _networks.CheckedItems.Cast<NetworkItem>().Select(n => n.Name).ToList();
                _s.DeleteSets = _delete.Text.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            }
            PropertySetsOp.Save(_doc, _s);
            if (fromPage1) { ReadSources(); ReadParts(); _status.Text = "Saved in the drawing. " + _status.Text; }
            return true;
        }

        private void ImportAndAttach()
        {
            if (!SaveSettings(true)) return;   // drawing switched or BOQ refused: nothing runs (review finding)
            Run("Attach KSIADC sets", () => PropertySetsOp.ImportDefinitions(_doc, _s) + PropertySetsOp.Attach(_doc));
        }

        private void Suggest()
        {
            if (!Ready()) return;
            string log = PropertySetsOp.SuggestRules(_doc.Database, _s, _src);
            SaveSettings(false);
            ReadParts();
            _lastLog = log; _lastWhat = "Rules";
            ShowLog("Rules suggested: check them before writing", log);
        }

        private void Fill()
        {
            if (!Ready()) return;
            ReadSources();
            Run("Write rules to parts", () => PropertySetsOp.Fill(_doc, _s, _src));
        }

        /// <summary>The parts you pick, in any network (cables too): rules suggested for their new types, then filled.</summary>
        private void FillSelected()
        {
            if (!Ready()) return;
            ObjectId[] ids;
            using (EditorUserInteraction ui = _doc.Editor.StartUserInteraction(this))
            {
                PromptSelectionResult sel = _doc.Editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nPick the network parts to fill: " });
                ui.End();
                if (sel.Status != PromptStatus.OK) return;
                ids = sel.Value.GetObjectIds();
            }
            ReadSources();
            string rules = PropertySetsOp.SuggestRules(_doc.Database, _s, _src, ids);
            PropertySetsOp.Save(_doc, _s);
            Run("Fill selected parts", () => rules + PropertySetsOp.Fill(_doc, _s, _src, ids));
        }

        private void RemoveRule()
        {
            if (!Ready()) return;
            List<PsetRule> doomed = _rules.SelectedCells.Cast<DataGridViewCell>().Select(c => _rules.Rows[c.RowIndex].Tag as PsetRule).Where(r => r != null).Distinct().ToList();
            if (doomed.Count == 0) return;
            if (MessageBox.Show(this, $"Remove {doomed.Count} rule(s)? The values already on the parts stay until you fill again with a new rule.", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            foreach (PsetRule r in doomed) _s.Rules.Remove(r);
            SaveSettings(false);
            FillRules();
        }

        private void NewBoq()
        {
            if (!Ready()) return;
            using (var d = new OpenFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", Title = "Update BOQ" })
                if (d.ShowDialog(this) == DialogResult.OK) TakeBoq(d.FileName, refill: true);
        }

        /// <summary>
        /// A new BOQ: the rules' items followed into it (dry run first); taken only when every item is found and you agree.
        /// True when the rules now use it.
        /// </summary>
        private bool TakeBoq(string path, bool refill)
        {
            List<BoqItem> boq;
            try { boq = PsetLogic.ParseBoq(XlsxReader.Read(path).SelectMany(x => x.rows)); }
            catch (Exception ex) { MessageBox.Show(this, "The BOQ could not be read: " + ex.Message, Text); return false; }
            if (boq.Count == 0) { MessageBox.Show(this, "No pay items were found in that workbook.", Text); return false; }
            string preview = PropertySetsOp.FollowBoq(_s, boq, apply: false, out int unresolved);
            if (unresolved > 0) { ShowLog("Update BOQ", preview); return false; }
            if (MessageBox.Show(this, preview + "\nTake this BOQ" + (refill ? " and write the rules to the parts again?" : "?"), Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return false;
            PropertySetsOp.FollowBoq(_s, boq, apply: true, out _);
            _s.BoqPath = path;
            _boq.Text = path;
            PropertySetsOp.Save(_doc, _s);
            ReadSources();
            FillRules();
            if (refill) Run("Write rules to parts", () => PropertySetsOp.Fill(_doc, _s, _src));
            return true;
        }

        private void Run(string what, Func<string> step)
        {
            Cursor = Cursors.WaitCursor;
            string log;
            try { log = step(); }
            catch (Exception ex) { C3DProLogger.Error("Property Sets: " + what + " failed", ex); log = $"{what} failed: {ex.Message}. Nothing was changed."; }
            finally { Cursor = Cursors.Default; }
            ReadParts();
            Report(what, log);
        }

        private string _lastLog = "", _lastWhat = "";

        /// <summary>The result in the status line; the full log opens by itself only when something failed or was refused (Antigravity's proposal).</summary>
        private void Report(string what, string log)
        {
            _lastLog = log ?? ""; _lastWhat = what;
            string first = _lastLog.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.EndsWith(":")) ?? what + " done.";
            _status.Text = $"{what}: {first}  (Last log shows all)";
            if (new[] { "failed", "could not", "Nothing was changed", "not found", "no rule", "lack" }.Any(w => _lastLog.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                ShowLog(what, _lastLog);
        }

        private void ShowLog(string what, string log)
        {
            using (var f = new Form { Text = "Property Sets - " + what, ClientSize = new Size(900, 480), StartPosition = FormStartPosition.CenterParent, Font = StyleUi.Base, ShowInTaskbar = false })
            {
                f.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Text = (log ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"), Font = new System.Drawing.Font("Consolas", 9f) });
                f.ShowDialog(this);
            }
        }

        private void SelectInDrawing(List<ObjectId> ids)
        {
            if (ids.Count == 0) return;
            using (_doc.LockDocument()) _doc.Editor.SetImpliedSelection(ids.ToArray());
            AcUiApp.MainWindow.Focus();
        }

        private static TableLayoutPanel Page(DataGridView grid, params Control[] top)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10, 6, 10, 6), BackColor = StyleUi.Surface };
            foreach (Control c in top) { page.RowStyles.Add(new RowStyle(SizeType.AutoSize)); page.Controls.Add(c, 0, page.RowCount++); }
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(grid, 0, page.RowCount++);
            return page;
        }

        private sealed class NetworkItem
        {
            public readonly string Name; private readonly int _parts;
            public NetworkItem(string name, int parts) { Name = name; _parts = parts; }
            public override string ToString() => $"{Name}  ({_parts} parts)";
        }
    }
}
