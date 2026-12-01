using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;
using Microsoft.Win32;

namespace C3DProTools.Organizer.Pages;

/// <summary>Step 4: after you ran the tests in Navisworks and saved, what is not done yet.</summary>
public sealed class ResultsPage : Page
{
    public override int Step => 4;
    public ResultsPage(MainWindow w) : base(w) { }

    public override UIElement Build()
    {
        var builds = P.Builds();
        string? nwf = S.ResultsNwf ?? S.LastBuild?.Nwf ?? builds.FirstOrDefault();
        var choices = builds.ToList();
        if (nwf != null && !choices.Contains(nwf, StringComparer.OrdinalIgnoreCase)) choices.Insert(0, nwf);
        var pick = new ComboBox { ItemsSource = choices.Select(Path.GetFileName).ToList(), SelectedIndex = nwf == null ? -1 : choices.FindIndex(c => c.Equals(nwf, StringComparison.OrdinalIgnoreCase)), MinWidth = 340 };
        pick.SelectionChanged += (_, _) => { if (pick.SelectedIndex >= 0) { S.ResultsNwf = choices[pick.SelectedIndex]; W.Reshow(); } };
        var other = U.Btn("Other NWF…", () =>
        {
            var d = new OpenFileDialog { Filter = "Navisworks|*.nwf;*.nwd", InitialDirectory = P.Root };
            if (d.ShowDialog(W) == true) { S.ResultsNwf = d.FileName; W.Reshow(); }
        }, small: true);
        var read = U.Btn("Read again", async () => await Read(nwf!), small: true);
        read.IsEnabled = nwf != null && S.Navis != null;

        if (nwf == null) return Frame(U.H1("No NWF yet"), U.Muted("Build one in step 3, run its tests in Navisworks and save it. Then come back here."), U.Row(10, other));
        if (!S.Results.TryGetValue(nwf, out var got))
        {
            W.Dispatcher.BeginInvoke(async () => { if (S.Navis != null && !S.Results.ContainsKey(nwf)) await Read(nwf); });
            return Frame(U.Bar(U.H1("Reading " + Path.GetFileName(nwf) + "…"), U.Field("NWF", pick), other));
        }
        var (report, check, when) = got;
        if (check == null) return Frame(U.Bar(U.H1("The NWF could not be read"), U.Field("NWF", pick), read, other), U.T(report.Error, 14, null, "Danger"));

        int gaps = (check.NotRun.Count > 0 ? 1 : 0) + (check.NotMade.Count > 0 ? 1 : 0) + (check.InNoTest.Count > 0 ? 1 : 0) + (check.Unreviewed > 0 ? 1 : 0);
        var head = U.Bar(U.Stack(6, U.H1(gaps == 0 ? "Nothing missed in this NWF" : gaps == 1 ? "1 gap left in this NWF" : gaps + " gaps left in this NWF"),
                                    U.Muted(Path.GetFileName(nwf) + ", saved " + File.GetLastWriteTime(nwf).ToString("d MMM HH:mm") + ", read at " + when.ToString("HH:mm") + ".")),
            U.Field("NWF", pick), read, other);

        Border Tile(int n, string label, string sub, string colour) => U.Card(U.Stack(6, U.T(n.ToString("N0"), 30, FontWeights.Bold, n == 0 ? "Success" : colour), U.T(label, 14, FontWeights.SemiBold), U.Muted(sub, 13)), 16, n == 0 ? "Rule" : colour);
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        foreach (var t in new[]
        {
            Tile(check.NotRun.Count, "Tests not run on today's models", check.NotRun.Count(n => n.Never) + " never run, " + check.NotRun.Count(n => !n.Never) + " run before a model was updated", "Danger"),
            check.FromOrganizer ? Tile(check.NotMade.Count, "Matrix tests not made", "A model is missing, or the test was removed from the NWF", "Danger")
                : U.Card(U.Stack(6, U.T("?", 30, FontWeights.Bold, "Muted"), U.T("Matrix tests not made", 14, FontWeights.SemiBold), U.Muted("Unknown: this NWF was not built here. Build one in step 3.", 13)), 16),
            Tile(check.InNoTest.Count, "Models in no test", check.LookOnly.Count > 0 ? check.LookOnly.Count + " more are only there to look at" : "Every model is in a test", "Warning"),
            Tile(check.Unreviewed, "Clashes not reviewed", "New or Active, in " + check.TestsWithUnreviewed + " tests", "Warning"),
        }) { t.Margin = new Thickness(0, 0, 12, 0); tiles.Children.Add(t); }

        UIElement? notRun = null;
        if (check.NotRun.Count > 0)
        {
            var g = U.Grid(check.NotRun);
            U.Col(g, "Test", nameof(NotRunTest.Name), star: true);
            U.Cell<NotRunTest>(g, "Why", n => U.Tag(n.Why, n.Never ? "Danger" : "Warning", n.Never ? "DangerSoft" : "WarningSoft"), 360);
            g.MaxHeight = 420;
            notRun = Section("Tests not run on today's models (" + check.NotRun.Count + ")", "Run them in Navisworks: C3D Pro › Run Clash Tests, then save.", g,
                U.Btn("Open in Navisworks", () => Process.Start(new ProcessStartInfo(nwf) { UseShellExecute = true }), primary: true, small: true));
        }
        var review = U.Grid(check.Review);
        U.Col(review, "Network", nameof(NetworkReview.Network), star: true);
        U.Col(review, "New", nameof(NetworkReview.New), 70);
        U.Col(review, "Active", nameof(NetworkReview.Active), 70);
        U.Col(review, "Tests", nameof(NetworkReview.Tests), 70);
        var reviewCard = Section("Clashes not reviewed", "Review them in Navisworks with Clash Grouper.", review);

        UIElement? notMade = null;
        if (check.NotMade.Count > 0)
        {
            var g = U.Grid(check.NotMade);
            U.Col(g, "Test", nameof(PlannedTest.Name), star: true);
            U.Col(g, "Missing", nameof(PlannedTest.Missing), 380);
            g.MaxHeight = 360;
            notMade = Section("Matrix tests not made (" + check.NotMade.Count + ")", null, g, U.Btn("Check in step 2", () => W.GoStep(2), small: true));
        }
        UIElement? noTest = check.InNoTest.Count == 0 ? null : U.Card(U.Stack(8, U.H2("Models in no test (" + check.InNoTest.Count + ")"), U.Muted(string.Join(", ", check.InNoTest)),
            U.Muted("No matrix search set finds them. Leave them out in All models, or add a search set in the clash matrix.")));

        return Frame(head, tiles, notRun, reviewCard, notMade, noTest);
    }

    async Task Read(string nwf)
    {
        if (S.Navis == null) return;
        (Protocol.Report, ResultsCheck?) got = default;
        bool ok = await W.Busy("Reading the NWF in Navisworks", async (say, cancel) => got = await Operations.Results(P, S.Navis, nwf, say, cancel));
        if (!ok) return;
        S.Results[nwf] = (got.Item1, got.Item2, DateTime.Now);
        S.ResultsNwf = nwf;
        if (got.Item2 != null && got.Item2.NotRun.Count == 0) S.Done.Add(4);
        W.Reshow();
    }
}
