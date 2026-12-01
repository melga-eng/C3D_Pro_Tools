using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using System.Windows.Media;
using C3DProTools.Navis.ClashMatrix;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>
/// The clash matrix as a grid you click: networks down, partners across. A change is a Test Override row (priority, off,
/// clearance value) or a partner's clearance in the workbook's own sheets; Save writes the workbook (a backup first).
/// </summary>
public sealed class MatrixPage : Page
{
    public MatrixPage(MainWindow w) : base(w) { }
    static (int Row, int Col) _sel = (3, 7);
    static bool _dirty;

    sealed record Pair(MatrixNetwork Network, string PartnerId, string Partner, string Group);
    sealed class CellState
    {
        public bool Diagonal, HardOn, ClrExists, ClrOn;
        public string Priority = "", DefaultPriority = "";
        public double ClrMm, DefaultClrMm;
        public string Status = "";
    }

    List<Pair> Partners(MatrixDefinition m, MatrixNetwork n) =>
        m.Networks.Select(o => new Pair(n, "DRY:" + o.SetKey, "DRY-" + o.Name, "Dry networks"))
         .Concat(m.Targets.Select(t => new Pair(n, "TARGET:" + t.Key, t.Name, t.Name.StartsWith("EX-") ? "Existing" : t.Name.StartsWith("EW-") ? "Enabling works" : "Proposed utilities"))).ToList();

    static MatrixDefinition WithoutOverrides(MatrixDefinition m)
    {
        var c = new MatrixDefinition { PowerTelecomMm = m.PowerTelecomMm, PowerTelecomStatus = m.PowerTelecomStatus };
        c.Sets.AddRange(m.Sets); c.Networks.AddRange(m.Networks); c.Targets.AddRange(m.Targets); c.Rules.AddRange(m.Rules);
        return c;
    }

    CellState State(MatrixDefinition m, Dictionary<string, MatrixTest> defaults, Pair p)
    {
        var s = new CellState();
        if (p.PartnerId == "DRY:" + p.Network.SetKey) { s.Diagonal = true; return s; }
        string hard = p.Network.SetKey + "|HARD|" + p.PartnerId, clr = p.Network.SetKey + "|CLR|" + p.PartnerId;
        var oh = m.Overrides.FirstOrDefault(o => o.TestId == hard); var oc = m.Overrides.FirstOrDefault(o => o.TestId == clr);
        s.DefaultPriority = defaults[hard].Priority;
        s.HardOn = oh?.Enabled ?? true;
        s.Priority = oh != null && oh.Priority.Length > 0 ? oh.Priority : s.DefaultPriority;
        if (defaults.TryGetValue(clr, out var d))
        {
            s.ClrExists = true; s.ClrOn = oc?.Enabled ?? true; s.DefaultClrMm = d.ValueMm; s.ClrMm = oc?.ValueMm ?? d.ValueMm;
            s.Status = d.Note.Split(';')[0].Trim();
        }
        return s;
    }

    static void SetOverride(MatrixDefinition m, string id, bool enabled, string priority, double? mm, string defaultPriority, double? defaultMm)
    {
        m.Overrides.RemoveAll(o => o.TestId == id);
        bool samePriority = priority.Length == 0 || priority == defaultPriority, sameMm = mm == null || defaultMm == null || Math.Abs(mm.Value - defaultMm.Value) < 1e-9;
        if (enabled && samePriority && sameMm) return;
        m.Overrides.Add(new MatrixOverride { TestId = id, Enabled = enabled, Priority = samePriority ? "" : priority, ValueMm = sameMm ? null : mm, Note = "NWC Organizer" });
    }

