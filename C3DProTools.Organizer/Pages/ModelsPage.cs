using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>
/// All models: areas, used or left out, HIDE / Transparant, many at once. From the Build screen (<c>forSetup</c>) it also
/// chooses the models of one setup. Undo of updates and the downloads left out are here too.
/// </summary>
public sealed class ModelsPage : Page
{
    readonly bool _forSetup;
    public ModelsPage(MainWindow w, bool forSetup = false) : base(w) { _forSetup = forSetup; }
    static string _find = "", _network = "All networks", _area = "All areas", _show = "In use";

    sealed class ModelRow : RowBase
    {
        public ModelEntry M { get; init; } = new();
        public Action Save { get; init; } = () => { };
        public Setup? Setup { get; init; }
        public string Network { get; init; } = "";
        public string Short => Docs.Short(M.Path);
        public string Date { get; init; } = "";
        public string Status { get; init; } = "";
        public bool Use { get => M.Use; set { M.Use = value; Save(); Changed(nameof(Use)); } }
        public bool InNwf
        {
            get => Setup != null && !Setup.ModelsOff.Contains(M.Path, StringComparer.OrdinalIgnoreCase);
            set { if (Setup == null) return; Setup.ModelsOff.RemoveAll(p => p.Equals(M.Path, StringComparison.OrdinalIgnoreCase)); if (!value) Setup.ModelsOff.Add(M.Path); Save(); Changed(nameof(InNwf)); }
        }
        public string Navis => M.Hide ? "HIDE" : M.Transparent ? "Transparant" : "Shown";
    }

    public override UIElement Build()
    {
        var s = P.State;
        var setup = _forSetup ? S.Setup : null;
        var replacedEverywhere = new HashSet<string>(s.Models.Where(m => m.Use && m.Areas.Count > 0 && m.Areas.All(a => !Planner.Scope(s, a, false).Contains(m))).Select(m => m.Path), StringComparer.OrdinalIgnoreCase);
        string StatusOf(ModelEntry m)
        {
            if (!m.Use) return "Left out";
            var replacedIn = m.Areas.Where(a => !Planner.Scope(s, a, false).Contains(m)).ToList();
            if (replacedIn.Count == 0) return "In tests";
            return replacedIn.Count == m.Areas.Count ? "Replaced by the shop drawing" : "IFC in " + string.Join(", ", m.Areas.Except(replacedIn)) + " only";
        }
        var all = s.Models.OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).Select(m => new ModelRow
        {
            M = m, Save = P.Save, Setup = setup, Network = Label(m.Path), Status = StatusOf(m),
            Date = P.DiskFile(m.Path) is FoundFile f ? f.ModifiedUtc.ToLocalTime().ToString("d MMM yyyy") : "missing",
        }).ToList();

        var networks = new[] { "All networks" }.Concat(all.Select(r => r.Network).Distinct().OrderBy(n => n)).ToList();
        var find = new TextBox { Text = _find, MinWidth = 260 };
        var net = new ComboBox { ItemsSource = networks, SelectedItem = networks.Contains(_network) ? _network : "All networks", MinWidth = 180 };
        var area = new ComboBox { ItemsSource = new[] { "All areas", "North", "Central", "South" }, SelectedItem = _area, MinWidth = 120 };
        var shows = new[] { "In use", "Replaced", "Left out", "All" };
        var show = new ComboBox { ItemsSource = shows, SelectedItem = _show, MinWidth = 130 };
        var rows = new System.Collections.ObjectModel.ObservableCollection<ModelRow>();
        var count = U.Muted("");
        void Filter()
        {
            _find = find.Text; _network = net.SelectedItem as string ?? "All networks"; _area = area.SelectedItem as string ?? "All areas"; _show = show.SelectedItem as string ?? "In use";
            var words = _find.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            rows.Clear();
            foreach (var r in all.Where(r =>
                words.All(w => r.M.Path.Contains(w, StringComparison.OrdinalIgnoreCase) || r.Network.Contains(w, StringComparison.OrdinalIgnoreCase)) &&
                (_network == "All networks" || r.Network == _network) && (_area == "All areas" || r.M.Areas.Contains(_area)) &&
                (_show == "All" || (_show == "In use" && r.M.Use) || (_show == "Left out" && !r.M.Use) || (_show == "Replaced" && r.M.Use && r.Status != "In tests"))))
                rows.Add(r);
            count.Text = rows.Count + " of " + all.Count + " models";
        }
        find.TextChanged += (_, _) => Filter(); net.SelectionChanged += (_, _) => Filter(); area.SelectionChanged += (_, _) => Filter(); show.SelectionChanged += (_, _) => Filter();
        Filter();

        var g = U.Grid(rows, multi: true);
        if (setup != null) U.Check(g, "In this NWF", nameof(ModelRow.InNwf), 90);
        U.Check(g, "Use", nameof(ModelRow.Use));
        U.Cell<ModelRow>(g, "Model", r => U.Stack(1, U.T(r.Network, 13.5, FontWeights.SemiBold), U.Mono(r.Short)), star: true);
        U.Cell<ModelRow>(g, "Areas", r => U.AreaToggles(r.M.Areas, Path.GetFileName(r.M.Path), P.Save), 120);
        U.Col(g, "Date", nameof(ModelRow.Date), 110);
        U.Cell<ModelRow>(g, "Used", r => r.Status == "In tests" ? U.Tag("In tests", "Success", "SuccessSoft") : r.Status == "Left out" ? U.Tag("Left out", "Muted", "RuleLight") : U.Tag(r.Status, "Warning", "WarningSoft"), 220);
        U.Col(g, "In Navisworks", nameof(ModelRow.Navis), 110);
        g.MaxHeight = 560;

