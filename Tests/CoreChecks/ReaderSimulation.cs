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
    private const int KnownAtStart = 40;
    /// Daily chance that a word learnt during the month, and not met for more
    /// than three days, is forgotten.
    private const double Forgetting = 0.05;

    internal static int Run()
    {
        Console.WriteLine("reader                   danish  precision  worst  learned  day>=20  probes  passed  examples  trust(engaged/lazy/gaveup) relookup");
        foreach (var reader in Enum.GetValues<Reader>())
        {
            var results = Enumerable.Range(0, int.TryParse(Environment.GetEnvironmentVariable("SIM_SEEDS"), out int n) ? n : 5).Select(seed => Simulate(reader, seed: 7 + seed)).ToArray();
            foreach (var r in results)
                Console.WriteLine($"{reader,-24} {r.Danish,6} {r.Precision,10:P0} {r.WorstDailyPrecision,6:P0} {r.Learned,8} {Day(r.DayReached20),8} {r.Probes,7} {r.Passed,7} {r.Examples,9}  {r.EngagedReliability:F2}/{r.LazyReliability:F2}/{r.GaveUpReliability:F2} {r.LookupRate:F2}");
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
        double EngagedReliability, double LazyReliability, double GaveUpReliability, double LookupRate);

    internal static Result Simulate(Reader reader, int seed)
    {
        var random = new Random(seed);
        // Zipf-like vocabulary: frequent words recur, rare ones seldom do.
        string[] vocabulary = Enumerable.Range(0, 600).Select(i => "w" + i).ToArray();
        var structural = new HashSet<string>(vocabulary.Take(Structural), StringComparer.Ordinal);
        var model = new LearnerModel(structural.Contains);
        double[] weight = vocabulary.Select((_, i) => 1.0 / (i + 1)).ToArray();
        double total = weight.Sum();
        var knows = new HashSet<string>(vocabulary.Take(KnownAtStart), StringComparer.Ordinal);
        long sequence = 0;
        int probes = 0, passed = 0, dayReached = -1;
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
            foreach (var w in knows.Where(w => Array.IndexOf(vocabulary, w) >= KnownAtStart).ToArray())
                if (day - lastMet.GetValueOrDefault(w, day) > 3 && random.NextDouble() < Forgetting) knows.Remove(w);
            for (int s = 0; s < SentencesPerDay; s++)
            {
                var at = start.AddDays(day).AddMinutes(s * 3);
                var sentence = Enumerable.Range(0, 10).Select(_ => Pick()).Distinct().ToArray();
                foreach (var w in sentence) lastMet[w] = day;
                var unknown = sentence.Where(w => !knows.Contains(w)).ToArray();
                double difficulty = (double)unknown.Length / sentence.Length;
                bool givesUp = reader == Reader.GivesUpOnHardSentences && difficulty > 0.4;
                double lookup = reader switch { Reader.Careful => 0.85, Reader.Lazy => 0.25, _ => givesUp ? 0 : 0.85 };

                var help = sentence.ToDictionary(w => w, w => model.Help(w, at), StringComparer.Ordinal);
                var hovered = new List<string>();
                foreach (var w in sentence)
                    if (!knows.Contains(w) && random.NextDouble() < lookup) hovered.Add(w);

                // The bridged line opens with the first hover: English words in
                // it may teach a little, and one probe candidate stays Danish.
                string? probe = null;
                if (hovered.Count > 0)
                {
                    probe = sentence.FirstOrDefault(w => help[w] == WordHelp.Probe && w != hovered[0]);
                    foreach (var w in sentence) if (help[w] == WordHelp.English && !hovered.Contains(w)) SeeMeaning(w, 0.05);
                }
                foreach (var w in hovered)
                {
                    Emit(new LearningEvent { At = at, Kind = LearningEventKind.Hover, Word = w });
                    SeeMeaning(w, 0.2);
                }

                int expectedUnknown = sentence.Count(w => help[w] != WordHelp.Danish);
                var features = givesUp
                    ? new SentenceFeatures { DwellSeconds = 0.6 + random.NextDouble(), WordCount = sentence.Length, ExpectedUnknown = expectedUnknown, ForwardShare = 0.1 + random.NextDouble() * 0.2, ExitSpeed = 30 + random.NextDouble() * 20, MeanSpeed = 20 }
                    : new SentenceFeatures { DwellSeconds = (reader == Reader.Lazy ? 2 : 5) + random.NextDouble() * 3, WordCount = sentence.Length, ExpectedUnknown = expectedUnknown, HoveredWords = hovered.Count, ForwardShare = 0.8 + random.NextDouble() * 0.15, ExitSpeed = 2 + random.NextDouble() * 3, MeanSpeed = 2 };
                var skipped = sentence.Where(w => !hovered.Contains(w)).ToArray();

                if (probe is not null && model.ProbeWorthy(features))
                {
                    probes++;
                    bool ok = !hovered.Contains(probe);
                    if (ok) passed++;
                    Emit(new LearningEvent { At = at.AddSeconds(features.DwellSeconds), Kind = LearningEventKind.ProbeOutcome, Word = probe, Success = ok, Features = features });
                }
                Emit(new LearningEvent { At = at.AddSeconds(features.DwellSeconds + 0.1), Kind = LearningEventKind.SentenceSession, Features = features, Skipped = skipped });
            }

            var evening = start.AddDays(day).AddHours(12);
            var (danishToday, precisionToday) = Danish(model, structural, knows, evening);
            if (danishToday >= 20 && dayReached < 0) dayReached = day;
            if (danishToday >= 10) worstDaily = Math.Min(worstDaily, precisionToday);
            if (Environment.GetEnvironmentVariable("SIM_TRACE") == $"{reader}:{seed}") Console.WriteLine($"  day {day}: danish {danishToday} precision {precisionToday:P0} trust {model.Behaviour.Predict(model.Behaviour.Features(new SentenceFeatures { DwellSeconds = 3, WordCount = 10, ExpectedUnknown = 4, ForwardShare = 0.9, ExitSpeed = 3 })):F2}");
        }

        var end = start.AddDays(Days - 1).AddHours(12);
        var (danish, precision) = Danish(model, structural, knows, end);
        var b = model.Behaviour;
        return new Result(
            danish, precision, knows.Count(w => !structural.Contains(w)), dayReached, worstDaily,
            probes, passed, b.Examples,
            b.Predict(b.Features(new SentenceFeatures { DwellSeconds = 6, WordCount = 10, ExpectedUnknown = 3, HoveredWords = 2, ForwardShare = 0.9, ExitSpeed = 3, MeanSpeed = 2 })),
            b.Predict(b.Features(new SentenceFeatures { DwellSeconds = 3, WordCount = 10, ExpectedUnknown = 4, HoveredWords = 0, ForwardShare = 0.9, ExitSpeed = 3, MeanSpeed = 2 })),
            b.Predict(b.Features(new SentenceFeatures { DwellSeconds = 1, WordCount = 10, ExpectedUnknown = 6, HoveredWords = 0, ForwardShare = 0.2, ExitSpeed = 40, MeanSpeed = 20 })), b.Examples == 0 ? 0 : (double)b.ExamplesLookedUp / b.Examples);
    }

    private static (int Count, double Precision) Danish(LearnerModel model, HashSet<string> structural, HashSet<string> knows, DateTimeOffset at)
    {
        var danish = model.Words.Where(p => !structural.Contains(p.Key) && p.Value.Help(at) == WordHelp.Danish).Select(p => p.Key).ToArray();
        return (danish.Length, danish.Length == 0 ? 1 : (double)danish.Count(knows.Contains) / danish.Length);
    }
}
