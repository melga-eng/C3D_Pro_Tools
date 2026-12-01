using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Plugins;
using NavisApp = Autodesk.Navisworks.Api.Application;
using Color = System.Drawing.Color;
using View = System.Windows.Forms.View;

namespace C3DProTools.Navis
{
    /// <summary>
    /// Clash Grouper (Add-ins tab): the window. With arguments it runs without one (for background tests):
    /// "group", tests ("*" or names joined by |), statuses ("New,Active,Reviewed"), connect gap m, largest span m, main side
    /// ("1" or "2"), report file.
    /// </summary>
#if !FIXTURE   // the background test compiles this window without registering a second Clash Grouper add-in
    [Plugin("C3DProTools.ClashGrouper", "C3DPro", DisplayName = "Clash Grouper", ToolTip = "Group clashes by connected elements, area and status")]
    // Not on the Add-ins tab (the C3D Pro tab opens the window); kept as an add-in so background tests can run it with arguments.
    [AddInPlugin(AddInLocation.None)]
#endif
    public class ClashGrouperCommand : AddInPlugin
    {
        private static FormClashGrouper _form;

        public override int Execute(params string[] args)
        {
            Document doc = NavisApp.ActiveDocument;
            if (args != null && args.Length >= 7 && args[0] == "group")
            {
                var o = new GroupingOptions
                {
                    Statuses = new HashSet<string>(args[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase),
                    ConnectGap = double.Parse(args[3], CultureInfo.InvariantCulture),
                    MaxSpan = double.Parse(args[4], CultureInfo.InvariantCulture),
                };
                var names = new HashSet<string>(args[1].Split('|'), StringComparer.OrdinalIgnoreCase);
                var runs = new List<TestGrouping>();
                foreach (ClashTest t in ClashGrouperEngine.Tests(doc).ToList())
                {
                    if (!names.Contains("*") && !names.Contains(t.DisplayName)) continue;
                    try { runs.Add(ClashGrouperEngine.Group(doc, t, args[5] != "2", o)); }
                    catch (Exception ex) { runs.Add(new TestGrouping { Test = t.DisplayName, Error = ex.Message }); }
                }
                File.WriteAllText(args[6], ClashGrouperEngine.Describe(runs), Encoding.UTF8);
                return 0;
            }
            // "run", test: runs the clash test again (background tests on a model whose files changed).
            if (args != null && args.Length >= 2 && args[0] == "run")
            {
                ClashTest t = ClashGrouperEngine.Tests(doc).FirstOrDefault(x => x.DisplayName == args[1]);
                if (t != null) doc.GetClash().TestsData.TestsRunTest(t);
                return 0;
            }
            // "send", test, group names joined by | ("*" = every group), main side "1"/"2", file: Send to Civil 3D (the clash
            // package), copied to the file for background tests.
            if (args != null && args.Length >= 5 && args[0] == "send")
            {
                ClashTest t = ClashGrouperEngine.Tests(doc).FirstOrDefault(x => x.DisplayName == args[1]);
                if (t == null) { File.WriteAllText(args[4], "no test " + args[1]); return 1; }
                List<string> names = args[2] == "*" ? t.Children.OfType<GroupItem>().Select(g => g.DisplayName).ToList() : args[2].Split('|').ToList();
                ClashGrouperEngine.Send(doc, t, names, args[3] != "2");
                File.Copy(NavisLink.NavisClashPackage.Path, args[4], true);
                return 0;
            }
            ShowWindow();
            return 0;
        }

        /// <summary>Opens (or brings back) the Clash Grouper window.</summary>
        public static void ShowWindow()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null || doc.IsClear) { MessageBox.Show("Open a model with clash tests first.", "Clash Grouper"); return; }
            if (_form == null || _form.IsDisposed) _form = new FormClashGrouper();
            _form.Show();
            _form.Activate();
            _form.Fill();
        }
    }

    /// <summary>
    /// The Clash Grouper window, two steps side by side: 1 group the ticked clash tests, 2 review a test's groups and clashes,
    /// select their items or send them to Civil 3D. Every row is sized by the layout, so nothing is cut off at any window size.
    /// </summary>
    internal sealed class FormClashGrouper : Form
    {
        private static readonly Color Ink = Color.FromArgb(15, 23, 42), Muted = Color.FromArgb(100, 116, 139), Line = Color.FromArgb(226, 232, 240);
        private static readonly Color Band = Color.FromArgb(30, 41, 59), Accent = Color.FromArgb(37, 99, 235), Page = Color.FromArgb(248, 250, 252);

        private readonly CheckedListBox _tests = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        private readonly TextBox _search = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 6) };
        private readonly CheckBox _onlyClashes = new CheckBox { Text = "Only tests with clashes", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 0, 6) };
        private readonly Label _testsCount = new Label { AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(0, 4, 0, 0) };
        private readonly List<TestItem> _all = new List<TestItem>();
        private readonly HashSet<Guid> _ticked = new HashSet<Guid>();   // by test id: two tests may share a name (review finding)
        private bool _showing;
        private readonly List<CheckBox> _statuses = new List<CheckBox>();
        private readonly RadioButton _item1 = new RadioButton { Text = "Item 1", AutoSize = true, Checked = true }, _item2 = new RadioButton { Text = "Item 2", AutoSize = true };
        private readonly NumericUpDown _gap = Number(1), _span = Number(25);
        private readonly ComboBox _groupTest = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, MaxDropDownItems = 25 };
        // Review: which tests the "Clash test" list offers (2026-11-30).
        private readonly TextBox _tFind = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 4) };
        private readonly ComboBox _tNetwork = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 4) };
        private readonly ComboBox _tArea = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 10, 4) };
        private readonly ComboBox _tModels = new ComboBox { Width = 75, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 10, 4) };
        private readonly ComboBox _tType = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 10, 4) };
        // Wet / Dry / Other partner (2026-12-01), read from the test name as NWC Organizer and Run Clash Tests do.
        private readonly ComboBox _tKind = new ComboBox { Width = 70, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 10, 4) };
        private readonly CheckBox _tWith = new CheckBox { Text = "With clashes only", AutoSize = true, Checked = true, Margin = new Padding(0, 3, 0, 4) };
        private readonly Label _tCount = new Label { AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139) };
        private const string AnyChoice = "All";
        private readonly ListView _groups = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.FixedSingle };
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoSize = false, ForeColor = Ink, Padding = new Padding(10, 6, 10, 6), BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        // Review filters and the rows of the test shown (2026-11-30).
        private readonly TextBox _find = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 4) };
        private readonly ComboBox _otherModel = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 4) };
        private readonly List<CheckBox> _reviewStatuses = new List<CheckBox>();
        private readonly NumericUpDown _minClashes = new NumericUpDown { Minimum = 0, Maximum = 100000, Width = 60, TextAlign = HorizontalAlignment.Right, Margin = new Padding(0, 0, 4, 4) };
        private readonly NumericUpDown _minDepth = new NumericUpDown { Minimum = 0, Maximum = 100000, Width = 70, TextAlign = HorizontalAlignment.Right, Margin = new Padding(0, 0, 4, 4) };
        private readonly Label _shownCount = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 0, 0, 4) };
        private List<ReviewRow> _rows = new List<ReviewRow>();
        private readonly HashSet<Guid> _tickedRows = new HashSet<Guid>();   // by id: two rows may share a name (review finding)
        private int _sortColumn = -1;
        private bool _sortAscending = true, _filling;
        private const string AnyModel = "(any model)";

        public FormClashGrouper()
        {
            Text = "Clash Grouper";
            FormClosing += (s, e) => { if (_grouping) e.Cancel = true; };   // press Cancel on the progress bar first
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9f);
            BackColor = Page;
            ClientSize = new Size(1280, 800);   // wider for the review columns (2026-11-30)
            MinimumSize = new Size(900, 740);   // the test list keeps at least ~8 rows
            StartPosition = FormStartPosition.CenterScreen;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(0), Margin = new Padding(0) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));   // review gets more room for its columns (2026-11-30)
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));

            Control header = Header();
            root.Controls.Add(header, 0, 0);
            root.SetColumnSpan(header, 2);
            root.Controls.Add(GroupStep(), 0, 1);
            root.Controls.Add(ReviewStep(), 1, 1);
            var foot = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 10) };
            foot.Controls.Add(_status);
            root.Controls.Add(foot, 0, 2);
            root.SetColumnSpan(foot, 2);
            Controls.Add(root);
            Say("Tick the clash tests on the left and press Group. Then pick a test on the right to review its groups and send them to Civil 3D.");
        }

        // ---------- layout ----------

        private static NumericUpDown Number(decimal value) =>
            new NumericUpDown { Value = value, Minimum = 0, Maximum = 10000, DecimalPlaces = 1, Increment = 0.5m, Width = 80, TextAlign = HorizontalAlignment.Right };

        private Control Header()
        {
            var band = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Band, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0) };
            band.Controls.Add(new Label { Text = "Clash Grouper", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 14f), Margin = new Padding(0) });
            band.Controls.Add(new Label
            {
                Text = "Groups clashes whose main-side elements touch, per status and area. Send the other side's items to Civil 3D with a revision cloud per group.",
                AutoSize = true, MaximumSize = new Size(980, 0), ForeColor = Color.FromArgb(203, 213, 225), Margin = new Padding(0, 4, 0, 0)
            });
            return band;
        }

        /// <summary>A step card: a numbered title, a one-line hint and the content filling the rest.</summary>
        private static TableLayoutPanel Card(string number, string title, string hint, out Panel body)
        {
            var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.White, Margin = new Padding(12, 12, 6, 6), Padding = new Padding(14, 12, 14, 12) };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // fit the card, never grow past it
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.Paint += (s, e) => { using (var p = new Pen(Line)) e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1); };
            card.Controls.Add(new Label { Text = $"{number}   {title}", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 11.5f), Margin = new Padding(0) }, 0, 0);
            var hintLabel = new Label { Text = hint, AutoSize = true, ForeColor = Muted, MaximumSize = new Size(600, 0), Margin = new Padding(0, 2, 0, 8) };
            card.Resize += (s, e) => hintLabel.MaximumSize = new Size(Math.Max(100, card.ClientSize.Width - card.Padding.Horizontal), 0);   // wraps to the card
            card.Controls.Add(hintLabel, 0, 1);
            body = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            card.Controls.Add(body, 0, 2);
            return card;
        }

        private static Label Caption(string text) => new Label { Text = text, AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 10, 0, 4) };

        private static Button Primary(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0, 6, 8, 0), Font = new Font("Segoe UI Semibold", 9.5f) };
            b.FlatAppearance.BorderSize = 0;
            b.Click += click;
            return b;
        }

        private static Button Secondary(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, BackColor = Color.White, ForeColor = Ink, FlatStyle = FlatStyle.Flat, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0, 6, 6, 0) };
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.Click += click;
            return b;
        }

        private static LinkLabel Link(string text, Action click)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, LinkColor = Accent, Margin = new Padding(0, 0, 12, 0) };
            l.LinkClicked += (s, e) => click();
            return l;
        }

        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var f = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            f.Controls.AddRange(controls);
            return f;
        }

        private Control GroupStep()
        {
            TableLayoutPanel card = Card("1", "Group clashes", "Old groups in the ticked tests are discarded and the clashes regrouped.", out Panel body);
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < 6; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var testsHead = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
            testsHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            testsHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Label testsCaption = Caption("Clash tests");
            testsCaption.Margin = new Padding(0, 0, 0, 4);
            testsHead.Controls.Add(testsCaption, 0, 0);
            FlowLayoutPanel links = Row(Link("Tick shown", () => TickTests(true)), Link("Untick shown", () => TickTests(false)), Link("Untick all", ClearTicks));
            links.WrapContents = false;   // a wrapping row in an auto-size column is cut off, not wrapped
            testsHead.Controls.Add(links, 1, 0);
            t.Controls.Add(testsHead);

            // Search: words all in the name, "-word" leaves out, "*" inside a word (ClashGrouping.TestMatches).
            var find = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
            find.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            find.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            find.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            find.Controls.Add(new Label { Text = "Search", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink, Margin = new Padding(0, 0, 8, 6) }, 0, 0);
            find.Controls.Add(_search, 1, 0);
            find.Controls.Add(_onlyClashes, 2, 0);
            t.Controls.Add(find);
            var tip = new ToolTip();
            tip.SetToolTip(_search, "Words in any order: \"mv dry\".  Leave out: \"dry -lv\".  Wildcard: \"B_*AGL\".  Esc clears.");
            _search.TextChanged += (s, e) => ShowTests();
            _search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _search.Clear(); e.SuppressKeyPress = true; } };
            _onlyClashes.CheckedChanged += (s, e) => ShowTests();
            _tests.ItemCheck += (s, e) =>
            {
                if (_showing) return;
                Guid id = ((TestItem)_tests.Items[e.Index]).Id;
                if (e.NewValue == CheckState.Checked) _ticked.Add(id); else _ticked.Remove(id);
                BeginInvoke((Action)ShowCount);
            };
            t.Controls.Add(_tests);
            t.Controls.Add(_testsCount);

            t.Controls.Add(Caption("Statuses to group (each status on its own)"));
            var statuses = Row();
            foreach (string s in new[] { "New", "Active", "Reviewed", "Approved", "Resolved" })
            {
                var c = new CheckBox { Text = s, AutoSize = true, Checked = s == "New" || s == "Active" || s == "Reviewed", Margin = new Padding(0, 0, 12, 2) };
                _statuses.Add(c);
                statuses.Controls.Add(c);
            }
            t.Controls.Add(statuses);

            var rules = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 10, 0, 0) };
            rules.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rules.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rules.Controls.Add(new Label { Text = "Main side (the network you change)", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink }, 0, 0);
            _item1.Margin = new Padding(0, 3, 10, 3); _item2.Margin = new Padding(0, 3, 0, 3);
            _item1.CheckedChanged += (s, e) => FillGroups();   // main and other side swap in the review columns
            FlowLayoutPanel sides = Row(_item1, _item2);
            sides.WrapContents = false;
            rules.Controls.Add(sides, 1, 0);
            rules.Controls.Add(new Label { Text = "Elements touching within (m)", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink }, 0, 1);
            rules.Controls.Add(_gap, 1, 1);
            rules.Controls.Add(new Label { Text = "Largest span of a group (m)", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink }, 0, 2);
            rules.Controls.Add(_span, 1, 2);
            t.Controls.Add(rules);

            t.Controls.Add(Row(Primary("Group ticked tests", (s, e) => RunGroup()), Secondary("Undo last grouping", (s, e) => RunUndo())));
            body.Controls.Add(t);
            return card;
        }

        private Control ReviewStep()
        {
            TableLayoutPanel card = Card("2", "Review and send", "Tick groups or single clashes, then select their items in the model or send them to Civil 3D.", out Panel body);
            card.Margin = new Padding(6, 12, 12, 6);
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 6; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // tests filter, test, find, status, size, tick
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));                             // the list takes the rest
            for (int i = 0; i < 3; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Which tests (2026-11-30, your request: "many clash tests and I get lost"): the test list is filtered first.
            var tf = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 0, 0, 4), BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(8, 6, 8, 2) };
            tf.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); tf.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            tf.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); tf.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            Label TL(string s) => new Label { Text = s, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink, Margin = new Padding(0, 0, 6, 4) };
            var tHead = new Label { Text = "Which tests to review", AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 0, 0, 4) };
            tf.Controls.Add(tHead, 0, 0); tf.SetColumnSpan(tHead, 4);
            tf.Controls.Add(TL("Find"), 0, 1); tf.Controls.Add(_tFind, 1, 1);
            tf.Controls.Add(TL("Network"), 2, 1); tf.Controls.Add(_tNetwork, 3, 1);
            var tRow = Row(TL("Area"), _tArea, TL("Models"), _tModels, TL("Type"), _tType, TL("Partner"), _tKind, _tWith);
            tf.Controls.Add(tRow, 0, 2); tf.SetColumnSpan(tRow, 4);
            new ToolTip().SetToolTip(_tFind, "Words in the test name, any order: \"mv storm\".  Leave out: \"-clr\".  Wildcard: \"B_*AGL\".  Esc clears.");
            _tFind.TextChanged += (s, e) => ShowReviewTests();
            _tFind.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _tFind.Clear(); e.SuppressKeyPress = true; } };
            foreach (ComboBox c in new[] { _tNetwork, _tArea, _tModels, _tType, _tKind }) c.SelectedIndexChanged += (s, e) => ShowReviewTests();
            _tWith.CheckedChanged += (s, e) => ShowReviewTests();
            _tModels.Items.AddRange(new object[] { "All", "Latest", "IFC" }); _tModels.SelectedIndex = 0;
            _tType.Items.AddRange(new object[] { "All", "Hard", "Clearance" }); _tType.SelectedIndex = 0;
            _tKind.Items.AddRange(new object[] { "All", Shared.PartnerKind.Wet, Shared.PartnerKind.Dry, Shared.PartnerKind.Other }); _tKind.SelectedIndex = 0;
            t.Controls.Add(tf);

            var pick = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5, Margin = new Padding(0, 0, 0, 6) };
            pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pick.Controls.Add(new Label { Text = "Clash test", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 0, 10, 0) }, 0, 0);
            pick.Controls.Add(_groupTest, 1, 0);
            // Step through the tests the filter shows, one by one.
            Button Step(string text, int by) { var b = new Button { Text = text, Width = 30, Height = 25, Margin = new Padding(6, 0, 0, 0), FlatStyle = FlatStyle.Flat, BackColor = Color.White }; b.FlatAppearance.BorderColor = Line; b.Click += (s, e) => StepTest(by); return b; }
            pick.Controls.Add(Step("◀", -1), 2, 0); pick.Controls.Add(Step("▶", 1), 3, 0);
            _tCount.Margin = new Padding(8, 0, 0, 0); _tCount.Anchor = AnchorStyles.Left;
            pick.Controls.Add(_tCount, 4, 0);
            t.Controls.Add(pick);

            // Filters (2026-11-30, your request): words, other side's model, status, size and depth; the list follows at once.
            var f = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 0, 0, 2) };
            f.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); f.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            f.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); f.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            Label L(string s) => new Label { Text = s, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ink, Margin = new Padding(0, 0, 6, 4) };
            f.Controls.Add(L("Find"), 0, 0); f.Controls.Add(_find, 1, 0);
            f.Controls.Add(L("Other side"), 2, 0); f.Controls.Add(_otherModel, 3, 0);
            t.Controls.Add(f);
            new ToolTip().SetToolTip(_find, "Words in any order, in the name, status, elements, model or layer: \"storm 600\".  Leave out: \"-jcb\".  Wildcard: \"CMH-9*\".  Esc clears.");
            var statusRow = Row(L("Status"));
            foreach (string s in new[] { "New", "Active", "Reviewed", "Approved", "Resolved" })
            {
                var c = new CheckBox { Text = s, AutoSize = true, Checked = s != "Resolved" && s != "Approved", Margin = new Padding(0, 0, 10, 2) };
                c.CheckedChanged += (o, e) => ApplyFilter();
                _reviewStatuses.Add(c); statusRow.Controls.Add(c);
            }
            t.Controls.Add(statusRow);
            t.Controls.Add(Row(L("At least"), _minClashes, L("clashes"), new Label { Width = 12 }, L("Deeper than"), _minDepth, L("mm")));
            t.Controls.Add(Row(new Label { Text = "Tick:", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 0, 8, 4) },
                Link("Shown", () => TickRows(r => true)), Link("Groups shown", () => TickRows(r => r.Group)), Link("None", () => TickRows(r => false)),
                new Label { Width = 10 }, _shownCount));
            _find.TextChanged += (s, e) => ApplyFilter();
            _find.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _find.Clear(); e.SuppressKeyPress = true; } };
            _otherModel.SelectedIndexChanged += (s, e) => ApplyFilter();
            _minClashes.ValueChanged += (s, e) => ApplyFilter();
            _minDepth.ValueChanged += (s, e) => ApplyFilter();

            foreach (var (head, width, right) in new[] { ("Group or clash", 250, false), ("Test", 0, false), ("Status", 70, false), ("Clashes", 58, true), ("Depth mm", 66, true), ("Other side model", 200, false),
                         ("Other side layer", 150, false), ("Main element", 160, false), ("E", 90, true), ("N", 90, true) })
                _groups.Columns.Add(head, width, right ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            _groups.ColumnClick += (s, e) => { _sortAscending = e.Column == _sortColumn ? !_sortAscending : !(e.Column == 3 || e.Column == 4); _sortColumn = e.Column; ApplyFilter(); };
            // Click a row to look at it in the model; double-click to see only it (Show all brings everything back).
            _groups.SelectedIndexChanged += (s, e) => { if (!_filling && _groups.SelectedItems.Count == 1) BeginInvoke((Action)(() => Look(false))); };
            _groups.DoubleClick += (s, e) => Look(true);
            _groups.ItemChecked += (s, e) => { if (_filling) return; Guid n = ((RowTag)e.Item.Tag).Id; if (e.Item.Checked) _tickedRows.Add(n); else _tickedRows.Remove(n); ShowShown(); };
            t.Controls.Add(_groups);
            t.Controls.Add(Row(new Label { Text = "Click a row to zoom to it (red: main side, green: other side); double-click to see only it.", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 4, 8, 0) },
                Link("Show all", () => { ClashGrouperEngine.ClearReview(Doc); Say("What the review hid is shown again and its colours are off; models you hid yourself stay hidden."); })));

            t.Controls.Add(Row(new Label { Text = "Select in the model:", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 12, 8, 0) },
                Secondary("All items", (s, e) => SelectItems(true, true)), Secondary("Item 1", (s, e) => SelectItems(true, false)), Secondary("Item 2", (s, e) => SelectItems(false, true))));
            t.Controls.Add(Row(Primary("Send ticked to Civil 3D", (s, e) => SendToCivil()),
                new Label { Text = "Then in Civil 3D: Navisworks Import > Import clashes.", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 12, 0, 0) }));
            // Rows are read again only when another test is chosen (not on every filter keystroke).
            _groupTest.SelectedIndexChanged += (s, e) => { if (!_refilling && (_groupTest.SelectedItem as TestItem)?.Key != _shownTest) FillGroups(); };
            body.Controls.Add(t);
            return card;
        }

        private void Say(string text, bool warn = false)
        {
            _status.Text = text;
            _status.ForeColor = warn ? Color.FromArgb(185, 28, 28) : Ink;
        }

        // ---------- data ----------

        private static Document Doc => NavisApp.ActiveDocument;

        public void Fill()
        {
            _shownTest = null;   // a full refresh re-reads the shown test (it may have changed in Clash Detective; review finding)
            _all.Clear();
            foreach (ClashTest t in ClashGrouperEngine.Tests(Doc))
                _all.Add(new TestItem(t, ClashGrouperEngine.Results(t).Count));
            _ticked.IntersectWith(_all.Select(x => x.Id));   // a test deleted in Navisworks is no longer ticked
            ShowTests();
            // The review filter's choices come from the tests themselves (networks and areas in their names).
            Refill(_tNetwork, _all.Select(x => ClashMatrix.TestNames.NetworkOf(x.Name)));
            Refill(_tArea, ClashMatrix.TestNames.AreasInOrder(_all.Select(x => ClashMatrix.TestNames.AreaOf(x.Name))), keepOrder: true);
            ShowReviewTests();
        }

        private bool _refilling;
        private void Refill(ComboBox box, IEnumerable<string> values, bool keepOrder = false)
        {
            string keep = box.SelectedItem as string;
            var list = values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!keepOrder) list = list.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
            _refilling = true;
            box.Items.Clear(); box.Items.Add(AnyChoice);
            foreach (string v in list) box.Items.Add(v);
            int at = keep == null ? -1 : box.Items.IndexOf(keep);
            box.SelectedIndex = at > 0 ? at : 0;
            _refilling = false;
        }

        /// <summary>Fills the "Clash test" list with the tests the review filters let through; the test shown stays when it still passes.</summary>
        private void ShowReviewTests()
        {
            if (_refilling) return;
            var currentItem = _groupTest.SelectedItem as TestItem;
            Guid? current = currentItem?.Id;
            string net = _tNetwork.SelectedItem as string, area = _tArea.SelectedItem as string, models = _tModels.SelectedItem as string, type = _tType.SelectedItem as string, kind = _tKind.SelectedItem as string;
            var shown = _all.Where(x =>
                (!_tWith.Checked || x.Count > 0) &&
                ClashGrouping.TestMatches(x.Name, _tFind.Text) &&
                (net == null || net == AnyChoice || ClashMatrix.TestNames.NetworkOf(x.Name).Equals(net, StringComparison.OrdinalIgnoreCase)) &&
                (area == null || area == AnyChoice || ClashMatrix.TestNames.AreaOf(x.Name).Equals(area, StringComparison.OrdinalIgnoreCase)) &&
                (models == null || models == "All" || (models == "IFC") == ClashMatrix.TestNames.IsIfc(x.Name)) &&
                (type == null || type == "All" || (type == "Clearance") == x.Clearance) &&
                (kind == null || kind == "All" || Shared.PartnerKind.Of(x.Name) == kind)).ToList();
            // Several tests at once (2026-11-30, your request): the first entry puts every test shown in one list.
            var items = new List<TestItem>();
            if (shown.Count > 1) items.Add(TestItem.AllOf(shown));
            items.AddRange(shown);
            _refilling = true;
            _groupTest.BeginUpdate();
            _groupTest.Items.Clear();
            foreach (TestItem ti in items) _groupTest.Items.Add(ti);
            _groupTest.EndUpdate();
            _refilling = false;
            _tCount.Text = $"{shown.Count} of {_all.Count} tests";
            int at = currentItem != null && currentItem.IsAll ? (items.Count > 0 && items[0].IsAll ? 0 : -1) : items.FindIndex(x => !x.IsAll && x.Id == current);
            if (items.Count == 0) { _groupTest.SelectedIndex = -1; _groupTest.Text = ""; FillGroups(); }
            else if (at >= 0) { _groupTest.SelectedIndex = at; }
            else _groupTest.SelectedIndex = items[0].IsAll && items.Count > 1 ? 1 : 0;   // the first single test, as before
        }

        /// <summary>The previous or next test of the filtered list.</summary>
        private void StepTest(int by)
        {
            if (_groupTest.Items.Count == 0) return;
            int i = _groupTest.SelectedIndex < 0 ? 0 : _groupTest.SelectedIndex + by;
            _groupTest.SelectedIndex = Math.Max(0, Math.Min(_groupTest.Items.Count - 1, i));
        }

        private sealed class TestItem
        {
            public readonly string Name; public readonly int Count; public readonly Guid Id; public readonly bool Clearance;
            public readonly bool IsAll; public readonly List<Guid> Ids;   // IsAll: every test the filter shows, in one list
            public TestItem(ClashTest t, int n) { Name = t.DisplayName; Count = n; Id = t.Guid; Clearance = t.TestType == ClashTestType.Clearance; Ids = new List<Guid> { Id }; }
            private TestItem(List<TestItem> tests) { IsAll = true; Ids = tests.Select(x => x.Id).ToList(); Count = tests.Sum(x => x.Count); Name = $"All {tests.Count} tests shown"; }
            public static TestItem AllOf(List<TestItem> tests) => new TestItem(tests);
            /// <summary>What the list shows: one test, or exactly these tests (a changed filter gives another key).</summary>
            public string Key => string.Join(",", Ids);
            public override string ToString() => IsAll ? $"▸ {Name}  ({Count} clashes): tick and send across tests" : $"{Name}   ({Count} clashes)";
        }

        private sealed class RowTag { public Guid Id; public Guid TestId; public string Name; public bool Group; }

        private ClashTest Find(TestItem ti) => ti == null || ti.IsAll ? null : ClashGrouperEngine.Tests(Doc).FirstOrDefault(t => t.Guid == ti.Id);

        /// <summary>The tests of the chosen entry: one, or all the filter shows.</summary>
        private List<ClashTest> TestsOf(TestItem ti)
        {
            if (ti == null) return new List<ClashTest>();
            var ids = new HashSet<Guid>(ti.Ids);
            return ClashGrouperEngine.Tests(Doc).Where(t => ids.Contains(t.Guid)).ToList();
        }

        private ClashTest TestById(Guid id) => ClashGrouperEngine.Tests(Doc).FirstOrDefault(t => t.Guid == id);

        /// <summary>Lists the tests the search and the clash filter let through; ticks are kept for hidden tests too.</summary>
        private void ShowTests()
        {
            _showing = true;
            _tests.BeginUpdate();
            _tests.Items.Clear();
            foreach (TestItem ti in _all)
                if ((!_onlyClashes.Checked || ti.Count > 0) && ClashGrouping.TestMatches(ti.Name, _search.Text))
                    _tests.Items.Add(ti, _ticked.Contains(ti.Id));
            _tests.EndUpdate();
            _showing = false;
            ShowCount();
        }

        private void ShowCount()
        {
            int hidden = _ticked.Count(n => !_tests.Items.Cast<TestItem>().Any(x => x.Id == n));
            _testsCount.Text = $"{_tests.Items.Count} of {_all.Count} tests shown, {_ticked.Count} ticked" + (hidden > 0 ? $" ({hidden} hidden by the search: they are grouped too)" : "");
        }

        private void TickTests(bool on)
        {
            _showing = true;
            for (int i = 0; i < _tests.Items.Count; i++)
            {
                _tests.SetItemChecked(i, on);
                Guid id = ((TestItem)_tests.Items[i]).Id;
                if (on) _ticked.Add(id); else _ticked.Remove(id);
            }
            _showing = false;
            ShowCount();
        }

        private void ClearTicks() { _ticked.Clear(); ShowTests(); }

        /// <summary>The ticked tests, shown or hidden by the search, in the model's order.</summary>
        private List<TestItem> Ticked() => _all.Where(x => _ticked.Contains(x.Id)).ToList();

        private void TickRows(Func<RowTag, bool> on)
        {
            _filling = true;   // one count at the end, not one per row (thousands of single clashes)
            foreach (ListViewItem i in _groups.Items)
            {
                var tag = (RowTag)i.Tag; bool tick = on(tag);
                i.Checked = tick;
                if (tick) _tickedRows.Add(tag.Id); else _tickedRows.Remove(tag.Id);
            }
            _filling = false;
            ShowShown();
        }

        private bool Options(out GroupingOptions o)
        {
            o = new GroupingOptions
            {
                Statuses = new HashSet<string>(_statuses.Where(c => c.Checked).Select(c => c.Text), StringComparer.OrdinalIgnoreCase),
                ConnectGap = (double)_gap.Value,
                MaxSpan = (double)_span.Value,
            };
            if (o.MaxSpan <= 0) { Say("The largest span must be more than 0 m.", true); return false; }
            if (o.Statuses.Count == 0) { Say("Tick at least one status to group.", true); return false; }
            return true;
        }

        private bool _grouping;   // the window stays responsive while grouping: a second press is ignored

        private void RunGroup()
        {
            if (_grouping) return;
            _grouping = true;
            // No other button while grouping (Undo or Send on a test being written); Cancel is on the Navisworks progress bar.
            foreach (Control c in Controls) c.Enabled = false;
            try { RunGroupOnce(); }
            finally { foreach (Control c in Controls) c.Enabled = true; _grouping = false; }
        }

        private void RunGroupOnce()
        {
            List<TestItem> chosen = Ticked();
            if (chosen.Count == 0) { Say("Tick the clash tests to group (left, step 1).", true); return; }
            if (!Options(out GroupingOptions o)) return;
            Cursor = Cursors.WaitCursor;
            Say($"Grouping {chosen.Count} test(s)…");
            Refresh();
            var runs = new List<TestGrouping>();
            // The Navisworks progress bar with Cancel (2026-11-30: thousands of clashes looked frozen).
            Progress bar = null;
            try
            {
                bar = NavisApp.BeginProgress("Clash Grouper", $"Grouping {chosen.Count} test(s)");
                for (int k = 0; k < chosen.Count; k++)
                {
                    TestItem ti = chosen[k];
                    ClashTest t = Find(ti);
                    if (t == null) continue;
                    int at = k;
                    try
                    {
                        runs.Add(ClashGrouperEngine.Group(Doc, t, _item1.Checked, o,
                            (what, part) => { bar.Update((at + part) / chosen.Count); Say(what); System.Windows.Forms.Application.DoEvents(); },
                            () => bar.IsCanceled));
                    }
                    catch (OperationCanceledException) { runs.Add(new TestGrouping { Test = ti.Name, Error = "stopped; the test was left as it was" }); break; }
                    catch (Exception ex) { C3DProLogger.Error("Clash Grouper failed on " + ti.Name, ex); runs.Add(new TestGrouping { Test = ti.Name, Error = ex.Message }); }
                }
            }
            finally
            {
                try { if (bar != null) NavisApp.EndProgress(); } catch (Exception) { }
                Cursor = Cursors.Default;
            }
            _shownTest = null;   // the tests were regrouped: read the shown test's rows again
            Fill();
            string first = runs.FirstOrDefault(r => string.IsNullOrEmpty(r.Error))?.Test;
            for (int i = 0; i < _groupTest.Items.Count; i++) if (((TestItem)_groupTest.Items[i]).Name == first) _groupTest.SelectedIndex = i;
            string text = ClashGrouperEngine.Describe(runs).Replace("\r", "");
            Say(string.Join("   ", text.Split('\n').Where(l => l.Trim().Length > 0 && !l.StartsWith(" ")).Take(4)), runs.Any(r => !string.IsNullOrEmpty(r.Error)));
        }

        private void RunUndo()
        {
            int n = 0;
            foreach (TestItem ti in Ticked())
            {
                ClashTest t = Find(ti);
                if (t != null && ClashGrouperEngine.Undo(Doc, t)) n++;
            }
            _shownTest = null;
            Fill();
            Say(n == 0 ? "Nothing to undo for the ticked tests (only the last grouping in this session can be undone)." : $"{n} test(s) put back as they were before the last grouping.", n == 0);
        }

        /// <summary>Reads the chosen test's groups and clashes (models, layers, depth, place), then shows them through the filters.</summary>
        private string _shownTest;   // the test(s) whose rows are in the list (TestItem.Key)

        private void FillGroups()
        {
            _rows = new List<ReviewRow>();
            _tickedRows.Clear();
            _shownTest = (_groupTest.SelectedItem as TestItem)?.Key;
            if (_groupTest.SelectedItem is TestItem ti)
            {
                Cursor = Cursors.WaitCursor;
                try { foreach (ClashTest t in TestsOf(ti)) _rows.AddRange(ClashGrouperEngine.ReviewRows(Doc, t, _item1.Checked)); }
                catch (Exception ex) { C3DProLogger.Error("Clash Grouper: reading the review rows failed", ex); Say("Reading the test's clashes failed: " + ex.Message, true); }
                finally { Cursor = Cursors.Default; }
            }
            // The other side's models of this test, for the drop-down (kept when still there).
            string keep = _otherModel.SelectedItem as string;
            _filling = true;
            _otherModel.Items.Clear();
            _otherModel.Items.Add(AnyModel);
            foreach (string m in _rows.SelectMany(r => r.OtherModels).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.OrdinalIgnoreCase)) _otherModel.Items.Add(m);
            int at = keep == null ? -1 : _otherModel.Items.IndexOf(keep);
            _otherModel.SelectedIndex = at > 0 ? at : 0;
            _filling = false;
            // The Test column only when the list holds several tests.
            if (_groups.Columns.Count > 1) _groups.Columns[1].Width = (_groupTest.SelectedItem as TestItem)?.IsAll == true ? 260 : 0;   // columns not made yet while the window is built (background test)
            ApplyFilter();
        }

        /// <summary>Shows the rows the filters let through, sorted by the clicked column. A row hidden by the filters is unticked,
        /// so Select and Send only ever take rows you can see.</summary>
        private void ApplyFilter()
        {
            if (_filling) return;
            var filter = new ReviewFilter
            {
                Text = _find.Text,
                Statuses = new HashSet<string>(_reviewStatuses.Where(c => c.Checked).Select(c => c.Text), StringComparer.OrdinalIgnoreCase),
                OtherModel = _otherModel.SelectedItem is string m && m != AnyModel ? m : "",
                MinClashes = (int)_minClashes.Value,
                MinDepthMm = (double)_minDepth.Value,
            };
            IEnumerable<ReviewRow> shown = _rows.Where(filter.Matches);
            if (_sortColumn >= 0)
            {
                Func<ReviewRow, IComparable> key = _sortColumn switch
                {
                    1 => r => r.Test, 2 => r => r.Status, 3 => r => r.Clashes, 4 => r => r.DepthMm, 5 => r => r.OtherModel, 6 => r => r.OtherLayer, 7 => r => r.MainElement, 8 => r => r.E, 9 => r => r.N,
                    _ => r => r.Name,
                };
                shown = _sortAscending ? shown.OrderBy(key) : shown.OrderByDescending(key);
            }
            var list = shown.ToList();
            _tickedRows.IntersectWith(list.Select(r => r.Id));
            _filling = true;
            _groups.BeginUpdate();
            _groups.Items.Clear();
            var bold = new Font(_groups.Font, FontStyle.Bold);
            foreach (ReviewRow r in list)
                _groups.Items.Add(new ListViewItem(new[] { r.Group ? r.Name : "    " + r.Name, r.Test, r.Status, r.Clashes.ToString(), r.DepthMm > 0 ? r.DepthMm.ToString("0") : "",
                    r.OtherModel, r.OtherLayer, r.MainElement, r.E.ToString("0.0"), r.N.ToString("0.0") })
                { Tag = new RowTag { Id = r.Id, TestId = r.TestId, Name = r.Name, Group = r.Group }, Font = r.Group ? bold : _groups.Font, Checked = _tickedRows.Contains(r.Id) });
            _groups.EndUpdate();
            _filling = false;
            ShowShown();
        }

        private void ShowShown() =>
            _shownCount.Text = $"{_groups.Items.Count} of {_rows.Count} shown, {_tickedRows.Count} ticked ({_rows.Where(r => _tickedRows.Contains(r.Id)).Sum(r => r.Clashes)} clashes)";

        /// <summary>Zooms to the clicked row (and with <paramref name="isolate"/> shows only it).</summary>
        private void Look(bool isolate)
        {
            if (_groups.SelectedItems.Count != 1) return;
            var tag = (RowTag)_groups.SelectedItems[0].Tag; string name = tag.Name;
            if (TestById(tag.TestId) is not ClashTest t) return;   // the row's own test (the list may hold several)
            try
            {
                int n = ClashGrouperEngine.Show(Doc, t, tag.Id, _item1.Checked, isolate);
                Say($"{name}: {n} item(s), main side red, other side green" + (isolate ? "; everything else hidden (Show all brings it back)." : "."));
            }
            catch (Exception ex) { C3DProLogger.Error("Clash Grouper: showing a row failed", ex); Say("Could not show it: " + ex.Message, true); }
        }

        private List<Guid> TickedIds() => _groups.CheckedItems.Cast<ListViewItem>().Select(i => ((RowTag)i.Tag).Id).ToList();

        /// <summary>The ticked rows by their own test: one test, or several when the list holds "All tests shown".</summary>
        private List<(ClashTest test, IEnumerable<Guid> ids)> TickedByTest() =>
            _groups.CheckedItems.Cast<ListViewItem>().Select(i => (RowTag)i.Tag).GroupBy(r => r.TestId)
                .Select(g => (test: TestById(g.Key), ids: (IEnumerable<Guid>)g.Select(r => r.Id).ToList())).Where(x => x.test != null).ToList();

        /// <summary>The ticked groups and clashes sent as the clash package: Navisworks Import's "Import clashes" brings them in.
        /// From several tests at once in one package (2026-11-30).</summary>
        private void SendToCivil()
        {
            var chosen = TickedByTest();
            if (chosen.Count == 0) { Say("Tick the groups or clashes to send (right, step 2).", true); return; }
            Cursor = Cursors.WaitCursor;
            try
            {
                NavisLink.NavisResponse p = ClashGrouperEngine.Send(Doc, chosen, _item1.Checked);
                string side = _item1.Checked ? "Item 2" : "Item 1";
                string from = chosen.Count == 1 ? chosen[0].test.DisplayName : $"{chosen.Count} tests";
                Say($"Sent {p.Elements.Count} {side} item(s) in {p.ClashAreas.Count} clash area(s) from {from}." +
                    "  In Civil 3D: Navisworks Import > Import clashes (one revision cloud per area)." +
                    (p.Warnings.Count > 0 ? "  " + string.Join("  ", p.Warnings.Take(2)) : ""), p.Elements.Count == 0);
            }
            catch (Exception ex)
            {
                C3DProLogger.Error("Clash Grouper: Send to Civil 3D failed", ex);
                Say("Send to Civil 3D failed: " + ex.Message, true);
            }
            finally { Cursor = Cursors.Default; }
        }

        private void SelectItems(bool item1, bool item2)
        {
            var chosen = TickedByTest();
            if (chosen.Count == 0) { Say("Tick the groups or clashes whose items to select.", true); return; }
            var items = new ModelItemCollection();
            foreach (var (test, ids) in chosen) items.AddRange(ClashGrouperEngine.Items(test, ids, item1, item2));
            Doc.CurrentSelection.CopyFrom(items);
            Say($"Selected {items.Count} item(s) of {chosen.Sum(c => c.ids.Count())} group(s) or clash(es) in {chosen.Count} test(s).");
        }
    }
}
