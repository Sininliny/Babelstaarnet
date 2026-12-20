using Babelstaarnet.Core.Profile.Models;

namespace Babelstaarnet.Core.Profile;

/// Follows the reader through bridged lines and turns what happens into
/// events: the app reports focus, pointer motion and the line closing; the
/// tracker keeps each line's <see cref="ReadingPlan"/> and records lookups,
/// the probe outcome and the sentence session. Platform code only forwards
/// input, so both clients and the reader simulation share the same loop.
public sealed class ReadingTracker
{
    private static readonly TimeSpan HelpWindow = TimeSpan.FromMinutes(10);

    private readonly LearningProfile profile;
    private readonly Func<bool> supported;
    private readonly Random random;
    private readonly Dictionary<string, List<DateTimeOffset>> helps = new(StringComparer.Ordinal);
    private readonly HashSet<string> lookedUp = new(StringComparer.Ordinal);
    private PointerSessionRecorder? recorder;
    private string? line;
    private string[] words = [];
    private int expectedUnknown;
    private DateTimeOffset lastHelpCheck;

    /// The open line's plan, or null between lines.
    public ReadingPlan? Plan { get; private set; }

    /// <param name="supported">Whether the reader chose full support now.</param>
    /// <param name="random">Source for the occasional exploration probe.</param>
    public ReadingTracker(LearningProfile profile, Func<bool> supported, Random? random = null)
    {
        this.profile = profile; this.supported = supported; this.random = random ?? new Random();
    }

    /// The reader settled on <paramref name="focus"/> in <paramref name="lineText"/>,
    /// whose word keys are <paramref name="lineWords"/>. A new line closes the
    /// previous one and gets its plan; the same line only gains help.
    public void Focus(string lineText, IReadOnlyList<string> lineWords, string focus, double lineHeight, DateTimeOffset now)
    {
        if (focus.Length == 0) return;
        if (line != lineText)
        {
            Close(now);
            line = lineText;
            words = [.. lineWords];
            Plan = ReadingPlan.Create(profile.Model, words, focus, now, supported(), random, w => HelpsInWindow(w, now));
            expectedUnknown = words.Count(w => Plan.For(w) != PlannedHelp.Danish);
            recorder = new PointerSessionRecorder(lineHeight);
        }
        else Plan!.Asked(focus);
        if (lookedUp.Add(focus))
        {
            NoteHelp(focus, now);
            profile.Record(new LearningEvent { At = now, Kind = LearningEventKind.Hover, Word = focus, Context = ContextHash.Of(lineText) });
        }
        recorder!.Hover(focus, now);
    }

    public void Move(double x, double y, DateTimeOffset now) => recorder?.Move(x, y, now);

    /// The line left the screen or the reader moved on: record the probe
    /// outcome, then the session with every word that was not looked up.
    public void Close(DateTimeOffset now, bool leftByScroll = false)
    {
        if (Plan is null || recorder is null || line is null) return;
        var features = recorder.Finish(words.Length, expectedUnknown, leftByScroll);
        if (Plan.Outcome(lookedUp, now, features) is { } outcome) profile.Record(outcome);
        profile.Record(new LearningEvent
        {
            At = now, Kind = LearningEventKind.SentenceSession, Features = features, Context = ContextHash.Of(line),
            Skipped = [.. words.Where(w => w.Length > 0 && !lookedUp.Contains(w)).Distinct(StringComparer.Ordinal)],
        });
        Plan = null; recorder = null; line = null; words = []; lookedUp.Clear();
    }

    /// The reader asked for the whole sentence's meaning.
    public void SentenceHelp(DateTimeOffset now)
    {
        if (line is not null) profile.Record(new LearningEvent { At = now, Kind = LearningEventKind.SentenceHelp, Context = ContextHash.Of(line) });
    }

    /// A new reading session: help counts start again.
    public void ResetSession() => helps.Clear();

    private void NoteHelp(string word, DateTimeOffset now)
    {
        if (!helps.TryGetValue(word, out var list)) helps[word] = list = [];
        list.Add(now);
        if (now - lastHelpCheck > HelpWindow)
        {
            lastHelpCheck = now;
            foreach (var key in helps.Where(p => p.Value.All(at => now - at >= HelpWindow)).Select(p => p.Key).ToArray()) helps.Remove(key);
        }
    }

    private int HelpsInWindow(string word, DateTimeOffset now) =>
        helps.TryGetValue(word, out var list) ? list.Count(at => now - at < HelpWindow) : 0;
}
