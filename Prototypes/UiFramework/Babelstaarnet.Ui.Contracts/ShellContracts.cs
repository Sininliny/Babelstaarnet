namespace Babelstaarnet.Ui;

/// What the shared UI reads from the learning engine. The engine is being
/// rewritten in Babelstaarnet.Core on another branch; the UI only sees this.
public interface ILearningSnapshotSource
{
    LearningSnapshot Current { get; }
    event Action? Changed;
}

public sealed record LearningSnapshot(int WordsSeen, int ProbablyUnderstood, int Saved, int DueForReview);

/// The state and commands the tray panel, menu and settings bind to. The real
/// app adapts its existing services to this; the prototypes use FakeShellModel.
public interface IShellModel
{
    bool Active { get; }
    string Status { get; }
    string? Failure { get; }
    bool WordMeaning { get; set; }
    bool WholeSentence { get; set; }
    string ToggleShortcut { get; }
    ILearningSnapshotSource Learning { get; }
    event Action? Changed;

    void Toggle();
    void OpenWordBook();
    void OpenNews();
    void OpenNewsCards();
    void OpenSettings(string? page = null);
    void Quit();
}

/// The only window behaviour that differs by OS. Everything else is shared.
public interface IOverlayPlatform
{
    /// Topmost, never takes focus, mouse passes through, visible on all spaces.
    void MakeOverlay(nint nativeWindow, bool clickThrough);
}
