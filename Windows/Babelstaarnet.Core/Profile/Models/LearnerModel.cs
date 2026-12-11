namespace Babelstaarnet.Core.Profile.Models;

/// The two-layer learner model, rebuilt from events:
/// the behaviour layer (<see cref="SkipReliabilityModel"/>) says how far each
/// skip can be trusted, and the word layer (<see cref="WordMemory"/>) turns
/// weighted evidence into how much help each word gets.
public sealed class LearnerModel : ILearningProjection
{
    /// How long a skip waits for later strong evidence to label it.
    private static readonly TimeSpan LabelWindow = TimeSpan.FromDays(14);
    /// A lookup soon after a skip says the skip did not mean understanding;
    /// later than this it may simply be forgetting.
    private static readonly TimeSpan HoverLabelWindow = TimeSpan.FromDays(3);

    private readonly Dictionary<string, WordMemory> words = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double[] Features, DateTimeOffset At)> pendingSkips = new(StringComparer.Ordinal);
    private readonly Func<string, bool> structural;

    public SkipReliabilityModel Behaviour { get; } = new();
    public IReadOnlyDictionary<string, WordMemory> Words => words;

    /// <param name="structural">Words the language pack says every reader
    /// knows (articles, pronouns…); they start confirmed.</param>
    public LearnerModel(Func<string, bool>? structural = null) => this.structural = structural ?? (_ => false);

    public void Reset()
    {
        words.Clear(); pendingSkips.Clear(); Behaviour.Reset();
    }

    public WordHelp Help(string word, DateTimeOffset now) =>
        structural(word) && !words.ContainsKey(word) ? WordHelp.Danish
        : words.TryGetValue(word, out var memory) ? memory.Help(now) : WordHelp.English;

    /// Whether a sentence session with these features is one where a quiet
    /// probe would be informative: the reader is engaged, not giving up.
    public bool ProbeWorthy(SentenceFeatures features) =>
        Behaviour.Predict(Behaviour.Features(features)) >= 0.6;

    public void Apply(LearningEvent e)
    {
        string? w = e.Word;
        switch (e.Kind)
        {
            case LearningEventKind.Hover when w is not null:
                Label(w, understood: false, e.At, HoverLabelWindow);
                Memory(w, e.At).Hovered(e.At);
                break;
            case LearningEventKind.Known when w is not null:
                Label(w, understood: true, e.At, LabelWindow);
                Memory(w, e.At).MarkedKnown(e.At);
                break;
            case LearningEventKind.Unknown when w is not null:
                Label(w, understood: false, e.At, LabelWindow);
                Memory(w, e.At).MarkedUnknown(e.At);
                break;
            case LearningEventKind.Review when w is not null && e.Success is { } remembered:
                Label(w, remembered, e.At, LabelWindow);
                Memory(w, e.At).Reviewed(remembered, e.At);
                break;
            case LearningEventKind.ProbeOutcome when w is not null && e.Success is { } passed:
                Label(w, passed, e.At, LabelWindow);
                Memory(w, e.At).Probed(passed, e.At);
                break;
            case LearningEventKind.SentenceSession when e.Features is { } f:
                var x = Behaviour.Features(f);
                double reliability = Behaviour.Predict(x);
                foreach (var skipped in e.Skipped ?? [])
                {
                    if (skipped.Length == 0 || structural(skipped) && !words.ContainsKey(skipped)) continue;
                    var memory = Memory(skipped, e.At);
                    if (memory.Confirmed && memory.Help(e.At) == WordHelp.Danish) continue; // nothing to learn
                    memory.Skipped(reliability, e.At);
                    pendingSkips[skipped] = (x, e.At);
                }
                Behaviour.Observe(f);
                break;
        }
    }

    private void Label(string word, bool understood, DateTimeOffset at, TimeSpan window)
    {
        if (!pendingSkips.Remove(word, out var skip)) return;
        if (at - skip.At <= window) Behaviour.Train(skip.Features, understood);
    }

    private WordMemory Memory(string word, DateTimeOffset at)
    {
        if (!words.TryGetValue(word, out var memory))
            words[word] = memory = structural(word) ? WordMemory.Known(at) : new WordMemory();
        return memory;
    }
}
