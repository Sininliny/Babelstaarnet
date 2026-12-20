namespace Babelstaarnet.Core.Profile.Models;

/// The two-layer learner model, rebuilt from events:
/// the behaviour layer (<see cref="SkipReliabilityModel"/>) says how far each
/// skip or passed probe can be trusted, and the word layer
/// (<see cref="WordMemory"/>) turns weighted evidence into how much help each
/// word gets. Under both sits a prior: how likely this reader is to know a
/// word there is no evidence about yet, from how common the word is and how
/// far the reader has got (<see cref="Ability"/>).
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

    /// The prior is logistic in log frequency rank: P(known) =
    /// σ(Ability − RankSlope·ln(rank)). Ability is on the same scale, so a
    /// reader with Ability = RankSlope·ln(500) knows about half of the words
    /// around rank 500.
    public const double RankSlope = 1.5;
    public static readonly double StartingAbility = RankSlope * Math.Log(50);
    private const double AbilityRate = 0.05, AbilityPull = 0.0001;
    /// A first-met word at least this likely starts as a probe candidate.
    public const double LikelyPrior = 0.8;
    /// Share of probes given to a word picked at random, for evaluation.
    public const double ExplorationShare = 0.05;
    /// Exploration avoids words looked up this recently: they are known to
    /// need help, and the reader should not be made to ask twice.
    private static readonly TimeSpan ExplorationRest = TimeSpan.FromDays(3);
    /// A word looked up this recently is never a probe: its meaning was just
    /// on screen, and short-term memory would pass the probe for it.
    public static readonly TimeSpan LookupRest = TimeSpan.FromDays(1);

    private readonly Dictionary<string, WordMemory> words = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> lastLookup = new(StringComparer.Ordinal);
    /// When each word was last looked up, kept for the probe rest.
    private readonly Dictionary<string, DateTimeOffset> lastHover = new(StringComparer.Ordinal);
    /// Per device, since that device's last sentence session: the lookups that
    /// belong to the sentence about to be closed, those of them met for the
    /// first time, and those of words that were in Danish when looked up.
    private readonly Dictionary<string, OpenSentence> open = new(StringComparer.Ordinal);
    private readonly Func<string, bool> structural;
    private readonly Func<string, int?> rank;

    private sealed class OpenSentence
    {
        public readonly HashSet<string> All = new(StringComparer.Ordinal), First = new(StringComparer.Ordinal), WasDanish = new(StringComparer.Ordinal);
    }

    public SkipReliabilityModel Behaviour { get; } = new();
    public IReadOnlyDictionary<string, WordMemory> Words => words;
    /// How far the reader has got, on the log-rank scale of the prior.
    public double Ability { get; private set; } = StartingAbility;
    /// How the model's calls hold up on evidence it did not pick.
    public ModelTally Tally { get; } = new();
    /// Keeps confirmations honest: raises the evidence a word needs when the
    /// Danish words shown are looked up more often than the target allows.
    public PrecisionCalibration Calibration { get; } = new();

    /// <param name="structural">Words the language pack says every reader
    /// knows (articles, pronouns…); they start confirmed.</param>
    /// <param name="rank">Frequency rank of a word in the language (1 = most
    /// common), when the language pack knows it.</param>
    public LearnerModel(Func<string, bool>? structural = null, Func<string, int?>? rank = null)
    {
        this.structural = structural ?? (_ => false);
        this.rank = rank ?? (_ => null);
    }

    public void Reset()
    {
        words.Clear(); lastLookup.Clear(); lastHover.Clear(); open.Clear(); Behaviour.Reset();
        Ability = StartingAbility; Tally.Reset(); Calibration.Reset();
    }

    public WordHelp Help(string word, DateTimeOffset now) =>
        structural(word) && !words.ContainsKey(word) ? WordHelp.Danish
        : words.TryGetValue(word, out var memory) ? memory.Help(now)
        : Prior(word) >= LikelyPrior ? WordHelp.Probe : WordHelp.English;

    /// The word's familiarity on the 0–5 scale the Word Book, news and the
    /// shared C policy use. It is only a view of the model, never written
    /// back: 4–5 are words shown in Danish, 3 a probe candidate, 1–2 words
    /// met and still helped, 0 a word with no evidence.
    public int Level(string word, DateTimeOffset now)
    {
        if (!words.TryGetValue(word, out var m)) return structural(word) ? 4 : 0;
        return LevelOf(m, now);
    }

    /// <see cref="Level"/> for a word with evidence.
    public static int LevelOf(WordMemory m, DateTimeOffset now)
    {
        return m.Help(now) switch
        {
            WordHelp.Danish => m.HalfLifeDays >= MasteredHalfLifeDays ? 5 : 4,
            WordHelp.Probe => 3,
            _ => m.HalfLifeDays >= 1 || m.ProbeEvidence > 0 ? 2 : 1,
        };
    }

    /// A word whose half-life is at least this long is shown as mastered.
    public const double MasteredHalfLifeDays = 30;

    /// When a saved word is next due for review: when the chance it is still
    /// recalled falls to <see cref="WordMemory.DanishThreshold"/>. A word
    /// with no evidence is due now.
    public DateTimeOffset ReviewDue(string word, DateTimeOffset now) =>
        words.TryGetValue(word, out var m) ? m.DueAt(WordMemory.DanishThreshold) ?? now : now;

    /// The chance this reader knows the word before any evidence about it,
    /// or null when the language pack does not know how common it is.
    public double? Prior(string word) =>
        rank(word) is int r and > 0 ? Sigmoid(Ability - RankSlope * Math.Log(r)) : null;

    /// How much a skip or a passed probe in a session like this is worth.
    public double Trust(SentenceFeatures features) =>
        SkipReliabilityModel.IsParked(features) ? 0 : Behaviour.Trust(Behaviour.Features(features));

    /// Whether a quiet probe in this session would tell us anything: the
    /// reader would plausibly look the word up if they did not know it.
    public bool ProbeWorthy(SentenceFeatures features) => Trust(features) >= MinimumProbeTrust;

    /// Picks the word, if any, to leave in Danish as a quiet probe in a
    /// sentence: usually the first probe candidate, but now and then a word
    /// picked at random among those met before, not in Danish and not looked
    /// up lately, so the model also hears about words it would not have
    /// chosen. Record the outcome with <see cref="LearningEvent.Explore"/> set
    /// as returned.
    public (string Word, bool Explore)? ChooseProbe(IReadOnlyList<string> sentence, DateTimeOffset now, Random random)
    {
        if (random.NextDouble() < ExplorationShare)
        {
            var pool = sentence.Where(w => w.Length > 0 && !structural(w) && words.TryGetValue(w, out var m) && m.Help(now) != WordHelp.Danish
                && !RecentlyLookedUp(w, now, ExplorationRest)).Distinct(StringComparer.Ordinal).ToList();
            if (pool.Count > 0) return (pool[random.Next(pool.Count)], true);
        }
        // A sentence holds one probe, so spend it where a pass would count
        // and would bring a word closest to confirmation; ties go to the
        // earlier word.
        string? best = null;
        (bool Counts, double Remaining) bestValue = default;
        foreach (var w in sentence)
        {
            if (w.Length == 0 || Help(w, now) != WordHelp.Probe || RecentlyLookedUp(w, now, LookupRest)) continue;
            var value = ProbeValue(w, now);
            if (best is null || value.Counts && !bestValue.Counts || value.Counts == bestValue.Counts && value.Remaining < bestValue.Remaining - 1e-9)
                (best, bestValue) = (w, value);
        }
        return best is null ? null : (best, false);
    }

    private bool RecentlyLookedUp(string word, DateTimeOffset now, TimeSpan rest) =>
        lastHover.TryGetValue(word, out var at) && now - at < rest;

    /// Evidence this word needs from probes before it is confirmed.
    public double RequiredEvidence(string word) => WordMemory.RequiredEvidence(Prior(word)) * Calibration.Margin;

    /// Whether a pass on this word now would count, and how much evidence it
    /// still needs to be confirmed.
    private (bool Counts, double Remaining) ProbeValue(string word, DateTimeOffset now)
    {
        double required = RequiredEvidence(word);
        return words.TryGetValue(word, out var m) ? (m.PassWouldCount(now), Math.Max(0, required - m.ProbeEvidence)) : (true, required);
    }

    public void Apply(LearningEvent e)
    {
        string? w = e.Word;
        switch (e.Kind)
        {
            case LearningEventKind.Hover when w is not null:
                if (!open.TryGetValue(e.Device, out var sentence)) open[e.Device] = sentence = new();
                if (sentence.All.Add(w))
                {
                    if (!words.ContainsKey(w) && !structural(w)) sentence.First.Add(w);
                    if (Help(w, e.At) == WordHelp.Danish) sentence.WasDanish.Add(w);
                }
                Memory(w, e.At).Hovered(e.At);
                lastHover[w] = e.At;
                break;
            case LearningEventKind.Reset:
                // Progress starts again; how this reader uses the pointer was
                // learnt from behaviour, not from word knowledge, and stays.
                words.Clear(); lastLookup.Clear(); lastHover.Clear(); open.Clear();
                Ability = StartingAbility; Calibration.Reset();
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
                if (e.Explore == true) Tally.AddExploration(passed, trust);
                Memory(w, e.At).Probed(passed, e.At, trust, RequiredEvidence(w));
                break;
            case LearningEventKind.SentenceSession when e.Features is { } f:
                open.Remove(e.Device, out var closed);
                closed ??= new();
                if (SkipReliabilityModel.IsParked(f)) break; // nothing was shown either way
                var x = Behaviour.Features(f);
                double reliability = Behaviour.Trust(x);

                // Every word left in Danish is a probe of its own once the
                // bridged line is open: how often are they looked up?
                if (closed.All.Count > 0)
                {
                    foreach (var word in closed.WasDanish) { Tally.AddDanish(lookedUp: true, reliability); Calibration.Add(lookedUp: true, reliability); }
                    foreach (var word in e.Skipped ?? [])
                        if (words.TryGetValue(word, out var m) && !structural(word) && m.Help(e.At) == WordHelp.Danish)
                        { Tally.AddDanish(lookedUp: false, reliability); Calibration.Add(lookedUp: false, reliability); }
                    Calibration.Update();
                }

                // Labels: recently needed words met again in this sentence.
                foreach (var word in closed.All)
                    if (Watched(word, e.At)) Behaviour.Train(x, lookedUp: true);
                foreach (var word in e.Skipped ?? [])
                    if (Watched(word, e.At)) { Behaviour.Train(x, lookedUp: false); lastLookup.Remove(word); }
                foreach (var word in closed.All) lastLookup[word] = e.At;

                // Ability: words met for the first time, which the model did
                // not choose. A first-met word is looked up with chance
                // trust × (1 − prior), whatever the model believed about it.
                foreach (var word in closed.First) LearnAbility(word, reliability, lookedUp: true);
                foreach (var word in e.Skipped ?? [])
                    if (word.Length > 0 && !words.ContainsKey(word) && !structural(word)) LearnAbility(word, reliability, lookedUp: false);

                foreach (var skipped in e.Skipped ?? [])
                {
                    if (skipped.Length == 0 || structural(skipped) && !words.ContainsKey(skipped)) continue;
                    Memory(skipped, e.At).Skipped(reliability, e.At);
                }
                Behaviour.Observe(f);
                break;
        }
    }

    /// One step of maximum likelihood on the reader's ability, where a word
    /// is looked up with probability trust × (1 − p) and p is the prior.
    private void LearnAbility(string word, double trust, bool lookedUp)
    {
        if (rank(word) is int r) Ability = AbilityStep(Ability, r, trust, lookedUp);
    }

    /// <see cref="LearnAbility"/>'s step on its own, for the shared C port.
    public static double AbilityStep(double ability, int rank, double trust, bool lookedUp)
    {
        if (rank <= 0 || trust <= 0) return ability;
        double p = Sigmoid(ability - RankSlope * Math.Log(rank));
        double gradient = lookedUp ? -p : trust * p * (1 - p) / (1 - trust * (1 - p));
        return ability + AbilityRate * gradient - AbilityPull * (ability - StartingAbility);
    }

    private bool Watched(string word, DateTimeOffset at) =>
        lastLookup.TryGetValue(word, out var last) && at - last >= RelookupMinimum && at - last <= RelookupMaximum;

    private WordMemory Memory(string word, DateTimeOffset at)
    {
        if (!words.TryGetValue(word, out var memory))
            words[word] = memory = structural(word) ? WordMemory.Known(at)
                : Prior(word) >= LikelyPrior ? WordMemory.Likely(at) : new WordMemory();
        return memory;
    }

    private static double Sigmoid(double z) => 1 / (1 + Math.Exp(-Math.Clamp(z, -30, 30)));
}

