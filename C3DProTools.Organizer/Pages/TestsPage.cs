using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>The tests of one setup: turn single tests off, change a clearance for this setup only.</summary>
public sealed class TestsPage : Page
{
    public enum Show { All, InNwf, Off, Changed, NotMade }
    static readonly string[] ShowNames = { "All", "In this NWF", "Off in this setup", "Changed in this setup", "Can't be made" };
    Show _show;
    string _find;
    static string _network = "All networks", _area = "All areas", _models = "Latest and IFC", _type = "Hard and clearance";

    public TestsPage(MainWindow w, Show show, string? find) : base(w)
    {
        _show = show;
        // From a Check card: show those tests (the missing partner's words).
        _find = find == null ? "" : find.Replace("No model for ", "").Split(" in ")[0];
        if (find != null) { _network = "All networks"; _area = "All areas"; }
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

    public override UIElement Build()
    {
        if (P.Matrix == null) return Frame(U.H1("The clash matrix could not be read"), U.Muted(P.MatrixError));
        var setup = S.Setup;
        var plan = P.Plan(setup);
        var all = plan.Tests.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => new TestRow { T = t, Setup = setup, Save = P.Save }).ToList();

        var find = new TextBox { Text = _find, MinWidth = 240 };
        var nets = new[] { "All networks" }.Concat(P.Matrix.Networks.Select(n => n.Label)).ToList();
        var net = new ComboBox { ItemsSource = nets, SelectedItem = nets.Contains(_network) ? _network : nets[0] };
        var area = new ComboBox { ItemsSource = new[] { "All areas", "North", "Central", "South" }, SelectedItem = _area };
        var models = new ComboBox { ItemsSource = new[] { "Latest and IFC", "Latest", "IFC" }, SelectedItem = _models };
        var type = new ComboBox { ItemsSource = new[] { "Hard and clearance", "Hard", "Clearance" }, SelectedItem = _type };
        int Count(Show s) => all.Count(r => Fits(r.T, s));
        var show = new ComboBox { ItemsSource = Enumerable.Range(0, 5).Select(i => ShowNames[i] + " (" + Count((Show)i) + ")").ToList(), SelectedIndex = (int)_show };
        var rows = new System.Collections.ObjectModel.ObservableCollection<TestRow>();
        var count = U.Muted("");
        void Filter()
        {
            _find = find.Text; _network = net.SelectedItem as string ?? nets[0]; _area = area.SelectedItem as string ?? "All areas";
            _models = models.SelectedItem as string ?? "Latest and IFC"; _type = type.SelectedItem as string ?? "Hard and clearance"; _show = (Show)Math.Max(0, show.SelectedIndex);
            // Words all must appear; a word starting with - must not.
            var words = _find.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            rows.Clear();
            foreach (var r in all.Where(r => Fits(r.T, _show) &&
                words.All(w => w.StartsWith('-') && w.Length > 1 ? !r.T.Name.Contains(w[1..], StringComparison.OrdinalIgnoreCase) : (r.T.Name + " " + r.T.Missing).Contains(w, StringComparison.OrdinalIgnoreCase)) &&
                (_network == nets[0] || r.T.Network == _network) && (_area == "All areas" || r.T.Area == _area) &&
                (_models == "Latest and IFC" || (_models == "IFC") == r.T.Ifc) && (_type == "Hard and clearance" || (_type == "Clearance") == r.T.Clearance)))
                rows.Add(r);
            count.Text = rows.Count + " of " + all.Count + " tests";
        }
        find.TextChanged += (_, _) => Filter();
        foreach (var c in new[] { net, area, models, type, show }) c.SelectionChanged += (_, _) => Filter();
        Filter();

        var g = U.Grid(rows);
        U.Check(g, "On", nameof(TestRow.On));
        U.Cell<TestRow>(g, "Test", r => U.T(r.T.Name, 13.5, null, r.T.InNwf ? "Ink" : "Muted"), star: true);
        U.Col(g, "Type", nameof(TestRow.Type), 90);
        U.Cell<TestRow>(g, "Clearance mm", r =>
        {
            if (!r.T.Clearance) return U.T("0", 13.5, null, "Muted");
            var box = new TextBox { Text = r.T.ValueMm.ToString("0.###", CultureInfo.InvariantCulture), Width = 80, MinHeight = 28 };
            if (r.T.Changed) { box.Background = U.B("AccentSoft"); box.BorderBrush = U.B("Accent"); box.FontWeight = FontWeights.Bold; }
            U.AutomationName(box, "Clearance in mm for " + r.T.Name);
            box.LostFocus += (_, _) =>
            {
                if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) || mm < 0) { box.Text = r.T.ValueMm.ToString(CultureInfo.InvariantCulture); return; }
                if (Math.Abs(mm - r.T.MatrixValueMm) < 1e-9) setup.Clearances.Remove(r.T.MatrixId); else setup.Clearances[r.T.MatrixId] = mm;
                if (Math.Abs(mm - r.T.ValueMm) > 1e-9) { P.Save(); W.Reshow(); }
            };
            return box;
        }, 120);
        U.Cell<TestRow>(g, "Note", r =>
            r.T.Missing.Length > 0 ? U.Tag("Can't be made: " + char.ToLowerInvariant(r.T.Missing[0]) + r.T.Missing[1..], "Danger", "DangerSoft") :
            r.T.Off ? U.Tag("Off in this setup", "Muted", "RuleLight") :
            r.T.Changed ? U.Tag("Changed here (matrix: " + r.T.MatrixValueMm.ToString("0.###", CultureInfo.InvariantCulture) + ")", "AccentHover", "AccentSoft") : new Border(), 330);

        var filters = U.Row(0, U.Field("Find", find), U.Field("Network", net), U.Field("Area", area), U.Field("Models", models), U.Field("Type", type), U.Field("Show", show));
        var head = U.Bar(U.Stack(4, U.Link("‹ Build NWF", () => W.GoStep(3)), U.H1("Tests of setup “" + setup.Name + "”"),
            U.Muted("Changes here are for this setup only. To change every NWF, edit the clash matrix.")), count);
        g.MaxHeight = 620;
        return Frame(head, filters, U.Card(g, 0));
    }

    static bool Fits(PlannedTest t, Show s) => s switch
    {
        Show.InNwf => t.InNwf,
        Show.Off => t.Off,
        Show.Changed => t.Changed,
        Show.NotMade => t.Missing.Length > 0,
        _ => true,
    };

    public override UIElement? Footer() => U.Bar(U.Muted("Hard tests stay at 0 mm. Kept in the setup as you change them."),
        U.Btn("Reset to the matrix", () =>
        {
            var setup = S.Setup;
            if (setup.TestsOff.Count + setup.Clearances.Count == 0) return;
            if (MessageBox.Show(W, "Turn every test back on and use the matrix clearances in “" + setup.Name + "”?", "Reset to the matrix", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            setup.TestsOff.Clear(); setup.Clearances.Clear(); P.Save(); W.Reshow();
        }),
        U.Btn("Done", () => W.GoStep(3), primary: true));
}
