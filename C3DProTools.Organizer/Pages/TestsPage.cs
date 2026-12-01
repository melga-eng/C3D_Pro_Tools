using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;
using C3DProTools.Shared;

namespace C3DProTools.Organizer.Pages;

/// <summary>
/// The tests of one setup: filter (network, partner, Wet / Dry, area, models, type), select several, and change them
/// together: on / off, clearance value, a clearance test added to hard-only pairs, back to the matrix. For this setup only.
/// </summary>
public sealed class TestsPage : Page
{
    public enum Show { All, InNwf, Off, Changed, NotMade }
    static readonly string[] ShowNames = { "All", "In this NWF", "Off in this setup", "Changed in this setup", "Can't be made" };
    Show _show;
    string _find;
    static string _network = "All networks", _partner = "All partners", _kind = "Wet, dry and other", _area = "All areas", _models = "Latest and IFC", _type = "Hard and clearance";

    public TestsPage(MainWindow w, Show show, string? find) : base(w)
    {
        _show = show;
        // From a Check card: show those tests (the missing partner's words).
        _find = find == null ? "" : find.Replace("No model for ", "").Split(" in ")[0];
        if (find != null) { _network = "All networks"; _partner = "All partners"; _kind = "Wet, dry and other"; _area = "All areas"; }
    }

    sealed class TestRow : RowBase
    {
        public PlannedTest T { get; init; } = new();
        public Setup Setup { get; init; } = new();
        public Action Save { get; init; } = () => { };
        public bool On
        {
            get => !T.Off && T.Missing.Length == 0;
            set { if (T.Missing.Length > 0) return; Setup.TestsOff.Remove(T.Key); if (!value) Setup.TestsOff.Add(T.Key); T.Off = !value; Save(); Changed(nameof(On)); }
        }
        public string Type => T.Clearance ? "Clearance" : "Hard";
    }

    /// <summary>The planned key of the hard test an added clearance test was made from.</summary>
    static string HardKey(PlannedTest t) => PlannedTest.PlanKey(t.MatrixId.Replace("|CLR+|", "|HARD|"), t.Area, t.Ifc);

    /// <summary>Sets one test's clearance in the setup (back to the matrix value removes the change).</summary>
    static void SetClearance(Setup setup, PlannedTest t, double mm)
    {
        if (t.Added) { setup.AddedClearances[HardKey(t)] = mm; return; }
        setup.Clearances.Remove(t.Key);
        if (Math.Abs(mm - t.MatrixValueMm) > 1e-9 || setup.Clearances.ContainsKey(t.MatrixId)) setup.Clearances[t.Key] = mm;
    }

    public override UIElement Build()
    {
        if (P.Matrix == null) return Frame(U.H1("The clash matrix could not be read"), U.Muted(P.MatrixError));
        var setup = S.Setup;
        var plan = P.Plan(setup);
        var all = plan.Tests.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => new TestRow { T = t, Setup = setup, Save = P.Save }).ToList();
        var hasClearance = new HashSet<string>(plan.Tests.Where(t => t.Clearance).Select(t => t.MatrixId.Replace("|CLR+|", "|HARD|").Replace("|CLR|", "|HARD|") + "|" + t.Area + "|" + t.Ifc));

