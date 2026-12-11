using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.Collections.Generic;
using System.Linq;

/// Replays a month of reading by three synthetic readers and reports how the
/// learner model treats each. This is for tuning, not proof: real pointer
/// habits come from the recording mode, and these readers are deliberately
/// simple caricatures.
internal static class ReaderSimulation
{
    private enum Reader { Careful, Lazy, GivesUpOnHardSentences }

    internal static int Run()
    {
        Console.WriteLine("reader                    danish  precision  probes  passed  examples");
        foreach (var reader in Enum.GetValues<Reader>())
        {
            var r = Simulate(reader, seed: 7);
            Console.WriteLine($"{reader,-24} {r.Danish,7} {r.Precision,10:P0} {r.Probes,7} {r.Passed,7} {r.Examples,9}");
        }
        return 0;
    }

    internal readonly record struct Result(int Danish, double Precision, int Probes, int Passed, int Examples);

    internal static Result Simulate(int readerIndex, int seed) => Simulate((Reader)readerIndex, seed);

    private static Result Simulate(Reader reader, int seed)
    {
        var random = new Random(seed);
        var model = new LearnerModel();
        // Zipf-like vocabulary: frequent words recur, rare ones seldom do.
        string[] vocabulary = Enumerable.Range(0, 600).Select(i => "w" + i).ToArray();
        double[] weight = vocabulary.Select((_, i) => 1.0 / (i + 1)).ToArray();
        double total = weight.Sum();
        var knows = new HashSet<string>(vocabulary.Take(40)); // starts knowing a few common words
        long sequence = 0;
        int probes = 0, passed = 0;
        var start = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        string Pick()
        {
            double x = random.NextDouble() * total;
            for (int i = 0; i < weight.Length; i++) { x -= weight[i]; if (x <= 0) return vocabulary[i]; }
            return vocabulary[^1];
        }
        void Emit(LearningEvent e) => model.Apply(e with { Device = "simulated", Sequence = ++sequence });
        void SeeMeaning(string w) { if (random.NextDouble() < 0.2) knows.Add(w); }

        for (int day = 0; day < 30; day++)
        for (int s = 0; s < 40; s++)
        {
            var at = start.AddDays(day).AddMinutes(s * 3);
            var sentence = Enumerable.Range(0, 10).Select(_ => Pick()).Distinct().ToArray();
            var unknown = sentence.Where(w => !knows.Contains(w)).ToArray();
            double difficulty = (double)unknown.Length / sentence.Length;
            bool givesUp = reader == Reader.GivesUpOnHardSentences && difficulty > 0.4;
            double lookup = reader switch { Reader.Careful => 0.85, Reader.Lazy => 0.25, _ => givesUp ? 0 : 0.85 };

            // Probe: one word the model would like to test, left in Danish.
            string? probe = sentence.FirstOrDefault(w => model.Help(w, at) == WordHelp.Probe);
            var hovered = new List<string>();
            foreach (var w in sentence)
            {
                var help = model.Help(w, at);
                bool shownEnglish = help == WordHelp.English || (help == WordHelp.Probe && w != probe);
                if (shownEnglish) { SeeMeaning(w); continue; } // English in the line: nothing to look up
                if (!knows.Contains(w) && random.NextDouble() < lookup) { hovered.Add(w); SeeMeaning(w); }
            }
            foreach (var w in hovered) Emit(new LearningEvent { At = at, Kind = LearningEventKind.Hover, Word = w });

            var features = givesUp
                ? new SentenceFeatures { DwellSeconds = 0.6 + random.NextDouble(), WordCount = sentence.Length, ExpectedUnknown = sentence.Count(w => model.Help(w, at) != WordHelp.Danish), ForwardShare = 0.1, ExitSpeed = 30 + random.NextDouble() * 20 }
                : new SentenceFeatures { DwellSeconds = (reader == Reader.Lazy ? 2 : 5) + random.NextDouble() * 3, WordCount = sentence.Length, ExpectedUnknown = sentence.Count(w => model.Help(w, at) != WordHelp.Danish), HoveredWords = hovered.Count, ForwardShare = 0.8 + random.NextDouble() * 0.15, ExitSpeed = 2 + random.NextDouble() * 3 };
            var skipped = sentence.Where(w => model.Help(w, at) != WordHelp.English && !hovered.Contains(w)).ToArray();
            Emit(new LearningEvent { At = at.AddSeconds(features.DwellSeconds), Kind = LearningEventKind.SentenceSession, Features = features, Skipped = skipped });

            // An outcome counts only where the behaviour layer trusts the session.
            if (probe is not null && model.ProbeWorthy(features))
            {
                probes++;
                bool ok = !hovered.Contains(probe);
                if (ok) passed++;
                Emit(new LearningEvent { At = at.AddSeconds(features.DwellSeconds + 0.1), Kind = LearningEventKind.ProbeOutcome, Word = probe, Success = ok });
            }
        }

        var end = start.AddDays(30);
        var danish = model.Words.Where(p => p.Value.Help(end) == WordHelp.Danish).Select(p => p.Key).ToArray();
        double precision = danish.Length == 0 ? 1 : (double)danish.Count(knows.Contains) / danish.Length;
        return new Result(danish.Length, precision, probes, passed, model.Behaviour.Examples);
    }
}
