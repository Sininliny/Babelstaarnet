namespace Babelstaarnet.Core.Profile;

/// Something rebuilt from events: the word profile, the behaviour model, or an
/// offline experiment over recorded sessions.
public interface ILearningProjection
{
    void Reset();
    void Apply(LearningEvent e);
}

/// Feeds events to projections in the one order every device agrees on.
///
/// Events normally arrive in order and are applied as they come. When the
/// other device's events turn up late, after newer local ones were applied,
/// the projections are rebuilt from the start so both devices still end in
/// the same state. Sessions are summaries, so even years of reading replay in
/// well under a second.
public sealed class ProfileReplay
{
    private readonly List<LearningEvent> history = [];
    private readonly List<ILearningProjection> projections;

    public ProfileReplay(params ILearningProjection[] projections) => this.projections = [.. projections];

    public IReadOnlyList<LearningEvent> History => history;
    public int Rebuilds { get; private set; }

    /// Returns true when it had to rebuild rather than append.
    public bool Add(IReadOnlyList<LearningEvent> ordered)
    {
        if (ordered.Count == 0) return false;
        bool late = history.Count > 0 && LearningEventOrder.Instance.Compare(ordered[0], history[^1]) < 0;
        history.AddRange(ordered);
        if (!late)
        {
            foreach (var e in ordered) foreach (var p in projections) p.Apply(e);
            return false;
        }
        history.Sort(LearningEventOrder.Instance);
        Rebuild();
        return true;
    }

    public void Rebuild()
    {
        Rebuilds++;
        foreach (var p in projections) p.Reset();
        foreach (var e in history) foreach (var p in projections) p.Apply(e);
    }
}
