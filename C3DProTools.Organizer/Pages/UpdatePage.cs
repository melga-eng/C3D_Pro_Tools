using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>Step 1: newer copies of your models, and new models, in the download folders.</summary>
public sealed class UpdatePage : Page
{
    public override int Step => 1;
    public UpdatePage(MainWindow w) : base(w) { }

    sealed class UpdateRow : RowBase
    {
        public UpdateItem Item { get; init; } = new();
        bool _use;
        public bool Use { get => _use; set { _use = value; Changed(nameof(Use)); } }
        public string Network { get; init; } = "";
        public string Doc => Docs.Short(Item.Model.Path);
        public string Area => Item.Model.Areas.Count == 3 ? "All areas" : string.Join(", ", Item.Model.Areas);
        public string Current => Item.Current.ModifiedUtc.ToLocalTime().ToString("d MMM");
        public string Newer => Item.Newer.ModifiedUtc.ToLocalTime().ToString("d MMM");
    }

    sealed class NewRow : RowBase
    {
        public NewItem Item { get; init; } = new();
        public string Name => Path.GetFileName(Item.File.Path);
        public string LooksLike => Item.Network.Length > 0 ? Item.Network : "Not in the clash matrix";
        public string Folder { get; set; } = "";
    }

    public override UIElement Build()
    {
        if (S.Scan == null)
        {
            // Looked for when the step opens, so the list is never stale.
            W.Dispatcher.BeginInvoke(async () => { if (await Look()) W.Reshow(); });
            return Frame(U.H1("Looking in your downloads…"));
        }
        var scan = S.Scan;
        var updates = new ObservableCollection<UpdateRow>(scan.Updates.Select(u => new UpdateRow { Item = u, Use = u.Use, Network = Label(u.Model.Path) }));
        _updates = updates;
        string heading = scan.Updates.Count == 0 ? "Your models are up to date" : scan.Updates.Count == 1 ? "1 newer model in your downloads" : scan.Updates.Count + " newer models in your downloads";
        var head = U.Bar(U.Stack(6, U.H1(heading), U.Muted("Looked in " + string.Join(" and ", S.Settings.SourceRoots) + " at " + scan.Utc.ToLocalTime().ToString("HH:mm") + ".")),
            U.Btn("Look again", async () => { if (await Look()) W.Reshow(); }, small: true));

        UIElement? updatesCard = null;
        if (scan.Updates.Count > 0)
        {
            var g = U.Grid(updates);
            U.Check(g, "Use", nameof(UpdateRow.Use));
            U.Cell<UpdateRow>(g, "Model", r => U.Stack(1, U.T(r.Network, 14, FontWeights.SemiBold), U.Mono(r.Doc)), star: true);
            U.Col(g, "Area", nameof(UpdateRow.Area), 110);
            U.Col(g, "In your clash folder", nameof(UpdateRow.Current), 150);
            U.Cell<UpdateRow>(g, "Newer copy", r => U.T(r.Newer, 14, FontWeights.SemiBold), 120);
            U.Cell<UpdateRow>(g, "Note", r => r.Item.Newer.OnlineOnly ? U.Stack(2, U.Tag("In the cloud: downloaded when you update", "AccentHover", "AccentSoft"), Where(r.Item.Newer.Path)) : Where(r.Item.Newer.Path), 330);
            updatesCard = Section("Newer copies of your models", "Ticked ones replace the copy in your clash folder.", g);
        }
        var notes = new List<UIElement>();
        if (scan.SameContent > 0) notes.Add(U.Muted(scan.SameContent + (scan.SameContent == 1 ? " copy" : " copies") + " with the same content as yours " + (scan.SameContent == 1 ? "was" : "were") + " skipped."));
        if (scan.Missing.Count > 0) notes.Add(U.Tag(scan.Missing.Count + " models of the register are no longer in the clash folder: " + string.Join(", ", scan.Missing.Take(4).Select(m => Path.GetFileName(m.Path))), "Danger", "DangerSoft"));

        UIElement? newCard = null;
        if (scan.New.Count > 0)
        {
            var folders = P.State.Models.Select(m => Path.GetDirectoryName(m.Path) ?? "").Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f).ToList();
            var rows = new ObservableCollection<NewRow>(scan.New.Select(n => new NewRow { Item = n, Folder = n.Folder }));
            var g = U.Grid(rows);
            U.Cell<NewRow>(g, "Model", r => U.Stack(2, U.T(r.Name, 13.5, FontWeights.SemiBold), r.Item.Note.Length > 0 ? U.Tag(r.Item.Note, "AccentHover", "AccentSoft") : Where(r.Item.File.Path)), star: true);
            U.Col(g, "Looks like", nameof(NewRow.LooksLike), 170);
            U.Cell<NewRow>(g, "Areas", r => U.AreaToggles(r.Item.Areas, r.Name, () => { }), 120);
            U.Cell<NewRow>(g, "Goes in", r =>
            {
                var c = new ComboBox { IsEditable = true, ItemsSource = folders, Text = r.Folder, MinWidth = 230 };
                c.LostFocus += (_, _) => r.Folder = c.Text;
                c.SelectionChanged += (_, _) => { if (c.SelectedItem is string s) r.Folder = s; };
                U.AutomationName(c, "Folder for " + r.Name);
                return c;
            }, 250);
            U.Cell<NewRow>(g, "", r => U.Row(6, U.Btn("Add", () => AddNew(r), primary: true, small: true), U.Btn("Leave out", () => LeaveOut(new[] { r }), small: true)), 170);
            newCard = Section("New models, not in your clash folder yet", "Add them or leave them out. Either way they stop showing here.", g,
                U.Btn("Leave out all " + rows.Count + "…", () => LeaveOut(rows.ToList()), small: true));
        }
        var leftOut = P.State.LeftOut.Count > 0 ? U.Link(P.State.LeftOut.Count + " downloads left out before (see All models)", () => W.Show(new ModelsPage(W))) : null;
        return Frame(head, updatesCard, notes.Count > 0 ? U.Stack(6, notes.ToArray()) : null, newCard, leftOut);
    }

    ObservableCollection<UpdateRow>? _updates;

    /// <summary>The download folder, shortened to its last three folders (the whole path on hover).</summary>
    static UIElement Where(string path)
    {
        string dir = Path.GetDirectoryName(path) ?? "";
        var parts = dir.Split('\\');
        var t = U.Muted(parts.Length > 4 ? "…\\" + string.Join("\\", parts[^3..]) : dir, 12);
        t.ToolTip = dir;
        return t;
    }

    string Label(string relative)
    {
        string n = P.NetworkOf(relative);
        return n.Length > 0 ? n : Path.GetFileNameWithoutExtension(relative);
    }

    async Task<bool> Look() => await W.Busy("Looking in your downloads", async (say, cancel) =>
    {
        say(string.Join("\n", S.Settings.SourceRoots));
        S.Scan = await Task.Run(() => { P.Rescan(); return P.FindUpdates(S.Settings); }, cancel);
    });

    void AddNew(NewRow r)
    {
        if (r.Folder.Trim().Length == 0) { MessageBox.Show(W, "Choose the folder it goes in.", "Add model"); return; }
        if (r.Item.Areas.Count == 0) { MessageBox.Show(W, "Choose at least one area.", "Add model"); return; }
        try
        {
            Updates.Add(P.Root, P.State, r.Item, r.Folder.Trim(), r.Item.Areas);
            P.Save(); P.Rescan();
            S.Scan!.New.Remove(r.Item);
            W.Reshow();
        }
        catch (Exception ex) { MessageBox.Show(W, ex.Message, "Add model", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void LeaveOut(IList<NewRow> rows)
    {
        string? reason = Ask.Text(W, "Leave out", rows.Count == 1 ? "Why is " + rows[0].Name + " not for clash coordination?" : "Why are these " + rows.Count + " models not for clash coordination?", "Not for clash coordination");
        if (reason == null) return;
        foreach (var r in rows) { Updates.LeaveOut(P.State, r.Item, reason); S.Scan!.New.Remove(r.Item); }
        P.Save(); W.Reshow();
    }

    public override UIElement? Footer()
    {
        int n = S.Scan?.Updates.Count ?? 0;
        var update = U.Btn(n == 0 ? "Next: check" : "Update ticked models", async () => await UpdateAndGo(), primary: true);
        return U.Bar(U.Muted("Old copies go to _Archive\\Organizer. You can undo an update in All models."), n > 0 ? U.Btn("Skip", () => W.GoStep(2)) : new Border(), update);
    }

    async Task UpdateAndGo()
    {
        var chosen = _updates?.Where(r => r.Use).Select(r => r.Item).ToList() ?? new();
        int updated = 0, same = 0; var failed = new List<string>();
        if (chosen.Count > 0)
        {
            bool ok = await W.Busy("Updating models", async (say, cancel) =>
            {
                var o = await Task.Run(() => Updates.ApplyAll(P.Root, P.State, chosen, DateTime.Now, Inventory.SameContent, say, P.Save, cancel));
                updated = o.Updated; same = o.Same; failed.AddRange(o.Failed);
                P.Rescan();
            });
            if (same + failed.Count > 0)
                MessageBox.Show(W, updated + (updated == 1 ? " model updated." : " models updated.") +
                    (same > 0 ? "\n" + same + " downloaded from the cloud had the same content as yours: left as they are." : "") +
                    (failed.Count > 0 ? "\n\nNot updated (is Desktop Connector running and signed in?):\n" + string.Join("\n", failed) : ""), "Update models");
            S.Scan = null;
            if (!ok) { W.Reshow(); return; }
        }
        S.Done.Add(1);
        W.GoStep(2);
    }
}
