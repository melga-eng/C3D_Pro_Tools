using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcCoreApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcUiApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Label = System.Windows.Forms.Label;

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// Layer Manager window (replaces the Layer names window, your choice 2026-11-25). Page 1, every layer: objects in model, on
    /// sheets and inside blocks, used or not, state, colour, linetype, line weight, plot, the KSIA layer it goes to, issues;
    /// filter and search; delete unused, merge, rename, set properties on many at once, select the objects, KSIA names.
    /// Page 2, objects on 0 / Defpoints by kind, each to a KSIA layer. Modeless; each change is one UNDO and reads again.
    /// </summary>
    internal sealed class FormLayerManager : Form
    {
        private static FormLayerManager _instance;

        public static void ShowTool()
        {
            Document doc = AcCoreApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (_instance == null || _instance.IsDisposed) { _instance = new FormLayerManager(); AcUiApp.ShowModelessDialog(null, _instance, false); }
            else { if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal; _instance.Activate(); }
            _instance._doc = doc;
            _instance.Read();
        }

        private Document _doc;
        private List<LayerFacts> _facts = new List<LayerFacts>();
        private Dictionary<string, List<string>> _alike = new Dictionary<string, List<string>>();
        /// <summary>The KSIA name rows (Layer names engine): whole layers by name, and the groups on 0 / Defpoints.</summary>
        private Dictionary<string, LayerMapRow> _names = new Dictionary<string, LayerMapRow>(StringComparer.OrdinalIgnoreCase);
        private List<LayerMapRow> _zero = new List<LayerMapRow>();
        private List<string> _template = new List<string>();
        private bool _filling;
        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly bool[] _stale = { true, true, true };

        private readonly DataGridView _grid = ToolUi.Grid(), _gridZero = ToolUi.Grid();
        private readonly ComboBox _filter = ToolUi.Combo(220);
        private readonly TextBox _search = new TextBox { Width = 200 };
        private readonly ComboBox _role = ToolUi.Combo(70), _group = ToolUi.Combo(240), _pres = ToolUi.Combo(70), _saved = ToolUi.Combo(200);
        private List<LayerFilter> _filters = new List<LayerFilter>();
        /// <summary>Uniclass code -> title (from the Uniclass tables set for Property Sets, when there are any).</summary>
        private static Dictionary<string, string> _uniclass;
        private static string _uniclassFolder;
        private readonly CheckBox _inBlocks = ToolUi.Check("Include objects inside blocks");
        private readonly Label _status = new Label { AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(3, 8, 3, 3) };
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 20000 };

        private FormLayerManager()
        {
            Text = "C3D Pro Tools - Layer Manager";
            Font = StyleUi.Base;
            BackColor = StyleUi.Surface;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            MinimumSize = new Size(1000, 560);
            ClientSize = new Size(1380, 780);

            _tabs.TabPages.Add(new TabPage("Layers") { Controls = { BuildLayersPage() }, BackColor = StyleUi.Surface });
            _tabs.TabPages.Add(new TabPage("Objects on 0 / Defpoints") { Controls = { BuildZeroPage() }, BackColor = StyleUi.Surface });
            _tabs.TabPages.Add(new TabPage("Blocks and styles") { Controls = { BuildNamesPage() }, BackColor = StyleUi.Surface });

            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10, 2, 10, 6), BackColor = StyleUi.Panel };
            footer.Controls.Add(_status);
            Controls.Add(_tabs);
            Controls.Add(footer);
            Controls.Add(ToolUi.Header("Layer Manager", "Every layer: what is on it, what uses it, its properties and KSIA name. One UNDO per change.",
                StyleUi.HeaderButton("Read again", (s, e) => Read())));
            FormClosed += (s, e) => _instance = null;
            _tabs.SelectedIndexChanged += (s, e) => ReadPage();
        }

        // =====================================================================================
        // Layout
        // =====================================================================================

        private Control BuildLayersPage()
        {
            _filter.Items.AddRange(new object[] { "All layers", "Used", "Unused", "With issues", "Name not KSIA", "Look-alike names", "Line weight not allowed", "Frozen in a viewport", "Xref layers (attached)" });
            _filter.SelectedIndex = 0;
            _filter.SelectedIndexChanged += (s, e) => Fill();
            _search.TextChanged += (s, e) => Fill();
            _inBlocks.Checked = LayerMap.IncludeBlocks();
            _inBlocks.CheckedChanged += (s, e) => { LayerMap.SetIncludeBlocks(_inBlocks.Checked); Read(); };
            _tips.SetToolTip(_inBlocks, "KSIA names: move the objects inside the drawing's own blocks too (xref blocks never). Bound xref layers always merge whole.");

            Button lineweight = Menu("Line weight ▾", StandardRules.LineWeights.Select(w => ($"{w / 100.0:0.00} mm", (Action)(() => Set("Line weight", (l, d) => l.LineWeight = (LineWeight)w)))).Prepend(("Nearest allowed width", (Action)FixWeights)).ToArray());
            Button state = Menu("State ▾",
                ("On", () => Set("On", (l, d) => l.IsOff = false)), ("Off", () => Set("Off", (l, d) => l.IsOff = true)),
                ("Thaw", () => Set("Thawed", (l, d) => l.IsFrozen = false)), ("Freeze", () => Set("Frozen", (l, d) => { if (d.Clayer != l.ObjectId) l.IsFrozen = true; })),
                ("Unlock", () => Set("Unlocked", (l, d) => l.IsLocked = false, false)), ("Lock", () => Set("Locked", (l, d) => l.IsLocked = true, false)),
                ("Plot", () => Set("Plot", (l, d) => l.IsPlottable = true, false)), ("No plot", () => Set("No plot", (l, d) => l.IsPlottable = false, false)));
            Button linetype = StyleUi.Secondary("Linetype ▾");
            linetype.Click += (s, e) => LinetypeMenu(linetype);

            foreach (ComboBox c in new[] { _role, _group, _pres }) c.SelectedIndexChanged += (s, e) => { if (!_filling) Fill(); };
            _saved.SelectedIndexChanged += (s, e) => { if (!_filling && _saved.SelectedItem is LayerFilter f) UseFilter(f); };
            _tips.SetToolTip(_search, "Words must all match; * and ? are wildcards; -word leaves out; a comma gives alternatives. Example: Ss_70 -prof, XREF_*");
            Control find = StyleUi.Row(new Label { Text = "Show", AutoSize = true, Margin = new Padding(0, 8, 3, 3) }, _filter,
                new Label { Text = "Role", AutoSize = true, Margin = new Padding(8, 8, 3, 3) }, _role,
                new Label { Text = "Uniclass", AutoSize = true, Margin = new Padding(8, 8, 3, 3) }, _group,
                new Label { Text = "Presentation", AutoSize = true, Margin = new Padding(8, 8, 3, 3) }, _pres,
                new Label { Text = "Find", AutoSize = true, Margin = new Padding(8, 8, 3, 3) }, _search);
            Control saved = StyleUi.Row(new Label { Text = "Saved filters", AutoSize = true, Margin = new Padding(0, 8, 3, 3) }, _saved,
                StyleUi.Secondary("Save filter…", (s, e) => SaveFilter()), StyleUi.Secondary("Delete filter", (s, e) => DeleteFilter()), StyleUi.Secondary("Clear filters", (s, e) => ClearFilters()),
                new Label { Text = "  Select", AutoSize = true, Margin = new Padding(8, 8, 3, 3) },
                StyleUi.Secondary("All", (s, e) => SelectRows(r => true)), StyleUi.Secondary("None", (s, e) => SelectRows(r => false)),
                StyleUi.Secondary("Invert", (s, e) => SelectRows(r => !r.Selected)), StyleUi.Secondary("From drawing…", (s, e) => SelectFromDrawing()));
            Control manage = StyleUi.Row(StyleUi.Secondary("Select objects", (s, e) => SelectObjects()), StyleUi.Secondary("Merge into…", (s, e) => MergeSelected()),
                StyleUi.Secondary("Rename…", (s, e) => RenameSelected()), StyleUi.Secondary("Rename parts…", (s, e) => RenameParts()),
                StyleUi.Secondary("Tick selected for KSIA", (s, e) => TickSelected()), StyleUi.DangerButton("Delete unused", (s, e) => DeleteUnused()));
            Control props = StyleUi.Row(StyleUi.Secondary("Colour…", (s, e) => PickColour()), linetype, lineweight, state);
            Control names = StyleUi.Row(StyleUi.Primary("Apply KSIA names (ticked)", (s, e) => ApplyNames()), _inBlocks,
                ToolUi.Note("Tick a layer and set \"Goes to\": a missing layer is renamed, an existing one merged. Bound xref layers go to XREF_[name]."));

            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = true;
            _grid.ReadOnly = false;
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "tick", HeaderText = "KSIA", FillWeight = 4 });
            foreach ((string n, string h, int w) in new[] { ("name", "Layer", 30), ("role", "Role", 4), ("code", "Uniclass", 16), ("pres", "Pres.", 4), ("model", "Model", 6), ("sheets", "Sheets", 6), ("blocks", "In blocks", 6), ("used", "Used", 6),
                         ("state", "State", 10), ("color", "Colour", 6), ("ltype", "Linetype", 10), ("lw", "Weight", 6), ("target", "Goes to (KSIA)", 24), ("issues", "Issues", 30) })
                _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = n, HeaderText = h, FillWeight = w, ReadOnly = n != "target" });
            _grid.CurrentCellDirtyStateChanged += (s, e) => { if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _grid.CellValueChanged += (s, e) =>
            {
                if (_filling || e.RowIndex < 0 || !(_grid.Rows[e.RowIndex].Tag is LayerFacts f)) return;
                LayerMapRow r = RowFor(f);
                DataGridViewRow row = _grid.Rows[e.RowIndex];
                if (_grid.Columns[e.ColumnIndex].Name == "target")
                {
                    r.Target = (row.Cells["target"].Value as string ?? "").Trim();
                    if (r.Target.Length > 0 && !r.FrozenInViewport) { _filling = true; row.Cells["tick"].Value = true; _filling = false; r.Tick = true; }
                }
                if (_grid.Columns[e.ColumnIndex].Name == "tick") r.Tick = row.Cells["tick"].Value is bool b && b && !r.FrozenInViewport;
            };
            _grid.EditingControlShowing += (s, e) =>
            {
                if (_grid.CurrentCell?.OwningColumn.Name == "target" && e.Control is TextBox box)
                {
                    box.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                    box.AutoCompleteSource = AutoCompleteSource.CustomSource;
                    var src = new AutoCompleteStringCollection();
                    src.AddRange(_template.Concat(_facts.Where(x => x.Standard).Select(x => x.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                    box.AutoCompleteCustomSource = src;
                }
            };
            return Page(_grid, find, saved, manage, props, names);
        }

        private Control BuildZeroPage()
        {
            _gridZero.SelectionMode = DataGridViewSelectionMode.CellSelect;
            _gridZero.ReadOnly = false;
            _gridZero.Columns.Add(new DataGridViewCheckBoxColumn { Name = "tick", HeaderText = "Apply", FillWeight = 6 });
            _gridZero.Columns.Add(new DataGridViewTextBoxColumn { Name = "what", HeaderText = "Objects (layer: kind, where)", ReadOnly = true, FillWeight = 40 });
            _gridZero.Columns.Add(new DataGridViewTextBoxColumn { Name = "objects", HeaderText = "Objects", ReadOnly = true, FillWeight = 8 });
            _gridZero.Columns.Add(new DataGridViewTextBoxColumn { Name = "target", HeaderText = "Goes to (KSIA layer)", FillWeight = 32 });
            _gridZero.Columns.Add(new DataGridViewTextBoxColumn { Name = "why", HeaderText = "Note", ReadOnly = true, FillWeight = 30 });
            _gridZero.CurrentCellDirtyStateChanged += (s, e) => { if (_gridZero.IsCurrentCellDirty) _gridZero.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _gridZero.CellValueChanged += (s, e) =>
            {
                if (_filling || e.RowIndex < 0 || !(_gridZero.Rows[e.RowIndex].Tag is LayerMapRow r)) return;
                if (_gridZero.Columns[e.ColumnIndex].Name == "target")
                {
                    r.Target = (_gridZero.Rows[e.RowIndex].Cells["target"].Value as string ?? "").Trim();
                    if (r.Target.Length > 0 && !r.FrozenInViewport) { _filling = true; _gridZero.Rows[e.RowIndex].Cells["tick"].Value = true; _filling = false; r.Tick = true; }
                }
                if (_gridZero.Columns[e.ColumnIndex].Name == "tick") r.Tick = _gridZero.Rows[e.RowIndex].Cells["tick"].Value is bool b && b && !r.FrozenInViewport;
            };
            return Page(_gridZero, StyleUi.Row(StyleUi.Primary("Apply KSIA names (ticked)", (s, e) => ApplyNames()),
                ToolUi.Note("Layer 0 inside blocks takes the layer of each insert: often on purpose. Shown when \"Include objects inside blocks\" is ticked.")));
        }

        // =====================================================================================
        // Release A (2026-11-26): filters by Role / Uniclass / Presentation, wildcard search, saved filters, select all / none /
        // invert / from the drawing, rename parts of many names at once, Uniclass titles and unknown codes
        // =====================================================================================

        private const string AllRoles = "All", AllGroups = "All Uniclass groups", AllPres = "All";

        private static string GroupKey(string label) => label == null || label == AllGroups ? "" : label.Split(' ')[0];

        private void FillFilterLists()
        {
            List<LayerNameParts> parts = _facts.Where(f => !f.IsXref).Select(f => LayerNames.Parse(f.Name)).Where(p => p.IsKsia).ToList();
            void Refill(ComboBox box, string all, IEnumerable<string> values)
            {
                string keep = box.SelectedItem as string;
                box.Items.Clear();
                box.Items.Add(all);
                foreach (string v in values.Distinct().OrderBy(v => v, StringComparer.Ordinal)) box.Items.Add(v);
                box.SelectedItem = keep != null && box.Items.Contains(keep) ? keep : all;
            }
            Refill(_role, AllRoles, parts.Select(p => p.Role));
            Refill(_group, AllGroups, parts.Select(p => p.Group).Distinct().Select(g => _uniclass != null && _uniclass.TryGetValue(g, out string t) ? $"{g}  {t}" : g));
            Refill(_pres, AllPres, parts.Select(p => p.Presentation));
        }

        private void LoadUniclass()
        {
            if (_doc == null) return;
            try
            {
                // Kept per folder: another drawing, or a changed folder, reads its own tables (review finding).
                string folder = PropertySets.PropertySetsOp.Load(_doc.Database).UniclassFolder;
                if (string.IsNullOrEmpty(folder) || !System.IO.Directory.Exists(folder)) { _uniclass = null; _uniclassFolder = null; return; }
                if (_uniclass != null && string.Equals(folder, _uniclassFolder, StringComparison.OrdinalIgnoreCase)) return;
                _uniclassFolder = folder;
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string f in System.IO.Directory.GetFiles(folder, "Uniclass2015_*.xlsx"))
                    foreach (var kv in PropertySets.PsetLogic.ParseUniclass(PropertySets.XlsxReader.Read(f).First().rows)) d[kv.Key] = kv.Value;
                _uniclass = d;
            }
            catch (Exception ex) { C3DProLogger.Error("Layer Manager: Uniclass tables", ex); }
        }

        // Saved filters live in the drawing (an Xrecord), so they travel with it.
        private const string FiltersKey = "C3DPRO_LAYERFILTERS";

        private void ReadFilters()
        {
            string json = null;
            using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(_doc.Database.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (nod.Contains(FiltersKey) && tr.GetObject(nod.GetAt(FiltersKey), OpenMode.ForRead) is Xrecord x && x.Data != null)
                    json = string.Concat(x.Data.AsArray().Where(v => v.TypeCode == (short)DxfCode.Text).Select(v => v.Value as string));
                tr.Commit();
            }
            _filters = LayerNames.ReadFilters(json);
            _filling = true;
            _saved.Items.Clear();
            _saved.Items.Add("(none)");
            foreach (LayerFilter f in _filters) _saved.Items.Add(f);
            _saved.SelectedIndex = 0;
            _filling = false;
        }

        private void WriteFilters()
        {
            string json = LayerNames.WriteFilters(_filters);
            var values = new List<TypedValue>();
            for (int i = 0; i < json.Length; i += 1000) values.Add(new TypedValue((short)DxfCode.Text, json.Substring(i, Math.Min(1000, json.Length - i))));
            using (_doc.LockDocument())
            using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(_doc.Database.NamedObjectsDictionaryId, OpenMode.ForRead);
                var data = new ResultBuffer(values.ToArray());
                if (nod.Contains(FiltersKey)) ((Xrecord)tr.GetObject(nod.GetAt(FiltersKey), OpenMode.ForWrite)).Data = data;
                else { nod.UpgradeOpen(); var x = new Xrecord { Data = data }; nod.SetAt(FiltersKey, x); tr.AddNewlyCreatedDBObject(x, true); }
                tr.Commit();
            }
        }

        private void SaveFilter()
        {
            if (!Ready()) return;
            string name = FormPartsLists.AskText(this, "Save filter", "Name", (_group.SelectedIndex > 0 ? GroupKey(_group.SelectedItem as string) : _search.Text).Trim());
            if (string.IsNullOrWhiteSpace(name)) return;
            _filters.RemoveAll(f => f.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            _filters.Add(new LayerFilter
            {
                Name = name.Trim(), Show = _filter.SelectedIndex, Find = _search.Text,
                Role = _role.SelectedIndex > 0 ? (string)_role.SelectedItem : "", Group = GroupKey(_group.SelectedItem as string), Presentation = _pres.SelectedIndex > 0 ? (string)_pres.SelectedItem : "",
            });
            WriteFilters();
            ReadFilters();
            _status.Text = $"Filter \"{name.Trim()}\" saved in the drawing.";
        }

        private void DeleteFilter()
        {
            if (!(_saved.SelectedItem is LayerFilter f) || !Ready()) return;
            _filters.Remove(f);
            WriteFilters();
            ReadFilters();
        }

        private void UseFilter(LayerFilter f)
        {
            _filling = true;
            _filter.SelectedIndex = Math.Max(0, Math.Min(f.Show, _filter.Items.Count - 1));
            _search.Text = f.Find ?? "";
            _role.SelectedItem = string.IsNullOrEmpty(f.Role) || !_role.Items.Contains(f.Role) ? AllRoles : f.Role;
            _group.SelectedItem = _group.Items.Cast<string>().FirstOrDefault(i => GroupKey(i) == f.Group && f.Group.Length > 0) ?? AllGroups;
            _pres.SelectedItem = string.IsNullOrEmpty(f.Presentation) || !_pres.Items.Contains(f.Presentation) ? AllPres : f.Presentation;
            _filling = false;
            Fill();
        }

        private void ClearFilters()
        {
            _filling = true;
            _filter.SelectedIndex = 0; _search.Text = ""; _role.SelectedIndex = 0; _group.SelectedIndex = 0; _pres.SelectedIndex = 0;
            if (_saved.Items.Count > 0) _saved.SelectedIndex = 0;
            _filling = false;
            Fill();
        }

        private void SelectRows(Func<DataGridViewRow, bool> select)
        {
            var want = _grid.Rows.Cast<DataGridViewRow>().Select(r => (r, s: select(r))).ToList();
            foreach ((DataGridViewRow r, bool s) in want) r.Selected = s;
            _status.Text = $"{_grid.SelectedRows.Count} of {_grid.Rows.Count} shown layers selected.";
        }

        /// <summary>Pick objects in the drawing: their layers are selected in the list.</summary>
        private void SelectFromDrawing()
        {
            if (!Ready()) return;
            var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (EditorUserInteraction ui = _doc.Editor.StartUserInteraction(this))
            {
                PromptSelectionResult sel = _doc.Editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nPick objects: their layers are selected in Layer Manager: " });
                ui.End();
                if (sel.Status != PromptStatus.OK) return;
                using (_doc.LockDocument())
                using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach (ObjectId id in sel.Value.GetObjectIds()) if (tr.GetObject(id, OpenMode.ForRead) is Entity e) layers.Add(e.Layer);
                    tr.Commit();
                }
            }
            SelectRows(r => r.Tag is LayerFacts f && layers.Contains(f.Name));
            int hidden = layers.Count(l => _grid.Rows.Cast<DataGridViewRow>().All(r => !(r.Tag is LayerFacts f) || !f.Name.Equals(l, StringComparison.OrdinalIgnoreCase)));
            _status.Text = $"{layers.Count} layer(s) on the picked objects; {layers.Count - hidden} selected" + (hidden > 0 ? $", {hidden} hidden by the filters (Clear filters to see them)." : ".");
        }

        private void TickSelected()
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count == 0) return;
            int ticked = 0;
            foreach (LayerFacts f in chosen)
            {
                LayerMapRow r = RowFor(f);
                if (r.FrozenInViewport || string.IsNullOrWhiteSpace(r.Target)) continue;
                r.Tick = true; ticked++;
            }
            Fill();
            _status.Text = $"{ticked} layer(s) ticked for KSIA names" + (ticked < chosen.Count ? $"; {chosen.Count - ticked} have no \"Goes to\" layer yet or are frozen in a viewport." : ".");
        }

        /// <summary>Change one part of many KSIA names at once (Role, Uniclass code, Presentation, or text in the Description), with a preview.</summary>
        private void RenameParts()
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count == 0) return;
            var role = new TextBox { Width = 60 }; var code = new TextBox { Width = 160 }; var pres = new TextBox { Width = 60 };
            var find = new TextBox { Width = 200 }; var repl = new TextBox { Width = 200 };
            var preview = new ListBox { Width = 760, Height = 260, HorizontalScrollbar = true };
            List<(string from, string to, string refused)> plan = null;
            void Update()
            {
                plan = LayerNames.PlanRenames(chosen.Select(f => f.Name), _facts.Select(f => f.Name), n => LayerNames.RenamePart(n, role.Text, code.Text, pres.Text, find.Text, repl.Text));
                preview.BeginUpdate();
                preview.Items.Clear();
                foreach (var x in plan) preview.Items.Add(x.refused == null ? $"{x.from}  →  {x.to}" : $"✗ {x.from}  →  {x.to}   ({x.refused})");
                int notKsia = chosen.Count(f => !LayerNames.Parse(f.Name).IsKsia);
                if (notKsia > 0) preview.Items.Add($"({notKsia} selected layer(s) are not KSIA-named and are left: name them on the Layers page first)");
                preview.EndUpdate();
            }
            foreach (TextBox t in new[] { role, code, pres, find, repl }) t.TextChanged += (s, e) => Update();
            using (Form f = FormPartsLists.SmallDialog($"Rename parts of {chosen.Count} layer name(s)", out TableLayoutPanel body, out Button ok))
            {
                ToolUi.Field(body, "Role", role);
                ToolUi.Field(body, "Uniclass code", code);
                ToolUi.Field(body, "Presentation", pres);
                ToolUi.Field(body, "In the description, find", find);
                ToolUi.Field(body, "replace with", repl);
                ToolUi.Wide(body, ToolUi.Note("Empty boxes leave that part as it is. Role-Uniclass code-Presentation-Description (CAD standard 5.6)."));
                ToolUi.Wide(body, preview);
                Update();
                if (f.ShowDialog(this) != DialogResult.OK) return;
            }
            List<(string from, string to)> go = plan.Where(x => x.refused == null).Select(x => (x.from, x.to)).ToList();
            if (go.Count == 0) { MessageBox.Show(this, "Nothing to rename.", Text); return; }
            int refused = plan.Count - go.Count;
            Run("Rename parts", () => LayerManager.RenameMany(_doc, go) + (refused > 0 ? $"\n{refused} refused (a name taken or shared: use Merge)." : ""));
        }

        // =====================================================================================
        // Blocks and styles: KSIA_ names, copies merged or numbered (2026-11-26, your request: show the copies, where they are
        // used, compare them, decide each one, with as little hand work as possible: every row comes with a decision)
        // =====================================================================================

        private List<NameDecision> _plan = new List<NameDecision>();
        private readonly HashSet<NameDecision> _nameTicks = new HashSet<NameDecision>();
        private readonly DataGridView _gridNames = ToolUi.Grid();
        private readonly ComboBox _nameKind = ToolUi.Combo(170);
        private readonly CheckBox _onlyCopies = ToolUi.Check("Only names with copies");
        private readonly TextBox _nameFind = new TextBox { Width = 200 };
        private const string ActRename = "Rename", ActMerge = "Merge into the kept one", ActKeep = "Keep as it is";

        private Control BuildNamesPage()
        {
            _nameKind.Items.Add("All kinds");
            foreach (string k in NameMerge.Kinds) _nameKind.Items.Add(k);
            _nameKind.SelectedIndex = 0;
            _nameKind.SelectedIndexChanged += (s, e) => FillNames();
            _onlyCopies.CheckedChanged += (s, e) => FillNames();
            _nameFind.TextChanged += (s, e) => FillNames();

            _gridNames.ReadOnly = false;
            _gridNames.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _gridNames.MultiSelect = true;
            _gridNames.Columns.Add(new DataGridViewCheckBoxColumn { Name = "tick", HeaderText = "Apply", FillWeight = 5 });
            _gridNames.Columns.Add(new DataGridViewTextBoxColumn { Name = "kind", HeaderText = "Kind", ReadOnly = true, FillWeight = 9 });
            _gridNames.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = "Name now", ReadOnly = true, FillWeight = 34 });
            _gridNames.Columns.Add(new DataGridViewTextBoxColumn { Name = "where", HeaderText = "Used", ReadOnly = true, FillWeight = 16 });
            var act = new DataGridViewComboBoxColumn { Name = "action", HeaderText = "Action", FillWeight = 15, FlatStyle = FlatStyle.Flat };
            act.Items.AddRange(ActRename, ActMerge, ActKeep);
            _gridNames.Columns.Add(act);
            _gridNames.Columns.Add(new DataGridViewTextBoxColumn { Name = "to", HeaderText = "New name / kept one", FillWeight = 22 });
            _gridNames.Columns.Add(new DataGridViewTextBoxColumn { Name = "note", HeaderText = "Compared with the kept one", ReadOnly = true, FillWeight = 24 });
            _gridNames.CurrentCellDirtyStateChanged += (s, e) => { if (_gridNames.IsCurrentCellDirty && !(_gridNames.CurrentCell is DataGridViewTextBoxCell)) _gridNames.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            // After the grid has finished the edit: an Action change rebuilds the list (Sheet Manager crash, 2026-11-26).
            _gridNames.CellValueChanged += (s, e) =>
            {
                if (_filling || e.RowIndex < 0) return;
                int r = e.RowIndex; string col = _gridNames.Columns[e.ColumnIndex].Name;
                BeginInvoke((Action)(() => { if (r < _gridNames.Rows.Count) TakeNameCell(r, col); }));
            };
            _gridNames.DataError += (s, e) => e.ThrowException = false;

            Control find = StyleUi.Row(new Label { Text = "Show", AutoSize = true, Margin = new Padding(0, 8, 3, 3) }, _nameKind, _onlyCopies,
                new Label { Text = "Find", AutoSize = true, Margin = new Padding(10, 8, 3, 3) }, _nameFind);
            Control pick = StyleUi.Row(StyleUi.Secondary("Select all", (s, e) => TickNames(_ => true)), StyleUi.Secondary("Select none", (s, e) => TickNames(_ => false)),
                StyleUi.Secondary("Invert", (s, e) => TickNames(d => !_nameTicks.Contains(d))), StyleUi.Secondary("Tick merges only", (s, e) => TickNames(d => d.Action == NameAction.Merge)),
                StyleUi.Primary("Apply ticked", (s, e) => ApplyNames2()), StyleUi.Secondary("Select inserts in drawing", (s, e) => SelectBlockInserts()));
            Control note = ToolUi.Note("Every row comes with a decision: KSIA_ name; copies that would share a name: identical ones merge into the kept one (every insert and style " +
                                       "repointed), different ones get _2, _3; blocks named after a drawing get KSIA_XREF_<number>. Change any Action or name, then Apply ticked (one UNDO).");
            return Page(_gridNames, find, pick, note);
        }

        private void ReadNames()
        {
            using (_doc.LockDocument())
            using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                _plan = NameMergeRules.Plan(NameMerge.Read(tr, _doc.Database));
                tr.Commit();
            }
            _nameTicks.Clear();
            foreach (NameDecision d in _plan) _nameTicks.Add(d);   // all ticked: one click applies the proposal
            FillNames();
        }

        private IEnumerable<NameDecision> ShownNames()
        {
            string kind = _nameKind.SelectedIndex > 0 ? _nameKind.SelectedItem as string : null;
            string q = _nameFind.Text.Trim();
            var groupsWithCopies = new HashSet<string>(_plan.GroupBy(d => d.Group).Where(g => g.Count() > 1 || g.Any(d => d.Keeper != d.Item)).Select(g => g.Key));
            return _plan.Where(d => (kind == null || d.Item.Kind == kind)
                                 && (!_onlyCopies.Checked || groupsWithCopies.Contains(d.Group))
                                 && (q.Length == 0 || d.Item.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (d.To ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                        .OrderBy(d => d.Group).ThenBy(d => d.Item == d.Keeper ? 0 : 1).ThenBy(d => d.Item.Name);
        }

        private static string ActionText(NameDecision d) => d.Action == NameAction.Merge ? ActMerge : d.Action == NameAction.Keep ? ActKeep : ActRename;

        private static string Compared(NameDecision d)
        {
            if (d.Keeper == null || d.Item == d.Keeper) return d.Why;
            bool same = !string.IsNullOrEmpty(d.Item.Fingerprint) && d.Item.Fingerprint == d.Keeper.Fingerprint;
            string kept = $"kept: {d.Keeper.Name} ({d.Keeper.Where})";
            if (d.Action == NameAction.Merge) return same ? "identical; " + kept : "CONTENTS DIFFER: after the merge they show as the kept one; " + kept;
            return (same ? "identical (could merge); " : "different; ") + kept;
        }

        private void FillNames()
        {
            _filling = true;
            _gridNames.Rows.Clear();
            foreach (NameDecision d in ShownNames())
            {
                int i = _gridNames.Rows.Add(_nameTicks.Contains(d), d.Item.Kind, d.Item.Name, d.Item.Where, ActionText(d), d.Action == NameAction.Merge ? d.Into?.Name : d.To, Compared(d));
                DataGridViewRow row = _gridNames.Rows[i];
                row.Tag = d;
                row.Cells["to"].ReadOnly = d.Action != NameAction.Rename;
                if (d.Action == NameAction.Merge) row.Cells["action"].Style.ForeColor = Color.DarkGreen;
                if (Compared(d).StartsWith("CONTENTS DIFFER", StringComparison.Ordinal)) row.Cells["note"].Style.ForeColor = Color.Firebrick;
            }
            _filling = false;
            _status.Text = $"Blocks and styles: {_plan.Count(d => d.Action == NameAction.Rename)} to rename, {_plan.Count(d => d.Action == NameAction.Merge)} to merge; " +
                           $"{_gridNames.Rows.Count} shown, {_nameTicks.Count} ticked.";
        }

        private void TakeNameCell(int rowIndex, string column)
        {
            DataGridViewRow row = _gridNames.Rows[rowIndex];
            if (!(row.Tag is NameDecision d)) return;
            if (column == "tick") { if (row.Cells["tick"].Value is bool b && b) _nameTicks.Add(d); else _nameTicks.Remove(d); return; }
            if (column == "to" && d.Action == NameAction.Rename)
            {
                string to = (row.Cells["to"].Value as string ?? "").Trim();
                if (to.Length > 0) d.To = to; else { _filling = true; row.Cells["to"].Value = d.To; _filling = false; }
                return;
            }
            if (column != "action") return;
            string a = row.Cells["action"].Value as string;
            if (a == ActMerge)
            {
                if (d.Keeper == null || d.Keeper == d.Item)
                {
                    MessageBox.Show(this, "This is the one kept for its name: there is nothing to merge it into. Merge the others into it.", Text);
                }
                else { d.Action = NameAction.Merge; d.Into = d.Keeper; d.To = d.Target; _nameTicks.Add(d); }
            }
            else if (a == ActRename)
            {
                if (d.Action != NameAction.Rename)
                {
                    d.Action = NameAction.Rename; d.Into = null;
                    var used = new HashSet<string>(_plan.Where(x => x != d && x.Item.Kind == d.Item.Kind && x.Action == NameAction.Rename).Select(x => x.To), StringComparer.OrdinalIgnoreCase);
                    int n = 2; string to;
                    do { to = $"{d.Target}_{n++}"; } while (used.Contains(to));
                    d.To = d.Item == d.Keeper ? d.Target : to;
                }
                _nameTicks.Add(d);
            }
            else if (a == ActKeep) { d.Action = NameAction.Keep; _nameTicks.Remove(d); }
            FillNames();
        }

        private void TickNames(Func<NameDecision, bool> tick)
        {
            foreach (DataGridViewRow row in _gridNames.Rows)
                if (row.Tag is NameDecision d && d.Action != NameAction.Keep)
                {
                    if (tick(d)) _nameTicks.Add(d); else _nameTicks.Remove(d);
                }
            FillNames();
        }

        private void ApplyNames2()
        {
            List<NameDecision> chosen = _plan.Where(d => _nameTicks.Contains(d) && d.Action != NameAction.Keep).ToList();
            if (chosen.Count == 0) { MessageBox.Show(this, "Tick the rows to apply first.", Text); return; }
            int merges = chosen.Count(d => d.Action == NameAction.Merge);
            int differ = chosen.Count(d => d.Action == NameAction.Merge && d.Item.Fingerprint != d.Keeper?.Fingerprint);
            if (MessageBox.Show(this, $"Rename {chosen.Count - merges} and merge {merges} item(s)?" +
                                      (differ > 0 ? $"\n\n{differ} merge(s) join items whose contents differ: those inserts will show as the kept one." : "") +
                                      "\n\nA merged copy still used by something this tool does not reach (a Civil 3D style) is kept under its own name. UNDO brings everything back.",
                    Text, MessageBoxButtons.OKCancel, differ > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.OK) return;
            Run("Blocks and styles", () =>
            {
                using (_doc.LockDocument())
                using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                {
                    string log = NameMerge.Apply(tr, _doc.Database, chosen);
                    tr.Commit();
                    return log;
                }
            }, merges > 0);
        }

        private void SelectBlockInserts()
        {
            if (!Ready()) return;
            var names = new HashSet<string>(_gridNames.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as NameDecision).Where(d => d != null && d.Item.Kind == "block").Select(d => d.Item.Name), StringComparer.OrdinalIgnoreCase);
            if (names.Count == 0) { MessageBox.Show(this, "Select block rows in the list first.", Text); return; }
            var ids = new List<ObjectId>();
            using (_doc.LockDocument())
            using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(_doc.Database.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                    if (tr.GetObject(id, OpenMode.ForRead) is BlockReference br && !(br is Table) && names.Contains(((BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead)).Name)) ids.Add(id);
                tr.Commit();
            }
            using (_doc.LockDocument()) _doc.Editor.SetImpliedSelection(ids.ToArray());
            _status.Text = $"{ids.Count} insert(s) selected in the current space.";
        }

        private static TableLayoutPanel Page(DataGridView grid, params Control[] top)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10, 6, 10, 6), BackColor = StyleUi.Surface };
            foreach (Control c in top) { page.RowStyles.Add(new RowStyle(SizeType.AutoSize)); page.Controls.Add(c, 0, page.RowCount++); }
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(grid, 0, page.RowCount++);
            return page;
        }

        private static Button Menu(string text, params (string label, Action act)[] items)
        {
            Button b = StyleUi.Secondary(text);
            var menu = new ContextMenuStrip();
            foreach ((string label, Action act) in items) menu.Items.Add(label, null, (s, e) => act());
            b.Click += (s, e) => menu.Show(b, new Point(0, b.Height));
            return b;
        }

        // =====================================================================================
        // Reading and filling
        // =====================================================================================

        private bool Ready()
        {
            Document active = AcCoreApp.DocumentManager.MdiActiveDocument;
            if (active != _doc)
            {
                if (!BindActive()) return false;
                ReadPage();
                MessageBox.Show(this, "The list now shows " + System.IO.Path.GetFileName(_doc.Name) + ". Select the layers again.", Text);
                return false;
            }
            return BindActive();
        }

        private bool BindActive()
        {
            Document active = AcCoreApp.DocumentManager.MdiActiveDocument;
            // Compare references only: even accessing Name/Database on the old Document can touch disposed native state.
            bool closed = _doc != null && !AcCoreApp.DocumentManager.Cast<Document>().Any(d => ReferenceEquals(d, _doc));
            if (active == null)
            {
                MessageBox.Show(this, closed ? "This window's drawing was closed. The Layer Manager will close." : "Open a drawing first.", Text);
                if (closed) Close();
                return false;
            }
            if (active != _doc || closed)
            {
                _doc = active;
                MarkStale();
                if (closed) MessageBox.Show(this, "This window's drawing was closed. The list will now show " + System.IO.Path.GetFileName(active.Name) + ".", Text);
            }
            return true;
        }

        private void MarkStale()
        {
            for (int i = 0; i < _stale.Length; i++) _stale[i] = true;
            _facts.Clear(); _alike.Clear(); _names.Clear(); _zero.Clear(); _plan.Clear(); _nameTicks.Clear();
            _filling = true;
            try { _grid.Rows.Clear(); _gridZero.Rows.Clear(); _gridNames.Rows.Clear(); }
            finally { _filling = false; }
        }

        private void Read()
        {
            if (!BindActive()) return;
            MarkStale();
            ReadPage();
        }

        private void ReadPage()
        {
            if (!BindActive()) return;
            int page = _tabs.SelectedIndex;
            if (page < 0 || !_stale[page]) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (page == 2) ReadNames();
                else
                {
                    List<string> template = LayerAudit.TemplateLayers(LayerAudit.TemplatePath());
                    List<LayerMapRow> rows;
                    using (_doc.LockDocument())
                    using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
                    {
                        CivilStyleLayers civil = page == 0 ? CivilStyleLayers.Read(tr, _doc.Database) : null;
                        if (page == 0) _facts = LayerManager.Read(tr, _doc.Database, civil);
                        rows = LayerMap.Scan(tr, _doc.Database, template, LayerMap.Remembered(), _inBlocks.Checked, civil,
                            page == 0 ? LayerMapScope.WholeLayers : LayerMapScope.ZeroGroups);
                        tr.Commit();
                    }
                    if (page == 0)
                    {
                        LoadUniclass();
                        ReadFilters();
                        _alike = LayerManagerRules.LookAlikes(_facts.Where(f => !f.IsXref).Select(f => f.Name));
                        _names = rows.Where(r => r.Kind == null).GroupBy(r => r.Layer, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                        _template = template.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                        Fill();
                    }
                    else
                    {
                        _zero = rows.Where(r => r.Kind != null).ToList();
                        FillZero();
                    }
                }
                _stale[page] = false;
            }
            catch (Exception ex)
            {
                MarkStale();
                C3DProLogger.Error("Layer Manager: reading failed", ex);
                _status.Text = "Reading failed: " + ex.Message;
            }
            finally { Cursor = Cursors.Default; }
        }

        private LayerMapRow RowFor(LayerFacts f)
        {
            if (!_names.TryGetValue(f.Name, out LayerMapRow r)) _names[f.Name] = r = new LayerMapRow { Layer = f.Name, Objects = f.Objects, FrozenInViewport = f.FrozenInViewports > 0, CivilUse = f.CivilUse, Why = f.CivilUse ?? "" };
            return r;
        }

        private bool Shown(LayerFacts f, List<string> issues)
        {
            if (!LayerNames.Matches(f.Name, _search.Text)) return false;
            LayerNameParts p = LayerNames.Parse(f.Name);
            if (_role.SelectedIndex > 0 && p.Role != (string)_role.SelectedItem) return false;
            if (_group.SelectedIndex > 0 && p.Group != GroupKey(_group.SelectedItem as string)) return false;
            if (_pres.SelectedIndex > 0 && p.Presentation != (string)_pres.SelectedItem) return false;
            switch (_filter.SelectedIndex)
            {
                case 1: return !f.IsXref && !f.Unused;
                case 2: return !f.IsXref && f.Unused && !f.IsProtected;
                case 3: return issues.Count > 0;
                case 4: return !f.IsXref && !f.Standard && !f.IsProtected;
                case 5: return _alike.ContainsKey(f.Name);
                case 6: return !f.IsXref && !StandardRules.LineWeightAllowed(f.LineWeight);
                case 7: return f.FrozenInViewports > 0;
                case 8: return f.IsXref;
                default: return !f.IsXref;
            }
        }

        private void Fill()
        {
            var keep = new HashSet<string>(Selected().Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            _filling = true;
            FillFilterLists();
            _grid.Rows.Clear();
            foreach (LayerFacts f in _facts)
            {
                List<string> issues = LayerManagerRules.Issues(f, _alike);
                LayerNameParts parts = LayerNames.Parse(f.Name);
                string codeIssue = f.IsXref ? null : LayerNames.CodeIssue(parts, _uniclass?.Keys);
                if (codeIssue != null) issues.Add(codeIssue);
                if (!Shown(f, issues)) continue;
                _names.TryGetValue(f.Name, out LayerMapRow r);
                string state = string.Join(" ", new[] { f.IsCurrent ? "current" : null, f.IsOff ? "off" : "on", f.IsFrozen ? "frozen" : null, f.IsLocked ? "locked" : null,
                                                        f.Plot ? null : "no plot", f.FrozenInViewports > 0 ? $"vp-frozen ×{f.FrozenInViewports}" : null }.Where(x => x != null));
                string code = parts.IsKsia ? parts.Code + (_uniclass != null && _uniclass.TryGetValue(parts.Code, out string title) ? "  " + title : "") : "";
                int i = _grid.Rows.Add(r?.Tick ?? false, f.Name, parts.Role, code, parts.Presentation, f.Model, f.Sheets, f.InBlocks, f.IsXref ? "xref" : f.CivilUse ?? (f.Unused ? "unused" : "yes"), state, f.Color, f.Linetype,
                    f.LineWeight < 0 ? "default" : (f.LineWeight / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), r?.Target ?? "", string.Join("; ", issues));
                DataGridViewRow row = _grid.Rows[i];
                row.Tag = f;
                row.Cells["used"].ToolTipText = f.CivilUse ?? "";
                if (f.IsXref || f.IsProtected || (r?.FrozenInViewport ?? f.FrozenInViewports > 0)) { row.Cells["tick"].ReadOnly = true; row.Cells["target"].ReadOnly = true; }
                if (f.IsXref || f.Unused) row.DefaultCellStyle.ForeColor = StyleUi.Muted;
                if (issues.Count > 0) row.Cells["issues"].Style.ForeColor = Color.Firebrick;
                if (r != null && r.Why.Length > 0) row.Cells["target"].ToolTipText = r.Why;
                row.Selected = keep.Contains(f.Name);
            }
            _filling = false;
            List<LayerFacts> own = _facts.Where(f => !f.IsXref).ToList();
            _status.Text = $"{own.Count} layers ({_facts.Count - own.Count} from attached xrefs): {own.Count(f => f.Unused && !f.IsProtected)} unused, " +
                           $"{own.Count(f => !f.Standard && !f.IsProtected)} not KSIA, {_alike.Count} with a look-alike, {own.Count(f => !StandardRules.LineWeightAllowed(f.LineWeight))} line weights not allowed. " +
                           $"{_grid.Rows.Count} shown; {_names.Values.Count(r => r.Tick)} ticked for KSIA names.";
        }

        private void FillZero()
        {
            _filling = true;
            _gridZero.Rows.Clear();
            foreach (LayerMapRow r in _zero)
            {
                int i = _gridZero.Rows.Add(r.Tick, r.What, r.Objects, r.Target, r.Why);
                _gridZero.Rows[i].Tag = r;
                if (r.FrozenInViewport) { _gridZero.Rows[i].ReadOnly = true; _gridZero.Rows[i].DefaultCellStyle.ForeColor = StyleUi.Muted; }
            }
            _filling = false;
        }

        private List<LayerFacts> Selected() => _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as LayerFacts).Where(f => f != null).ToList();

        private List<LayerFacts> Chosen()
        {
            List<LayerFacts> list = Selected().Where(f => !f.IsXref).ToList();
            if (list.Count == 0) MessageBox.Show(this, "Select one or more layers in the list first (Ctrl or Shift for several).", Text);
            return list;
        }

        // =====================================================================================
        // Actions: each one UNDO, then read again
        // =====================================================================================

        private void Run(string what, Func<string> work, bool redraw = false)
        {
            if (!Ready()) return;
            string report;
            Cursor = Cursors.WaitCursor;
            bool changed = false;
            try { report = work(); changed = true; }
            catch (Exception ex) { C3DProLogger.Error("Layer Manager: " + what, ex); report = $"{what} stopped and nothing was changed: {ex.Message}"; }
            finally { Cursor = Cursors.Default; }
            if (changed && redraw)
            {
                try { using (_doc.LockDocument()) _doc.Editor.Regen(); }
                catch (Exception ex) { C3DProLogger.Warn("Layer Manager: redraw failed after the change committed", ex); report += "\nThe change committed; redraw failed: " + ex.Message; }
            }
            Read();
            string summary = RunReport.Write(report ?? "", "C3DPROLAYERMGR", what);
            _status.Text = summary.Split('\n')[0];
            if ((report ?? "").Count(c => c == '\n') > 1) MessageBox.Show(this, summary, Text);
        }

        private void Set(string what, Action<LayerTableRecord, Database> set, bool redraw = true)
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count > 0) Run(what, () => LayerManager.SetProperty(_doc, chosen.Select(f => f.Name).ToList(), what, set), redraw);
        }

        private void FixWeights()
        {
            List<LayerFacts> chosen = Selected().Where(f => !f.IsXref).ToList();
            if (chosen.Count == 0) chosen = _facts.Where(f => !f.IsXref && !StandardRules.LineWeightAllowed(f.LineWeight)).ToList();
            if (chosen.Count == 0) { _status.Text = "Every line weight is an allowed width."; return; }
            Run("Line weights", () => LayerManager.FixWeights(_doc, chosen.Select(f => f.Name).ToList()), true);
        }

        private void PickColour()
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count == 0) return;
            var dlg = new Autodesk.AutoCAD.Windows.ColorDialog { IncludeByBlockByLayer = false };
            if (dlg.ShowDialog() != DialogResult.OK) return;
            Autodesk.AutoCAD.Colors.Color c = dlg.Color;
            Run("Colour", () => LayerManager.SetProperty(_doc, chosen.Select(f => f.Name).ToList(), "Colour", (l, d) => l.Color = c), true);
        }

        private void LinetypeMenu(Button at)
        {
            if (!Ready()) return;
            var menu = new ContextMenuStrip();
            using (_doc.LockDocument())
            using (Transaction tr = _doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var lt = (LinetypeTable)tr.GetObject(_doc.Database.LinetypeTableId, OpenMode.ForRead);
                foreach (ObjectId id in lt)
                    if (tr.GetObject(id, OpenMode.ForRead) is LinetypeTableRecord r && !r.IsDependent && !r.Name.StartsWith("By", StringComparison.OrdinalIgnoreCase))
                    {
                        ObjectId pick = id; string name = r.Name;
                        menu.Items.Add(name, null, (s, e) => Set("Linetype " + name, (l, d) => l.LinetypeObjectId = pick));
                    }
                tr.Commit();
            }
            menu.Show(at, new Point(0, at.Height));
        }

        private void SelectObjects()
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count == 0 || !Ready()) return;
            ObjectId[] ids = LayerManager.ObjectsInCurrentSpace(_doc, chosen.Select(f => f.Name).ToList());
            using (_doc.LockDocument()) _doc.Editor.SetImpliedSelection(ids);
            _status.Text = $"{ids.Length} object(s) selected in the current space on {chosen.Count} layer(s).";
        }

        private void DeleteUnused()
        {
            List<LayerFacts> pick = Selected().Where(f => !f.IsXref).ToList();
            if (pick.Count == 0) pick = _facts.Where(f => f.Unused).ToList();
            List<LayerFacts> can = pick.Where(f => LayerManagerRules.CannotDelete(f) == null).ToList();
            List<string> cannot = pick.Except(can).Select(f => $"{f.Name}: {LayerManagerRules.CannotDelete(f)}").ToList();
            if (can.Count == 0) { MessageBox.Show(this, "None of these layers can be deleted.\n\n" + string.Join("\n", cannot.Take(12)), Text); return; }
            if (MessageBox.Show(this, $"Delete {can.Count} unused layer(s)?\n\n" + string.Join("\n", can.Take(15).Select(f => "• " + f.Name)) + (can.Count > 15 ? "\n…" : "") +
                                      (cannot.Count > 0 ? $"\n\n{cannot.Count} kept: " + string.Join("; ", cannot.Take(4)) : "") + "\n\nUNDO brings them back.",
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            Run("Delete", () => LayerManager.Delete(_doc, can.Select(f => f.Name).ToList()));
        }

        private void MergeSelected()
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count == 0) return;
            // The proposal: a KSIA layer among them, else the first one's KSIA target, else the first.
            string start = chosen.FirstOrDefault(f => f.Standard)?.Name ?? chosen.Select(f => RowFor(f).Target).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? chosen[0].Name;
            string target;
            using (Form f = FormPartsLists.SmallDialog($"Merge {chosen.Count} layer(s)", out TableLayoutPanel body, out Button ok))
            {
                var box = new ComboBox { Width = 420, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
                foreach (string n in chosen.Select(x => x.Name).Concat(_facts.Where(x => x.Standard && !x.IsXref).Select(x => x.Name)).Concat(_template).Distinct(StringComparer.OrdinalIgnoreCase)) box.Items.Add(n);
                box.Text = start;
                ToolUi.Field(body, "Into layer", box);
                ToolUi.Wide(body, ToolUi.Note("Every object moves (model, sheets, inside blocks, attributes) and the emptied layers are deleted. A layer of this drawing, " +
                                              "else the KSIA template's, else the first selected is renamed to it. Layers frozen in a viewport are refused."));
                if (f.ShowDialog(this) != DialogResult.OK) return;
                target = box.Text.Trim();
            }
            List<LayerFacts> sources = chosen.Where(x => !x.Name.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
            string why = LayerManagerRules.CannotMerge(sources, target);
            if (why != null) { MessageBox.Show(this, "Not merged: " + why + ".", Text); return; }
            Run("Merge", () => LayerManager.Merge(_doc, _facts, sources.Select(x => x.Name).ToList(), target), true);
        }

        private void RenameSelected()
        {
            List<LayerFacts> chosen = Chosen();
            if (chosen.Count != 1) { if (chosen.Count > 1) MessageBox.Show(this, "Select the one layer to rename (several into one: Merge).", Text); return; }
            string to = FormPartsLists.AskText(this, "Rename layer", "New name", RowFor(chosen[0]).Target.Length > 0 ? RowFor(chosen[0]).Target : chosen[0].Name);
            if (string.IsNullOrWhiteSpace(to) || to.Trim() == chosen[0].Name) return;
            Run("Rename", () => LayerManager.Rename(_doc, chosen[0].Name, to));
        }

        private void ApplyNames()
        {
            _grid.EndEdit(); _gridZero.EndEdit();
            List<LayerMapRow> chosen = _names.Values.Concat(_zero).Where(r => r.Tick && !r.FrozenInViewport && !string.IsNullOrWhiteSpace(r.Target)).ToList();
            if (chosen.Count == 0) { MessageBox.Show(this, "Tick the layers to apply and choose the layer each goes to.", Text); return; }
            if (MessageBox.Show(this, $"Apply {chosen.Count} KSIA name(s)? Missing layers are renamed, existing ones merged. UNDO reverses it.",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Run("Layers", () => { string r = LayerMap.Apply(_doc, chosen, _inBlocks.Checked); LayerMap.Remember(chosen); return r; }, true);
        }
    }
}
