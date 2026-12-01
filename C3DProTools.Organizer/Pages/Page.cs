using System.Windows;
using System.Windows.Controls;
using Page = C3DProTools.Organizer.Pages.Page;
using C3DProTools.Organizer.Ui;

namespace C3DProTools.Organizer.Pages;

/// <summary>A screen of the organizer: a body and, when it has actions, a footer.</summary>
public abstract class Page
{
    protected readonly MainWindow W;
    protected Session S => W.S;
    protected Project P => W.S.Project!;
    protected Page(MainWindow w) { W = w; }
    /// <summary>1–4 for the steps, 0 for the other screens.</summary>
    public virtual int Step => 0;
    public abstract UIElement Build();
    public virtual UIElement? Footer() => null;

    /// <summary>The usual page frame: centred, at most 1200 wide, scrolling.</summary>
    protected static UIElement Frame(params UIElement?[] items)
    {
        var inner = U.Stack(20, items);
        inner.MaxWidth = 1200; inner.Margin = new Thickness(24, 26, 24, 26);
        return U.Scroll(inner);
    }

    protected static Border Section(string title, string? hint, UIElement content, UIElement? action = null)
    {
        var head = U.Bar(U.Row(12, U.H2(title), hint == null ? null : U.Muted(hint)), action == null ? Array.Empty<UIElement>() : new[] { action });
        head.Margin = new Thickness(16, 12, 16, 12);
        var panel = new DockPanel();
        var top = new Border { BorderBrush = U.B("Rule"), BorderThickness = new Thickness(0, 0, 0, 1), Child = head };
        DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top); panel.Children.Add(content);
        return U.Card(panel, 0);
    }
}

/// <summary>Asks for one line of text.</summary>
public static class Ask
{
    public static string? Text(Window owner, string title, string label, string value)
    {
        var box = new TextBox { Text = value, MinWidth = 380 };
        string? answer = null;
        var w = new Window { Owner = owner, Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Style = (Style)Application.Current.Resources[typeof(Window)] };
        var ok = U.Btn("OK", () => { answer = box.Text.Trim(); w.Close(); }, primary: true); ok.IsDefault = true;
        var cancel = U.Btn("Cancel", () => w.Close()); cancel.IsCancel = true;
        w.Content = new Border { Padding = new Thickness(22), Child = U.Stack(14, U.Field(label, box), U.Row(10, ok, cancel)) };
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        w.ShowDialog();
        return string.IsNullOrWhiteSpace(answer) ? null : answer;
    }
}
