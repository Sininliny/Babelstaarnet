namespace Babelstaarnet.Ui;

/// Single source of truth for menu order and settings pages, so Mac and
/// Windows can no longer drift apart. Both prototypes render from these lists.
public static class ShellLayout
{
    public enum MenuKind { Action, Separator, ToggleReading }

    public sealed record MenuEntry(string Id, MenuKind Kind, Func<IShellModel, string> Title, Action<IShellModel> Run);

    public static readonly IReadOnlyList<MenuEntry> TrayMenu =
    [
        new("word-book", MenuKind.Action, m => WordBookTitle(m.Learning.Current), m => m.OpenWordBook()),
        new("news", MenuKind.Action, _ => "Read something new", m => m.OpenNews()),
        new("news-cards", MenuKind.Action, _ => "Scheduled news cards…", m => m.OpenNewsCards()),
        new("-1", MenuKind.Separator, _ => "", _ => { }),
        new("toggle", MenuKind.ToggleReading, m => m.Active ? "Stop translating" : "Start translating", m => m.Toggle()),
        new("-2", MenuKind.Separator, _ => "", _ => { }),
        new("settings", MenuKind.Action, _ => "Settings…", m => m.OpenSettings()),
        new("quit", MenuKind.Action, _ => "Quit Babelstårnet", m => m.Quit()),
    ];

    /// Page id, navigation title. Ids match the existing section names so
    /// deep links such as "News (internet)" keep working on both platforms.
    public static readonly IReadOnlyList<(string Id, string Title)> SettingsPages =
    [
        ("Languages & packs", "Languages & packs"),
        ("Translation", "Translation"),
        ("Reading", "Reading"),
        ("News (internet)", "News (internet)"),
        ("Shortcuts", "Shortcuts"),
        ("What you have picked up", "Learning profile"),
        ("Local engines", "Local engines"),
        ("Contextual meanings", "Contextual meanings"),
        ("Appearance", "Appearance"),
        ("Access", "Access"),
    ];

    public static string WordBookTitle(LearningSnapshot s) =>
        s.Saved == 0 ? "Word Book" : $"Word Book ({s.Saved}" + (s.DueForReview > 0 ? $" · {s.DueForReview} to review)" : ")");
}
