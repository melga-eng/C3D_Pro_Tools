using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using System.Windows.Media;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>Step 2: your models against the clash matrix, area by area.</summary>
public sealed class CheckPage : Page
{
    public override int Step => 2;
    public CheckPage(MainWindow w) : base(w) { }

    public override UIElement Build()
    {
        if (P.Matrix == null) return Frame(U.H1("The clash matrix could not be read"), U.Muted(P.MatrixError), U.Btn("Choose the workbook in Settings", () => W.Show(new SettingsPage(W))));
        var setup = S.Setup;
        var plan = P.Plan(setup);
        int asked = plan.Tests.Count, made = plan.Tests.Count(t => t.Missing.Length == 0), missing = asked - made;
        var unread = P.FactsToRead();

        // Cards: what to look at, most important first.
        var cards = new List<UIElement>();
        if (unread.Count > 0)
            cards.Add(Card(unread.Count + (unread.Count == 1 ? " model not looked inside yet" : " models not looked inside yet"),
                "Partners like existing utilities sit inside combined models (Sewerage.dwg inside GEO 000066). Navisworks reads them in the background, about 20 seconds a model.",
                "Danger", U.Btn("Look inside them", async () => await ReadInsides(), primary: true, small: true)));
        foreach (var bad in P.Unreadable())
            cards.Add(Card("Navisworks cannot open " + Path.GetFileName(bad.Path),
                bad.Error.Split('\n')[0].Trim() + " Its tests only use what its file name says. Replace it with a good copy (Undo the update in All models, or a new download), then look again.", "Danger",
                U.Row(8, U.Btn("All models", () => W.Show(new ModelsPage(W)), small: true),
                         U.Btn("Try again", () => { P.State.Facts.RemoveAll(f => f.Path == bad.Path); P.Save(); W.Reshow(); }, small: true))));
        foreach (var g in plan.NotMade.GroupBy(t => t.Missing.Substring(0, t.Missing.LastIndexOf(" in ", StringComparison.Ordinal))).OrderByDescending(g => g.Count()))
        {
            string areas = string.Join(", ", Areas.All.Where(a => g.Any(t => t.Area == a)));
            cards.Add(Card(g.Count() + " tests: " + char.ToLowerInvariant(g.Key[0]) + g.Key.Substring(1), "In " + areas + ". Add the model in step 1, or check its search set in the clash matrix.", "Rule",
                U.Row(8, U.Btn("See the tests", () => W.Show(new TestsPage(W, TestsPage.Show.NotMade, g.First().Missing)), small: true))));
        }
        var auto = DoneForYou(plan);
        var autoBox = auto.Count == 0 ? null : new Expander
        {
            Header = U.T("Done for you (" + auto.Count + ")", 14, FontWeights.SemiBold),
            Content = U.Stack(8, auto.Select(a => (UIElement)U.T("• " + a, 13.5)).ToArray()),
        };
        var right = U.Stack(14, new UIElement?[] { U.H2(cards.Count == 0 ? "Nothing to check" : "To check (" + cards.Count + ")") }.Concat(cards).Append(autoBox == null ? null : U.Card(autoBox, 12)).ToArray());

        var bar = new ProgressBar { Maximum = Math.Max(asked, 1), Value = made, Height = 12, Foreground = U.B("Success"), Background = U.B("DangerSoft"), BorderThickness = new Thickness(0) };
        U.AutomationName(bar, made + " of " + asked + " tests can be made");
        var matrixCard = U.Card(U.Stack(10,
            U.Bar(U.H2("The clash matrix asks for " + asked + " tests. Your models make " + made + "."), U.Link("See all " + asked, () => W.Show(new TestsPage(W, TestsPage.Show.All, null)))),
            bar,
            U.Row(20, U.T(made + " ready", 13, FontWeights.SemiBold, "Success"), missing > 0 ? U.T(missing + " missing a model on one side", 13, FontWeights.SemiBold, "Danger") : null,
                  U.Muted("Setup: " + setup.Name + " (" + string.Join(", ", setup.Areas) + ")", 13))));

        var grid = Coverage(plan);
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
        Grid.SetColumn(grid, 0); Grid.SetColumn(right, 2);
        columns.Children.Add(grid); columns.Children.Add(right);

        int things = cards.Count;
        return Frame(U.Stack(6, U.H1(things == 0 ? "Ready to build" : things == 1 ? "1 thing to check before you build" : things + " things to check before you build"),
                               U.Muted("Your models against the clash matrix, area by area.")), matrixCard, columns);
    }

    static Border Card(string title, string text, string border, UIElement action) =>
        U.Card(U.Stack(8, U.T(title, 15, FontWeights.Bold), U.Muted(text, 13.5), action), 16, border);

    /// <summary>The rules applied without asking: which IFC models the shop drawings replace, and where IFC is used for want of one.</summary>
    List<string> DoneForYou(BuildPlan plan)
    {
        var lines = new List<string>();
        var s = P.State;
        foreach (var jcb in s.Models.Where(m => m.Use && Docs.Issuer(m.Path) == "JCB"))
        {
            var areas = plan.Setup.Areas.Where(a => jcb.Areas.Contains(a)).ToList();
            var replacedIn = areas.Where(a => !Planner.Scope(s, a, false, plan.Setup.ModelsOff).Contains(jcb)).ToList();
            var usedIn = areas.Except(replacedIn).ToList();
            string name = Docs.Short(jcb.Path) + " (" + (s.Component(jcb.Path) ?? "") + ")";
            if (replacedIn.Count > 0) lines.Add("The shop drawing (FCC) replaces " + name + " in " + string.Join(", ", replacedIn) + ".");
            if (usedIn.Count > 0 && replacedIn.Count > 0) lines.Add(string.Join(", ", usedIn) + " uses the IFC model " + name + " until a shop drawing comes.");
        }
        int hidden = plan.Hide.Count(h => Docs.Issuer(h) == "JCB" && !(s.Model(h)?.Hide ?? false));
        if (hidden > 0) lines.Add(hidden + " IFC models replaced everywhere go into the HIDE set.");
        return lines;
    }

