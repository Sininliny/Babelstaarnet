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

        foreach (bool withRanks in new[] { true, false })
        foreach (var reader in Enum.GetValues<ReaderSimulation.Reader>())
        for (int seed = 7; seed < 7 + Seeds; seed++)
        {
            var r = ReaderSimulation.Simulate(reader, seed, withRanks);
            string who = $"{reader} (seed {seed}, {(withRanks ? "with" : "without")} frequency ranks)";
            Check(r.Precision >= 0.9, $"{who}: at least 90% of the words left in Danish are known, got {r.Precision:P0}.");
            Check(r.WorstDailyPrecision >= 0.9, $"{who}: no day ends below 90% precision, got {r.WorstDailyPrecision:P0}.");
            Check(r.Danish >= 3, $"{who}: the reader gets some Danish back within a month, got {r.Danish} words.");
            switch (reader)
            {
                case ReaderSimulation.Reader.Careful:
                    Check(r.DayReached20 is >= 0 and <= 8, $"{who}: 20 words are back in Danish within about a week, got day {r.DayReached20}.");
                    Check(r.Danish >= 80, $"{who}: a careful reader gets most familiar words back in Danish, got {r.Danish}.");
                    break;
                case ReaderSimulation.Reader.GivesUpOnHardSentences:
                    Check(r.GaveUpReliability < 0.15, $"{who}: giving up earns skips no trust, got {r.GaveUpReliability:F2}.");
                    Check(r.EngagedReliability > 0.4, $"{who}: the same reader's engaged skips still count, got {r.EngagedReliability:F2}.");
                    Check(r.DayReached20 is >= 0 and <= 12, $"{who}: 20 words are back in Danish within twelve days, got day {r.DayReached20}.");
                    Check(r.Danish >= 50, $"{who}: giving up on hard sentences does not stop the easy ones from counting, got {r.Danish}.");
                    break;
                case ReaderSimulation.Reader.Lazy:
                    Check(r.LookupRate < 0.35, $"{who}: the reader is seen to let needed words go by, relookup rate {r.LookupRate:F2}.");
                    Check(r.Danish >= 10, $"{who}: a reader who seldom looks words up still gets common words back, got {r.Danish}.");
                    Check(r.LazyReliability < 0.45, $"{who}: such a reader's skips earn little trust, got {r.LazyReliability:F2}.");
                    break;
            }
        }
        return checks;
    }
}
