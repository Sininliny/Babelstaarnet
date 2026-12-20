using Babelstaarnet.Core;
using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.Collections.Generic;
using System.Linq;

/// The invariants of the learning loop (docs/PROFILE_SYNC.md, "Learning
/// loop"): one model decides everything, lookups never count as progress,
/// every Danish word is a test, a plan only ever adds help.
internal static class LearningLoopChecks
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static long sequence;

    private static LearningEvent E(DateTimeOffset at, LearningEventKind kind, string? word = null, bool? ok = null, SentenceFeatures? f = null, string[]? skipped = null) =>
        new() { Device = "device-loop1", Sequence = ++sequence, At = at, Kind = kind, Word = word, Success = ok, Features = f, Skipped = skipped };

    private static SentenceFeatures Engaged() => LearnerModelChecks.Engaged();

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }

        // I2: looking a word up is never progress, however often and however
        // spread out (the old Level system made such a word Danish after 7 days).
        var model = new LearnerModel();
        for (int day = 0; day < 30; day++)
        {
            model.Apply(E(T0.AddDays(day), LearningEventKind.Hover, "kat"));
            model.Apply(E(T0.AddDays(day).AddSeconds(5), LearningEventKind.SentenceSession, f: Engaged()));
        }
        Check(model.Help("kat", T0.AddDays(30)) == WordHelp.English && model.Level("kat", T0.AddDays(30)) <= 2, "A word looked up every day for a month is still helped.");

        // Asking for the whole sentence is recorded, and changes no word.
        var before = model.Words["kat"].HalfLifeDays;
        model.Apply(E(T0.AddDays(30), LearningEventKind.SentenceHelp));
        Check(model.Words["kat"].HalfLifeDays == before, "Sentence help changes no word.");

        // The plan: focus always answered, Danish only for confirmed words,
        // one probe at most, none in supported mode or after two helps.
        var plan = new LearnerModel(w => w == "og");
        plan.Apply(E(T0.AddDays(7.8), LearningEventKind.Known, "hus"));
        for (int half = 0; half < 16; half++) plan.Apply(E(T0.AddHours(half * 12 + 6), LearningEventKind.SentenceSession, f: Engaged(), skipped: ["sol", "bil", "hus"]));
        var at = T0.AddDays(8);
        string[] line = ["og", "hus", "sol", "bil", "ny"];
        var natural = ReadingPlan.Create(plan, line, "ny", at, supported: false, new NoExploration());
        Check(natural.For("ny") == PlannedHelp.English, "The focus word always gets its meaning.");
        Check(natural.For("og") == PlannedHelp.Danish && natural.For("hus") == PlannedHelp.Danish, $"Structural and confirmed words stay Danish ({natural.For("og")}, {natural.For("hus")}, trust {plan.Trust(Engaged()):F2}, hl {plan.Words["hus"].HalfLifeDays:F1}).");
        Check(natural.Probe is "sol" or "bil" && line.Count(w => natural.For(w) == PlannedHelp.Probe) == 1, $"One probe candidate is left in Danish, got {natural.Probe}.");
        Check(ReadingPlan.Create(plan, line, "ny", at, supported: true, new NoExploration()).Probe is null, "Full support leaves no probe.");
        var tired = ReadingPlan.Create(plan, line, "ny", at, supported: false, new NoExploration(), w => w == "hus" || w == "sol" ? 2 : 0);
        Check(tired.For("hus") == PlannedHelp.English && tired.Probe != "sol", "A word asked about twice this session gets its meaning and is not probed.");
        Check(ReadingPlan.Create(plan, line, "hus", at, supported: false, new NoExploration()).For("hus") == PlannedHelp.English, "Even a confirmed word gets its meaning when it is the focus.");

        // I5: help only grows; asking about the probe fails it.
        string probe = natural.Probe!;
        Check(natural.Asked(probe) && natural.For(probe) == PlannedHelp.English, "Asking about the probe shows its meaning and counts as the probe failing.");
        var outcome = natural.Outcome(new HashSet<string> { probe }, at.AddSeconds(8), Engaged());
        Check(outcome is { Kind: LearningEventKind.ProbeOutcome, Success: false } && outcome.Word == probe, "The outcome event records the failed probe.");
        Check(!natural.Asked("hus") && natural.For("hus") == PlannedHelp.English, "Asking about a Danish word shows its meaning.");

        // I4: a word looked up today is never the probe, even when it is the
        // best candidate, because its meaning was just on screen.
        plan.Apply(E(at.AddMinutes(1), LearningEventKind.Hover, "sol"));
        plan.Apply(E(at.AddMinutes(1).AddSeconds(5), LearningEventKind.SentenceSession, f: Engaged()));
        for (int i = 0; i < 400; i++)
        {
            var again = ReadingPlan.Create(plan, ["sol"], null, at.AddHours(2), supported: false, new Random(i));
            Check(again.Probe is null, "A word looked up two hours ago is never probed.");
            checks--;
        }
        checks++;

        // The Level view and the review schedule come from the model.
        var view = new LearnerModel(w => w == "og");
        Check(view.Level("og", T0) == 4 && view.Level("ukendt", T0) == 0, "Structural words show as known, unseen words as new.");
        view.Apply(E(T0, LearningEventKind.Known, "hus"));
        Check(view.Level("hus", T0.AddHours(1)) == 4, "Knew shows as known.");
        view.Apply(E(T0.AddDays(10), LearningEventKind.Known, "hus"));
        view.Apply(E(T0.AddDays(40), LearningEventKind.Review, "hus", ok: true));
        Check(view.Level("hus", T0.AddDays(40).AddHours(1)) == 5, "A word confirmed again and again shows as mastered.");
        view.Apply(E(T0, LearningEventKind.Hover, "kat"));
        var due = view.ReviewDue("kat", T0);
        Check(due > T0 && due < T0.AddHours(2), $"A word just looked up is due for review within the hour or so, got {(due - T0).TotalMinutes:F0} minutes.");
        Check(view.ReviewDue("hus", T0.AddDays(40)) > T0.AddDays(45), "A well-known word is due much later.");
        Check(view.ReviewDue("ny", T0) == T0, "A word with no evidence is due now.");

        // I8: an old Level profile keeps its confirmed and saved words, and
        // nothing else: Levels reached by meeting words carry no evidence.
        var legacy = new List<VocabularyEntry>
        {
            new() { Key = "hus", Word = "hus", Level = 5, Tracked = true, KnownConfirmationCount = 2, ReviewedAt = T0 },
            new() { Key = "bil", Word = "bil", Level = 4, Tracked = true, KnownConfirmationCount = 1, ReviewedAt = T0 },
            new() { Key = "sol", Word = "sol", Level = 3, Tracked = true, SpacedEncounters = 9, LastSeen = T0 },
            new() { Key = "kat", Word = "kat", Level = 0, Tracked = true, MoreEnglishCount = 1, ReviewedAt = T0, Saved = true, SavedAt = T0 },
        };
        var seeds = LegacyImport.Events(legacy, T0);
        var imported = new LearnerModel();
        long n = 0;
        foreach (var s in seeds) imported.Apply(s with { Device = "device-loop1", Sequence = ++n });
        Check(imported.Help("hus", T0.AddDays(1)) == WordHelp.Danish && imported.Help("bil", T0.AddDays(1)) == WordHelp.Danish, "Confirmed words stay Danish after the move.");
        Check(imported.Help("sol", T0.AddDays(1)) == WordHelp.English, "A Level reached only by meeting the word carries no evidence.");
        Check(seeds.Any(e => e.Kind == LearningEventKind.Saved && e.Word == "kat") && imported.Help("kat", T0.AddDays(1)) == WordHelp.English, "Saved words stay in the Word Book, unknown ones stay helped.");
        Check(LegacyImport.Events(legacy, T0).Select(e => e.Word + e.Kind + e.At).SequenceEqual(seeds.Select(e => e.Word + e.Kind + e.At)), "The import is deterministic.");

        // Calibration: Danish words looked up too often raise the evidence a
        // confirmation needs; a clean record leaves it alone.
        var strict = new PrecisionCalibration();
        for (int i = 0; i < 200; i++) { strict.Add(lookedUp: i % 4 == 0, trust: 0.7); strict.Update(); }
        Check(strict.Margin > 1.5, $"A quarter of Danish words looked up raises the margin, got {strict.Margin:F2}.");
        var calm = new PrecisionCalibration();
        for (int i = 0; i < 400; i++) { calm.Add(lookedUp: i % 100 == 0, trust: 0.7); calm.Update(); }
        Check(calm.Margin == 1, $"A clean record leaves the margin at 1, got {calm.Margin:F2}.");
        var recovering = new PrecisionCalibration();
        for (int i = 0; i < 200; i++) { recovering.Add(lookedUp: i % 4 == 0, trust: 0.7); recovering.Update(); }
        double high = recovering.Margin;
        for (int i = 0; i < 3000; i++) { recovering.Add(lookedUp: false, trust: 0.7); recovering.Update(); }
        Check(recovering.Margin < high && recovering.Margin >= 1, "The margin comes back down once the record is clean again.");

        var raised = new LearnerModel();
        string[] danish = ["d0", "d1", "d2", "d3"];
        for (int i = 0; i < 300; i++)
        {
            var t = T0.AddMinutes(i * 3);
            foreach (var d in danish) raised.Apply(E(t, LearningEventKind.Known, d));
            string asked = i % 2 == 0 ? danish[i / 2 % 4] : "x" + i;
            raised.Apply(E(t.AddSeconds(1), LearningEventKind.Hover, asked));
            raised.Apply(E(t.AddSeconds(5), LearningEventKind.SentenceSession, f: Engaged(), skipped: [.. danish.Where(d => d != asked)]));
        }
        Check(raised.Calibration.Margin > 1 && raised.RequiredEvidence("ny") > WordMemory.ConfirmEvidence,
            $"The model raises its own bar when its Danish words keep being looked up (margin {raised.Calibration.Margin:F2}).");
        return checks;
    }
}
