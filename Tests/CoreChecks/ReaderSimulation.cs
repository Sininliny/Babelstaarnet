using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.Collections.Generic;
using System.Linq;

/// Replays a month of reading by synthetic readers and reports how the learner
/// model treats each. This is for tuning, not proof: real pointer habits come
/// from the recording mode, and these readers are deliberately simple
/// caricatures.
///
/// How a simulated sentence works, matching the app: the Danish text is on
/// screen; the reader hovers some of the words they cannot read; a hover opens
/// the bridged line, where words the model calls English are replaced and one
/// probe candidate may be left in Danish. Hovering a word shows its meaning,
/// which sometimes teaches it. Every word not hovered was "skipped".
internal static class ReaderSimulation
{
    internal enum Reader { Careful, Lazy, GivesUpOnHardSentences }

    internal const int Days = 30;
    private const int SentencesPerDay = 40;
    private const int Structural = 15;
    /// The reader starts knowing about half of the words around this rank.
    private const int KnownAtStart = 40;
    private const double StartingSlope = 1.2;
    /// Daily chance that a word learnt during the month, and not met for more
    /// than three days, is forgotten.
    private const double Forgetting = 0.05;
    /// Chance a word is learnt from seeing its meaning once. Studies of
    /// reading for meaning find roughly one word in ten learnt per encounter
    /// (Webb, Uchihara and Yanagisawa 2023: 9–18% on immediate tests).
    private const double Learning = 0.1;
    /// Share of sentences read with the pointer parked.
    private const double ParkedShare = 0.1;

    internal static int Run()
    {
        int seeds = int.TryParse(Environment.GetEnvironmentVariable("SIM_SEEDS"), out int n) ? n : 5;
        foreach (bool withRanks in new[] { true, false })
        {
            Console.WriteLine(withRanks ? "With frequency ranks:" : "Without frequency ranks:");
            Console.WriteLine("reader                   danish  precision  estimated  worst  learned  day>=20  probes  passed  examples  trust(engaged/lazy/gaveup) relookup trust-rmse");
            foreach (var reader in Enum.GetValues<Reader>())
            for (int seed = 7; seed < 7 + seeds; seed++)
            {
                var r = Simulate(reader, seed, withRanks);
                Console.WriteLine($"{reader,-24} {r.Danish,6} {r.Precision,10:P0} {r.EstimatedPrecision,10:P0} {r.WorstDailyPrecision,6:P0} {r.Learned,8} {Day(r.DayReached20),8} {r.Probes,7} {r.Passed,7} {r.Examples,9}  {r.EngagedReliability:F2}/{r.LazyReliability:F2}/{r.GaveUpReliability:F2} {r.LookupRate:F2} {r.ProbeTrustError:F3}");
            }
        }
        return 0;
    }

    private static string Day(int day) => day < 0 ? "never" : day.ToString();

    /// <param name="Danish">Words left in Danish at the end, structural words excluded.</param>
    /// <param name="Precision">Share of those the reader really knows.</param>
    /// <param name="Learned">Words the reader really knows at the end, structural words excluded.</param>
    /// <param name="DayReached20">First day ending with at least 20 non-structural words in Danish, or -1.</param>
    internal readonly record struct Result(
        int Danish, double Precision, int Learned, int DayReached20, double WorstDailyPrecision,
        int Probes, int Passed, int Examples,
        double EngagedReliability, double LazyReliability, double GaveUpReliability, double LookupRate,
        double EstimatedPrecision, double ProbeTrustError);

    internal static Result Simulate(Reader reader, int seed) => Simulate(reader, seed, withRanks: true);

