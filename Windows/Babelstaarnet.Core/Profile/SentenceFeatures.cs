using System.Text.Json.Serialization;

namespace Babelstaarnet.Core.Profile;

/// What the pointer did while one sentence was on screen under it.
/// Only these summaries are synced; the raw samples that produce them stay in
/// memory on the device that recorded them.
public sealed record SentenceFeatures
{
    [JsonPropertyName("dwell")] public double DwellSeconds { get; init; }
    [JsonPropertyName("words")] public int WordCount { get; init; }
    /// Words in the sentence the profile expected to be unfamiliar.
    [JsonPropertyName("unk")] public int ExpectedUnknown { get; init; }
    [JsonPropertyName("hov")] public int HoveredWords { get; init; }
    [JsonPropertyName("rehov")] public int Rehovers { get; init; }
    /// Share of travelled distance that moved forward along the line.
    [JsonPropertyName("fwd")] public double ForwardShare { get; init; }
    /// Times the pointer went back against the reading direction.
    [JsonPropertyName("back")] public int Regressions { get; init; }
    /// Mean speed in sentence line-heights per second, so it is independent
    /// of font size and display scale.
    [JsonPropertyName("speed")] public double MeanSpeed { get; init; }
    /// Speed over the last part of the session, in line-heights per second.
    [JsonPropertyName("exit")] public double ExitSpeed { get; init; }
    /// The sentence left the view by scrolling rather than by pointer motion.
    [JsonPropertyName("scroll")] public bool LeftByScroll { get; init; }
    /// Seconds between settling on the first word and the first hover.
    [JsonPropertyName("lat")] public double? FirstHoverLatency { get; init; }
}
