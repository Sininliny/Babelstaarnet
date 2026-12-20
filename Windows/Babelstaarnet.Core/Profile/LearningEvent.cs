using System.Text.Json.Serialization;

namespace Babelstaarnet.Core.Profile;

/// What happened, recorded once on the device where it happened.
/// Events are the only thing devices share: words, review state and the
/// behaviour model are all derived from them, so two devices that hold the
/// same events always arrive at the same profile.
public enum LearningEventKind
{
    /// The pointer settled on a word and its meaning was shown.
    Hover = 0,
    /// A sentence the reader spent time on, with its pointer features.
    SentenceSession = 1,
    /// The reader pressed Knew.
    Known = 2,
    /// The reader pressed Don't know.
    Unknown = 3,
    /// A Word Book review answer.
    Review = 4,
    /// A word was deliberately left in Danish as a quiet probe.
    ProbeShown = 5,
    /// What the reader did with a probe word before leaving the sentence.
    ProbeOutcome = 6,
    /// The reader saved a word to the Word Book.
    Saved = 7,
    /// The reader asked for the whole sentence's meaning. Recorded only: it
    /// says the sentence needed help, not that any word in it is unknown.
    SentenceHelp = 8,
    /// The reader reset their learning progress. Word knowledge recorded
    /// before it no longer counts; the reader's pointer habits still do.
    Reset = 9,
}

public sealed record LearningEvent
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("v")] public int Version { get; init; } = CurrentVersion;
    /// Device that recorded the event; with <see cref="Sequence"/> it is unique.
    [JsonPropertyName("d")] public string Device { get; init; } = "";
    /// Strictly increasing per device, never reused.
    [JsonPropertyName("n")] public long Sequence { get; init; }
    [JsonPropertyName("t")] public DateTimeOffset At { get; init; }
    [JsonPropertyName("k")] public LearningEventKind Kind { get; init; }
    /// Normalized word key, when the event is about one word.
    [JsonPropertyName("w")] public string? Word { get; init; }
    /// Short hash of the sentence, never the sentence itself.
    [JsonPropertyName("c")] public string? Context { get; init; }
    /// Review remembered, or probe passed.
    [JsonPropertyName("ok")] public bool? Success { get; init; }
    /// Aggregated pointer features for a sentence session.
    [JsonPropertyName("f")] public SentenceFeatures? Features { get; init; }
    /// Session only: word keys the reader moved past without hovering.
    [JsonPropertyName("skip")] public string[]? Skipped { get; init; }
    /// Probe only: the word was picked at random for evaluation rather than
    /// because the model thought it was known (see LearnerModel.ChooseProbe).
    [JsonPropertyName("x")] public bool? Explore { get; init; }

    [JsonIgnore] public EventId Id => new(Device, Sequence);
}

public readonly record struct EventId(string Device, long Sequence);

/// The deterministic order every device replays events in: by time, then by
/// device and sequence so that equal times still sort the same everywhere.
public sealed class LearningEventOrder : IComparer<LearningEvent>
{
    public static readonly LearningEventOrder Instance = new();
    public int Compare(LearningEvent? x, LearningEvent? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int c = x.At.UtcTicks.CompareTo(y.At.UtcTicks);
        if (c != 0) return c;
        c = string.CompareOrdinal(x.Device, y.Device);
        return c != 0 ? c : x.Sequence.CompareTo(y.Sequence);
    }
}