/// How the model's calls hold up on evidence it did not pick, for the
/// recording period to measure the model on real reading.
public sealed class ModelTally
{
    /// Non-structural words in Danish in an opened bridged line, and how many
    /// of them were looked up; each weighted by the session's trust.
    public double DanishShown { get; private set; }
    public double DanishLookedUp { get; private set; }
    /// Randomly picked probes on words not in Danish, and how many passed.
    public int ExplorationProbes { get; private set; }
    public double ExplorationPassed { get; private set; }

    /// Estimated share of Danish words the reader really knows: an unknown
    /// word is looked up with chance trust, so the lookup rate divided by the
    /// mean trust estimates the unknown share. Null before there is data.
    public double? DanishPrecision => DanishShown < 1 ? null : Math.Max(0, 1 - DanishLookedUp / DanishShown);

    public void AddDanish(bool lookedUp, double trust)
    {
        if (trust <= 0) return;
        DanishShown += trust;
        if (lookedUp) DanishLookedUp += 1;
    }

    public void AddExploration(bool passed, double trust)
    {
        ExplorationProbes++;
        if (passed) ExplorationPassed += 1;
    }

    public void Reset() { DanishShown = DanishLookedUp = ExplorationPassed = 0; ExplorationProbes = 0; }
}

/// Watches how often Danish words in opened bridged lines are looked up and
/// scales the evidence confirmation needs so that the share of Danish words
/// the reader really knows stays above <see cref="Target"/>. It reacts only to
/// recent evidence (each observation's weight decays) and moves in small
/// steps once per sentence, and it is rebuilt from events like everything
/// else, so every device arrives at the same margin.
public sealed class PrecisionCalibration
{
    /// Share of Danish words that must really be known.
    public const double Target = 0.9;
    /// Decay per observation: about the last few hundred Danish words count.
    private const double Decay = 0.995;
    /// Weighted observations needed before the margin moves at all.
    public const double MinimumWeight = 30;
    public const double MaximumMargin = 2.5;

