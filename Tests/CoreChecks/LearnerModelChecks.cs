using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;

internal static class LearnerModelChecks
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    internal static SentenceFeatures Engaged(int unknown = 1) => new()
    { DwellSeconds = 8, WordCount = 12, ExpectedUnknown = unknown, HoveredWords = 1, ForwardShare = 0.9, MeanSpeed = 2, ExitSpeed = 3 };

    internal static SentenceFeatures GaveUp() => new()
    { DwellSeconds = 0.8, WordCount = 12, ExpectedUnknown = 8, HoveredWords = 0, ForwardShare = 0.1, MeanSpeed = 20, ExitSpeed = 40 };

    private static LearningEvent Session(DateTimeOffset at, SentenceFeatures f, params string[] skipped) =>
        new() { Device = "device-a1", Sequence = at.Ticks, At = at, Kind = LearningEventKind.SentenceSession, Features = f, Skipped = skipped };

    private static LearningEvent Word(DateTimeOffset at, LearningEventKind kind, string word, bool? ok = null) =>
        new() { Device = "device-a1", Sequence = at.Ticks, At = at, Kind = kind, Word = word, Success = ok };

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }

        var model = new LearnerModel(w => w == "og");
        Check(model.Help("og", T0) == WordHelp.Danish, "Structural words start in Danish.");
        Check(model.Help("hus", T0) == WordHelp.English, "An unseen word gets English.");

        var behaviour = model.Behaviour;
        Check(behaviour.Predict(behaviour.Features(Engaged())) > 0.6, "An engaged, easy sentence makes a skip trustworthy.");
        Check(behaviour.Predict(behaviour.Features(GaveUp())) < 0.3, "A hard sentence left in a flick is not.");

        // Skips alone never make a word Danish, however many there are.
        for (int day = 0; day < 30; day++) model.Apply(Session(T0.AddDays(day), Engaged(), "hus"));
        Check(model.Words["hus"].HalfLifeDays <= WordMemory.PassiveCapDays, "Skips are capped below known.");
        Check(model.Help("hus", T0.AddDays(29.2)) == WordHelp.Probe, "A word skipped while engaged becomes a probe candidate.");

        // Giving up teaches the word layer nothing.
        model.Apply(Session(T0, GaveUp(), "bil"));
        Check(model.Help("bil", T0.AddMinutes(1)) == WordHelp.English, "A skip while giving up earns no credit.");

        // A passed probe confirms; a failed one sends the word back.
        model.Apply(Word(T0.AddDays(30), LearningEventKind.ProbeOutcome, "hus", true));
        Check(model.Help("hus", T0.AddDays(30.1)) == WordHelp.Danish, "A passed probe returns the word to Danish.");
        model.Apply(Word(T0.AddDays(31), LearningEventKind.ProbeOutcome, "hus", false));
        Check(model.Help("hus", T0.AddDays(31.5)) == WordHelp.English, "A failed probe restores English and is not probed again at once.");

        // Repeated rereading of the same page earns at most one credit per 12 h.
        var memory = new WordMemory();
        Check(memory.Skipped(0.9, T0) && !memory.Skipped(0.9, T0.AddHours(1)), "Skips are spaced.");

        // Labels: lazy skips that later turn out unknown pull the behaviour
        // layer down for sentences like those.
        var lazy = new LearnerModel();
        var lazyFeatures = Engaged(unknown: 4) with { HoveredWords = 0, DwellSeconds = 3 };
        double before = lazy.Behaviour.Predict(lazy.Behaviour.Features(lazyFeatures));
        for (int i = 0; i < 200; i++)
        {
            var at = T0.AddHours(i * 13);
            string w = "ord" + i;
            lazy.Apply(Session(at, lazyFeatures, w));
            lazy.Apply(Word(at.AddHours(1), LearningEventKind.ProbeOutcome, w, false));
        }
        double after = lazy.Behaviour.Predict(lazy.Behaviour.Features(lazyFeatures));
        Check(after < before - 0.15 && lazy.Behaviour.Examples == 200, "The behaviour layer learns that this reader's skips were not understanding.");

        // Replays agree: the same events give the same model.
        var again = new LearnerModel();
        for (int i = 0; i < 200; i++)
        {
            var at = T0.AddHours(i * 13);
            string w = "ord" + i;
            again.Apply(Session(at, lazyFeatures, w));
            again.Apply(Word(at.AddHours(1), LearningEventKind.ProbeOutcome, w, false));
        }
        Check(again.Behaviour.Weights()["bias"] == lazy.Behaviour.Weights()["bias"], "Replaying the same events gives identical weights.");
        return checks;
    }
}
