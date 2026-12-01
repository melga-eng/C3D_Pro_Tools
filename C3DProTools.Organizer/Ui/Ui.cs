using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace C3DProTools.Organizer.Ui;

/// <summary>Small builders so every screen is made of the same few pieces.</summary>
public static class U
{
    public static Brush B(string key) => (Brush)Application.Current.Resources[key];
    public static Style S(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock T(string text, double size = 14, FontWeight? weight = null, string brush = "Ink", Thickness? margin = null) =>
        new() { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Foreground = B(brush), Margin = margin ?? new Thickness(0), TextWrapping = TextWrapping.Wrap };
    public static TextBlock H1(string text) => T(text, 26, FontWeights.Bold);
    public static TextBlock H2(string text) => T(text, 16, FontWeights.Bold);
    public static TextBlock Muted(string text, double size = 13.5) => T(text, size, null, "Muted");
    public static TextBlock Mono(string text) => new() { Text = text, FontFamily = (FontFamily)Application.Current.Resources["Mono"], FontSize = 12, Foreground = B("Muted"), TextWrapping = TextWrapping.Wrap };

    public static Button Btn(string text, Action click, bool primary = false, bool small = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Style = S("Primary");
        if (small) { b.MinHeight = 30; b.Padding = new Thickness(12, 0, 12, 0); b.FontSize = 13; }
        b.Click += (_, _) => click();
        return b;
    }
    public static Button Link(string text, Action click) { var b = Btn(text, click); b.Style = S("Quiet"); b.HorizontalAlignment = HorizontalAlignment.Left; return b; }

    public static Border Card(UIElement child, double pad = 16, string border = "Rule") =>
        new() { Background = Brushes.White, BorderBrush = B(border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(pad), Child = child };

    public static StackPanel Stack(double gap, params UIElement?[] items)
    {
        var s = new StackPanel();
        bool first = true;
        foreach (var i in items.Where(i => i != null))
        {
            if (!first && i is FrameworkElement f && f.Margin.Top == 0) f.Margin = new Thickness(f.Margin.Left, gap, f.Margin.Right, f.Margin.Bottom);
            s.Children.Add(i!); first = false;
        }
        return s;
    }

    public static WrapPanel Row(double gap, params UIElement?[] items)
    {
        var w = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items.Where(i => i != null))
        {
            if (i is FrameworkElement f) f.Margin = new Thickness(0, 0, gap, 0);
            w.Children.Add(i!);
        }
        return w;
    }

    /// <summary>Left content stretches, right items stay right.</summary>
    public static DockPanel Bar(UIElement left, params UIElement[] right)
    {
        var d = new DockPanel { LastChildFill = true };
        for (int i = right.Length - 1; i >= 0; i--)
        {
            if (right[i] is FrameworkElement f) { f.Margin = new Thickness(10, 0, 0, 0); f.VerticalAlignment = VerticalAlignment.Center; }
            DockPanel.SetDock(right[i], Dock.Right); d.Children.Add(right[i]);
        }
        d.Children.Add(left);
        return d;
    }

    public static Border Tag(string text, string fg, string bg) => new()
    {
        Background = B(bg), CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock { Text = text, Foreground = B(fg), FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
    };

    public static ToggleButton Pill(string text, bool on, Action<bool>? changed = null)
    {
        var t = new ToggleButton { Content = text, IsChecked = on, Style = (Style)Application.Current.Resources["Pill"] };
        if (changed != null) { t.Checked += (_, _) => changed(true); t.Unchecked += (_, _) => changed(false); }
        return t;
    }

    /// <summary>N, C, S toggles for a list of areas (changed in place).</summary>
    public static StackPanel AreaToggles(List<string> areas, string name, Action changed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (string a in Organizer.Areas.All)
        {
            string area = a;
            var t = new ToggleButton { Content = a.Substring(0, 1), IsChecked = areas.Contains(a), Style = S("AreaPill"), ToolTip = a };
            AutomationName(t, a + " for " + name);
            t.Checked += (_, _) => { if (!areas.Contains(area)) areas.Add(area); Sort(); changed(); };
            t.Unchecked += (_, _) => { areas.Remove(area); changed(); };
            row.Children.Add(t);
        }
        void Sort() { var sorted = Organizer.Areas.All.Where(areas.Contains).ToList(); areas.Clear(); areas.AddRange(sorted); }
        return row;
    }

    /// <summary>A labelled field: small grey label above the control.</summary>
    public static StackPanel Field(string label, FrameworkElement control)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        s.Children.Add(T(label, 12, null, "Muted"));
        control.Margin = new Thickness(0, 3, 0, 0);
        s.Children.Add(control);
        AutomationName(control, label);
        return s;
    }
    public static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    public static DataGrid Grid(System.Collections.IEnumerable rows, bool multi = false)
    {
        var g = new DataGrid { ItemsSource = rows, SelectionMode = multi ? DataGridSelectionMode.Extended : DataGridSelectionMode.Single, IsReadOnly = false };
        VirtualizingPanel.SetIsVirtualizing(g, true);
        return g;
    }
    public static DataGridTextColumn Col(DataGrid g, string header, string path, double width = 0, bool star = false)
    {
        var c = new DataGridTextColumn { Header = header, Binding = new Binding(path) { Mode = BindingMode.OneWay }, IsReadOnly = true };
        c.ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap), new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center) } };
        c.Width = star ? new DataGridLength(1, DataGridLengthUnitType.Star) : width > 0 ? new DataGridLength(width) : DataGridLength.Auto;
        g.Columns.Add(c); return c;
    }
    public static DataGridCheckBoxColumn Check(DataGrid g, string header, string path, double width = 50)
    {
        var c = new DataGridCheckBoxColumn { Header = header, Binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = width };
        var style = new Style(typeof(CheckBox)) { Setters = { new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center), new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center) } };
        c.ElementStyle = style; c.EditingElementStyle = style;
        g.Columns.Add(c); return c;
    }
    /// <summary>A column of any control, made per row.</summary>
    public static DataGridTemplateColumn Cell<TRow>(DataGrid g, string header, Func<TRow, UIElement> make, double width = 0, bool star = false)
    {
        var c = new DataGridTemplateColumn { Header = header, Width = star ? new DataGridLength(1, DataGridLengthUnitType.Star) : width > 0 ? new DataGridLength(width) : DataGridLength.Auto };
        c.CellTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(RowHost)) };
        RowHost.Makers[c] = o => o is TRow r ? make(r) : new TextBlock();
        g.Columns.Add(c); return c;
    }

    public static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    public static Border Line() => new() { Height = 1, Background = B("RuleLight"), Margin = new Thickness(0, 12, 0, 12) };
}

/// <summary>Hosts a per-row control in a template column (the column's maker builds it from the row).</summary>
public sealed class RowHost : ContentControl
{
    public static readonly Dictionary<DataGridColumn, Func<object, UIElement>> Makers = new();
    public RowHost()
    {
        DataContextChanged += (_, _) => Build();
        Loaded += (_, _) => Build();
        VerticalAlignment = VerticalAlignment.Center;
    }
    void Build()
    {
        var cell = FindParent<DataGridCell>(this);
        if (cell?.Column != null && Makers.TryGetValue(cell.Column, out var make) && DataContext != null) Content = make(DataContext);
    }
    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p)) if (p is T t) return t;
        return null;
    }
}

/// <summary>Base for a row whose ticks the grid changes.</summary>
public abstract class RowBase : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    protected void Changed(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
