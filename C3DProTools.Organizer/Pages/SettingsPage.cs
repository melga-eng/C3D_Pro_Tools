using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;
using Microsoft.Win32;

namespace C3DProTools.Organizer.Pages;

/// <summary>Where things are: the clash folder, the download folders, the clash matrix workbook, Navisworks' helper.</summary>
public sealed class SettingsPage : Page
{
    public SettingsPage(MainWindow w) : base(w) { }
    TextBox _root = new(), _sources = new(), _matrix = new(), _navis = new();

    public override UIElement Build()
    {
        var set = S.Settings;
        _root = new TextBox { Text = set.ProjectRoot, MinWidth = 640 };
        _sources = new TextBox { Text = string.Join(Environment.NewLine, set.SourceRoots), AcceptsReturn = true, MinHeight = 70, MinWidth = 640, VerticalContentAlignment = VerticalAlignment.Top };
        _matrix = new TextBox { Text = S.Project?.MatrixPath ?? "", MinWidth = 640, IsEnabled = S.Project != null };
        _navis = new TextBox { Text = set.NavisFolder, MinWidth = 640 };
        Button Browse(Action a) => U.Btn("Browse…", a, small: true);
        var navis = S.Navis == null ? U.Tag("Not found: build or install C3D Pro for Navisworks, or choose its folder", "Danger", "DangerSoft") : U.Tag("Found: " + S.Navis.Folder, "Success", "SuccessSoft");
        return Frame(
            U.H1("Settings"),
            U.Card(U.Stack(18,
                U.Stack(6, U.Row(10, U.Field("Clash folder (your coordination models)", _root), Browse(() => Folder(_root))), U.Muted("Builds go into its Builds folder; old copies into _Archive\\Organizer.")),
                U.Stack(6, U.Field("Download folders, one per line (Desktop Connector, working files)", _sources), U.Muted("Looked in for newer copies and new models. The clash folder itself is skipped.")),
                U.Row(10, U.Field("Clash matrix workbook", _matrix), Browse(() =>
                {
                    var d = new OpenFileDialog { Filter = "Excel workbook|*.xlsx", InitialDirectory = Path.GetDirectoryName(_matrix.Text) };
                    if (d.ShowDialog(W) == true) _matrix.Text = d.FileName;
                })),
                U.Stack(6, U.Row(10, U.Field("Navisworks helper folder (empty: find it)", _navis), Browse(() => Folder(_navis))), navis)), 22));
    }

    void Folder(TextBox box)
    {
        var d = new OpenFolderDialog { InitialDirectory = Directory.Exists(box.Text) ? box.Text : "" };
        if (d.ShowDialog(W) == true) box.Text = d.FolderName;
    }

    public override UIElement? Footer() => U.Bar(U.Muted("Kept for this computer."), S.Project != null ? U.Btn("Cancel", () => W.GoStep(1)) : new Border(), U.Btn("Save", async () => await Save(), primary: true));

    async Task Save()
    {
        if (!Directory.Exists(_root.Text)) { MessageBox.Show(W, "The clash folder does not exist.", "Settings"); return; }
        var set = S.Settings;
        bool newRoot = !string.Equals(Path.GetFullPath(set.ProjectRoot), Path.GetFullPath(_root.Text), StringComparison.OrdinalIgnoreCase) || S.Project == null;
        set.ProjectRoot = _root.Text.Trim();
        set.SourceRoots = _sources.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        set.NavisFolder = _navis.Text.Trim();
        set.Save();
        S.Navis = Navis.Find(set);
        if (newRoot) { await W.OpenProject(); return; }
        if (S.Project != null && _matrix.Text.Trim() != S.Project.MatrixPath)
        {
            S.Project.State.MatrixPath = _matrix.Text.Trim(); S.Project.ReloadMatrix(); S.Project.Save();
        }
        S.Scan = null;
        W.GoStep(1);
    }
}
