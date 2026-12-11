namespace Babelstaarnet.Ui;

/// Stand-in for the real app so prototypes run without OCR, engines or data.
public sealed class FakeShellModel : IShellModel, ILearningSnapshotSource
{
    public bool Active { get; private set; }
    public string Status => Active ? "Active" : "Inactive";
    public string? Failure => null;
    public bool WordMeaning { get; set; } = true;
    public bool WholeSentence { get; set; } = true;
    public string ToggleShortcut => OperatingSystem.IsMacOS() ? "⌃⌥T" : "Ctrl+Alt+T";
    public ILearningSnapshotSource Learning => this;
    public LearningSnapshot Current { get; } = new(412, 268, 37, 5);
    public event Action? Changed;
    public Action<string?> SettingsRequested { get; set; } = _ => { };
    public Action QuitRequested { get; set; } = () => { };
    public void Toggle() { Active = !Active; Changed?.Invoke(); }
    public void OpenWordBook() => Console.WriteLine("[fake] open Word Book");
    public void OpenNews() => Console.WriteLine("[fake] open news");
    public void OpenNewsCards() => OpenSettings("News (internet)");
    public void OpenSettings(string? page = null) => SettingsRequested(page);
    public void Quit() => QuitRequested();
}
