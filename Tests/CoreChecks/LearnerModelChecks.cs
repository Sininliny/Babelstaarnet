using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;

internal static class LearnerModelChecks
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static long sequence;

    internal static SentenceFeatures Engaged(int unknown = 1) => new()
    { DwellSeconds = 8, WordCount = 12, ExpectedUnknown = unknown, HoveredWords = 1, ForwardShare = 0.9, MeanSpeed = 2, ExitSpeed = 3 };

    internal static SentenceFeatures GaveUp() => new()
    { DwellSeconds = 0.8, WordCount = 12, ExpectedUnknown = 8, HoveredWords = 0, ForwardShare = 0.1, MeanSpeed = 20, ExitSpeed = 40 };

    private static LearningEvent Session(DateTimeOffset at, SentenceFeatures f, params string[] skipped) => Session("device-a1", at, f, skipped);

    private static LearningEvent Session(string device, DateTimeOffset at, SentenceFeatures f, params string[] skipped) =>
        new() { Device = device, Sequence = ++sequence, At = at, Kind = LearningEventKind.SentenceSession, Features = f, Skipped = skipped };

    private static LearningEvent Word(DateTimeOffset at, LearningEventKind kind, string word, bool? ok = null, SentenceFeatures? f = null, string device = "device-a1") =>
        new() { Device = device, Sequence = ++sequence, At = at, Kind = kind, Word = word, Success = ok, Features = f };

    /// Teaches a model this reader's habits the way real reading does: a word
    /// is looked up, and two hours later it comes up again, once in an engaged
    /// sentence (looked up again when <paramref name="diligent"/>) and once in
    /// a sentence the reader flicks past (never looked up).
    private static void Habituate(LearnerModel model, int rounds, bool diligent)
    {
        for (int i = 0; i < rounds; i++)
        {
            var at = T0.AddDays(-60).AddHours(i * 5);
            string w = "habit" + i;
            model.Apply(Word(at, LearningEventKind.Hover, w));
            model.Apply(Session(at.AddSeconds(5), Engaged()));
            if (diligent)
            {
                model.Apply(Word(at.AddHours(2), LearningEventKind.Hover, w));
                model.Apply(Session(at.AddHours(2).AddSeconds(5), Engaged()));
            }
            else model.Apply(Session(at.AddHours(2), Engaged(), w));
            string v = "flick" + i;
            model.Apply(Word(at.AddHours(3), LearningEventKind.Hover, v));
            model.Apply(Session(at.AddHours(3).AddSeconds(5), Engaged()));
            model.Apply(Session(at.AddHours(5), GaveUp(), v));
        }
    }

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }

        var model = new LearnerModel(w => w == "og");
        Check(model.Help("og", T0) == WordHelp.Danish, "Structural words start in Danish.");
        Check(model.Help("hus", T0) == WordHelp.English, "An unseen word gets English.");

        var behaviour = model.Behaviour;
        Check(behaviour.Predict(behaviour.Features(Engaged())) > 0.6, "The prior expects an engaged reader to look up what they do not know.");
        Check(behaviour.Predict(behaviour.Features(GaveUp())) < 0.2, "The prior does not expect lookups in a hard sentence left in a flick.");
        Check(model.Trust(Engaged()) <= SkipReliabilityModel.CautiousTrust + 0.01, "Before it knows the reader, the model trusts skips only cautiously.");

        // Skips alone never make a word Danish, however many there are.
        for (int day = 0; day < 30; day++) model.Apply(Session(T0.AddDays(day), Engaged(), "hus"));
        Check(model.Words["hus"].HalfLifeDays <= WordMemory.PassiveCapDays, "Skips are capped below known.");
        Check(model.Help("hus", T0.AddDays(29.2)) == WordHelp.Probe, "A word skipped while engaged becomes a probe candidate.");

        // Once it knows a diligent reader, engaged skips are trusted and
        // flicks are not.
        var careful = new LearnerModel();
        Habituate(careful, 150, diligent: true);
        Check(careful.Trust(Engaged()) > 0.6, "A diligent reader's engaged skips are trusted.");
        Check(careful.Trust(GaveUp()) < 0.15, "The same reader's flicks past hard sentences are not.");
        careful.Apply(Session(T0, GaveUp(), "bil"));
        Check(careful.Help("bil", T0.AddMinutes(1)) == WordHelp.English, "A skip while giving up earns no credit.");

        // A reader who lets words they needed go by is trusted less, even when
        // the pointer looks engaged.
        var lazy = new LearnerModel();
        Habituate(lazy, 150, diligent: false);
        Check(lazy.Trust(Engaged()) < careful.Trust(Engaged()) - 0.3, "The behaviour layer learns this reader's skips do not mean understanding.");
        Check(lazy.Behaviour.Examples == 300 && careful.Behaviour.Examples == 300, "Each recently needed word met again is one example.");

        // A passed probe from a trusted session confirms; a failed one sends
        // the word back and is not probed again at once.
        careful.Apply(Session(T0.AddDays(1), Engaged(), "hus"));
        careful.Apply(Session(T0.AddDays(1.6), Engaged(), "hus"));
        careful.Apply(Word(T0.AddDays(2), LearningEventKind.ProbeOutcome, "hus", true, Engaged()));
        Check(careful.Help("hus", T0.AddDays(2.1)) == WordHelp.Danish, "A probe passed by a diligent, engaged reader returns the word to Danish.");
        careful.Apply(Word(T0.AddDays(3), LearningEventKind.ProbeOutcome, "hus", false, Engaged()));
        Check(careful.Help("hus", T0.AddDays(3.5)) == WordHelp.English, "A failed probe restores English and is not probed again at once.");

        // A pass from a reader who seldom looks words up is weak evidence: it
        // takes passes on several days, and passes close together count once.
        var weak = new WordMemory();
        weak.Probed(true, T0, trust: 0.2);
        weak.Probed(true, T0.AddHours(2), trust: 0.2);
        Check(!weak.Confirmed && weak.ProbeEvidence < 0.25, "Low-trust passes on one day count once and do not confirm.");
        for (int day = 1; day < 8; day++) weak.Probed(true, T0.AddDays(day), trust: 0.2);
        Check(weak.Confirmed, "Enough low-trust passes on separate days confirm the word.");
        weak.Hovered(T0.AddDays(9));
        weak.Hovered(T0.AddDays(9.5));
        Check(!weak.Confirmed && weak.ProbeEvidence == 0, $"Lookups soon after start the evidence again (confirmed {weak.Confirmed}, half-life {weak.HalfLifeDays:F2}, evidence {weak.ProbeEvidence:F2}).");

        // Repeated rereading of the same page earns at most one credit per 12 h.
        var memory = new WordMemory();
        Check(memory.Skipped(0.9, T0) && !memory.Skipped(0.9, T0.AddHours(1)), "Skips are spaced.");
        var confirmed = WordMemory.Known(T0);
        Check(!confirmed.Skipped(0.3, T0.AddDays(1)) && confirmed.Skipped(0.6, T0.AddDays(2)), "Only well-trusted skips keep a confirmed word fresh.");

        // Lookups belong to the sentence on the device where they happened.
        var twoDevices = new LearnerModel();
        twoDevices.Apply(Word(T0, LearningEventKind.Hover, "kat", device: "device-a1"));
        twoDevices.Apply(Session("device-a1", T0.AddSeconds(5), Engaged()));
        twoDevices.Apply(Word(T0.AddHours(2), LearningEventKind.Hover, "kat", device: "device-a1"));
        twoDevices.Apply(Session("device-b2", T0.AddHours(2).AddSeconds(1), Engaged()));
        Check(twoDevices.Behaviour.Examples == 0, "Another device's sentence does not claim this device's lookups.");
        twoDevices.Apply(Session("device-a1", T0.AddHours(2).AddSeconds(5), Engaged()));
        Check(twoDevices.Behaviour.Examples == 1 && twoDevices.Behaviour.ExamplesLookedUp == 1, "The lookup is counted with its own device's sentence.");

        // A parked pointer shows nothing either way.
        var parkedModel = new LearnerModel();
        Habituate(parkedModel, 100, diligent: true);
        var parked = new SentenceFeatures { DwellSeconds = 6, WordCount = 12, ExpectedUnknown = 4, MeanSpeed = 0.01 };
        int examplesBefore = parkedModel.Behaviour.Examples;
        parkedModel.Apply(Session(T0, parked, "sol"));
        Check(parkedModel.Trust(parked) == 0 && parkedModel.Help("sol", T0.AddMinutes(1)) == WordHelp.English
            && parkedModel.Behaviour.Examples == examplesBefore, "A sentence read with the pointer parked earns no credit and teaches no habit.");

        // The frequency prior: common words start as probe candidates, never
        // as Danish; rare ones need more evidence than common ones.
        var ranked = new LearnerModel(rank: w => w switch { "dag" => 3, "hus" => 30, "fjord" => 4000, _ => null });
        Check(ranked.Help("dag", T0) == WordHelp.Probe, "A very common word starts as a probe candidate.");
        Check(ranked.Help("fjord", T0) == WordHelp.English && ranked.Help("ukendt", T0) == WordHelp.English, "Rare and unranked words start in English.");
        double common = WordMemory.RequiredEvidence(ranked.Prior("dag")), rare = WordMemory.RequiredEvidence(ranked.Prior("fjord"));
        Check(common == WordMemory.MinimumConfirmEvidence && rare == WordMemory.MaximumConfirmEvidence && WordMemory.RequiredEvidence(null) == WordMemory.ConfirmEvidence,
            "Confirmation needs less evidence for likely words, more for unlikely ones, and the default when the rank is unknown.");
        ranked.Apply(Session(T0, Engaged(), "dag"));
        Check(ranked.Help("dag", T0.AddMinutes(1)) != WordHelp.Danish, "The prior alone never puts a word back in Danish.");

        // Ability follows first meetings: skipped common words raise it,
        // looked-up ones lower it.
        var skipper = new LearnerModel(rank: w => w.StartsWith("r", StringComparison.Ordinal) ? int.Parse(w[1..]) : null);
        var looker = new LearnerModel(rank: w => w.StartsWith("r", StringComparison.Ordinal) ? int.Parse(w[1..]) : null);
        Habituate(skipper, 60, diligent: true); Habituate(looker, 60, diligent: true);
        for (int i = 0; i < 100; i++)
        {
            var at = T0.AddMinutes(i * 10);
            string w = "r" + (100 + i);
            skipper.Apply(Session(at, Engaged(), w));
            looker.Apply(Word(at, LearningEventKind.Hover, w));
            looker.Apply(Session(at.AddSeconds(5), Engaged()));
        }
        Check(skipper.Ability > LearnerModel.StartingAbility + 0.5 && looker.Ability < LearnerModel.StartingAbility - 0.5, "Ability rises with common words read past and falls with common words looked up.");

        // Exploration picks words met before, not Danish and not just looked up.
        var explorer = new LearnerModel(w => w == "og");
        explorer.Apply(Session(T0, Engaged(), "kat", "hund"));
        explorer.Apply(Word(T0.AddDays(1), LearningEventKind.Hover, "hund"));
        explorer.Apply(Session(T0.AddDays(1).AddSeconds(5), Engaged()));
        var random = new Random(1);
        int explored = 0;
        for (int i = 0; i < 2000; i++)
            if (explorer.ChooseProbe(["og", "kat", "hund", "ny"], T0.AddDays(1.5), random) is { Explore: true } pick)
            {
                explored++;
                Check(pick.Word == "kat", $"Exploration avoids structural, unseen and just looked-up words, picked {pick.Word}.");
                checks--; // one check for the lot, below
            }
        Check(explored is > 60 and < 150, $"About one probe in twenty explores, got {explored} of 2000.");

        // Danish words in an opened bridged line are counted as probes.
        var tally = new LearnerModel(w => w == "og");
        Habituate(tally, 60, diligent: true);
        tally.Apply(Word(T0, LearningEventKind.Known, "kat"));
        tally.Apply(Word(T0.AddMinutes(1), LearningEventKind.Hover, "hus"));
        tally.Apply(Session(T0.AddMinutes(1).AddSeconds(5), Engaged(), "kat", "og"));
        Check(tally.Tally.DanishShown > 0 && tally.Tally.DanishLookedUp == 0, "A Danish word left alone in an opened line counts towards precision; structural words do not.");

        // Replays agree: the same events give the same model.
        var again = new LearnerModel();
        var once = new LearnerModel();
        Habituate(again, 50, diligent: false);
        Habituate(once, 50, diligent: false);
        Check(again.Behaviour.Weights()["bias"] == once.Behaviour.Weights()["bias"], "Replaying the same events gives identical weights.");
        return checks;
    }
}