    public override UIElement Build()
    {
        var m = P.Matrix;
        if (m == null) return Frame(U.H1("The clash matrix could not be read"), U.Muted(P.MatrixError), U.Btn("Choose the workbook in Settings", () => W.Show(new SettingsPage(W))));
        var defaults = WithoutOverrides(m).Generate().ToDictionary(t => t.Id);
        var nets = m.Networks;
        var first = Partners(m, nets[0]);

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var _ in first) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        for (int i = 0; i < nets.Count + 2; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Put(UIElement e, int r, int c, int span = 1) { Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, span); g.Children.Add(e); }
        int col = 1;
        foreach (var grp in first.GroupBy(p => p.Group))
        {
            int n = grp.Count();
            Put(new Border { BorderBrush = U.B("Rule"), BorderThickness = new Thickness(0, 0, 0, 2), Margin = new Thickness(3, 0, 3, 4), Child = U.T(grp.Key.ToUpperInvariant(), 11, FontWeights.SemiBold, "Muted") }, 0, col, n);
            col += n;
        }
        for (int c = 0; c < first.Count; c++)
        {
            string shortName = first[c].Partner.Replace("DRY-", "").Replace("PR-", "").Replace("EX-", "").Replace("EW-", "EW ").Replace("Appurtenance", "App.").Replace("Secondary", "Sec.").Replace(" Systems", "").Replace(" & Suspected", "").Replace(" (Electric, Telecom)", "").Replace(" (SEW, DRN)", "").Replace(" (HYD, POT, IRR)", "");
            var head = U.T(shortName, 11, FontWeights.SemiBold, "Muted", new Thickness(2, 0, 2, 4));
            head.TextAlignment = TextAlignment.Center; head.TextWrapping = TextWrapping.WrapWithOverflow; head.FontSize = 10.5; head.VerticalAlignment = VerticalAlignment.Bottom; head.ToolTip = first[c].Partner;
            Put(head, 1, c + 1);
        }
        for (int r = 0; r < nets.Count; r++)
        {
            var label = U.T(nets[r].Label, 13, FontWeights.SemiBold, "Ink", new Thickness(0, 0, 12, 0)); label.VerticalAlignment = VerticalAlignment.Center; Put(label, r + 2, 0);
            var row = Partners(m, nets[r]);
            for (int c = 0; c < row.Count; c++)
            {
                var st = State(m, defaults, row[c]);
                int rr = r, cc = c;
                Put(CellButton(st, row[c], () => { _sel = (rr, cc); W.Reshow(); }, _sel == (r, c)), r + 2, c + 1);
            }
        }
        var legend = U.Row(16, U.T("A high", 12, FontWeights.SemiBold, "Danger"), U.T("B medium", 12, FontWeights.SemiBold, "Warning"), U.T("C low", 12, FontWeights.SemiBold, "AccentHover"),
            U.Muted("300 = also a 300 mm clearance test", 12), U.Muted("Hard tests are always 0 mm", 12));
        legend.Margin = new Thickness(0, 10, 0, 0);
        var gridCard = U.Card(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = U.Stack(0, g, legend) }, 14);

        var editor = Editor(m, defaults, nets[Math.Min(_sel.Row, nets.Count - 1)]);
        var columns = U.Stack(14, gridCard, editor);

        var head2 = U.Bar(U.Stack(6, U.H1("Clash matrix"), U.Muted("Every NWF follows this. Click a box to change it. Saved into your workbook, so Excel stays in step.")),
            U.Muted(Path.GetFileName(P.MatrixPath), 12.5),
            U.Btn("Undo changes", () => { P.ReloadMatrix(); _dirty = false; W.Reshow(); }, small: true),
            SaveButton());
        return Frame(head2, _dirty ? U.Tag("Changes not saved yet. Plans already use them; Save writes them to the workbook.", "Warning", "WarningSoft") : null, columns, Separation(m), Made(m));
    }

    Button SaveButton()
    {
        var b = U.Btn("Save", () =>
        {
            try
            {
                var m = P.Matrix!; m.Generate();
                var (written, lost) = MatrixSave.Save(P.MatrixPath, m, DateTime.Now);
                if (lost.Count > 0)
                {
                    P.State.MatrixPath = written; P.Save();
                    MessageBox.Show(W, "Your workbook has " + string.Join(", ", lost) + ", which saving would remove. It is left as it is.\n\nThe changes are saved in a new workbook beside it, and the organizer uses that one now:\n" + written, "Save the clash matrix");
                }
                P.ReloadMatrix(); _dirty = false; W.Reshow();
            }
            catch (IOException ex) { MessageBox.Show(W, "The workbook could not be written. If it is open in Excel, close it there first.\n\n" + ex.Message, "Save the clash matrix"); }
            catch (Exception ex) { MessageBox.Show(W, ex.Message, "Save the clash matrix"); }
        }, primary: true);
        b.IsEnabled = _dirty;
        return b;
    }

    static Button CellButton(CellState s, Pair p, Action pick, bool selected)
    {
        string text = s.Diagonal || !s.HardOn ? "—" : s.Priority;
        string sub = !s.Diagonal && s.ClrExists && s.ClrOn ? s.ClrMm.ToString("0.###", CultureInfo.InvariantCulture) : "";
        var (fg, bg) = s.Diagonal || !s.HardOn ? ("Muted", "Vellum") : s.Priority == "A" ? ("Danger", "DangerSoft") : s.Priority == "B" ? ("Warning", "WarningSoft") : ("AccentHover", "AccentSoft");
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = U.B(fg), HorizontalAlignment = HorizontalAlignment.Center });
        if (sub.Length > 0) content.Children.Add(new TextBlock { Text = sub, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = U.B(fg), HorizontalAlignment = HorizontalAlignment.Center });
        var b = new Button
        {
            Content = content, Width = 44, Height = 42, Margin = new Thickness(3), Padding = new Thickness(0), Background = U.B(bg),
            BorderBrush = selected ? U.B("Navy") : Brushes.Transparent, BorderThickness = new Thickness(2), IsEnabled = !s.Diagonal,
        };
        U.AutomationName(b, p.Network.Label + " vs " + p.Partner + ": " + (s.Diagonal ? "none" : !s.HardOn ? "no test" : "priority " + s.Priority + (sub.Length > 0 ? ", plus " + sub + " mm clearance" : "")));
        b.ToolTip = p.Network.Label + " vs " + p.Partner;
        b.Click += (_, _) => pick();
        return b;
    }

    Border Editor(MatrixDefinition m, Dictionary<string, MatrixTest> defaults, MatrixNetwork n)
    {
        var pairs = Partners(m, n);
        var p = pairs[Math.Min(_sel.Col, pairs.Count - 1)];
        var s = State(m, defaults, p);
        if (s.Diagonal) return U.Card(U.Muted("Pick a box in the grid."), 18, "Accent");
        string hard = n.SetKey + "|HARD|" + p.PartnerId, clr = n.SetKey + "|CLR|" + p.PartnerId;
        void Change(Action a) { a(); _dirty = true; W.Reshow(); }
        var seg = new WrapPanel();
        foreach (string pr in new[] { "A", "B", "C" })
        {
            string pri = pr;
            bool on = s.HardOn && s.Priority == pr;
            var b = new Button { Content = pr, Width = 44, Margin = new Thickness(0, 0, 6, 0), Background = on ? U.B("Accent") : Brushes.White, Foreground = on ? Brushes.White : U.B("Ink") };
            b.Click += (_, _) => Change(() =>
            {
                SetOverride(m, hard, true, pri, null, s.DefaultPriority, null);
                if (s.ClrExists) SetOverride(m, clr, s.ClrOn, pri, s.ClrMm, s.DefaultPriority, s.DefaultClrMm);
            });
            U.AutomationName(b, "Priority " + pr);
            seg.Children.Add(b);
        }
        var none = new Button { Content = "No test", Padding = new Thickness(10, 0, 10, 0), Background = !s.HardOn ? U.B("Accent") : Brushes.White, Foreground = !s.HardOn ? Brushes.White : U.B("Muted") };
        none.Click += (_, _) => Change(() => { SetOverride(m, hard, false, "", null, s.DefaultPriority, null); if (s.ClrExists) SetOverride(m, clr, false, "", null, s.DefaultPriority, null); });
        seg.Children.Add(none);

        UIElement clearance;
        if (!s.ClrExists) clearance = U.Muted("No clearance test for this pair. A partner gets one by its clearance below (power and telecom networks by the separation).", 13);
        else
        {
            var tick = new CheckBox { Content = "Clearance test", IsChecked = s.ClrOn && s.HardOn, IsEnabled = s.HardOn, FontSize = 14 };
            tick.Click += (_, _) => Change(() => SetOverride(m, clr, tick.IsChecked == true, s.Priority, s.ClrMm, s.DefaultPriority, s.DefaultClrMm));
            var mm = new TextBox { Text = s.ClrMm.ToString("0.###", CultureInfo.InvariantCulture), Width = 90, IsEnabled = s.ClrOn && s.HardOn };
            U.AutomationName(mm, "Clearance in mm");
            mm.LostFocus += (_, _) =>
            {
                if (double.TryParse(mm.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 && Math.Abs(v - s.ClrMm) > 1e-9)
                    Change(() => SetOverride(m, clr, true, s.Priority, v, s.DefaultPriority, s.DefaultClrMm));
            };
            clearance = U.Stack(8, tick, U.Row(8, mm, U.T("mm", 14), s.Status.Length > 0 ? U.Tag(s.Status, s.Status == "Approved" ? "Success" : "Warning", s.Status == "Approved" ? "SuccessSoft" : "WarningSoft") : null),
                U.Muted("For this pair only. The matrix value is " + s.DefaultClrMm.ToString("0.###", CultureInfo.InvariantCulture) + " mm.", 12.5));
        }
        int tests = (s.HardOn ? 1 : 0) + (s.ClrExists && s.ClrOn && s.HardOn ? 1 : 0);
        // One line under the grid: the pair, its priority, its clearance, what it makes.
        var parts = new Grid();
        foreach (var w in new[] { 1.1, 1.0, 1.2, 1.0 }) parts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        UIElement[] cells =
        {
            U.Stack(4, U.Muted("Selected", 12), U.T(n.Label + " vs " + p.Partner, 17, FontWeights.Bold)),
            U.Stack(6, U.Muted("Priority", 12.5), seg),
            clearance,
            U.T(tests == 0 ? "No tests for this pair." : "Makes " + tests * 3 + " tests: 3 areas × " + (tests == 2 ? "hard and clearance" : "hard") + ", plus [IFC] copies where the models differ.", 13.5),
        };
        for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); if (cells[i] is FrameworkElement f) f.Margin = new Thickness(0, 0, 18, 0); parts.Children.Add(cells[i]); }
        return U.Card(parts, 18, "Accent");
    }

    /// <summary>Partner clearances and the power / telecom separation: they apply to every network.</summary>
    UIElement Separation(MatrixDefinition m)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        int r = 0;
        void Row(string name, double? mm, string status, Action<double?> setMm, Action<string> setStatus)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = U.T(name, 13.5, null, "Ink", new Thickness(0, 6, 0, 6));
            var box = new TextBox { Text = mm?.ToString("0.###", CultureInfo.InvariantCulture) ?? "", Width = 90, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Empty: no clearance test" };
            U.AutomationName(box, "Clearance in mm for " + name);
            box.LostFocus += (_, _) =>
            {
                double? v = box.Text.Trim().Length == 0 ? null : double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && x >= 0 ? x : mm;
                if (v != mm) { setMm(v); if (v != null && status.Length == 0) setStatus("Provisional"); if (v == null) setStatus(""); _dirty = true; W.Reshow(); }
            };
            var st = new ComboBox { ItemsSource = new[] { "Provisional", "Approved" }, SelectedItem = status.Length == 0 ? null : status, IsEnabled = mm != null };
            U.AutomationName(st, "Status of " + name);
            st.SelectionChanged += (_, _) => { if (st.SelectedItem is string v && v != status) { setStatus(v); _dirty = true; W.Reshow(); } };
            Grid.SetRow(label, r); Grid.SetRow(box, r); Grid.SetColumn(box, 1); Grid.SetRow(st, r); Grid.SetColumn(st, 2);
            g.Children.Add(label); g.Children.Add(box); g.Children.Add(st); r++;
        }
        Row("Power and telecom networks (separation)", m.PowerTelecomMm, m.PowerTelecomStatus, v => m.PowerTelecomMm = v ?? 0, s => m.PowerTelecomStatus = s.Length == 0 ? "Provisional" : s);
        foreach (var t in m.Targets) { var target = t; Row(t.Name, t.ClearanceMm, t.ClearanceStatus, v => target.ClearanceMm = v, s => target.ClearanceStatus = s); }
        return Section("Clearances", "Apply to every network. Empty = no clearance test.", new Border { Padding = new Thickness(16, 8, 16, 12), Child = g });
    }

    /// <summary>What each partner's search finds in your models (latest models, any area).</summary>
    UIElement Made(MatrixDefinition m)
    {
        var rows = new List<(string Partner, string Finds, int Count)>();
        var used = P.State.Models.Where(x => x.Use).ToList();
        int Found(IEnumerable<string> keys) => used.Count(x => keys.Any(k => Planner.Matches(m.Sets.First(s => s.Key == k), x.Path, P.State.FactsOf(x.Path))));
        foreach (var n in m.Networks) rows.Add((n.Label, m.Sets.First(s => s.Key == n.SetKey).Patterns, Found(new[] { n.SetKey })));
        foreach (var t in m.Targets) rows.Add((t.Name, string.Join("; ", MatrixDefinition.Keys(t.SetKeys).Select(k => m.Sets.First(s => s.Key == k).Patterns)), Found(MatrixDefinition.Keys(t.SetKeys))));
        var g = U.Grid(rows.Select(x => new { x.Partner, x.Finds, x.Count }).ToList());
        U.Col(g, "Network / partner", "Partner", 240);
        U.Col(g, "Looks for (file or source name contains)", "Finds", star: true);
        U.Cell<object>(g, "Models found", o =>
        {
            int c = (int)o.GetType().GetProperty("Count")!.GetValue(o)!;
            return c == 0 ? U.Tag("0 · none in your models", "Danger", "DangerSoft") : U.T(c.ToString(), 13.5, FontWeights.SemiBold, "Success");
        }, 190);
        return Section("What each network and partner is made of", "Search sets are edited in the workbook (Search Sets sheet).", g);
    }
}