    /// <param name="withRanks">Whether the language pack supplies frequency
    /// ranks for the prior; without them every word starts unknown.</param>
    internal static Result Simulate(Reader reader, int seed, bool withRanks)
    {
        var random = new Random(seed);
        // Zipf-like vocabulary: frequent words recur, rare ones seldom do.
        string[] vocabulary = Enumerable.Range(0, 600).Select(i => "w" + i).ToArray();
        var structural = new HashSet<string>(vocabulary.Take(Structural), StringComparer.Ordinal);
        var ranks = vocabulary.Select((w, i) => (w, i)).ToDictionary(p => p.w, p => p.i + 1, StringComparer.Ordinal);
        var model = withRanks ? new LearnerModel(structural.Contains, w => ranks.TryGetValue(w, out int r) ? r : null) : new LearnerModel(structural.Contains);
        double[] weight = vocabulary.Select((_, i) => 1.0 / (i + 1)).ToArray();
        double total = weight.Sum();
        // Starting vocabulary: likelier the commoner the word, but not a clean
        // cut-off, and deliberately on a gentler slope than the model's prior.
        var knows = new HashSet<string>(vocabulary.Where((w, i) => i < Structural
            || random.NextDouble() < 1 / (1 + Math.Exp(-StartingSlope * Math.Log((double)KnownAtStart / (i + 1))))), StringComparer.Ordinal);
        var knownAtStart = new HashSet<string>(knows, StringComparer.Ordinal);
        long sequence = 0;
        int probes = 0, passed = 0, dayReached = -1;
        // How far the trust put on each probe is from the reader's real chance
        // of looking up an unknown word in that sentence.
        double trustError = 0;
        double worstDaily = 1;
        var start = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        string Pick()
        {
            double x = random.NextDouble() * total;
            for (int i = 0; i < weight.Length; i++) { x -= weight[i]; if (x <= 0) return vocabulary[i]; }
            return vocabulary[^1];
        }
        void Emit(LearningEvent e) => model.Apply(e with { Device = "simulated", Sequence = ++sequence });
        void SeeMeaning(string w, double chance) { if (random.NextDouble() < chance) knows.Add(w); }

        var lastMet = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int day = 0; day < Days; day++)
        {
            // Words learnt here and not met for a while can slip away again.
            foreach (var w in knows.Where(w => !knownAtStart.Contains(w)).ToArray())
                if (day - lastMet.GetValueOrDefault(w, day) > 3 && random.NextDouble() < Forgetting) knows.Remove(w);
            for (int s = 0; s < SentencesPerDay; s++)
            {
                var at = start.AddDays(day).AddMinutes(s * 3);
                var sentence = Enumerable.Range(0, 10).Select(_ => Pick()).Distinct().ToArray();
                foreach (var w in sentence) lastMet[w] = day;
                var unknown = sentence.Where(w => !knows.Contains(w)).ToArray();
                double difficulty = (double)unknown.Length / sentence.Length;
                bool givesUp = reader == Reader.GivesUpOnHardSentences && difficulty > 0.4;
                // Now and then any reader reads with the pointer parked.
                bool parked = !givesUp && random.NextDouble() < ParkedShare;
                double lookup = parked ? 0 : reader switch { Reader.Careful => 0.85, Reader.Lazy => 0.25, _ => givesUp ? 0 : 0.85 };

                var help = sentence.ToDictionary(w => w, w => model.Help(w, at), StringComparer.Ordinal);
                var hovered = new List<string>();
                foreach (var w in sentence)
                    if (!knows.Contains(w) && random.NextDouble() < lookup) hovered.Add(w);

                // The bridged line opens with the first hover: English words in
                // it may teach a little, and one probe candidate stays Danish.
                string? probe = null;
                bool explore = false;
                if (hovered.Count > 0)
                {
                    if (model.ChooseProbe(sentence.Where(w => w != hovered[0]).ToArray(), at, random) is { } chosen) (probe, explore) = chosen;
                    foreach (var w in sentence) if (help[w] == WordHelp.English && !hovered.Contains(w)) SeeMeaning(w, 0.05);
                }
                foreach (var w in hovered)
                {
                    Emit(new LearningEvent { At = at, Kind = LearningEventKind.Hover, Word = w });
                    SeeMeaning(w, Learning);
                }

                int expectedUnknown = sentence.Count(w => help[w] != WordHelp.Danish);
                var features = parked
                    ? new SentenceFeatures { DwellSeconds = 4 + random.NextDouble() * 4, WordCount = sentence.Length, ExpectedUnknown = expectedUnknown, MeanSpeed = 0.02 }
                    : givesUp
                    ? new SentenceFeatures { DwellSeconds = 0.6 + random.NextDouble(), WordCount = sentence.Length, ExpectedUnknown = expectedUnknown, ForwardShare = 0.1 + random.NextDouble() * 0.2, ExitSpeed = 30 + random.NextDouble() * 20, MeanSpeed = 20 }
                    : new SentenceFeatures { DwellSeconds = (reader == Reader.Lazy ? 2 : 5) + random.NextDouble() * 3, WordCount = sentence.Length, ExpectedUnknown = expectedUnknown, HoveredWords = hovered.Count, ForwardShare = 0.8 + random.NextDouble() * 0.15, ExitSpeed = 2 + random.NextDouble() * 3, MeanSpeed = 2 };
                var skipped = sentence.Where(w => !hovered.Contains(w)).ToArray();

                if (probe is not null && model.ProbeWorthy(features))
                {
                    probes++;
                    double probeTrust = model.Trust(features);
                    trustError += (probeTrust - lookup) * (probeTrust - lookup);
                    bool ok = !hovered.Contains(probe);
                    if (ok) passed++;
                    Emit(new LearningEvent { At = at.AddSeconds(features.DwellSeconds), Kind = LearningEventKind.ProbeOutcome, Word = probe, Success = ok, Features = features, Explore = explore ? true : null });
                }
                Emit(new LearningEvent { At = at.AddSeconds(features.DwellSeconds + 0.1), Kind = LearningEventKind.SentenceSession, Features = features, Skipped = skipped });
            }

            var evening = start.AddDays(day).AddHours(12);
            var (danishToday, precisionToday) = Danish(model, structural, knows, evening);
            if (danishToday >= 20 && dayReached < 0) dayReached = day;
            if (danishToday >= 10) worstDaily = Math.Min(worstDaily, precisionToday);
            string? trace = Environment.GetEnvironmentVariable("SIM_TRACE");
            if (trace == $"{reader}:{seed}" || trace == $"{reader}:bad" && danishToday >= 10 && precisionToday < 0.85)
            {
                var wrong = model.Words.Where(p => !structural.Contains(p.Key) && p.Value.Help(evening) == WordHelp.Danish && !knows.Contains(p.Key)).Select(p => $"{p.Key}(hl {p.Value.HalfLifeDays:F1}, ev {p.Value.ProbeEvidence:F2})");
                Console.WriteLine($"  seed {seed} day {day}: danish {danishToday} precision {precisionToday:P0} ability {model.Ability:F2} wrong: {string.Join(" ", wrong)}");
            }
        }

