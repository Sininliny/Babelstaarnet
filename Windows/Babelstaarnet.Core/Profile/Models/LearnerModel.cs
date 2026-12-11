namespace Babelstaarnet.Core.Profile.Models;

/// The two-layer learner model, rebuilt from events:
/// the behaviour layer (<see cref="SkipReliabilityModel"/>) says how far each
/// skip or passed probe can be trusted, and the word layer
/// (<see cref="WordMemory"/>) turns weighted evidence into how much help each
/// word gets.
public sealed class LearnerModel : ILearningProjection
{
    /// A word looked up is watched for its next meeting in this window: does
    /// the reader look it up again? Closer than the minimum it is the same
    /// reading; later than the maximum the word may really have been learnt.
    private static readonly TimeSpan RelookupMinimum = TimeSpan.FromHours(1);
    private static readonly TimeSpan RelookupMaximum = TimeSpan.FromDays(7);
    /// Trust assumed for a probe outcome recorded without its features.
    private const double DefaultProbeTrust = 0.5;
    /// Below this a passed probe is worth so little that it is not shown.
    public const double MinimumProbeTrust = 0.15;

    private readonly Dictionary<string, WordMemory> words = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> lastLookup = new(StringComparer.Ordinal);
    /// Words looked up on each device since that device's last sentence
    /// session: the lookups that belong to the sentence about to be closed.
    private readonly Dictionary<string, HashSet<string>> openLookups = new(StringComparer.Ordinal);
    private readonly Func<string, bool> structural;

    public SkipReliabilityModel Behaviour { get; } = new();
    public IReadOnlyDictionary<string, WordMemory> Words => words;

    /// <param name="structural">Words the language pack says every reader
    /// knows (articles, pronouns…); they start confirmed.</param>
    public LearnerModel(Func<string, bool>? structural = null) => this.structural = structural ?? (_ => false);

    public void Reset()
    {
        words.Clear(); lastLookup.Clear(); openLookups.Clear(); Behaviour.Reset();
    }

    public WordHelp Help(string word, DateTimeOffset now) =>
        structural(word) && !words.ContainsKey(word) ? WordHelp.Danish
        : words.TryGetValue(word, out var memory) ? memory.Help(now) : WordHelp.English;

    /// How much a skip or a passed probe in a session like this is worth.
    public double Trust(SentenceFeatures features) => Behaviour.Trust(Behaviour.Features(features));

    /// Whether a quiet probe in this session would tell us anything: the
    /// reader would plausibly look the word up if they did not know it.
    public bool ProbeWorthy(SentenceFeatures features) => Trust(features) >= MinimumProbeTrust;

    public void Apply(LearningEvent e)
    {
        string? w = e.Word;
        switch (e.Kind)
        {
            case LearningEventKind.Hover when w is not null:
                if (!openLookups.TryGetValue(e.Device, out var open)) openLookups[e.Device] = open = new(StringComparer.Ordinal);
                open.Add(w);
                Memory(w, e.At).Hovered(e.At);
                break;
            case LearningEventKind.Known when w is not null:
                Memory(w, e.At).MarkedKnown(e.At);
                break;
            case LearningEventKind.Unknown when w is not null:
                Memory(w, e.At).MarkedUnknown(e.At);
                break;
            case LearningEventKind.Review when w is not null && e.Success is { } remembered:
                Memory(w, e.At).Reviewed(remembered, e.At);
                break;
            case LearningEventKind.ProbeOutcome when w is not null && e.Success is { } passed:
                double trust = e.Features is { } pf ? Trust(pf) : DefaultProbeTrust;
                Memory(w, e.At).Probed(passed, e.At, trust);
                break;
            case LearningEventKind.SentenceSession when e.Features is { } f:
                var x = Behaviour.Features(f);
                double reliability = Behaviour.Trust(x);
                openLookups.Remove(e.Device, out var looked);
                looked ??= [];

                // Labels: recently needed words met again in this sentence.
                foreach (var word in looked)
                    if (Watched(word, e.At)) Behaviour.Train(x, lookedUp: true);
                foreach (var word in e.Skipped ?? [])
                    if (Watched(word, e.At)) { Behaviour.Train(x, lookedUp: false); lastLookup.Remove(word); }
                foreach (var word in looked) lastLookup[word] = e.At;

                foreach (var skipped in e.Skipped ?? [])
                {
                    if (skipped.Length == 0 || structural(skipped) && !words.ContainsKey(skipped)) continue;
                    var memory = Memory(skipped, e.At);
                    memory.Skipped(reliability, e.At);
                }
                Behaviour.Observe(f);
                break;
        }
    }

    private bool Watched(string word, DateTimeOffset at) =>
        lastLookup.TryGetValue(word, out var last) && at - last >= RelookupMinimum && at - last <= RelookupMaximum;

    private WordMemory Memory(string word, DateTimeOffset at)
    {
        if (!words.TryGetValue(word, out var memory))
            words[word] = memory = structural(word) ? WordMemory.Known(at) : new WordMemory();
        return memory;
    }
}
