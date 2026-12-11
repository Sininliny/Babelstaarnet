using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Babelstaarnet.Ui.AvaloniaProto;

/// Navigation rail + one page, identical on both platforms. Only "Access"
/// shows OS-specific text. Pages other than Translation, Learning profile and
/// Access are placeholders in the prototype.
internal sealed class SettingsWindow : Window
{
    private readonly IShellModel model;
    private readonly ListBox nav = new() { Width = 200, Background = Brushes.Transparent };
    private readonly TextBlock title = new() { FontSize = 26, FontWeight = FontWeight.SemiBold, Margin = new Thickness(24, 22, 24, 10) };
    private readonly ContentControl page = new() { Margin = new Thickness(24, 0, 24, 24) };

    public SettingsWindow(IShellModel model)
    {
        this.model = model;
        Title = "Babelstårnet Settings"; Width = 780; Height = 560; MinWidth = 640; MinHeight = 420;
        foreach (var (id, name) in ShellLayout.SettingsPages) nav.Items.Add(new ListBoxItem { Content = name, Tag = id });
        nav.SelectionChanged += (_, _) => { if (nav.SelectedItem is ListBoxItem item) ShowPage((string)item.Tag!, (string)item.Content!); };
        var rail = new DockPanel { Margin = new Thickness(12, 18, 8, 12) };
        var brand = new TextBlock { Text = "Babelstårnet", FontSize = 17, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 0, 0, 18) };
        DockPanel.SetDock(brand, Dock.Top); rail.Children.Add(brand); rail.Children.Add(nav);
        var body = new DockPanel(); DockPanel.SetDock(title, Dock.Top); body.Children.Add(title); body.Children.Add(new ScrollViewer { Content = page });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(rail); Grid.SetColumn(body, 1); grid.Children.Add(body);
        Content = grid;
        nav.SelectedIndex = 1;
    }

    public void Select(string id)
    {
        foreach (ListBoxItem item in nav.Items.Cast<ListBoxItem>()) if ((string)item.Tag! == id) nav.SelectedItem = item;
    }

    private void ShowPage(string id, string name)
    {
        title.Text = name;
        var stack = new StackPanel { Spacing = 10 };
        switch (id)
        {
            case "Translation":
                stack.Children.Add(Toggle("Word meaning", model.WordMeaning, v => model.WordMeaning = v));
                stack.Children.Add(Toggle("Whole sentence", model.WholeSentence, v => model.WholeSentence = v));
                stack.Children.Add(Caption("Hovering a word shows what it means. Use either panel on its own or both together."));
                stack.Children.Add(Toggle("Speak on hover", true, _ => { }));
                stack.Children.Add(Row("Voice", new ComboBox { ItemsSource = new[] { "Danish neural · offline", "System Danish · offline" }, SelectedIndex = 0, Width = 230 }));
                stack.Children.Add(Row("Speak after", new Slider { Minimum = .2, Maximum = 1.2, Value = .5, Width = 200 }));
                break;
            case "What you have picked up":
                var s = model.Learning.Current;
                stack.Children.Add(Row("Words seen", new TextBlock { Text = s.WordsSeen + " words" }));
                stack.Children.Add(Row("Probably understood", new TextBlock { Text = s.ProbablyUnderstood + " words" }));
                stack.Children.Add(Row("In your word book", new TextBlock { Text = $"{s.Saved} words, {s.DueForReview} to review" }));
                stack.Children.Add(Caption("Numbers come from ILearningSnapshotSource, so the new learning engine plugs in without UI changes."));
                break;
            case "Access":
                stack.Children.Add(Caption(OperatingSystem.IsMacOS()
                    ? "Babelstårnet needs Screen Recording permission to read text under the pointer."
                    : "Screen capture is available to desktop apps. Secure desktops and apps that block capture cannot be read."));
                stack.Children.Add(new Button { Content = OperatingSystem.IsMacOS() ? "Open Screen Recording Settings" : "Open Windows language settings" });
                break;
            default:
                stack.Children.Add(Caption("Placeholder page in the prototype. Same position and title on Mac and Windows."));
                break;
        }
        page.Content = stack;
    }

    private static Control Toggle(string text, bool value, Action<bool> set)
    {
        var t = new ToggleSwitch { OnContent = null, OffContent = null, IsChecked = value };
        t.IsCheckedChanged += (_, _) => set(t.IsChecked == true);
        return Row(text, t);
    }

    private static Control Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*") };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1); control.HorizontalAlignment = HorizontalAlignment.Left; grid.Children.Add(control);
        return grid;
    }

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
}
