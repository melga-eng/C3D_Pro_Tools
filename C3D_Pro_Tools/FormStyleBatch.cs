using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Label = System.Windows.Forms.Label;

namespace C3DProTools
{
    /// <summary>Runs the style clean-up over a folder of drawings without opening them. Results fill in next to each file.</summary>
    internal sealed class FormStyleBatch : Form
    {
        private readonly StyleManagerSettings _settings;
        private readonly RenameRuleEditor _renameFields = new RenameRuleEditor();
        private readonly TextBox _sample = StyleUi.Box("Example style name or description");
        private readonly Label _example = new Label { AutoSize = true, ForeColor = StyleUi.Muted };
        private readonly TextBox _txtFolder = StyleUi.Box("Folder with drawings");
        private readonly CheckBox _chkSub = new CheckBox { Text = "Include subfolders", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        private readonly ListView _files = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, BorderStyle = BorderStyle.None };
        private readonly CheckBox _chkImport = Step("Import styles missing from the template");
        private readonly CheckBox _chkUpdate = Step("Update matching styles from the template (overwrite definitions)");
        private readonly CheckBox _chkMapping = Step("Apply the mapping file (merge non-standard styles)");
        private readonly CheckBox _chkDuplicates = Step("Merge duplicates (\"Name (1)\", \"Copy of Name\"...) into the original");
        private readonly CheckBox _chkRename = Step("Rename styles with the rule below");
        private readonly CheckBox _chkPurge = Step("Purge unused styles (repeat until nothing more frees up)");
        private readonly TextBox _txtTemplate = StyleUi.Box("Template (.dwt/.dwg)");
        private readonly TextBox _txtMapping = StyleUi.Box("Mapping file (.json)");
        private readonly RadioButton _rbOverwrite = new RadioButton { Text = "Save over each drawing (keeps a .bak copy)", AutoSize = true };
        private readonly RadioButton _rbFolder = new RadioButton { Text = "Save copies into:", AutoSize = true };
        private readonly TextBox _txtOutput = StyleUi.Box("Output folder");
        private readonly ProgressBar _progress = new ProgressBar { Width = 260, Height = 18, Margin = new Padding(3, 10, 3, 3) };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(3, 10, 3, 3) };
        private readonly Button _btnRun, _btnStop, _btnExport;
        /// <summary>The drawings, steps and output cards: locked while a batch runs.</summary>
        private readonly TableLayoutPanel _body;
        private bool _stop, _running;

