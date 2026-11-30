using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Color = System.Drawing.Color;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>
    /// Model check picker (2026-11-30, your request): tick models in the NWF (or add a file from anywhere), and the network whose
    /// tests they should go through. Run Clash Tests makes and runs the tests.
    /// </summary>
    internal sealed class FormModelCheck : Form
    {
        private static readonly Color Ink = Color.FromArgb(15, 23, 42), Muted = Color.FromArgb(100, 116, 139), Accent = Color.FromArgb(37, 99, 235);
        private readonly Document _doc;
        private readonly TextBox _filter = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
        private readonly CheckedListBox _models = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        private readonly ComboBox _network = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Label _note = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 6, 0, 0) };
        private List<Model> _all = new List<Model>();
        private readonly HashSet<string> _ticked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public List<Model> Chosen { get; private set; } = new List<Model>();
        public string NetworkName => _network.SelectedItem as string ?? "";

        private sealed class Item
        {
            public Model Model;
            public override string ToString() => Path.GetFileName(Model.FileName ?? "");
            public string Key => Full(Model.FileName);
        }

        public FormModelCheck(Document doc, IEnumerable<string> networks, string lastNetwork)
        {
            _doc = doc;
            Text = "Check models";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(640, 560);
            MinimumSize = new Size(520, 420);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < 7; i++) t.RowStyles.Add(new RowStyle(i == 3 ? SizeType.Percent : SizeType.AutoSize, 100));
            Label Head(string s) => new Label { Text = s, AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 8, 0, 4) };

            var h1 = Head("1   Models to check (tick one or more)"); t.Controls.Add(h1, 0, 0); t.SetColumnSpan(h1, 2);
            t.Controls.Add(new Label { Text = "Filter", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 2, 0, 2) }, 0, 1);
            t.Controls.Add(_filter, 0, 2);
            var browse = new Button { Text = "Browse for a file…", AutoSize = true, Margin = new Padding(8, 0, 0, 6) };
            browse.Click += (s, e) => Browse();
            t.Controls.Add(browse, 1, 2);
            t.Controls.Add(_models, 0, 3); t.SetColumnSpan(_models, 2);
            var h2 = Head("2   Test them like this network (its tests, against everything it is tested against)"); t.Controls.Add(h2, 0, 4); t.SetColumnSpan(h2, 2);
            t.Controls.Add(_network, 0, 5); t.SetColumnSpan(_network, 2);

            var ok = new Button { Text = "Check", AutoSize = true, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(14, 4, 14, 4), Margin = new Padding(0, 12, 8, 0) };
            ok.FlatAppearance.BorderSize = 0;
            ok.Click += (s, e) => Done();
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel, Margin = new Padding(0, 12, 0, 0) };
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel); buttons.Controls.Add(_note);
            t.Controls.Add(buttons, 0, 6); t.SetColumnSpan(buttons, 2);
            Controls.Add(t);
            AcceptButton = ok; CancelButton = cancel;

            foreach (string n in networks) _network.Items.Add(n);
            int last = _network.Items.IndexOf(lastNetwork ?? "");
            if (_network.Items.Count > 0) _network.SelectedIndex = last >= 0 ? last : 0;
            _filter.TextChanged += (s, e) => FillList();
            _models.ItemCheck += (s, e) =>
            {
                string key = ((Item)_models.Items[e.Index]).Key;   // by full path: two files of one name are two models (review finding)
                if (e.NewValue == CheckState.Checked) _ticked.Add(key); else _ticked.Remove(key);
                BeginInvoke((Action)(() => _note.Text = $"{_ticked.Count} model(s) ticked"));
            };
            Reload();
        }

        private static string Full(string path) { try { return Path.GetFullPath(path ?? ""); } catch (Exception) { return path ?? ""; } }

        private void Reload() { _all = MatrixEngine.TopModels(_doc); FillList(); }

        private void FillList()
        {
            string q = _filter.Text.Trim();
            _models.BeginUpdate();
            _models.Items.Clear();
            foreach (Model m in _all)
            {
                string name = Path.GetFileName(m.FileName ?? "");
                if (q.Length > 0 && !C3DProTools.Shared.WordSearch.Matches(name, q)) continue;
                _models.Items.Add(new Item { Model = m }, _ticked.Contains(Full(m.FileName)));
            }
            _models.EndUpdate();
        }

        /// <summary>A model file from anywhere (also outside the project folders): appended to the NWF, then ticked.</summary>
        private void Browse()
        {
            using (var d = new OpenFileDialog { Title = "Model to check", Filter = "Models|*.nwc;*.nwd;*.dwg;*.dxf;*.ifc;*.rvt;*.dgn;*.fbx;*.3ds|All files|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string name = Path.GetFileName(d.FileName);
                bool already = _all.Any(m => string.Equals(Path.GetFullPath(m.FileName ?? ""), Path.GetFullPath(d.FileName), StringComparison.OrdinalIgnoreCase));
                if (!already)
                {
                    UseWaitCursor = true;
                    try { if (!_doc.TryAppendFile(d.FileName)) { _note.Text = "Navisworks could not open " + name; return; } }
                    finally { UseWaitCursor = false; }
                }
                _ticked.Add(Full(d.FileName));
                _filter.Text = "";
                Reload();
                _note.Text = (already ? name + " is already in the model; ticked." : name + " added to the model and ticked.") + $"  {_ticked.Count} model(s) ticked";
            }
        }

        private void Done()
        {
            Chosen = _all.Where(m => _ticked.Contains(Full(m.FileName))).ToList();
            if (Chosen.Count == 0) { _note.Text = "Tick at least one model."; return; }
            if (NetworkName.Length == 0) { _note.Text = "This model has no network tests to copy. Set up or create the tests first."; return; }
            DialogResult = DialogResult.OK;
        }
    }
}
