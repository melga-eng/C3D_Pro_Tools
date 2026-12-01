using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>Step 3: build an NWF from a saved setup. Every change is kept in the setup at once.</summary>
public sealed class BuildPage : Page
{
    public override int Step => 3;
    public BuildPage(MainWindow w) : base(w) { }

    void Keep() { P.Save(); W.Reshow(); }

    public override UIElement Build()
    {
        if (P.Matrix == null) return Frame(U.H1("The clash matrix could not be read"), U.Muted(P.MatrixError));
        var setup = S.Setup;
        var plan = P.Plan(setup);

        var setups = new ComboBox { ItemsSource = P.State.Setups.Select(s => s.Name).ToList(), SelectedItem = setup.Name, MinWidth = 240, FontWeight = FontWeights.SemiBold };
        setups.SelectionChanged += (_, _) => { if (setups.SelectedItem is string n && n != setup.Name) { P.State.LastSetup = n; Keep(); } };
        var head = U.Bar(U.Stack(6, U.H1("Build an NWF"), U.Muted("Pick a saved setup, or change anything below: it is kept in the setup.")),
            U.Field("Setup", setups),
            U.Btn("Save as new setup…", () =>
            {
                string? name = Ask.Text(W, "New setup", "Name of the new setup", setup.Name + " (copy)");
                if (name == null) return;
                if (P.State.Setups.Any(s => s.Name == name)) { MessageBox.Show(W, "A setup with that name exists.", "New setup"); return; }
                P.State.Setups.Add(setup.Copy(name)); P.State.LastSetup = name; Keep();
            }),
            P.State.Setups.Count > 1 ? U.Btn("Delete setup", () =>
            {
                if (MessageBox.Show(W, "Delete the setup \"" + setup.Name + "\"? Its NWFs stay.", "Delete setup", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                P.State.Setups.Remove(setup); P.State.LastSetup = P.State.Setups[0].Name; Keep();
            }, small: true) : new Border());

        var areas = new WrapPanel();
        foreach (string a in Areas.All)
        {
            string area = a;
            areas.Children.Add(U.Pill(a, setup.Areas.Contains(a), on => { if (on) setup.Areas.Add(area); else setup.Areas.Remove(area); setup.Areas = Areas.All.Where(setup.Areas.Contains).ToList(); Keep(); }));
        }
        var nets = new WrapPanel();
        var labels = P.Matrix.Networks.Select(n => n.Label).ToList();
        foreach (string l in labels)
        {
            string label = l;
            bool on = setup.Networks.Count == 0 || setup.Networks.Contains(l);
            nets.Children.Add(U.Pill(l, on, now =>
            {
                var list = setup.Networks.Count == 0 ? new List<string>(labels) : setup.Networks;
                if (now) list.Add(label); else list.Remove(label);
                setup.Networks = list.Distinct().Count() == labels.Count ? new List<string>() : labels.Where(list.Contains).ToList();
                Keep();
            }));
        }
        RadioButton Radio(string text, ModelsChoice c)
        {
            var r = new RadioButton { Content = text, IsChecked = setup.Models == c, GroupName = "models" };
            r.Checked += (_, _) => { if (setup.Models != c) { setup.Models = c; Keep(); } };
            return r;
        }
        int inUse = P.State.Models.Count(m => m.Use);
        var models = U.Stack(12,
            U.Row(24, Radio("Latest and IFC", ModelsChoice.Both), Radio("Latest only", ModelsChoice.Latest), Radio("IFC only", ModelsChoice.Ifc)),
            U.Muted("Latest tests use the shop drawings (FCC); the [IFC] copies use the IFC models (JCB) where they differ."),
            U.Line(),
            U.Bar(U.T(plan.Models.Count + " of " + inUse + " models in use · " + plan.Hide.Count + " hidden, " + plan.Transparent.Count + " transparent in Navisworks", 14),
                  U.Link("Choose models for this NWF", () => W.Show(new ModelsPage(W, forSetup: true)))));
        int off = setup.TestsOff.Count, changed = setup.Clearances.Count + setup.AddedClearances.Count;
        var tests = U.Bar(U.Stack(4, U.T("Tests", 15, FontWeights.Bold), U.Muted("From the clash matrix." + (off + changed == 0 ? "" : " This setup turns " + off + (off == 1 ? " test" : " tests") + " off and changes " + changed + (changed == 1 ? " clearance." : " clearances.")))),
            U.Btn("Edit tests", () => W.Show(new TestsPage(W, TestsPage.Show.InNwf, null)), small: true));

        var left = U.Stack(14,
            U.Card(U.Stack(10, U.T("Areas", 15, FontWeights.Bold), areas), 18),
            U.Card(U.Stack(10, U.T("Networks", 15, FontWeights.Bold), nets), 18),
            U.Card(U.Stack(10, U.T("Models", 15, FontWeights.Bold), models), 18),
            U.Card(tests, 18));

        var made = plan.InNwf.ToList();
        UIElement Num(string k, int v) => U.Stack(2, U.T(k, 12.5, null, "Muted"), U.T(v.ToString("N0"), 15, FontWeights.SemiBold));
        var numbers = new UniformGrid2(2,
            Num("Hard (0 mm)", made.Count(t => !t.Clearance)), Num("Clearance", made.Count(t => t.Clearance)),
            Num("Latest", made.Count(t => !t.Ifc)), Num("IFC", made.Count(t => t.Ifc)),
            Num("North", made.Count(t => t.Area == "North")), Num("Central", made.Count(t => t.Area == "Central")),
            Num("South", made.Count(t => t.Area == "South")), Num("Models", plan.Models.Count));
        string compare = Compare(setup, made);
        string nwf = P.NewBuildPath(setup, DateTime.Now);
        var build = U.Btn("Build NWF", async () => await BuildNow(setup), primary: true);
        build.MinHeight = 44; build.FontSize = 15; build.IsEnabled = made.Count > 0 && S.Navis != null;
        var summary = U.Card(U.Stack(12,
            U.T("This NWF will have", 15, FontWeights.Bold),
            U.Row(6, U.T(made.Count.ToString("N0"), 40, FontWeights.Bold), U.T("clash tests", 18, FontWeights.SemiBold, "Ink", new Thickness(0, 18, 0, 0))),
            numbers,
            U.Line(),
            plan.NotMade.Any() ? U.Row(6, U.T(plan.NotMade.Count() + " matrix tests can't be made (a model is missing).", 13.5, null, "Danger"), U.Link("Why", () => W.GoStep(2))) : U.T("Every matrix test can be made.", 13.5, null, "Success"),
            compare.Length > 0 ? U.T(compare, 13.5) : null,
            U.Stack(2, U.T("Saved as", 12.5, null, "Muted"), U.Mono(ProjectPaths.Relative(nwf, P.Root))),
            S.Navis == null ? U.Tag("The Navisworks helper was not found (Settings)", "Danger", "DangerSoft") : null,
            build), 20);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
        Grid.SetColumn(left, 0); Grid.SetColumn(summary, 2); summary.VerticalAlignment = VerticalAlignment.Top;
        columns.Children.Add(left); columns.Children.Add(summary);
        return Frame(head, columns);
    }

    /// <summary>"Compared with 30 Nov 11:31: 2 tests added, 1 removed."</summary>
    string Compare(Setup setup, List<PlannedTest> made)
    {
        var last = P.Builds().Select(n => (Nwf: n, M: BuildManifest.Load(n))).FirstOrDefault(x => x.M?.Setup.Name == setup.Name);
        if (last.M == null) return "";
        var before = new HashSet<string>(last.M.Tests.Where(t => t.InNwf).Select(t => t.Name));
        var now = new HashSet<string>(made.Select(t => t.Name));
        int added = now.Count(n => !before.Contains(n)), removed = before.Count(n => !now.Contains(n));
        int newer = P.OnDisk.Count(f => f.ModifiedUtc > last.M.BuiltUtc);
        string when = last.M.BuiltUtc.ToLocalTime().ToString("d MMM HH:mm");
        var parts = new List<string>();
        if (added + removed == 0) parts.Add("same tests"); else { if (added > 0) parts.Add(added + " tests added"); if (removed > 0) parts.Add(removed + " removed"); }
        if (newer > 0) parts.Add(newer + (newer == 1 ? " newer model" : " newer models"));
        return "Compared with the build of " + when + ": " + string.Join(", ", parts) + ".";
    }

    async Task BuildNow(Setup setup)
    {
        Operations.BuildOutcome? outcome = null;
        bool ok = await W.Busy("Building the NWF in Navisworks", async (say, cancel) => outcome = await Operations.Build(P, S.Navis!, setup, say, cancel));
        if (!ok || outcome == null) return;
        S.LastBuild = outcome;
        if (outcome.Report.Ok) S.Done.Add(3);
        W.Show(new DonePage(W));
    }
}

/// <summary>Step 3 finished: what was built and checked.</summary>
public sealed class DonePage : Page
{
    public override int Step => 3;
    public DonePage(MainWindow w) : base(w) { }

    public override UIElement Build()
    {
        var o = S.LastBuild!;
        var r = o.Report;
        var made = o.Plan.InNwf.ToList();
        UIElement Line(bool ok, string text) => U.Row(12, U.T(ok ? "✓" : "!", 16, FontWeights.Bold, ok ? "Success" : "Warning"), U.T(text, 15));
        var lines = new List<UIElement>();
        if (r.Ok)
        {
            lines.Add(Line(true, r.Models + " models added"));
            lines.Add(Line(true, r.Sets.ToString("N0") + " selection sets, HIDE and Transparant at the top"));
            lines.Add(Line(true, r.Tests + " clash tests (" + made.Count(t => !t.Clearance) + " hard, " + made.Count(t => t.Clearance) + " clearance)"));
            lines.Add(Line(true, "Opened again: every test has models on both sides; viewpoint lighting off"));
        }
        else lines.Add(U.T(r.Error.Length > 0 ? r.Error : "The build did not finish.", 14, null, "Danger"));
        foreach (string e in r.EmptyTests.Take(10)) lines.Add(Line(false, "Empty: " + e));
        if (r.EmptySets.Count > 0) lines.Add(Line(false, r.EmptySets.Count + " search sets found nothing: " + string.Join(", ", r.EmptySets.Take(6))));
        int notMade = o.Plan.NotMade.Count();
        if (notMade > 0) lines.Add(Line(false, notMade + " matrix tests not made (a model is missing); step 4 lists them"));
        bool exists = File.Exists(o.Nwf);
        var body = U.Stack(24,
            U.Stack(8, U.H1(r.Ok ? "NWF built and checked" : "The NWF has a problem"), U.Mono(o.Nwf)),
            U.Card(U.Stack(12, lines.ToArray()), 22),
            U.Row(12,
                exists ? U.Btn("Open in Navisworks", () => Process.Start(new ProcessStartInfo(o.Nwf) { UseShellExecute = true }), primary: true) : null,
                exists ? U.Btn("Open folder", () => Process.Start("explorer.exe", "/select,\"" + o.Nwf + "\"")) : null,
                U.Muted("Then in Navisworks: C3D Pro › Run Clash Tests. Save, and come back to 4 · Results.")));
        body.MaxWidth = 820; body.Margin = new Thickness(24, 40, 24, 40);
        return U.Scroll(body);
    }

    public override UIElement? Footer() => U.Bar(new Border(), U.Btn("Back to the setup", () => W.GoStep(3)), U.Btn("Next: results", () => W.GoStep(4), primary: true));
}

/// <summary>A grid of equal columns that flows its children row by row.</summary>
public sealed class UniformGrid2 : System.Windows.Controls.Primitives.UniformGrid
{
    public UniformGrid2(int columns, params UIElement[] items)
    {
        Columns = columns;
        foreach (var i in items) { if (i is FrameworkElement f) f.Margin = new Thickness(0, 0, 12, 10); Children.Add(i); }
    }
}
