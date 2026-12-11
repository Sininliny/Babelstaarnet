using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Babelstaarnet.Ui.AvaloniaProto;

/// The shared tray / menu-bar panel. Same structure as today's Windows card,
/// built once for both platforms.
internal sealed class TrayPanelWindow : Window
{
    private readonly IShellModel model;
    private readonly TextBlock status = new() { FontSize = 11, Opacity = .65 };
    private readonly Button toggle = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 12, 0, 6) };
    private readonly Button book = new() { HorizontalAlignment = HorizontalAlignment.Stretch, FontWeight = FontWeight.SemiBold };

    public TrayPanelWindow(IShellModel model)
    {
        this.model = model;
        WindowDecorations = WindowDecorations.None; Topmost = true; ShowInTaskbar = false; CanResize = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent]; Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        Deactivated += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var panel = new StackPanel { Width = 262, Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = "Babelstårnet", FontSize = 14, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(status);
        book.Click += (_, _) => { model.OpenWordBook(); Close(); }; panel.Children.Add(book);
        panel.Children.Add(Link("Read something new", model.OpenNews));
        panel.Children.Add(Link("Scheduled news cards…", model.OpenNewsCards));
        toggle.Click += (_, _) => model.Toggle(); panel.Children.Add(toggle);
        var word = new CheckBox { Content = "Word meaning", IsChecked = model.WordMeaning };
        word.IsCheckedChanged += (_, _) => model.WordMeaning = word.IsChecked == true;
        var sentence = new CheckBox { Content = "Whole sentence", IsChecked = model.WholeSentence };
        sentence.IsCheckedChanged += (_, _) => model.WholeSentence = sentence.IsChecked == true;
        panel.Children.Add(word); panel.Children.Add(sentence);
        panel.Children.Add(new TextBlock { Text = "1 Knew · 2 Don’t know · 3 Pin", FontSize = 10, Opacity = .65 });
        panel.Children.Add(new Separator { Margin = new Thickness(0, 6) });
        var footer = new DockPanel();
        var quit = Link("Quit", model.Quit); DockPanel.SetDock(quit, Dock.Right); footer.Children.Add(quit);
        footer.Children.Add(Link("Settings…", () => model.OpenSettings()));
        panel.Children.Add(footer);

        Content = new Border
        {
            Margin = new Thickness(10), Padding = new Thickness(14), CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFB, 0xFA, 0xF7)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)),
            BorderThickness = new Thickness(.7), BoxShadow = BoxShadows.Parse("0 6 24 0 #33000000"), Child = panel,
        };
        model.Changed += Refresh; Closed += (_, _) => model.Changed -= Refresh; Refresh();
    }

    private Button Link(string text, Action action)
    {
        var b = new Button { Content = text, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 3), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => { action(); Close(); }; return b;
    }

    private void Refresh()
    {
        status.Text = model.Status;
        book.Content = ShellLayout.WordBookTitle(model.Learning.Current);
        toggle.Content = (model.Active ? "Stop translating" : "Start translating") + "   " + model.ToggleShortcut;
    }

    /// Windows: above the pointer near the tray. macOS: below the menu bar.
    public void ShowNearPointer()
    {
        Show();
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea; var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        Position = OperatingSystem.IsMacOS()
            ? new PixelPoint(area.Right - size.Width - 8, area.Y + 4)
            : new PixelPoint(area.Right - size.Width - 8, area.Bottom - size.Height - 8);
        Activate();
    }
}