        List<ModelRow> Picked() => g.SelectedItems.OfType<ModelRow>().ToList();
        void Each(Action<ModelEntry> change) { var p = Picked(); if (p.Count == 0) { MessageBox.Show(W, "Select models in the list first (Ctrl or Shift for several).", "All models"); return; } foreach (var r in p) change(r.M); P.Save(); W.Reshow(); }
        var actions = U.Row(8,
            U.Muted("Selected models:"),
            U.Btn("Areas…", () => { var a = PickAreas(); if (a != null) Each(m => m.Areas = a); }, small: true),
            U.Btn("Hide in Navisworks", () => Each(m => { m.Hide = true; m.Transparent = false; }), small: true),
            U.Btn("Transparent", () => Each(m => { m.Transparent = true; m.Hide = false; }), small: true),
            U.Btn("Show normally", () => Each(m => { m.Hide = false; m.Transparent = false; m.KeepVisible = true; }), small: true),
            U.Btn("Leave out", () => Each(m => m.Use = false), small: true),
            U.Btn("Use again", () => Each(m => m.Use = true), small: true));

        var filters = U.Row(0, U.Field("Find", find), U.Field("Network", net), U.Field("Area", area), U.Field("Show", show));
        string title = setup == null ? "All models" : "Models of setup “" + setup.Name + "”";
        var head = U.Bar(U.Stack(6, U.H1(title), U.Muted(setup == null ? "Click N, C or S to change a model's areas. Select several rows to change them together." : "Untick a model to leave it out of this setup only.")), count);

        return Frame(head, filters, U.Card(actions, 10), U.Card(g, 0), History(), LeftOutDownloads(), replacedEverywhere.Count > 0 ? U.Muted(replacedEverywhere.Count + " IFC models are replaced by shop drawings in all their areas; they go into HIDE unless you click Show normally.") : null);
    }

    string Label(string rel) { string n = P.NetworkOf(rel); return n.Length > 0 ? n : "Not in the clash matrix"; }

    List<string>? PickAreas()
    {
        var chosen = new List<string>();
        var w = new Window { Owner = W, Title = "Areas", SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Style = (Style)Application.Current.Resources[typeof(Window)] };
        var pills = new WrapPanel();
        foreach (string a in Areas.All) { string area = a; pills.Children.Add(U.Pill(a, false, on => { if (on) chosen.Add(area); else chosen.Remove(area); })); }
        bool ok = false;
        var okB = U.Btn("OK", () => { ok = true; w.Close(); }, primary: true); okB.IsDefault = true;
        var cancel = U.Btn("Cancel", () => w.Close()); cancel.IsCancel = true;
        w.Content = new Border { Padding = new Thickness(22), Child = U.Stack(14, U.T("Areas for the selected models", 15, FontWeights.Bold), pills, U.Row(10, okB, cancel)) };
        w.ShowDialog();
        return ok && chosen.Count > 0 ? Areas.All.Where(chosen.Contains).ToList() : null;
    }

    UIElement? History()
    {
        var recent = P.State.History.Where(h => !h.Undone).OrderByDescending(h => h.Utc).Take(12).ToList();
        if (recent.Count == 0) return null;
        var g = U.Grid(recent);
        U.Cell<UpdateRecord>(g, "When", h => U.T(h.Utc.ToLocalTime().ToString("d MMM HH:mm")), 120);
        U.Cell<UpdateRecord>(g, "Model", h => U.Mono(Docs.Short(h.Model)), star: true);
        U.Cell<UpdateRecord>(g, "", h => U.Btn("Undo", () =>
        {
            if (MessageBox.Show(W, "Put the copy from before " + h.Utc.ToLocalTime().ToString("d MMM HH:mm") + " back for " + Path.GetFileName(h.Model) + "?", "Undo update", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            try { Updates.Undo(P.Root, P.State, h, DateTime.Now); P.Save(); P.Rescan(); W.Reshow(); }
            catch (Exception ex) { MessageBox.Show(W, ex.Message, "Undo update"); }
        }, small: true), 100);
        return Section("Recent updates", "Undo puts the archived copy back.", g);
    }

    UIElement? LeftOutDownloads()
    {
        var list = P.State.LeftOut.OrderBy(l => l.Reason).ThenBy(l => l.Key + l.Folder).ToList();
        if (list.Count == 0) return null;
        var g = U.Grid(list);
        U.Cell<LeftOut>(g, "Download", l => U.Mono(l.Key.Length > 0 ? l.Key : l.Folder + "\\ (whole folder)"), star: true);
        U.Cell<LeftOut>(g, "Why", l => U.T(l.Reason, 13), 240);
        U.Cell<LeftOut>(g, "", l => U.Btn("Put back", () => { P.State.LeftOut.Remove(l); P.Save(); S.Scan = null; W.Reshow(); }, small: true), 110);
        g.MaxHeight = 320;
        return new Expander { Header = U.H2("Downloads left out (" + list.Count + ")"), Content = U.Card(g, 0), Margin = new Thickness(0, 4, 0, 0) };
    }

    public override UIElement? Footer() => _forSetup ? U.Bar(U.Muted("Kept in the setup as you tick."), U.Btn("Done", () => W.GoStep(3), primary: true)) : null;
}
