namespace Babelstaarnet.Ui.MauiProto;

/// Same navigation rail + page as the Avalonia prototype.
internal sealed class SettingsPage : ContentPage
{
    private readonly IShellModel model;
    private readonly CollectionView nav = new() { SelectionMode = SelectionMode.Single, WidthRequest = 200 };
    private readonly Label title = new() { FontSize = 26, FontAttributes = FontAttributes.Bold, Margin = new Thickness(24, 22, 24, 10) };
    private readonly ContentView page = new() { Margin = new Thickness(24, 0, 24, 24) };

    public SettingsPage(IShellModel model)
    {
        this.model = model;
        nav.ItemsSource = ShellLayout.SettingsPages.Select(p => p.Title).ToList();
        nav.ItemTemplate = new DataTemplate(() => { var l = new Label { Padding = new Thickness(12, 9) }; l.SetBinding(Label.TextProperty, "."); return l; });
        nav.SelectionChanged += (_, e) => { if (e.CurrentSelection.FirstOrDefault() is string name) ShowPage(ShellLayout.SettingsPages.First(p => p.Title == name).Id, name); };
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        var rail = new VerticalStackLayout { Margin = new Thickness(12, 18, 8, 12), Children = { new Label { Text = "Babelstårnet", FontSize = 17, FontAttributes = FontAttributes.Bold, Margin = new Thickness(8, 0, 0, 18) }, nav } };
        grid.Add(rail, 0, 0);
        grid.Add(new VerticalStackLayout { Children = { title, new ScrollView { Content = page } } }, 1, 0);
        Content = grid;
        nav.SelectedItem = ShellLayout.SettingsPages[1].Title;
    }

    public void Select(string id) => nav.SelectedItem = ShellLayout.SettingsPages.First(p => p.Id == id).Title;

    private void ShowPage(string id, string name)
    {
        title.Text = name;
        var stack = new VerticalStackLayout { Spacing = 10 };
        switch (id)
        {
            case "Translation":
                stack.Add(Toggle("Word meaning", model.WordMeaning, v => model.WordMeaning = v));
                stack.Add(Toggle("Whole sentence", model.WholeSentence, v => model.WholeSentence = v));
                stack.Add(Caption("Hovering a word shows what it means. Use either panel on its own or both together."));
                stack.Add(Row("Voice", new Picker { ItemsSource = new[] { "Danish neural · offline", "System Danish · offline" }, SelectedIndex = 0, WidthRequest = 230 }));
                stack.Add(Row("Speak after", new Slider { Minimum = .2, Maximum = 1.2, Value = .5, WidthRequest = 200 }));
                break;
            case "What you have picked up":
                var s = model.Learning.Current;
                stack.Add(Row("Words seen", new Label { Text = s.WordsSeen + " words" }));
                stack.Add(Row("Probably understood", new Label { Text = s.ProbablyUnderstood + " words" }));
                stack.Add(Row("In your word book", new Label { Text = $"{s.Saved} words, {s.DueForReview} to review" }));
                break;
            case "Access":
                stack.Add(Caption(OperatingSystem.IsMacCatalyst() ? "Babelstårnet needs Screen Recording permission to read text under the pointer." : "Screen capture is available to desktop apps."));
                break;
            default:
                stack.Add(Caption("Placeholder page in the prototype. Same position and title on Mac and Windows."));
                break;
        }
        page.Content = stack;
    }

    private static View Toggle(string text, bool value, Action<bool> set) { var s = new Switch { IsToggled = value }; s.Toggled += (_, e) => set(e.Value); return Row(text, s); }
    private static View Row(string label, View control)
    {
        var g = new Grid { ColumnDefinitions = { new ColumnDefinition(200), new ColumnDefinition(GridLength.Star) } };
        g.Add(new Label { Text = label, VerticalOptions = LayoutOptions.Center }, 0, 0); control.HorizontalOptions = LayoutOptions.Start; g.Add(control, 1, 0); return g;
    }
    private static Label Caption(string text) => new() { Text = text, FontSize = 11, Opacity = .7, MaxLines = 4, WidthRequest = 460, HorizontalOptions = LayoutOptions.Start };
}