        var end = start.AddDays(Days - 1).AddHours(12);
        var (danish, precision) = Danish(model, structural, knows, end);
        var b = model.Behaviour;
        return new Result(
            danish, precision, knows.Count(w => !structural.Contains(w)), dayReached, worstDaily,
            probes, passed, b.Examples,
            b.Predict(b.Features(new SentenceFeatures { DwellSeconds = 6, WordCount = 10, ExpectedUnknown = 3, HoveredWords = 2, ForwardShare = 0.9, ExitSpeed = 3, MeanSpeed = 2 })),
            b.Predict(b.Features(new SentenceFeatures { DwellSeconds = 3, WordCount = 10, ExpectedUnknown = 4, HoveredWords = 0, ForwardShare = 0.9, ExitSpeed = 3, MeanSpeed = 2 })),
            b.Predict(b.Features(new SentenceFeatures { DwellSeconds = 1, WordCount = 10, ExpectedUnknown = 6, HoveredWords = 0, ForwardShare = 0.2, ExitSpeed = 40, MeanSpeed = 20 })), b.Examples == 0 ? 0 : (double)b.ExamplesLookedUp / b.Examples,
            model.Tally.DanishPrecision ?? -1, probes == 0 ? 0 : Math.Sqrt(trustError / probes));
    }

    private static (int Count, double Precision) Danish(LearnerModel model, HashSet<string> structural, HashSet<string> knows, DateTimeOffset at)
    {
        var danish = model.Words.Where(p => !structural.Contains(p.Key) && p.Value.Help(at) == WordHelp.Danish).Select(p => p.Key).ToArray();
        return (danish.Length, danish.Length == 0 ? 1 : (double)danish.Count(knows.Contains) / danish.Length);
    }
}
