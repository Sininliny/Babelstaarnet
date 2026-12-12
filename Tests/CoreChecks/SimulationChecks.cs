using System;

/// The tuning targets for the learner model, checked against the synthetic
/// readers in <see cref="ReaderSimulation"/> over several random seeds.
/// These guard the constants in WordMemory and SkipReliabilityModel from
/// drifting; they are not evidence about real readers.
internal static class SimulationChecks
{
    private const int Seeds = 5;

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }

        foreach (var reader in Enum.GetValues<ReaderSimulation.Reader>())
        for (int seed = 7; seed < 7 + Seeds; seed++)
        {
            var r = ReaderSimulation.Simulate(reader, seed);
            string who = $"{reader} (seed {seed})";
            Check(r.Precision >= 0.9, $"{who}: at least 90% of the words left in Danish are known, got {r.Precision:P0}.");
            Check(r.WorstDailyPrecision >= 0.9, $"{who}: no day ends below 90% precision, got {r.WorstDailyPrecision:P0}.");
            Check(r.Danish >= 10, $"{who}: the reader gets some Danish back within a month, got {r.Danish} words.");
            switch (reader)
            {
                case ReaderSimulation.Reader.Careful:
                    Check(r.DayReached20 is >= 0 and <= 6, $"{who}: 20 words are back in Danish within a week, got day {r.DayReached20}.");
                    Check(r.Danish >= 80, $"{who}: a careful reader gets most familiar words back in Danish, got {r.Danish}.");
                    break;
                case ReaderSimulation.Reader.GivesUpOnHardSentences:
                    Check(r.GaveUpReliability < 0.15, $"{who}: giving up earns skips no trust, got {r.GaveUpReliability:F2}.");
                    Check(r.EngagedReliability > 0.4, $"{who}: the same reader's engaged skips still count, got {r.EngagedReliability:F2}.");
                    Check(r.DayReached20 is >= 0 and <= 10, $"{who}: 20 words are back in Danish within ten days, got day {r.DayReached20}.");
                    break;
                case ReaderSimulation.Reader.Lazy:
                    Check(r.LazyReliability < 0.35, $"{who}: a reader who lets needed words go by earns skips little trust, got {r.LazyReliability:F2}.");
                    break;
            }
        }
        return checks;
    }
}
