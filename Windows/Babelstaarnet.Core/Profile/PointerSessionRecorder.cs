namespace Babelstaarnet.Core.Profile;

/// Turns raw pointer samples over one sentence into <see cref="SentenceFeatures"/>.
/// Samples are kept only for the life of the session and are never written.
public sealed class PointerSessionRecorder
{
    public readonly record struct Sample(double X, double Y, DateTimeOffset At);

    private readonly List<Sample> samples = [];
    private readonly HashSet<string> hovered = new(StringComparer.Ordinal);
    private readonly double lineHeight;
    private readonly bool rightToLeft;
    private int rehovers;
    private DateTimeOffset? firstHover;
    private string? lastHovered;

    public PointerSessionRecorder(double lineHeight, bool rightToLeft = false)
    {
        this.lineHeight = lineHeight > 0 ? lineHeight : 1;
        this.rightToLeft = rightToLeft;
    }

    /// The raw samples so far, for <see cref="RawTraceStore"/>; read before <see cref="Finish"/>.
    public IReadOnlyList<Sample> Samples => samples;

    public DateTimeOffset? StartedAt => samples.Count > 0 ? samples[0].At : null;

    public void Move(double x, double y, DateTimeOffset at)
    {
        if (samples.Count > 0 && at < samples[^1].At) return;
        samples.Add(new Sample(x, y, at));
    }

    public void Hover(string wordKey, DateTimeOffset at)
    {
        if (wordKey.Length == 0) return;
        firstHover ??= at;
        if (!hovered.Add(wordKey) && lastHovered != wordKey) rehovers++;
        lastHovered = wordKey;
    }

    public SentenceFeatures Finish(int wordCount, int expectedUnknown, bool leftByScroll)
    {
        double dwell = 0, travelled = 0, forward = 0;
        int regressions = 0;
        if (samples.Count > 1)
        {
            dwell = (samples[^1].At - samples[0].At).TotalSeconds;
            double direction = rightToLeft ? -1 : 1;
            bool wasBack = false;
            for (int i = 1; i < samples.Count; i++)
            {
                double dx = samples[i].X - samples[i - 1].X, dy = samples[i].Y - samples[i - 1].Y;
                double step = Math.Sqrt(dx * dx + dy * dy);
                travelled += step;
                double along = dx * direction;
                if (along > 0) forward += along;
                // A regression is a deliberate move back of at least a quarter
                // line-height, counted once per run, not per jittery sample.
                bool back = along < -lineHeight / 4;
                if (back && !wasBack) regressions++;
                wasBack = back || (wasBack && along <= 0);
            }
        }
        double exitSpeed = 0;
        if (samples.Count > 1)
        {
            var end = samples[^1].At;
            int start = samples.Count - 1;
            while (start > 0 && (end - samples[start - 1].At).TotalMilliseconds <= 250) start--;
            double seconds = (end - samples[start].At).TotalSeconds, distance = 0;
            for (int i = start + 1; i < samples.Count; i++)
            {
                double dx = samples[i].X - samples[i - 1].X, dy = samples[i].Y - samples[i - 1].Y;
                distance += Math.Sqrt(dx * dx + dy * dy);
            }
            exitSpeed = seconds > 0 ? distance / lineHeight / seconds : 0;
        }
        var result = new SentenceFeatures
        {
            DwellSeconds = Math.Max(0, dwell),
            WordCount = Math.Max(0, wordCount),
            ExpectedUnknown = Math.Clamp(expectedUnknown, 0, Math.Max(0, wordCount)),
            HoveredWords = hovered.Count,
            Rehovers = rehovers,
            ForwardShare = travelled > 0 ? Math.Clamp(forward / travelled, 0, 1) : 0,
            Regressions = regressions,
            MeanSpeed = dwell > 0 ? travelled / lineHeight / dwell : 0,
            ExitSpeed = exitSpeed,
            LeftByScroll = leftByScroll,
            FirstHoverLatency = firstHover is { } h && StartedAt is { } s ? Math.Max(0, (h - s).TotalSeconds) : null,
        };
        samples.Clear(); hovered.Clear(); rehovers = 0; firstHover = null; lastHovered = null;
        return result;
    }
}
