using System.Windows;

namespace C3DProTools.Organizer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] == "--screens") { Shutdown(Screens.Render(e.Args)); return; }
        if (e.Args.Length > 0 && e.Args[0].StartsWith("--", StringComparison.Ordinal))
        {
            // Background use (tests, scripts): no window; the answer goes to the file named by --out, else beside the app.
            int code = Task.Run(() => Cli.Run(e.Args)).GetAwaiter().GetResult(); // off the UI thread: no deadlock on await
            Shutdown(code);
            return;
        }
        new MainWindow().Show();
    }
}