        public FormStyleBatch(StyleManagerSettings settings, RenameRule rule, string templatePath)
        {
            _settings = settings;
            // Saved Batch fields take precedence when this window is reopened.
            RenameRule initialRule = settings.Batch?.Options?.Rule ?? rule ?? new RenameRule();
            Text = "Style Manager - Batch processor";
            Font = StyleUi.Base;
            BackColor = StyleUi.Surface;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1280, 820);
            MinimumSize = new Size(1100, 640);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            // Drawings card
            _files.Columns.Add("Drawing", 220);
            _files.Columns.Add("Folder", 200);
            _files.Columns.Add("Result", 70);
            _files.Columns.Add("Imported", 70, HorizontalAlignment.Right);
            _files.Columns.Add("Merged", 64, HorizontalAlignment.Right);
            _files.Columns.Add("Renamed", 70, HorizontalAlignment.Right);
            _files.Columns.Add("Deleted", 64, HorizontalAlignment.Right);
            _files.Columns.Add("Note", 220);
            TableLayoutPanel pick = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
            pick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; i++) pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pick.Controls.Add(_txtFolder, 0, 0);
            pick.Controls.Add(StyleUi.Secondary("Browse…", (s, e) => BrowseFolder(_txtFolder)), 1, 0);
            pick.Controls.Add(_chkSub, 2, 0);
            pick.Controls.Add(StyleUi.Primary("Add folder", (s, e) => FindFiles()), 3, 0);
            Panel drawingsBody = new Panel();
            drawingsBody.Controls.Add(_files);
            drawingsBody.Controls.Add(StyleUi.Row(
                StyleUi.Secondary("Tick all", (s, e) => SetAll(true)),
                StyleUi.Secondary("Untick all", (s, e) => SetAll(false)),
                StyleUi.Secondary("Add files…", (s, e) => AddFiles())));
            drawingsBody.Controls.Add(pick);
            StyleCard drawings = new StyleCard("Drawings", "Drawings that are open in Civil 3D are skipped; close them first.", drawingsBody);

            // Steps card
            TableLayoutPanel paths = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            paths.Controls.Add(StyleUi.Caption("Template"), 0, 0);
            paths.Controls.Add(_txtTemplate, 1, 0);
            paths.Controls.Add(StyleUi.Secondary("Browse…", (s, e) => BrowseFile(_txtTemplate, "Drawings and templates (*.dwt;*.dwg)|*.dwt;*.dwg")), 2, 0);
            paths.Controls.Add(StyleUi.Caption("Mapping"), 0, 1);
            paths.Controls.Add(_txtMapping, 1, 1);
            paths.Controls.Add(StyleUi.Row(
                StyleUi.Secondary("Browse...", (s, e) => BrowseFile(_txtMapping, "Style mapping (*.json)|*.json")),
                StyleUi.Secondary("Make mapping...", (s, e) => MakeMapping())), 2, 1);
            var hint = new Label { AutoSize = true, ForeColor = StyleUi.Muted,
                Text = "A mapping turns each non-standard style into the standard style you pick; the batch merges them in every drawing." };
            paths.Controls.Add(hint, 0, 2);
            paths.SetColumnSpan(hint, 3);
            paths.Resize += (s, e) => hint.MaximumSize = new Size(Math.Max(200, paths.ClientSize.Width - 12), 0);
            var steps = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            steps.Controls.Add(paths);
            foreach (Control step in new Control[] { _chkImport, _chkUpdate, _chkMapping, _chkDuplicates, _chkRename }) steps.Controls.Add(step);
            steps.Controls.Add(_renameFields);
            steps.Controls.Add(StyleUi.Caption("Try the rule on this text (example only):"));
            _sample.Text = "ICT-Pipe Style";
            steps.Controls.Add(_sample);
            steps.Controls.Add(_example);
            steps.Controls.Add(_chkPurge);
            Panel stepsBody = new Panel { AutoScroll = true };
            stepsBody.Controls.Add(steps);
            StyleCard stepCard = new StyleCard("Steps", "They run in this order on each drawing.", stepsBody);

            // Output card
            TableLayoutPanel output = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
            output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            output.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            output.Controls.Add(_rbOverwrite, 0, 0);
            output.SetColumnSpan(_rbOverwrite, 3);
            output.Controls.Add(_rbFolder, 0, 1);
            output.Controls.Add(_txtOutput, 1, 1);
            output.Controls.Add(StyleUi.Secondary("Browse…", (s, e) => BrowseFolder(_txtOutput)), 2, 1);
            StyleCard outCard = new StyleCard("Output", "", output);

            TableLayoutPanel right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 80));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
            right.Controls.Add(stepCard, 0, 0);
            right.Controls.Add(outCard, 0, 1);

            _body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(6) };
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            _body.Controls.Add(drawings, 0, 0);
            _body.Controls.Add(right, 1, 0);

            _btnRun = StyleUi.Primary("Run batch", (s, e) => Run());
            _btnStop = StyleUi.Secondary("Stop after this drawing", (s, e) => _stop = true);
            _btnStop.Enabled = false;
            Button close = StyleUi.Secondary("Close", (s, e) => Close());
            _btnExport = StyleUi.Secondary("Export results…", (s, e) => ExportResults());
            FlowLayoutPanel bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft, Padding = new Padding(12, 6, 12, 10) };
            bottom.Controls.AddRange(new Control[] { close, _btnRun, _btnStop, _btnExport, _status, _progress });

            Controls.Add(_body);
            Controls.Add(bottom);
            FormClosing += (s, e) => { if (_running) { e.Cancel = true; _stop = true; } else SaveChoices(); };

            _txtFolder.Text = settings.BatchFolder ?? "";
            _chkSub.Checked = settings.BatchSubfolders;
            _chkImport.Checked = settings.BatchImportMissing;
            _chkUpdate.Checked = settings.BatchOverwriteFromTemplate;
            _chkMapping.Checked = settings.BatchApplyMapping;
            _chkDuplicates.Checked = settings.BatchMergeDuplicates;

            _chkPurge.Checked = settings.BatchDeleteUnused;
            _txtTemplate.Text = string.IsNullOrEmpty(templatePath) ? settings.TemplatePath ?? "" : templatePath;
            _txtMapping.Text = settings.MappingPath ?? "";
            _rbOverwrite.Checked = settings.BatchOverwrite;
            _rbFolder.Checked = !settings.BatchOverwrite;
            _txtOutput.Text = settings.BatchOutputFolder ?? "";
            if (settings.Batch != null)
            {
                var saved = settings.Batch;
                var o = saved.Options ?? new BatchOptions();
                _txtFolder.Text = settings.BatchFolder;
                _chkSub.Checked = saved.IncludeSubfolders;
                _chkImport.Checked = o.ImportMissing;
                _chkUpdate.Checked = o.OverwriteFromTemplate;
                _chkMapping.Checked = o.ApplyMapping;
                _chkDuplicates.Checked = o.MergeDuplicates;

                _chkPurge.Checked = o.DeleteUnused;
                _txtTemplate.Text = o.TemplatePath;
                _txtMapping.Text = o.MappingPath;
                _rbOverwrite.Checked = o.Overwrite;
                _rbFolder.Checked = !o.Overwrite;
                _txtOutput.Text = o.OutputFolder;
                foreach (string f in saved.Files ?? new List<string>()) AddFile(f);
            }
            else if (Directory.Exists(_txtFolder.Text)) FindFiles();
            _renameFields.SetRule(initialRule);
            _renameFields.RuleChanged += (s, e) => UpdateRule();
            _sample.TextChanged += (s, e) => UpdateExample();
            UpdateRule();
        }

        private static CheckBox Step(string text) => new CheckBox { Text = text, AutoSize = true, Margin = new Padding(3, 5, 3, 3) };

        private void UpdateRule()
        {
            bool hasRule = !_renameFields.ReadRule().IsEmpty;
            _chkRename.Enabled = hasRule;
            _chkRename.Checked = hasRule;
            UpdateExample();
        }

        private void UpdateExample()
        {
            string changed = _renameFields.ReadRule().Apply(_sample.Text, out string error);
            _example.Text = error ?? (_sample.Text + " -> " + changed);
            _example.ForeColor = error == null ? StyleUi.Muted : StyleUi.Danger;
            _example.MaximumSize = new Size(Math.Max(200, _renameFields.Width - 12), 0);
        }

        private async void MakeMapping()
        {
            if (!File.Exists(_txtTemplate.Text.Trim())) { _status.Text = "Choose the template first"; return; }
            var rows = _files.CheckedItems.Cast<ListViewItem>().ToList();
            if (rows.Count == 0) { _status.Text = "Tick the drawings first."; return; }
            foreach (var row in rows)
                for (int c = 2; c < row.SubItems.Count; c++) row.SubItems[c].Text = "";
            _running = true;
            _stop = false;
            _body.Enabled = _btnRun.Enabled = _btnExport.Enabled = false;
            _progress.Maximum = rows.Count;
            _progress.Value = 0;
            _status.Text = "Reading template styles...";
            try
            {
                await System.Threading.Tasks.Task.Delay(1); // paint before reading; all Autodesk calls stay on the host thread
                var collected = new BatchMappingCollection();
                foreach (var file in StyleBatchMapping.Read(_txtTemplate.Text.Trim(), rows.Select(r => (string)r.Tag), collected, () => _stop))
                {
                    var row = rows.First(r => string.Equals((string)r.Tag, file.File, StringComparison.OrdinalIgnoreCase));
                    row.SubItems[2].Text = file.Status;
                    row.SubItems[7].Text = file.Note;
                    _progress.Value++;
                    _status.Text = $"Read {_progress.Value}/{rows.Count}: {Path.GetFileName(file.File)}";
                    _files.Refresh(); _progress.Refresh(); _status.Refresh();
                    await System.Threading.Tasks.Task.Delay(1);
                }
                if (_stop) { _status.Text = "Mapping collection stopped."; return; }
                int skipped = collected.Files.Count(f => f.Status == "Skipped");
                _status.Text = $"{collected.Sources.Count} non-standard styles; {skipped} drawings skipped (see Note).";
                if (collected.Sources.Count == 0) return;
                // Detached names only: the collector has already closed every database.
                var template = collected.Template.Select(t => new StyleItem { Name = t.Name, CollectionKey = t.Collection }).ToList();
                using (var mapping = new FormStyleMapping(collected.Sources, template, _txtMapping.Text.Trim(), true))
                {
                    mapping.ShowDialog(this);
                    if (!string.IsNullOrEmpty(mapping.SavedMappingPath))
                    {
                        _txtMapping.Text = mapping.SavedMappingPath;
                        _chkMapping.Checked = true;
                        SaveChoices();
                    }
                }
            }
            catch (Exception ex) { _status.Text = "Could not make mapping: " + ex.Message; }
            finally
            {
                _running = false;
                _body.Enabled = _btnRun.Enabled = _btnExport.Enabled = true;
            }
        }

        private void FindFiles()
        {
            string folder = _txtFolder.Text.Trim();
            if (!Directory.Exists(folder)) { _status.Text = "Folder not found."; return; }
            try
            {
                var settings = new StyleBatchSettings { Folder = folder, IncludeSubfolders = _chkSub.Checked };
                _files.BeginUpdate();
                foreach (string f in settings.DrawingFiles()) AddFile(f);
                _status.Text = $"{_files.Items.Count} drawing(s) listed.";
            }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { _files.EndUpdate(); }
        }

        private void AddFile(string path)
        {
            path = Path.GetFullPath(path);
            if (_files.Items.Cast<ListViewItem>().Any(i => string.Equals((string)i.Tag, path, StringComparison.OrdinalIgnoreCase))) return;
            _files.Items.Add(new ListViewItem(new[] { Path.GetFileName(path), Path.GetDirectoryName(path), "", "", "", "", "", "" }) { Tag = path, Checked = true });
        }

        private void AddFiles()
        {
            using (OpenFileDialog ofd = new OpenFileDialog { Multiselect = true, Filter = "Drawings (*.dwg;*.dwt)|*.dwg;*.dwt" })
                if (ofd.ShowDialog(this) == DialogResult.OK) foreach (string f in ofd.FileNames) AddFile(f);
        }

        private void SetAll(bool value) { foreach (ListViewItem i in _files.Items) i.Checked = value; }

        private void BrowseFolder(TextBox target)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog { SelectedPath = Directory.Exists(target.Text) ? target.Text : "" })
                if (fbd.ShowDialog(this) == DialogResult.OK) target.Text = fbd.SelectedPath;
        }

        private void BrowseFile(TextBox target, string filter)
        {
            using (OpenFileDialog ofd = new OpenFileDialog { Filter = filter })
                if (ofd.ShowDialog(this) == DialogResult.OK) target.Text = ofd.FileName;
        }

        private StyleBatchSettings Choices() => new StyleBatchSettings
        {
            // The checked list is the exact run: do not re-expand Folder and include unchecked drawings.
            Files = _files.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (string)i.Tag).ToList(),
            IncludeSubfolders = _chkSub.Checked,
            Options = new BatchOptions
            {
                ImportMissing = _chkImport.Checked, OverwriteFromTemplate = _chkUpdate.Checked, ApplyMapping = _chkMapping.Checked,
                MergeDuplicates = _chkDuplicates.Checked, Rename = _chkRename.Checked, DeleteUnused = _chkPurge.Checked,
                TemplatePath = _txtTemplate.Text.Trim(), MappingPath = _txtMapping.Text.Trim(), Rule = _renameFields.ReadRule(),
                Overwrite = _rbOverwrite.Checked, OutputFolder = _txtOutput.Text.Trim()
            }
        };

        private void SaveChoices()
        {
            _settings.Batch = Choices();
            // Remember the folder picker separately from the exact checked list.
            _settings.BatchFolder = _txtFolder.Text.Trim();
            _settings.Save();
        }

        private async void Run()
        {
            StyleBatchSettings settings = Choices();
            List<ListViewItem> rows = _files.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
            BatchTargetPlan targets;
            try { targets = settings.Validate(settings.DrawingFiles()); }
            catch (Exception ex) { _status.Text = ex.Message; return; }
            BatchOptions o = settings.Options;
            string warning = o.Overwrite ? "Each drawing will be saved over (a .bak copy is kept next to it)."
                : $"Copies will be saved into {o.OutputFolder}, keeping their subfolders." + (targets.Existing > 0 ? $"\n{targets.Existing} existing copy(ies) will be replaced." : "");
            if (MessageBox.Show(this, $"Process {rows.Count} drawing(s)?\n\n{warning}", "Batch processor", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            SaveChoices();
            _running = true;
            _stop = false;
            _body.Enabled = _btnRun.Enabled = _btnExport.Enabled = false;
            _btnStop.Enabled = true;
            _progress.Maximum = rows.Count;
            _progress.Value = 0;
            foreach (ListViewItem row in rows)
                for (int c = 2; c < row.SubItems.Count; c++) row.SubItems[c].Text = "";
            int done = 0, failed = 0, skipped = 0;
            try
            {
                // No worker thread: Autodesk API calls remain on Civil 3D's main thread.
                await System.Threading.Tasks.Task.Delay(1);
                foreach (BatchFileResult r in StyleBatchOperation.Run(settings, s => { _status.Text = s; _status.Refresh(); }, () => _stop))
                {
                    ListViewItem row = rows.First(i => string.Equals((string)i.Tag, r.File, StringComparison.OrdinalIgnoreCase));
                    row.EnsureVisible();
                    Fill(row, r);
                    if (r.Status.StartsWith("Done")) done++;
                    else if (r.Status == "Skipped") skipped++;
                    else failed++;
                    _progress.Value++;
                    await System.Threading.Tasks.Task.Delay(1); // Stop and repaint between drawings
                }
                _status.Text = $"Finished: {done} done, {skipped} skipped, {failed} failed" + (_stop ? " (stopped)." : ".");
            }
            catch (Exception ex) { _status.Text = "The batch stopped: " + ex.Message; }
            finally
            {
                _running = false;
                _body.Enabled = _btnRun.Enabled = _btnExport.Enabled = true;
                _btnStop.Enabled = false;
            }
        }

        private static void Fill(ListViewItem row, BatchFileResult r)
        {
            row.SubItems[2].Text = r.Status;
            row.SubItems[3].Text = r.Imported.ToString();
            row.SubItems[4].Text = r.Merged.ToString();
            row.SubItems[5].Text = r.Renamed.ToString();
            row.SubItems[6].Text = r.Deleted.ToString();
            row.SubItems[7].Text = r.Note;
            row.ForeColor = r.Status.StartsWith("Failed") ? StyleUi.Danger : r.Status == "Done with problems" ? StyleUi.Danger : r.Status == "Skipped" ? StyleUi.Muted : StyleUi.Text;
        }

        private void ExportResults()
        {
            using (SaveFileDialog sfd = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "StyleBatch_Results.csv" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                StringBuilder sb = new StringBuilder("Drawing,Folder,Result,Imported,Merged,Renamed,Deleted,Note\r\n");
                foreach (ListViewItem i in _files.Items)
                    sb.AppendLine(string.Join(",", i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => BatchFileResult.CsvCell(s.Text))));
                try { File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true)); }
                catch (IOException ex) { MessageBox.Show(this, ex.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }
    }
}