        var find = new TextBox { Text = _find, MinWidth = 200 };
        var nets = new[] { "All networks" }.Concat(P.Matrix.Networks.Select(n => n.Label)).ToList();
        var net = new ComboBox { ItemsSource = nets, SelectedItem = nets.Contains(_network) ? _network : nets[0] };
        var partners = new[] { "All partners" }.Concat(all.Select(r => r.T.Partner).Distinct().OrderBy(p => p)).ToList();
        var partner = new ComboBox { ItemsSource = partners, SelectedItem = partners.Contains(_partner) ? _partner : partners[0], MinWidth = 170 };
        var kinds = new[] { "Wet, dry and other", PartnerKind.Wet, PartnerKind.Dry, PartnerKind.Other };
        var kind = new ComboBox { ItemsSource = kinds, SelectedItem = _kind };
        var area = new ComboBox { ItemsSource = new[] { "All areas", "North", "Central", "South" }, SelectedItem = _area };
        var models = new ComboBox { ItemsSource = new[] { "Latest and IFC", "Latest", "IFC" }, SelectedItem = _models };
        var type = new ComboBox { ItemsSource = new[] { "Hard and clearance", "Hard", "Clearance" }, SelectedItem = _type };
        int Count(Show s) => all.Count(r => Fits(r.T, s));
        var show = new ComboBox { ItemsSource = Enumerable.Range(0, 5).Select(i => ShowNames[i] + " (" + Count((Show)i) + ")").ToList(), SelectedIndex = (int)_show };
        var rows = new System.Collections.ObjectModel.ObservableCollection<TestRow>();
        var count = U.Muted("");
        void Filter()
        {
            _find = find.Text; _network = net.SelectedItem as string ?? nets[0]; _partner = partner.SelectedItem as string ?? partners[0]; _kind = kind.SelectedItem as string ?? kinds[0];
            _area = area.SelectedItem as string ?? "All areas"; _models = models.SelectedItem as string ?? "Latest and IFC"; _type = type.SelectedItem as string ?? "Hard and clearance"; _show = (Show)Math.Max(0, show.SelectedIndex);
            // Words all must appear; a word starting with - must not.
            var words = _find.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            rows.Clear();
            foreach (var r in all.Where(r => Fits(r.T, _show) &&
                words.All(w => w.StartsWith('-') && w.Length > 1 ? !r.T.Name.Contains(w[1..], StringComparison.OrdinalIgnoreCase) : (r.T.Name + " " + r.T.Missing).Contains(w, StringComparison.OrdinalIgnoreCase)) &&
                (_network == nets[0] || r.T.Network == _network) && (_partner == partners[0] || r.T.Partner == _partner) && (_kind == kinds[0] || r.T.Kind == _kind) &&
                (_area == "All areas" || r.T.Area == _area) &&
                (_models == "Latest and IFC" || (_models == "IFC") == r.T.Ifc) && (_type == "Hard and clearance" || (_type == "Clearance") == r.T.Clearance)))
                rows.Add(r);
            count.Text = rows.Count + " of " + all.Count + " tests";
        }
        find.TextChanged += (_, _) => Filter();
        foreach (var c in new[] { net, partner, kind, area, models, type, show }) c.SelectionChanged += (_, _) => Filter();
        Filter();