    private double weight, lookups;

    /// Multiplies the evidence a word needs before it is confirmed.
    public double Margin { get; private set; } = 1;

    /// Unknown share of the Danish words shown, from recent evidence: an
    /// unknown word is looked up with chance trust, so lookups divided by
    /// summed trust. Null until there is enough.
    public double? UnknownShare => weight < MinimumWeight ? null : lookups / weight;

    public void Add(bool lookedUp, double trust)
    {
        if (trust <= 0) return;
        weight = weight * Decay + trust;
        lookups = lookups * Decay + (lookedUp ? 1 : 0);
    }

    /// One step after a sentence: up when even an optimistic reading of the
    /// recent lookups breaks the target, back down slowly when a cautious
    /// one clears it with room to spare.
    public void Update()
    {
        if (weight < MinimumWeight) return;
        // A rough one-sigma Poisson band on the lookup count.
        double optimistic = Math.Max(0, lookups - Math.Sqrt(lookups)) / weight;
        double cautious = (lookups + 1 + Math.Sqrt(lookups + 1)) / weight;
        if (optimistic > 1 - Target) Margin = Math.Min(MaximumMargin, Margin * 1.02);
        else if (cautious < (1 - Target) / 2) Margin = Math.Max(1, Margin / 1.005);
    }

    public void Reset() { weight = lookups = 0; Margin = 1; }
}
