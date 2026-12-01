using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using C3DProTools.Organizer.Pages;
using C3DProTools.Organizer.Ui;
using Page = C3DProTools.Organizer.Pages.Page;

namespace C3DProTools.Organizer;

/// <summary>What the screens share while the window is open.</summary>
public sealed class Session
{
    public AppSettings Settings { get; set; } = AppSettings.Load();
    public Project? Project { get; set; }
    public Navis? Navis { get; set; }
    public UpdateScan? Scan { get; set; }
    public Operations.BuildOutcome? LastBuild { get; set; }
    /// <summary>Step 4 answers read this session, by NWF path.</summary>
    public Dictionary<string, (Protocol.Report Report, ResultsCheck? Check, DateTime Read)> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ResultsNwf { get; set; }
    public Setup Setup => Project!.State.Setup(Project.State.LastSetup);
    /// <summary>Setup being edited on the Build screen (saved when built or saved as).</summary>
    public HashSet<int> Done { get; } = new();
}

public partial class MainWindow : Window
{
    public Session S { get; } = new();
    Page? _page;
    CancellationTokenSource? _cancel;
    static readonly string[] StepNames = { "Update models", "Check", "Build NWF", "Results" };

    public MainWindow(bool start = true)
    {
        InitializeComponent();
        if (start) Loaded += async (_, _) => await Start();
    }

    async Task Start()
    {
        S.Navis = Navis.Find(S.Settings);
        if (!Directory.Exists(S.Settings.ProjectRoot)) { Show(new SettingsPage(this)); return; }
        await OpenProject();
    }

    public async Task OpenProject()
    {
        await Busy("Opening the clash folder", async (say, _) => { say(S.Settings.ProjectRoot); S.Project = await Task.Run(() => Project.Open(S.Settings.ProjectRoot)); }, cancellable: false);
        S.Scan = null;
        Show(new UpdatePage(this));
    }

    public void RefreshSummary()
    {
        var p = S.Project;
        if (p == null) { Summary.Text = ""; return; }
        string last = p.Builds().FirstOrDefault() is string nwf ? " · last NWF built " + File.GetLastWriteTime(nwf).ToString("d MMM HH:mm") : "";
        Summary.Text = Path.GetFileName(p.Root.TrimEnd('\\')) + " · " + p.State.Models.Count(m => m.Use) + " models in use" + last;
    }

    public void Show(Page page)
    {
        _page = page;
        RefreshSummary();
        Steps.Children.Clear();
        for (int i = 1; i <= 4; i++)
        {
            int step = i;
            bool current = page.Step == step, done = S.Done.Contains(step) && !current;
            var num = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
                BorderBrush = U.B(current ? "Accent" : done ? "Success" : "Muted"), Background = current ? U.B("Accent") : done ? U.B("Success") : Brushes.White,
                Child = new TextBlock { Text = done ? "✓" : step.ToString(), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = current || done ? Brushes.White : U.B("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(num);
            label.Children.Add(new TextBlock { Text = StepNames[i - 1], Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = current ? FontWeights.Bold : FontWeights.Normal, Foreground = U.B(current ? "Accent" : "Muted") });
            var b = new Button { Content = label, Style = U.S("Quiet"), MinHeight = 50, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 32, 0), BorderThickness = new Thickness(0, 0, 0, 3), BorderBrush = current ? U.B("Accent") : Brushes.Transparent, IsEnabled = S.Project != null };
            System.Windows.Automation.AutomationProperties.SetName(b, "Step " + step + ": " + StepNames[i - 1] + (current ? " (current)" : done ? " (done)" : ""));
            b.Click += (_, _) => GoStep(step);
            Steps.Children.Add(b);
        }
        ModelsLink.FontWeight = page is ModelsPage ? FontWeights.Bold : FontWeights.Normal;
        MatrixLink.FontWeight = page is MatrixPage ? FontWeights.Bold : FontWeights.Normal;
        Body.Content = page.Build();
        var footer = page.Footer();
        Footer.Content = footer;
        FooterBar.Visibility = footer == null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void GoStep(int step)
    {
        if (S.Project == null) return;
        Show(step switch { 1 => new UpdatePage(this), 2 => new CheckPage(this), 3 => new BuildPage(this), _ => new ResultsPage(this) });
    }

    public void Reshow() { if (_page != null) Show(_page); }

    /// <summary>Runs work with the busy layer up; the window stays usable afterwards whatever happens. Errors are shown in plain words.</summary>
    public async Task<bool> Busy(string title, Func<Action<string>, CancellationToken, Task> work, bool cancellable = true)
    {
        _cancel = new CancellationTokenSource();
        BusyTitle.Text = title; BusyText.Text = ""; BusyCancel.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        BusyLayer.Visibility = Visibility.Visible;
        void Say(string text) => Dispatcher.BeginInvoke(() => BusyText.Text = text);
        try { await work(Say, _cancel.Token); return true; }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        finally { BusyLayer.Visibility = Visibility.Collapsed; _cancel = null; }
    }

    void OnCancel(object sender, RoutedEventArgs e) { _cancel?.Cancel(); BusyText.Text = "Stopping…"; }
    void OnModels(object sender, RoutedEventArgs e) { if (S.Project != null) Show(new ModelsPage(this)); }
    void OnMatrix(object sender, RoutedEventArgs e) { if (S.Project != null) Show(new MatrixPage(this)); }
    void OnSettings(object sender, RoutedEventArgs e) => Show(new SettingsPage(this));
}
