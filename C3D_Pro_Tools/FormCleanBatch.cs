using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using Label = System.Windows.Forms.Label;

namespace C3DProTools
{
    /// <summary>
    /// Batch Clean Up (2026-11-28, the user: "start batch Clean Up"): the Drawing Cleaner on many drawings without opening them.
    /// Every drawing gets a cleaned copy in the output folder; the originals are never written. Fills a
    /// <see cref="CleanBatchSettings"/> and shows one result per drawing; the work is <see cref="CleanBatchOperation"/>.
    /// </summary>
    internal sealed class FormCleanBatch : Form
    {
        private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "C3DProTools", "CleanBatch.json");

        private readonly TextBox _txtFolder = StyleUi.Box("Folder with drawings");
        private readonly CheckBox _chkSub = new CheckBox { Text = "Include subfolders", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        private readonly ListView _files = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, BorderStyle = BorderStyle.None, ShowItemToolTips = true };
        private readonly CheckBox _corridors = Opt("Corridors and assemblies"), _surfaces = Opt("Surfaces"), _alignments = Opt("Alignments, profiles, views and frames"),
            _cogo = Opt("COGO points and point groups"), _featureLines = Opt("Feature lines, gradings and sites"), _parcels = Opt("Parcels and catchments"),
            _labels = Opt("Civil 3D labels and tables"), _annotations = Opt("CAD texts, dimensions, leaders and tables"), _blocks = Opt("Blocks, images and PDFs"),
            _cad = Opt("CAD lines, hatches and solids"), _sheets = Opt("Sheets (paper space layouts)"), _purge = Opt("Purge everything unused afterwards");
        private readonly ComboBox _xrefs = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        private readonly ComboBox _dataRefs = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        private readonly TextBox _gravity = StyleUi.Box("Gravity networks to delete, ; between (empty: keep all)");
        private readonly TextBox _pressure = StyleUi.Box("Pressure networks to delete, ; between (empty: keep all)");
        private readonly TextBox _txtOutput = StyleUi.Box("Output folder (required)");
        private readonly TextBox _txtSuffix = StyleUi.Box("Added to each name, e.g. _clean");
        private readonly ProgressBar _progress = new ProgressBar { Width = 260, Height = 18, Margin = new Padding(3, 10, 3, 3) };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = StyleUi.Muted, Margin = new Padding(3, 10, 3, 3) };
        private readonly Button _btnRun, _btnStop;
        private readonly TableLayoutPanel _body;
        private bool _stop, _running;

        private static readonly (string text, string value)[] XrefChoices =
            { ("Keep attached", "Keep"), ("Detach unreferenced", "DetachUnreferenced"), ("Detach all", "DetachAll"), ("Bind (insert)", "Bind") };
        private static readonly (string text, string value)[] DataRefChoices =
            { ("Leave as they are", "Leave"), ("Strip (delete references)", "Strip") };

        /// <param name="fromWindow">The options ticked in the Drawing Cleaner window; null opens with the last batch's.</param>
        public FormCleanBatch(CleanBatchOptions fromWindow)
        {
            Text = "Drawing Cleaner - Batch Clean Up";
            Font = StyleUi.Base;
            BackColor = StyleUi.Surface;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1280, 820);
            MinimumSize = new Size(1100, 640);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            // Drawings card (same as the Style Manager batch)
            _files.Columns.Add("Drawing", 200);
            _files.Columns.Add("Folder", 110);
            _files.Columns.Add("Result", 90);
            _files.Columns.Add("Deleted", 58, HorizontalAlignment.Right);
            _files.Columns.Add("Sheets", 50, HorizontalAlignment.Right);
            _files.Columns.Add("Purged", 56, HorizontalAlignment.Right);
            _files.Columns.Add("MB", 72, HorizontalAlignment.Right);
            _files.Columns.Add("Note", 200);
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
                StyleUi.Secondary("Add files…", (s, e) => AddFiles()),
                StyleUi.Secondary("Remove ticked", (s, e) => RemoveTicked())));
            drawingsBody.Controls.Add(pick);
            StyleCard drawings = new StyleCard("Drawings", "Each gets a cleaned copy; the drawing itself is never changed. Drawings open in Civil 3D are skipped.", drawingsBody);

            // What to remove
            foreach (var c in XrefChoices) _xrefs.Items.Add(c.text);
            foreach (var c in DataRefChoices) _dataRefs.Items.Add(c.text);
            var steps = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            steps.Controls.Add(StyleUi.Row(
                StyleUi.Secondary("Keep networks only", (s, e) => NetworksOnly()),
                StyleUi.Secondary("Tick all", (s, e) => SetOptions(true)),
                StyleUi.Secondary("Clear", (s, e) => SetOptions(false))));
            foreach (CheckBox c in Options()) steps.Controls.Add(c);
            var refs = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            refs.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            refs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            refs.Controls.Add(StyleUi.Caption("Xrefs"), 0, 0); refs.Controls.Add(_xrefs, 1, 0);
            refs.Controls.Add(StyleUi.Caption("Data shortcuts"), 0, 1); refs.Controls.Add(_dataRefs, 1, 1);
            refs.Controls.Add(StyleUi.Caption("Delete gravity networks"), 0, 2); refs.Controls.Add(_gravity, 1, 2);
            refs.Controls.Add(StyleUi.Caption("Delete pressure networks"), 0, 3); refs.Controls.Add(_pressure, 1, 3);
            steps.Controls.Add(refs);
            Panel stepsBody = new Panel { AutoScroll = true };
            stepsBody.Controls.Add(steps);
            StyleCard stepCard = new StyleCard("Remove from every drawing", "Started from what is ticked in the Drawing Cleaner window.", stepsBody);

            // Output
            TableLayoutPanel output = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
            output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            output.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            output.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            output.Controls.Add(StyleUi.Caption("Save copies into"), 0, 0);
            output.Controls.Add(_txtOutput, 1, 0);
            output.Controls.Add(StyleUi.Secondary("Browse…", (s, e) => BrowseFolder(_txtOutput)), 2, 0);
            output.Controls.Add(StyleUi.Caption("Name ending"), 0, 1);
            output.Controls.Add(_txtSuffix, 1, 1);
            StyleCard outCard = new StyleCard("Cleaned copies", "The originals stay as they are.", output);

            TableLayoutPanel right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
            right.Controls.Add(stepCard, 0, 0);
            right.Controls.Add(outCard, 0, 1);

            _body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(6) };
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            _body.Controls.Add(drawings, 0, 0);
            _body.Controls.Add(right, 1, 0);

            _btnRun = StyleUi.Primary("Clean the ticked drawings", (s, e) => Run());
            _btnStop = StyleUi.Secondary("Stop after this drawing", (s, e) => _stop = true);
            _btnStop.Enabled = false;
            Button close = StyleUi.Secondary("Close", (s, e) => Close());
            FlowLayoutPanel bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft, Padding = new Padding(12, 6, 12, 10) };
            bottom.Controls.AddRange(new Control[] { close, _btnRun, _btnStop, _status, _progress });

            Controls.Add(_body);
            Controls.Add(bottom);
            FormClosing += (s, e) => { if (_running) { e.Cancel = true; _stop = true; } else SaveChoices(); };

            CleanBatchSettings last = LoadChoices();
            _txtFolder.Text = last?.Folder ?? "";
            _chkSub.Checked = last?.IncludeSubfolders ?? false;
            _txtOutput.Text = last?.OutputFolder ?? "";
            _txtSuffix.Text = last?.Suffix ?? "_clean";
            foreach (string f in last?.Files ?? new List<string>()) if (File.Exists(f)) AddFile(f);
            ShowOptions(fromWindow ?? last?.Options ?? new CleanBatchOptions());
        }

        private static CheckBox Opt(string text) => new CheckBox { Text = text, AutoSize = true, Margin = new Padding(3, 2, 3, 0) };
        private IEnumerable<CheckBox> Options() => new[] { _corridors, _surfaces, _alignments, _cogo, _featureLines, _parcels, _labels, _annotations, _blocks, _cad, _sheets, _purge };

        private void ShowOptions(CleanBatchOptions o)
        {
            _corridors.Checked = o.Corridors; _surfaces.Checked = o.Surfaces; _alignments.Checked = o.Alignments; _cogo.Checked = o.CogoPoints;
            _featureLines.Checked = o.FeatureLines; _parcels.Checked = o.Parcels; _labels.Checked = o.LabelsTables; _annotations.Checked = o.Annotations;
            _blocks.Checked = o.Blocks; _cad.Checked = o.CadGeometry; _sheets.Checked = o.Sheets; _purge.Checked = o.DeepPurge;
            _xrefs.SelectedIndex = Math.Max(0, Array.FindIndex(XrefChoices, c => c.value.Equals(o.Xrefs, StringComparison.OrdinalIgnoreCase)));
            _dataRefs.SelectedIndex = Math.Max(0, Array.FindIndex(DataRefChoices, c => c.value.Equals(o.DataReferences, StringComparison.OrdinalIgnoreCase)));
            _gravity.Text = string.Join("; ", o.GravityNetworks ?? new List<string>());
            _pressure.Text = string.Join("; ", o.PressureNetworks ?? new List<string>());
        }

        private CleanBatchOptions ReadOptions() => new CleanBatchOptions
        {
            Corridors = _corridors.Checked, Surfaces = _surfaces.Checked, Alignments = _alignments.Checked, CogoPoints = _cogo.Checked,
            FeatureLines = _featureLines.Checked, Parcels = _parcels.Checked, LabelsTables = _labels.Checked, Annotations = _annotations.Checked,
            Blocks = _blocks.Checked, CadGeometry = _cad.Checked, Sheets = _sheets.Checked, DeepPurge = _purge.Checked,
            Xrefs = XrefChoices[Math.Max(0, _xrefs.SelectedIndex)].value, DataReferences = DataRefChoices[Math.Max(0, _dataRefs.SelectedIndex)].value,
            GravityNetworks = Names(_gravity.Text), PressureNetworks = Names(_pressure.Text),
        };

        private static List<string> Names(string text) =>
            (text ?? "").Split(';').Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Same as the Drawing Cleaner's "Keep networks only": everything else goes, xrefs detached.</summary>
        private void NetworksOnly()
        {
            SetOptions(true);
            _xrefs.SelectedIndex = Array.FindIndex(XrefChoices, c => c.value == "DetachAll");
            _gravity.Text = ""; _pressure.Text = "";
        }

        private void SetOptions(bool value)
        {
            foreach (CheckBox c in Options()) c.Checked = value;
            if (value) return;
            // Clear means nothing is removed but the purge: networks, xrefs and data shortcuts too (review finding).
            _purge.Checked = true;
            _xrefs.SelectedIndex = 0; _dataRefs.SelectedIndex = 0;
            _gravity.Text = ""; _pressure.Text = "";
        }

        /// <summary>Everything the run will remove, for the confirmation (ticked kinds, networks, xrefs, data shortcuts).</summary>
        private string RemovedText(CleanBatchOptions o)
        {
            var parts = Options().Where(c => c.Checked && c != _purge).Select(c => c.Text.ToLowerInvariant()).ToList();
            if (o.GravityNetworks.Count > 0) parts.Add("gravity networks " + string.Join(", ", o.GravityNetworks));
            if (o.PressureNetworks.Count > 0) parts.Add("pressure networks " + string.Join(", ", o.PressureNetworks));
            if (o.Xrefs != "Keep") parts.Add("xrefs: " + XrefChoices.First(c => c.value == o.Xrefs).text.ToLowerInvariant());
            if (o.DataReferences != "Leave") parts.Add("data shortcuts: " + DataRefChoices.First(c => c.value == o.DataReferences).text.ToLowerInvariant());
            return parts.Count == 0 ? "nothing (purge only)" : string.Join(", ", parts);
        }

        private CleanBatchSettings Choices() => new CleanBatchSettings
        {
            // The ticked list is the exact run.
            Files = _files.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (string)i.Tag).ToList(),
            Folder = _txtFolder.Text.Trim(), IncludeSubfolders = _chkSub.Checked,
            OutputFolder = _txtOutput.Text.Trim(), Suffix = _txtSuffix.Text.Trim(), Options = ReadOptions(),
        };

        // ---- remembered choices (per user; a missing or broken file just starts empty) ----

        private static CleanBatchSettings LoadChoices()
        {
            try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<CleanBatchSettings>(File.ReadAllText(SettingsPath)) : null; }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { return null; }
        }

        private void SaveChoices()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Choices(), new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        // ---- drawings list ----

        private void FindFiles()
        {
            string folder = _txtFolder.Text.Trim();
            if (!Directory.Exists(folder)) { _status.Text = "Folder not found."; return; }
            try
            {
                _files.BeginUpdate();
                foreach (string f in CleanBatchOperation.DrawingFiles(new CleanBatchSettings { Folder = folder, IncludeSubfolders = _chkSub.Checked })) AddFile(f);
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
            using (OpenFileDialog ofd = new OpenFileDialog { Multiselect = true, Filter = "Drawings (*.dwg)|*.dwg" })
                if (ofd.ShowDialog(this) == DialogResult.OK) foreach (string f in ofd.FileNames) AddFile(f);
        }

        private void RemoveTicked() { foreach (ListViewItem i in _files.CheckedItems.Cast<ListViewItem>().ToList()) _files.Items.Remove(i); }

        private void SetAll(bool value) { foreach (ListViewItem i in _files.Items) i.Checked = value; }

        private void BrowseFolder(TextBox target)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog { SelectedPath = Directory.Exists(target.Text) ? target.Text : "" })
                if (fbd.ShowDialog(this) == DialogResult.OK) target.Text = fbd.SelectedPath;
        }

        // ---- run ----

        private async void Run()
        {
            if (_running) return;
            CleanBatchSettings settings = Choices();
            // The ticked list is the whole run: the engine would add every drawing of Folder again, unticked ones too.
            settings.Folder = ""; settings.IncludeSubfolders = false;
            List<ListViewItem> rows = _files.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
            if (rows.Count == 0) { _status.Text = "Tick the drawings to clean."; return; }
            string why;
            try { why = CleanBatchOperation.Validate(settings, settings.Files); }
            catch (Exception ex) { why = ex.Message; }
            if (why != null) { _status.Text = why; MessageBox.Show(this, why, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (MessageBox.Show(this, $"Clean {rows.Count} drawing(s)?\n\nRemoved from each copy: {RemovedText(settings.Options)}." +
                    $"\n\nCleaned copies go into {settings.OutputFolder}. The original drawings are not changed.",
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            SaveChoices();
            _running = true; _stop = false;
            _body.Enabled = _btnRun.Enabled = false; _btnStop.Enabled = true;
            _progress.Maximum = rows.Count; _progress.Value = 0;
            foreach (ListViewItem row in rows) for (int c = 2; c < row.SubItems.Count; c++) row.SubItems[c].Text = "";
            int done = 0, problems = 0, skipped = 0, failed = 0;
            try
            {
                await System.Threading.Tasks.Task.Delay(1); // paint first; every Autodesk call stays on this (the host) thread
                foreach (CleanBatchResult r in CleanBatchOperation.Run(settings, s => { _status.Text = s; _status.Refresh(); }, () => _stop))
                {
                    ListViewItem row = rows.FirstOrDefault(i => string.Equals((string)i.Tag, r.File, StringComparison.OrdinalIgnoreCase));
                    if (row != null)
                    {
                        row.SubItems[2].Text = r.Status.StartsWith("Failed", StringComparison.Ordinal) ? "Failed" : r.Status;
                        row.SubItems[3].Text = r.Deleted.ToString();
                        row.SubItems[4].Text = r.SheetsRemoved.ToString();
                        row.SubItems[5].Text = r.Purged.ToString();
                        row.SubItems[6].Text = r.BytesAfter > 0 ? $"{r.BytesBefore / 1048576.0:0.#} > {r.BytesAfter / 1048576.0:0.#}" : "";
                        string note = r.Status.StartsWith("Failed", StringComparison.Ordinal) ? r.Status.Substring(7).Trim() + " " + r.Note : r.Note;
                        // The engine lists every object it could not delete; the row shows the start, the tooltip a bit more.
                        row.SubItems[7].Text = note.Length > 300 ? note.Substring(0, 300) + "…" : note;
                        row.ToolTipText = note.Length > 2000 ? note.Substring(0, 2000) + "…" : note;
                        row.ForeColor = r.Status.StartsWith("Failed", StringComparison.Ordinal) ? StyleUi.Danger : r.Status == "Skipped" ? StyleUi.Muted : r.Status == "Done" ? ForeColor : Color.DarkOrange;
                        row.EnsureVisible();
                    }
                    if (r.Status == "Done") done++; else if (r.Status == "Skipped") skipped++; else if (r.Status.StartsWith("Failed", StringComparison.Ordinal)) failed++; else problems++;
                    _progress.Value = Math.Min(_progress.Maximum, _progress.Value + 1);
                    _files.Refresh(); _progress.Refresh();
                    await System.Threading.Tasks.Task.Delay(1);
                }
                _status.Text = (_stop ? "Stopped. " : "") + $"{done} cleaned, {problems} with objects not deleted, {skipped} skipped, {failed} failed. Copies in {settings.OutputFolder}.";
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Batch Clean Up stopped", ex);
                _status.Text = "The batch stopped: " + ex.Message;
            }
            finally
            {
                _running = false;
                _body.Enabled = _btnRun.Enabled = true; _btnStop.Enabled = false;
            }
        }
    }
}
