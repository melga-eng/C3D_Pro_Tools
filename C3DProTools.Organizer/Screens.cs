using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using C3DProTools.Organizer.Pages;

namespace C3DProTools.Organizer;

/// <summary>
/// --screens --root R --out FOLDER: renders every screen to PNG off screen (no window on the desktop), for checking the
/// layout on a copy of the clash folder. Read-only apart from the register the copy already has.
/// </summary>
public static class Screens
{
    public static int Render(string[] args)
    {
        string Arg(string name, string fallback = "") { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback; }
        string outDir = Arg("--out", Path.Combine(AppContext.BaseDirectory, "screens"));
        Directory.CreateDirectory(outDir);
        var w = new MainWindow(start: false) { Left = -20000, Top = 0, Width = 1280, Height = 900, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        w.S.Project = Project.Open(Arg("--root", w.S.Settings.ProjectRoot));
        w.S.Navis = Navis.Find(w.S.Settings);
        w.S.Scan = w.S.Project.FindUpdates(w.S.Settings);
        w.Show();
        void Shot(string name, Pages.Page page)
        {
            w.Show(page);
            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(outDir, name + ".png")); png.Save(f);
        }
        try
        {
            Shot("1-update", new UpdatePage(w));
            Shot("2-check", new CheckPage(w));
            Shot("3-build", new BuildPage(w));
            Shot("3-tests", new TestsPage(w, TestsPage.Show.All, null));
            Shot("models", new ModelsPage(w));
            Shot("matrix", new MatrixPage(w));
            Shot("settings", new SettingsPage(w));
            string? nwf = Arg("--nwf", "");
            if (nwf.Length > 0 && w.S.Navis != null)
            {
                var got = Task.Run(() => Operations.Results(w.S.Project, w.S.Navis, nwf, null, CancellationToken.None)).GetAwaiter().GetResult();
                w.S.Results[nwf] = (got.Report, got.Check, DateTime.Now); w.S.ResultsNwf = nwf;
                Shot("4-results", new ResultsPage(w));
            }
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString()); return 1; }
        finally { w.Close(); }
    }
}