        var g = U.Grid(rows, multi: true);
        U.Check(g, "On", nameof(TestRow.On));
        U.Cell<TestRow>(g, "Test", r => U.T(r.T.Name, 13.5, null, r.T.InNwf ? "Ink" : "Muted"), star: true);
        U.Cell<TestRow>(g, "Partner", r => r.T.Kind == PartnerKind.Wet ? U.Tag("Wet", "AccentHover", "AccentSoft") : r.T.Kind == PartnerKind.Dry ? U.Tag("Dry", "Warning", "WarningSoft") : U.Tag("Other", "Muted", "RuleLight"), 70);
        U.Col(g, "Type", nameof(TestRow.Type), 85);
        U.Cell<TestRow>(g, "Clearance mm", r =>
        {
            if (!r.T.Clearance) return U.T("0", 13.5, null, "Muted");
            var box = new TextBox { Text = r.T.ValueMm.ToString("0.###", CultureInfo.InvariantCulture), Width = 80, MinHeight = 28 };
            if (r.T.Changed) { box.Background = U.B("AccentSoft"); box.BorderBrush = U.B("Accent"); box.FontWeight = FontWeights.Bold; }
            U.AutomationName(box, "Clearance in mm for " + r.T.Name);
            box.LostFocus += (_, _) =>
            {
                if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) || mm < 0) { box.Text = r.T.ValueMm.ToString(CultureInfo.InvariantCulture); return; }
                if (Math.Abs(mm - r.T.ValueMm) < 1e-9) return;
                SetClearance(setup, r.T, mm); P.Save(); W.Reshow();
            };
            return box;
        }, 115);
        U.Cell<TestRow>(g, "Note", r =>
            r.T.Missing.Length > 0 ? U.Tag("Can't be made: " + char.ToLowerInvariant(r.T.Missing[0]) + r.T.Missing[1..], "Danger", "DangerSoft") :
            r.T.Off ? U.Tag("Off in this setup", "Muted", "RuleLight") :
            r.T.Added ? U.Tag("Added here", "AccentHover", "AccentSoft") :
            r.T.Changed ? U.Tag("Changed here (matrix: " + r.T.MatrixValueMm.ToString("0.###", CultureInfo.InvariantCulture) + ")", "AccentHover", "AccentSoft") : new Border(), 270);
        g.MaxHeight = 560;

        // Several at once: what is selected, or everything shown when nothing is selected.
        List<PlannedTest> Picked()
        {
            var sel = g.SelectedItems.OfType<TestRow>().ToList();
            return (sel.Count > 0 ? sel : rows.ToList()).Select(r => r.T).ToList();
        }
        string Which() => g.SelectedItems.Count > 0 ? g.SelectedItems.Count + " selected tests" : "all " + rows.Count + " tests shown";
        void Done() { P.Save(); W.Reshow(); }
        void OnOff(bool on)
        {
            foreach (var t in Picked().Where(t => t.Missing.Length == 0)) { setup.TestsOff.Remove(t.Key); if (!on) setup.TestsOff.Add(t.Key); }
            Done();
        }
        void Clearance()
        {
            var picked = Picked(); var clr = picked.Where(t => t.Clearance).ToList();
            if (clr.Count == 0) { MessageBox.Show(W, "No clearance tests in " + Which() + ". Hard tests stay at 0 mm; use Add clearance test for them.", "Clearance"); return; }
            string? text = Ask.Text(W, "Clearance", "Clearance in mm for " + clr.Count + " clearance tests (" + Which() + ")", clr[0].ValueMm.ToString("0.###", CultureInfo.InvariantCulture));
            if (text == null) return;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) || mm < 0) { MessageBox.Show(W, "Type a number of millimetres, for example 500.", "Clearance"); return; }
            foreach (var t in clr) SetClearance(setup, t, mm);
            Done();
        }
        void AddClearance()
        {
            var hard = Picked().Where(t => !t.Clearance && t.Missing.Length == 0 && !hasClearance.Contains(t.MatrixId + "|" + t.Area + "|" + t.Ifc)).ToList();
            if (hard.Count == 0) { MessageBox.Show(W, "Every hard test in " + Which() + " already has a clearance test.", "Add clearance test"); return; }
            string? text = Ask.Text(W, "Add clearance test", "A clearance test beside " + hard.Count + " hard tests that have none (" + Which() + "). Clearance in mm:", "300");
            if (text == null) return;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) || mm <= 0) { MessageBox.Show(W, "Type a number of millimetres above 0, for example 500.", "Add clearance test"); return; }
            foreach (var t in hard) setup.AddedClearances[t.Key] = mm;
            Done();
        }
        void Reset()
        {
            var picked = Picked();
            if (MessageBox.Show(W, "Put " + Which() + " back as the matrix has them (on, matrix clearances, added clearance tests removed)?", "Back to the matrix", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            foreach (var t in picked)
            {
                setup.TestsOff.Remove(t.Key);
                if (t.Added) { setup.AddedClearances.Remove(HardKey(t)); continue; }
                // The matrix value, also where an older setup-wide value would otherwise still apply (review finding).
                if (t.Clearance) SetClearance(setup, t, t.MatrixValueMm);
                // A hard test: its added clearance test goes, with that test's on / off state.
                setup.AddedClearances.Remove(t.Key);
                setup.TestsOff.Remove(PlannedTest.PlanKey(t.MatrixId.Replace("|HARD|", "|CLR+|"), t.Area, t.Ifc));
            }
            Done();
        }
        var batch = U.Card(U.Row(8,
            U.Muted("Change the selected tests (none selected: all shown):"),
            U.Btn("Select all shown", () => g.SelectAll(), small: true),
            U.Btn("Turn on", () => OnOff(true), small: true),
            U.Btn("Turn off", () => OnOff(false), small: true),
            U.Btn("Clearance…", Clearance, small: true),
            U.Btn("Add clearance test…", AddClearance, small: true),
            U.Btn("Back to the matrix", Reset, small: true)), 10);

        var filters = U.Row(0, U.Field("Find", find), U.Field("Network", net), U.Field("Partner", partner), U.Field("Wet / dry", kind), U.Field("Area", area), U.Field("Models", models), U.Field("Type", type), U.Field("Show", show));
        var head = U.Bar(U.Stack(4, U.Link("‹ Build NWF", () => W.GoStep(3)), U.H1("Tests of setup “" + setup.Name + "”"),
            U.Muted("Changes here are for this setup only. To change every NWF, edit the clash matrix.")), count);
        return Frame(head, filters, batch, U.Card(g, 0));
    }

    static bool Fits(PlannedTest t, Show s) => s switch
    {
        Show.InNwf => t.InNwf,
        Show.Off => t.Off,
        Show.Changed => t.Changed,
        Show.NotMade => t.Missing.Length > 0,
        _ => true,
    };

    public override UIElement? Footer() => U.Bar(U.Muted("Hard tests stay at 0 mm. Kept in the setup as you change them. Partner kind: Wet = storm, drainage, sewer, fire, water, fuel; Dry = dry networks, AGL, MET, electric, telecom."),
        U.Btn("Reset the whole setup", () =>
        {
            var setup = S.Setup;
            if (setup.TestsOff.Count + setup.Clearances.Count + setup.AddedClearances.Count == 0) return;
            if (MessageBox.Show(W, "Turn every test back on, use the matrix clearances and remove added clearance tests in “" + setup.Name + "”?", "Reset to the matrix", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            setup.TestsOff.Clear(); setup.Clearances.Clear(); setup.AddedClearances.Clear(); P.Save(); W.Reshow();
        }),
        U.Btn("Done", () => W.GoStep(3), primary: true));
}
