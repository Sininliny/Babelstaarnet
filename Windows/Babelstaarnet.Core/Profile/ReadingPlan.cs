using Babelstaarnet.Core.Profile.Models;

namespace Babelstaarnet.Core.Profile;

/// How one word is shown in the bridged line.
public enum PlannedHelp
{
    /// Left in Danish because the model is sure the reader knows it.
    Danish = 0,
    /// Replaced by its English meaning.
    English = 1,
    /// Left in Danish as the sentence's one quiet probe; looking it up is
    /// always possible and counts as the probe failing.
    Probe = 2,
}

/// The decision for one bridged line, made once when the line opens and kept
/// until the next one (LEARNING_POLICY UX-03: help already shown is never
/// taken back while it is read). It is the only place that turns the learner
/// model into what the reader sees, and the reader simulation calls the same
/// code, so what the simulation checks is what ships.
public sealed class ReadingPlan
{
    private readonly PlannedHelp[] help;

    /// Word keys of the line, in order.
    public IReadOnlyList<string> Words { get; }
    public IReadOnlyList<PlannedHelp> Help => help;
    /// The probe word, if one was chosen.
    public string? Probe { get; private set; }
    /// The probe was picked at random for evaluation; record it on the outcome.
    public bool Explore { get; }

    private ReadingPlan(IReadOnlyList<string> words, PlannedHelp[] help, string? probe, bool explore)
    {
        Words = words; this.help = help; Probe = probe; Explore = explore;
    }

    /// Plans a bridged line.
    /// <param name="words">Normalized word keys of the line, in order.</param>
    /// <param name="focus">The word the reader looked up to open the line: it
    /// always gets its meaning (UX-01).</param>
    /// <param name="supported">The reader chose full support: no probe (UX-04).</param>
    /// <param name="helpsInSession">Lookups of a word in the last ten minutes
    /// of this reading session; two or more stop any challenge on it (UX-04).</param>
    public static ReadingPlan Create(LearnerModel model, IReadOnlyList<string> words, string? focus, DateTimeOffset now,
        bool supported, Random random, Func<string, int>? helpsInSession = null)
    {
        var help = new PlannedHelp[words.Count];
        for (int i = 0; i < words.Count; i++)
        {
            string w = words[i];
            bool tired = (helpsInSession?.Invoke(w) ?? 0) >= 2;
            help[i] = w.Length > 0 && w != focus && !tired && model.Help(w, now) == WordHelp.Danish ? PlannedHelp.Danish : PlannedHelp.English;
        }
        string? probe = null;
        bool explore = false;
        if (!supported)
        {
            var candidates = words.Where(w => w.Length > 0 && w != focus && (helpsInSession?.Invoke(w) ?? 0) == 0).ToArray();
            if (model.ChooseProbe(candidates, now, random) is { } chosen)
            {
                (probe, explore) = chosen;
                for (int i = 0; i < words.Count; i++) if (words[i] == probe) help[i] = PlannedHelp.Probe;
            }
        }
        return new ReadingPlan(words, help, probe, explore);
    }

    public PlannedHelp For(string word)
    {
        for (int i = 0; i < Words.Count; i++) if (Words[i] == word) return help[i];
        return PlannedHelp.English;
    }

    /// The reader asked about a word in the line: from now on it shows its
    /// meaning. Help only ever grows; a probe asked about has failed.
    /// Returns true when this was the probe.
    public bool Asked(string word)
    {
        bool wasProbe = word == Probe;
        for (int i = 0; i < Words.Count; i++) if (Words[i] == word) help[i] = PlannedHelp.English;
        return wasProbe;
    }

    /// The probe outcome event to record when the reader leaves the line, or
    /// null when there was no probe. <paramref name="lookedUp"/> holds every
    /// word the reader looked up while the line was open.
    public LearningEvent? Outcome(ISet<string> lookedUp, DateTimeOffset at, SentenceFeatures features) =>
        Probe is null ? null : new LearningEvent
        {
            At = at, Kind = LearningEventKind.ProbeOutcome, Word = Probe,
            Success = !lookedUp.Contains(Probe), Features = features, Explore = Explore ? true : null,
        };
}
