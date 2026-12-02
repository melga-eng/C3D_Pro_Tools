using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Application = System.Windows.Forms.Application;
using FlowDirection = System.Windows.Forms.FlowDirection;

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// Style names (your request 2026-12-02). Page 1: which drawings, the prefixes found (tick the ones to replace), the new prefix,
    /// what to do when two styles end with the same name. Page 2: every change for review; for one drawing each clash can be
    /// switched between merge and keep with a suffix. Nothing changes before Apply. One drawing: one UNDO step. Several drawings:
    /// renamed copies in the output folder, then a result per drawing.
    /// </summary>
    internal sealed class FormStyleNames : Form
    {
        private readonly Document _doc;
        private readonly StyleNamesSettings _settings;
        private readonly ToolTip _tips = new ToolTip();

        // Page 1
        private readonly Panel _setupPage;
        private readonly RadioButton _thisDrawing = new RadioButton { Text = "This drawing", AutoSize = true, Checked = true };
        private readonly RadioButton _several = new RadioButton { Text = "Several drawings (renamed copies go to an output folder)", AutoSize = true };
        private readonly ListBox _files = new ListBox { Height = 110, HorizontalScrollbar = true, SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false };
        private readonly TextBox _output = StyleUi.Box();
        private readonly Control _batchBox;
        private readonly DataGridView _prefixes = ToolUi.Grid();
        private readonly TextBox _newPrefix = StyleUi.Box("KSIA_");
        private readonly CheckBox _addToOthers = ToolUi.Check("Also give the new prefix to every other style name (not only the ticked prefixes)");
        private readonly RadioButton _mergeDifferent = new RadioButton { Text = "Merge them anyway: the objects take the look of the style that is kept", AutoSize = true, Checked = true };
        private readonly RadioButton _suffixDifferent = new RadioButton { Text = "Keep both: the other one gets the suffix", AutoSize = true };
        private readonly TextBox _suffix = StyleUi.Box("_1");
        private readonly Label _status = new Label { AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(0, 8, 12, 0) };
        private readonly Button _find, _review;

        // Page 2
        private readonly Panel _reviewPage;
        private readonly Label _summary = new Label { AutoSize = true, Font = StyleUi.Bold, ForeColor = StyleUi.Text, Margin = new Padding(0, 6, 0, 2) };
        private readonly Label _reviewNote = ToolUi.Note("");
        private readonly DataGridView _changes = ToolUi.Grid();
        private readonly ComboBox _show = ToolUi.Combo(220);
        private readonly Button _apply, _back, _saveReport, _openOutput;

        private List<StyleNameEntry> _names = new List<StyleNameEntry>();
        private List<List<StyleNameEntry>> _batchNames = new List<List<StyleNameEntry>>();
        private StyleNamesPlan _plan;
        private List<StyleNamesFileResult> _results;
        private bool _running, _stop;

        /// <summary>The reviewed plan for this drawing; the command applies it after the window closes (one UNDO step).</summary>
        public StyleNamesPlan Approved { get; private set; }

        public FormStyleNames(Document doc)
        {
            _doc = doc;
            _settings = StyleNamesSettings.Remembered();
            Text = "Style Names";
            Font = StyleUi.Base;
            BackColor = StyleUi.Surface;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(820, 560);
            Size = new Size(Math.Max(820, _settings.WindowWidth), Math.Max(560, _settings.WindowHeight));
            AutoScaleMode = AutoScaleMode.Dpi;

            _find = StyleUi.Secondary("Find prefixes", (s, e) => FindPrefixes());
            _review = StyleUi.Primary("Review changes  ›", (s, e) => Review());
            _back = StyleUi.Secondary("‹  Back", (s, e) => ShowPage(_setupPage));
            _apply = StyleUi.Primary("Apply", (s, e) => ApplyClicked());
            _saveReport = StyleUi.Secondary("Save report...", (s, e) => SaveReport());
            _openOutput = StyleUi.Secondary("Open output folder", (s, e) => { if (Directory.Exists(_output.Text)) Process.Start("explorer.exe", _output.Text); });

            // ---------- Page 1 ----------
            var (setupHost, stack) = ToolUi.Page();
            _setupPage = setupHost;

            TableLayoutPanel where = ToolUi.Card("Drawings");
            ToolUi.Exclusive(_thisDrawing, _several);
            ToolUi.Wide(where, ToolUi.Inline(_thisDrawing, new Label { Text = Path.GetFileName(_doc?.Name ?? ""), AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(0, 4, 16, 0) }));
            ToolUi.Wide(where, _several);
            TableLayoutPanel batch = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Margin = new Padding(20, 0, 0, 0) };
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            batch.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _files.Dock = DockStyle.Fill;
            FlowLayoutPanel fileButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            fileButtons.Controls.Add(StyleUi.Secondary("Add drawings...", (s, e) => AddFiles()));
            fileButtons.Controls.Add(StyleUi.Secondary("Add a folder...", (s, e) => AddFolder()));
            fileButtons.Controls.Add(StyleUi.Secondary("Remove", (s, e) => { foreach (object o in _files.SelectedItems.Cast<object>().ToList()) _files.Items.Remove(o); NamesChanged(); }));
            batch.Controls.Add(_files, 0, 0);
            batch.Controls.Add(fileButtons, 1, 0);
            _output.Width = 420;
            batch.Controls.Add(ToolUi.Inline(new Label { Text = "Output folder", AutoSize = true, Margin = new Padding(0, 7, 8, 0) }, _output,
                StyleUi.Secondary("Browse...", (s, e) => BrowseOutput())), 0, 1);
            batch.SetColumnSpan(batch.GetControlFromPosition(0, 1), 2);
            batch.Controls.Add(ToolUi.Note("The drawings themselves are never changed: each gets a renamed copy in the output folder, in the same folder layout."), 0, 2);
            batch.SetColumnSpan(batch.GetControlFromPosition(0, 2), 2);
            _batchBox = batch;
            ToolUi.Wide(where, batch);
            ToolUi.Add(stack, where);

            TableLayoutPanel prefixCard = ToolUi.Card("1   Prefixes in the style names",
                "Every style that can be named is read: Civil 3D styles, label styles, parts lists, label and band sets, text, dimension, " +
                "multileader and table styles. Tick the prefixes to replace. Ticked at first: other companies' codes, bound xref names and drawing numbers.");
            ToolUi.Wide(prefixCard, ToolUi.Inline(_find, _status));
            _prefixes.Height = 220;
            _prefixes.Dock = DockStyle.Top;
            _prefixes.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Replace", HeaderText = "Replace", FillWeight = 22 });
            _prefixes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Prefix", HeaderText = "Prefix", ReadOnly = true, FillWeight = 45 });
            _prefixes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Styles", HeaderText = "Styles", ReadOnly = true, FillWeight = 22 });
            _prefixes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Drawings", HeaderText = "Drawings", ReadOnly = true, FillWeight = 24 });
            _prefixes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Kinds", HeaderText = "Kinds", ReadOnly = true, FillWeight = 20 });
            _prefixes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Examples", HeaderText = "Examples", ReadOnly = true, FillWeight = 160 });
            _prefixes.CurrentCellDirtyStateChanged += (s, e) => { if (_prefixes.IsCurrentCellDirty) _prefixes.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            ToolUi.Wide(prefixCard, _prefixes);
            _newPrefix.Width = 160;
            ToolUi.Field(prefixCard, "New prefix", _newPrefix, _tips, "Every renamed style starts with this. Leave empty to only take the ticked prefixes off.");
            ToolUi.Wide(prefixCard, _addToOthers);
            ToolUi.Add(stack, prefixCard);

            TableLayoutPanel clashCard = ToolUi.Card("2   Two styles end with the same name",
                "The style used by more objects keeps the name; the other one's objects move to it and it is removed. If only one is used, " +
                "the unused one is removed. On a tie, the one already named so is kept. Styles that look the same are always merged.");
            ToolUi.Exclusive(_mergeDifferent, _suffixDifferent);
            ToolUi.Wide(clashCard, new Label { Text = "When they look different:", AutoSize = true, Font = StyleUi.Bold, Margin = new Padding(0, 4, 0, 2) });
            ToolUi.Wide(clashCard, _mergeDifferent);
            _suffix.Width = 90;
            ToolUi.Wide(clashCard, ToolUi.Inline(_suffixDifferent, _suffix, new Label { Text = "(for example _1 or _Copy)", AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(6, 5, 0, 0) }));
            ToolUi.Wide(clashCard, ToolUi.Note("You see each of these on the next page before anything changes, and for one drawing you can switch each one."));
            ToolUi.Add(stack, clashCard);

            // ---------- Page 2 ----------
            _reviewPage = new Panel { Dock = DockStyle.Fill, BackColor = StyleUi.Surface, Padding = new Padding(12, 8, 12, 4), Visible = false };
            TableLayoutPanel reviewTop = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            reviewTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            reviewTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            FlowLayoutPanel texts = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
            texts.Controls.Add(_summary);
            texts.Controls.Add(_reviewNote);
            reviewTop.Controls.Add(texts, 0, 0);
            reviewTop.Controls.Add(ToolUi.Inline(new Label { Text = "Show", AutoSize = true, Margin = new Padding(0, 7, 6, 0) }, _show), 1, 0);
            _show.SelectedIndexChanged += (s, e) => FillChanges();
            _changes.Dock = DockStyle.Fill;
            _changes.CurrentCellDirtyStateChanged += (s, e) => { if (_changes.IsCurrentCellDirty) _changes.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _changes.CellValueChanged += ChangeEdited;
            _reviewPage.Controls.Add(_changes);
            _reviewPage.Controls.Add(reviewTop);

            // ---------- Frame ----------
            Control header = ToolUi.Header("Style Names", "Your prefix on every style; one style per name");
            FlowLayoutPanel bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 6, 10, 8), BackColor = StyleUi.Surface };
            bar.Controls.Add(StyleUi.Secondary("Close", (s, e) => { if (_running) _stop = true; else Close(); }));
            bar.Controls.Add(_review);
            bar.Controls.Add(_apply);
            bar.Controls.Add(_openOutput);
            bar.Controls.Add(_saveReport);
            bar.Controls.Add(_back);
            Controls.Add(_reviewPage);
            Controls.Add(_setupPage);
            Controls.Add(bar);
            Controls.Add(header);

            LoadSettings();
            _thisDrawing.CheckedChanged += (s, e) => { _batchBox.Enabled = _several.Checked; NamesChanged(); };
            _batchBox.Enabled = _several.Checked;
            ShowPage(_setupPage);
            Shown += (s, e) => { if (_thisDrawing.Checked) FindPrefixes(); };
            FormClosing += (s, e) =>
            {
                if (_running) { _stop = true; e.Cancel = true; return; }
                SaveSettings();
            };
        }

        private void LoadSettings()
        {
            StyleNameRule r = _settings.Rule ?? new StyleNameRule();
            _newPrefix.Text = string.IsNullOrEmpty(r.NewPrefix) ? "KSIA_" : r.NewPrefix;
            _addToOthers.Checked = r.AddToOthers;
            _suffixDifferent.Checked = r.WhenDifferent == DifferentLook.KeepWithSuffix;
            _mergeDifferent.Checked = !_suffixDifferent.Checked;
            _suffix.Text = string.IsNullOrEmpty(r.Suffix) ? "_1" : r.Suffix;
            foreach (string f in _settings.Files ?? new List<string>()) if (File.Exists(f)) _files.Items.Add(f);
            _output.Text = _settings.OutputFolder ?? "";
            _several.Checked = _settings.IsBatch && _files.Items.Count > 0 && _doc == null;
            if (_doc == null) { _several.Checked = true; _thisDrawing.Enabled = false; }
        }

        private StyleNameRule RuleFromScreen()
        {
            List<string> remove = new List<string>();
            foreach (DataGridViewRow row in _prefixes.Rows)
                if (row.Cells["Replace"].Value is bool b && b) remove.Add((string)row.Tag);
            return new StyleNameRule
            {
                Remove = remove,
                NewPrefix = _newPrefix.Text.Trim(),
                AddToOthers = _addToOthers.Checked,
                WhenDifferent = _suffixDifferent.Checked ? DifferentLook.KeepWithSuffix : DifferentLook.Merge,
                Suffix = string.IsNullOrWhiteSpace(_suffix.Text) ? "_1" : _suffix.Text.Trim()
            };
        }

        private void SaveSettings()
        {
            if (_prefixes.Rows.Count > 0) _settings.Rule = RuleFromScreen();
            else
            {
                _settings.Rule.NewPrefix = _newPrefix.Text.Trim();
                _settings.Rule.AddToOthers = _addToOthers.Checked;
                _settings.Rule.WhenDifferent = _suffixDifferent.Checked ? DifferentLook.KeepWithSuffix : DifferentLook.Merge;
                _settings.Rule.Suffix = _suffix.Text.Trim();
            }
            _settings.Files = _files.Items.Cast<string>().ToList();
            _settings.Folder = "";
            _settings.OutputFolder = _output.Text.Trim();
            _settings.Apply = false;
            if (WindowState == FormWindowState.Normal) { _settings.WindowWidth = Width; _settings.WindowHeight = Height; }
            _settings.Remember();
        }

        private void ShowPage(Control page)
        {
            _setupPage.Visible = page == _setupPage;
            _reviewPage.Visible = page == _reviewPage;
            _review.Visible = page == _setupPage;
            _back.Visible = page == _reviewPage && _results == null;
            _apply.Visible = page == _reviewPage && _results == null;
            _saveReport.Visible = page == _reviewPage;
            _openOutput.Visible = page == _reviewPage && _results != null;
            if (page == _setupPage) { _results = null; _show.Enabled = true; }
        }

        private void NamesChanged()
        {
            _names.Clear();
            _batchNames.Clear();
            _plan = null;
            _prefixes.Rows.Clear();
            _status.Text = "Press Find prefixes.";
        }

        // ---------------- Page 1 ----------------

        private void AddFiles()
        {
            using (OpenFileDialog d = new OpenFileDialog { Filter = "Drawings (*.dwg)|*.dwg", Multiselect = true, Title = "Drawings to rename styles in" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (string f in d.FileNames) if (!_files.Items.Contains(f)) _files.Items.Add(f);
            }
            _several.Checked = true;
            NamesChanged();
        }

        private void AddFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "A folder of drawings (its subfolders too)" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (string f in Directory.EnumerateFiles(d.SelectedPath, "*.dwg", SearchOption.AllDirectories)
                             .Where(f => !Path.GetFileName(f).StartsWith(".c3dpro-", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f))
                    if (!_files.Items.Contains(f)) _files.Items.Add(f);
            }
            _several.Checked = true;
            NamesChanged();
        }

        private void BrowseOutput()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "Where the renamed copies are saved" })
                if (d.ShowDialog(this) == DialogResult.OK) _output.Text = d.SelectedPath;
        }

        private void FindPrefixes()
        {
            if (_running) return;
            Busy(true, "Reading the style names...");
            try
            {
                string target = _newPrefix.Text.Trim();
                List<(FoundPrefix prefix, int drawings)> rows;
                if (_thisDrawing.Checked)
                {
                    using (_doc.LockDocument())
                    using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                    {
                        StyleSession s = new StyleSession(_doc.Database) { Items = StyleCatalog.Build(_doc.Database, tr) };
                        _names = StyleNames.Entries(s);
                        tr.Commit();
                    }
                    rows = StyleNameRules.FindPrefixes(_names, target).Select(f => (f, 1)).ToList();
                    _status.Text = $"{_names.Count} styles read.";
                }
                else
                {
                    _batchNames.Clear();
                    List<string> failed = new List<string>();
                    int n = 0;
                    foreach (string f in _files.Items.Cast<string>())
                    {
                        if (_stop) break;
                        _status.Text = $"Reading {++n} of {_files.Items.Count}: {Path.GetFileName(f)}";
                        Application.DoEvents();
                        try { _batchNames.Add(StyleNames.ReadNames(f)); }
                        catch (Exception ex) { failed.Add(Path.GetFileName(f) + ": " + ex.Message); }
                    }
                    rows = StyleNameRules.FindPrefixes(_batchNames, target);
                    _status.Text = $"{_batchNames.Count} drawing(s) read" + (failed.Count > 0 ? $", {failed.Count} could not be read ({string.Join("; ", failed)})" : ".");
                }
                FillPrefixes(rows);
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Style names: reading the names failed", ex);
                _status.Text = "Could not read the styles: " + ex.Message;
            }
            finally { Busy(false); }
        }

        private void FillPrefixes(List<(FoundPrefix prefix, int drawings)> rows)
        {
            List<string> remembered = _settings.Rule?.Remove ?? new List<string>();
            bool useRemembered = remembered.Count > 0 && rows.Any(r => remembered.Contains(r.prefix.Prefix, StringComparer.OrdinalIgnoreCase));
            _prefixes.Rows.Clear();
            foreach (var (f, drawings) in rows)
            {
                bool tick = !f.IsTarget && (useRemembered ? remembered.Contains(f.Prefix, StringComparer.OrdinalIgnoreCase) : f.Suggested);
                int i = _prefixes.Rows.Add(tick, f.Label + (f.IsTarget ? "   (your prefix)" : ""), f.Styles,
                    _several.Checked ? drawings.ToString() : "", f.Kinds, string.Join("   ·   ", f.Examples));
                DataGridViewRow row = _prefixes.Rows[i];
                row.Tag = f.Prefix;
                if (f.IsTarget) { row.ReadOnly = true; row.DefaultCellStyle.ForeColor = StyleUi.Muted; }
            }
            _prefixes.Columns["Drawings"].Visible = _several.Checked;
            if (rows.Count == 0) _status.Text += " No prefix found.";
        }

        // ---------------- Page 2 ----------------

        private void Review()
        {
            if (_running) return;
            if (_prefixes.Rows.Count == 0) FindPrefixes();
            StyleNameRule rule = RuleFromScreen();
            if (rule.Remove.Count == 0 && !rule.AddToOthers) { MessageBox.Show(this, "Tick at least one prefix to replace.", Text); return; }
            if (_several.Checked)
            {
                if (_files.Items.Count == 0) { MessageBox.Show(this, "Add the drawings first.", Text); return; }
                if (string.IsNullOrWhiteSpace(_output.Text)) { MessageBox.Show(this, "Choose the output folder.", Text); return; }
                ReviewBatch(rule);
                return;
            }
            Busy(true, "Reading which objects use each style (this can take a minute on a big drawing)...");
            try
            {
                using (_doc.LockDocument())
                {
                    StyleSession session = new StyleSession(_doc.Database);
                    session.Reload();
                    _plan = StyleNames.Plan(session, rule);
                }
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Style names: planning failed", ex);
                MessageBox.Show(this, "The styles could not be read: " + ex.Message, Text);
                return;
            }
            finally { Busy(false); }

            _show.Items.Clear();
            _show.Items.AddRange(new object[] { "All changes", "Only styles with the same name", "Only styles that look different" });
            _show.SelectedIndex = _plan.LooksDifferent > 0 ? 2 : 0;
            _apply.Text = "Apply to this drawing";
            _reviewNote.Text = _plan.Decisions.Count == 0
                ? "Nothing to change with these prefixes."
                : "Change column: for two styles that end with the same name, choose Merge or Keep with suffix. Nothing has changed yet; " +
                  "Apply makes every change as one step, so one UNDO puts it all back.";
            UpdateSummary();
            FillChanges();
            ShowPage(_reviewPage);
            _apply.Enabled = _plan.Decisions.Count > 0;
        }

        private void UpdateSummary()
        {
            if (_plan == null) return;
            _summary.Text = $"{_plan.Count(StyleNameAct.Rename)} renamed   ·   {_plan.Count(StyleNameAct.Merge)} merged into another   ·   " +
                            $"{_plan.Count(StyleNameAct.Suffix)} kept with a suffix   ·   {_plan.LooksDifferent} look different";
        }

        private void FillChanges()
        {
            if (_plan == null) return;
            _changes.CellValueChanged -= ChangeEdited;
            _changes.Rows.Clear();
            _changes.Columns.Clear();
            _changes.Columns.Add(new DataGridViewComboBoxColumn { Name = "Change", HeaderText = "Change", FillWeight = 40, FlatStyle = FlatStyle.Flat });
            _changes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Kind", HeaderText = "Kind of style", ReadOnly = true, FillWeight = 70 });
            _changes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Style", HeaderText = "Style now", ReadOnly = true, FillWeight = 80 });
            _changes.Columns.Add(new DataGridViewTextBoxColumn { Name = "After", HeaderText = "After", ReadOnly = true, FillWeight = 80 });
            _changes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Uses", HeaderText = "Used by", ReadOnly = true, FillWeight = 22 });
            _changes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Look", HeaderText = "Look", ReadOnly = true, FillWeight = 34 });
            _changes.Columns.Add(new DataGridViewTextBoxColumn { Name = "Why", HeaderText = "Why", ReadOnly = true, FillWeight = 90 });

            IEnumerable<StyleNameDecision> shown = _plan.Decisions;
            if (_show.SelectedIndex == 1) shown = shown.Where(d => d.Group.Length > 0);
            if (_show.SelectedIndex == 2)
            {
                HashSet<string> groups = new HashSet<string>(_plan.Decisions.Where(d => d.LooksDifferent).Select(d => d.Group));
                shown = shown.Where(d => groups.Contains(d.Group) && d.Group.Length > 0);
            }
            // A clash group's rows together, the kept style first.
            foreach (StyleNameDecision d in shown.OrderBy(d => d.Group.Length == 0).ThenBy(d => d.Group, StringComparer.OrdinalIgnoreCase)
                         .ThenByDescending(d => d.Keeper).ThenBy(d => d.Item.Category).ThenBy(d => d.Item.Name, StringComparer.OrdinalIgnoreCase))
            {
                int i = _changes.Rows.Add();
                DataGridViewRow row = _changes.Rows[i];
                row.Tag = d;
                bool switchable = d.Group.Length > 0 && !d.Keeper && d.Into != null;
                if (switchable)
                {
                    DataGridViewComboBoxCell cell = (DataGridViewComboBoxCell)row.Cells["Change"];
                    cell.Items.Add("Keep with suffix");
                    if (d.NoMerge == null && StyleNameRules.WhyNoMerge(d.Item, d.Into) == null) cell.Items.Add("Merge");
                }
                else row.Cells["Change"] = new DataGridViewTextBoxCell();
                FillRow(row, d);
                row.Cells["Change"].ReadOnly = !switchable;
            }
            _changes.CellValueChanged += ChangeEdited;
        }

        private static string ActText(StyleNameDecision d) =>
            d.Act == StyleNameAct.Merge ? "Merge" : d.Act == StyleNameAct.Suffix ? "Keep with suffix" : d.Keeper ? "Keep, rename" : "Rename";

        private static void FillRow(DataGridViewRow row, StyleNameDecision d)
        {
            row.Cells["Change"].Value = ActText(d);
            row.Cells["Kind"].Value = d.Item.Category.Replace("Civil 3D › ", "").Replace("AutoCAD › ", "");
            row.Cells["Style"].Value = d.Item.Name;
            row.Cells["After"].Value = d.Act == StyleNameAct.Merge ? $"into {d.GroupName}  (now {d.Into.Name})" : d.NewName;
            row.Cells["Uses"].Value = d.Item.Uses;
            row.Cells["Look"].Value = d.Group.Length == 0 ? "" : d.Keeper ? "kept" : !d.LooksDifferent ? "same" : d.Item.Look == null || d.Into?.Look == null ? "not compared" : "different";
            row.Cells["Why"].Value = d.Why;
            row.DefaultCellStyle.BackColor = d.LooksDifferent ? Color.FromArgb(253, 243, 224) : d.Keeper ? Color.FromArgb(240, 245, 251) : StyleUi.Panel;
            row.Cells["Look"].Style.ForeColor = d.LooksDifferent ? StyleUi.Danger : StyleUi.Text;
            row.Cells["Change"].ToolTipText = d.Act == StyleNameAct.Merge
                ? $"Its {d.Item.Uses} user(s) move to {d.Into.Name}, then it is removed."
                : d.Act == StyleNameAct.Suffix ? "Kept as its own style, beside the one that holds the name." : "";
        }

        private void ChangeEdited(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || _changes.Columns[e.ColumnIndex].Name != "Change") return;
            DataGridViewRow row = _changes.Rows[e.RowIndex];
            if (!(row.Tag is StyleNameDecision d)) return;
            StyleNameAct act = (string)row.Cells["Change"].Value == "Merge" ? StyleNameAct.Merge : StyleNameAct.Suffix;
            StyleNameRules.SetAct(d, act, _plan.Rule, _plan.Entries, _plan.Decisions);
            _changes.CellValueChanged -= ChangeEdited;
            FillRow(row, d);
            _changes.CellValueChanged += ChangeEdited;
            UpdateSummary();
        }

        private void ApplyClicked()
        {
            if (_plan == null || _several.Checked) return;
            // The plan's order is the order of applying: merges, then suffixes, then renames.
            _plan.Decisions = _plan.Decisions.OrderBy(d => d.Act == StyleNameAct.Merge ? 0 : d.Act == StyleNameAct.Suffix ? 1 : 2).ToList();
            Approved = _plan;
            SaveSettings();
            DialogResult = DialogResult.OK;
            Close();
        }

        // ---------------- Several drawings ----------------

        private void ReviewBatch(StyleNameRule rule)
        {
            if (_batchNames.Count == 0) FindPrefixes();
            // From the names alone (who uses what is read when each drawing is processed): the names that will clash, and in how many drawings.
            Dictionary<string, (string kind, string name, HashSet<string> styles, int drawings)> clashes = new Dictionary<string, (string, string, HashSet<string>, int)>(StringComparer.OrdinalIgnoreCase);
            int renames = 0;
            foreach (List<StyleNameEntry> drawing in _batchNames)
            {
                List<StyleNameDecision> plan = StyleNameRules.Plan(drawing, rule);
                renames += plan.Count(d => d.Group.Length == 0);
                foreach (var g in plan.Where(d => d.Group.Length > 0).GroupBy(d => d.Group))
                {
                    if (!clashes.TryGetValue(g.Key, out var c))
                        c = (g.First().Item.Category, g.First().GroupName, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                    foreach (StyleNameDecision d in g) { c.styles.Add(d.Item.Name); if (d.Into != null) c.styles.Add(d.Into.Name); }
                    clashes[g.Key] = (c.kind, c.name, c.styles, c.drawings + 1);
                }
            }
            _changes.Rows.Clear();
            _changes.Columns.Clear();
            _changes.Columns.Add("Kind", "Kind of style");
            _changes.Columns.Add("Name", "Name after");
            _changes.Columns.Add("Styles", "Styles that end with it");
            _changes.Columns.Add("Drawings", "In drawings");
            foreach (DataGridViewColumn c in _changes.Columns) c.ReadOnly = true;
            foreach (var c in clashes.Values.OrderByDescending(c => c.drawings).ThenBy(c => c.name))
                _changes.Rows.Add(c.kind.Replace("Civil 3D › ", "").Replace("AutoCAD › ", ""), c.name, string.Join("  ·  ", c.styles), c.drawings);
            _summary.Text = $"{_files.Items.Count} drawings   ·   about {renames} renames   ·   {clashes.Count} names that clash";
            _reviewNote.Text = "In each drawing, the style used by more objects keeps the name (read when that drawing is processed). " +
                               (rule.WhenDifferent == DifferentLook.Merge ? "Styles that look different are merged too." : $"Styles that look different are kept with '{rule.Suffix}'.") +
                               $" Copies are saved in {_output.Text}; the drawings themselves are not changed.";
            _show.Enabled = false;
            _apply.Text = $"Run on {_files.Items.Count} drawings";
            ShowPage(_reviewPage);
            _apply.Click -= RunBatchClicked;
            _apply.Click += RunBatchClicked;
            _apply.Enabled = true;
        }

        private void RunBatchClicked(object sender, EventArgs e)
        {
            if (!_several.Checked || _running) return;
            _apply.Click -= RunBatchClicked;
            StyleNamesSettings run = new StyleNamesSettings
            {
                Rule = RuleFromScreen(), Apply = true, Files = _files.Items.Cast<string>().ToList(), OutputFolder = _output.Text.Trim()
            };
            SaveSettings();
            _results = new List<StyleNamesFileResult>();
            _changes.Rows.Clear();
            _changes.Columns.Clear();
            _changes.Columns.Add("Drawing", "Drawing");
            _changes.Columns.Add("Result", "Result");
            _changes.Columns.Add("Renamed", "Renamed");
            _changes.Columns.Add("Merged", "Merged");
            _changes.Columns.Add("Suffixed", "With suffix");
            _changes.Columns.Add("Different", "Looked different");
            _changes.Columns.Add("NotDone", "Not done");
            foreach (DataGridViewColumn c in _changes.Columns) c.ReadOnly = true;
            Busy(true, "Running...");
            try
            {
                int n = 0;
                foreach (StyleNamesFileResult r in StyleNamesBatch.Run(run, s => { _summary.Text = $"Drawing {n + 1} of {run.Files.Count}: {s}"; Application.DoEvents(); }, () => _stop))
                {
                    n++;
                    _results.Add(r);
                    int i = _changes.Rows.Add(Path.GetFileName(r.File), r.Status, r.Renamed, r.Merged, r.Suffixed, r.LooksDifferent, r.NotDone);
                    _changes.Rows[i].Tag = r;
                    if (!r.Status.StartsWith("Done", StringComparison.Ordinal)) _changes.Rows[i].DefaultCellStyle.ForeColor = StyleUi.Danger;
                    Application.DoEvents();
                }
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Style names batch failed", ex);
                MessageBox.Show(this, ex.Message, Text);
            }
            finally { Busy(false); }
            _summary.Text = $"{_results.Count(r => r.Status.StartsWith("Done", StringComparison.Ordinal))} of {run.Files.Count} drawings done" +
                            (_stop ? " (stopped)" : "") + $"   ·   copies in {run.OutputFolder}";
            _reviewNote.Text = "Save report... lists every change per drawing. Open a few copies to check them before you use them.";
            _stop = false;
            ShowPage(_reviewPage);
        }

        private void SaveReport()
        {
            using (SaveFileDialog d = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "Style names report.txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                List<string> lines = new List<string>();
                if (_results != null)
                    foreach (StyleNamesFileResult r in _results) { lines.Add(r.Summary()); lines.AddRange(r.Lines.Select(l => "    " + l)); lines.Add(""); }
                else if (_plan != null) lines.AddRange(_plan.Decisions.Select(StyleNames.Line));
                File.WriteAllLines(d.FileName, lines);
            }
        }

        private void Busy(bool busy, string text = null)
        {
            _running = busy;
            UseWaitCursor = busy;
            _find.Enabled = _review.Enabled = _apply.Enabled = _back.Enabled = !busy;
            if (text != null) _status.Text = text;
            Application.DoEvents();
        }

        /// <summary>The result of applying to this drawing: every change, and what was not done and why.</summary>
        public static void ShowResult(OpResult result)
        {
            using (Form f = new Form
            {
                Text = "Style Names: done", Font = StyleUi.Base, BackColor = StyleUi.Surface, Size = new Size(900, 560),
                StartPosition = FormStartPosition.CenterScreen, MinimizeBox = false
            })
            {
                Label head = new Label
                {
                    Dock = DockStyle.Top, AutoSize = false, Height = 54, Padding = new Padding(12, 10, 12, 0), Font = StyleUi.Bold,
                    Text = $"{result.Changed} changed   ·   {result.Skipped + result.Failed} not done\nOne UNDO puts the whole change back."
                };
                TextBox list = new TextBox
                {
                    Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = StyleUi.Mono,
                    Text = string.Join(Environment.NewLine, result.Log.OrderBy(l => l.StartsWith("Not", StringComparison.Ordinal) ? 0 : 1)), BackColor = StyleUi.Panel
                };
                FlowLayoutPanel bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 6, 10, 8) };
                bar.Controls.Add(StyleUi.Primary("Close", (s, e) => f.Close()));
                bar.Controls.Add(StyleUi.Secondary("Save report...", (s, e) =>
                {
                    using (SaveFileDialog d = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "Style names report.txt" })
                        if (d.ShowDialog(f) == DialogResult.OK) File.WriteAllText(d.FileName, list.Text);
                }));
                f.Controls.Add(list);
                f.Controls.Add(bar);
                f.Controls.Add(head);
                Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(f);
            }
        }
    }
}