    UIElement Coverage(BuildPlan plan)
    {
        var areas = Areas.All.Where(plan.Setup.Areas.Contains).ToList();
        var g = new Grid { Margin = new Thickness(8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var _ in areas) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Put(UIElement e, int row, int col, int span = 1) { Grid.SetRow(e, row); Grid.SetColumn(e, col); Grid.SetColumnSpan(e, span); g.Children.Add(e); }
        g.RowDefinitions.Add(new RowDefinition());
        Put(U.T("Network / partner", 12, FontWeights.SemiBold, "Muted", new Thickness(8, 4, 8, 6)), 0, 0);
        for (int i = 0; i < areas.Count; i++) Put(U.T(areas[i], 12, FontWeights.SemiBold, "Muted", new Thickness(4, 4, 4, 6)), 0, i + 1);
        int r = 1;
        foreach (var row in plan.Coverage)
        {
            g.RowDefinitions.Add(new RowDefinition());
            Put(U.T(row.Name, 13, row.Network ? FontWeights.SemiBold : FontWeights.Normal, "Ink", new Thickness(8, 6, 12, 6)), r, 0);
            var first = row.Latest[areas[0]];
            bool sameEverywhere = areas.All(a => row.Latest[a].SequenceEqual(first, StringComparer.OrdinalIgnoreCase)) && first.Count > 0 && first.All(m => (P.State.Model(m)?.Areas.Count ?? 0) == 3);
            if (sameEverywhere) Put(Cell(row.Latest[areas[0]], row.Ifc[areas[0]], true), r, 1, areas.Count);
            else for (int i = 0; i < areas.Count; i++) Put(Cell(row.Latest[areas[i]], row.Ifc[areas[i]], false), r, i + 1);
            r++;
        }
        var legend = U.Row(16, U.Tag("Latest", "Success", "SuccessSoft"), U.Muted("shop drawing (FCC) or own model", 12), U.Tag("IFC only", "Warning", "WarningSoft"), U.Muted("IFC model used", 12), U.Tag("No model", "Danger", "DangerSoft"), U.Muted("its tests are skipped", 12));
        legend.Margin = new Thickness(16, 4, 16, 12);
        var title = U.Row(8, U.H2("Model used per area"), U.Muted("· point at a box for its models", 13));
        title.Margin = new Thickness(16, 12, 16, 8);
        return U.Card(U.Stack(0, title, g, legend), 0);
    }

    Border Cell(List<string> latest, List<string> ifc, bool allAreas)
    {
        string text, fg, bg;
        if (latest.Count == 0) { text = "No model"; fg = "Danger"; bg = "DangerSoft"; }
        else
        {
            var newest = latest.Select(m => P.DiskFile(m)?.ModifiedUtc).Where(d => d.HasValue).Select(d => d!.Value).DefaultIfEmpty().Max();
            string date = newest == default ? "" : " · " + newest.ToLocalTime().ToString("d MMM");
            bool onlyIfc = latest.All(m => Docs.Issuer(m) == "JCB");
            if (onlyIfc) { text = "IFC only (JCB)" + date; fg = "Warning"; bg = "WarningSoft"; }
            else if (allAreas) { text = "One model set for all areas" + date; fg = "Purple"; bg = "PurpleSoft"; }
            else { text = (latest.Count > 1 ? latest.Count + " models" : "Latest") + date; fg = "Success"; bg = "SuccessSoft"; }
        }
        var tip = latest.Count == 0 ? "No model in this area" : string.Join("\n", latest.Select(Path.GetFileName));
        if (!ifc.SequenceEqual(latest, StringComparer.OrdinalIgnoreCase)) tip += "\n\nIFC tests use:\n" + string.Join("\n", ifc.Select(Path.GetFileName));
        return new Border
        {
            Background = U.B(bg), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(3), ToolTip = tip,
            Child = new TextBlock { Text = text, Foreground = U.B(fg), FontSize = 12, FontWeight = fg == "Success" || fg == "Purple" ? FontWeights.Normal : FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
        };
    }

    async Task ReadInsides()
    {
        if (S.Navis == null) { MessageBox.Show(W, "The Navisworks helper was not found. Install C3D Pro for Navisworks, or set its folder in Settings.", "Look inside models"); return; }
        int read = 0;
        await W.Busy("Looking inside models in Navisworks", async (say, cancel) => read = await Operations.ReadInsides(P, S.Navis, say, cancel));
        var bad = P.Unreadable();
        if (bad.Count > 0) MessageBox.Show(W, "Navisworks could not open " + string.Join(", ", bad.Select(b => Path.GetFileName(b.Path))) + ". The Check screen lists " + (bad.Count == 1 ? "it" : "them") + ".", "Look inside models");
        W.Reshow();
    }

    public override UIElement? Footer() => U.Bar(U.Muted("You can build with items still open. Step 4 lists the tests that were not made."),
        U.Btn("Back", () => W.GoStep(1)), U.Btn("Next: build NWF", () => { S.Done.Add(2); W.GoStep(3); }, primary: true));
}
