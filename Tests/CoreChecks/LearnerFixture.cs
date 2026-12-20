using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

/// Tests/Shared/learner-model.json: operation sequences on the learner model's
/// arithmetic with the C# reference's results, so the Mac client's C port
/// (Shared/BabelPolicy/LearnerModel.c) is checked against the same numbers.
/// `dotnet run --project Tests/CoreChecks -- --write-learner-fixture <path>`
/// regenerates it; the portable checks replay it against the C# model.
internal static class LearnerFixture
{
    private const double Epoch = 1_797_000_000; // 2026-12-11, seconds since 1970
    private static DateTimeOffset At(double seconds) => DateTimeOffset.UnixEpoch.AddSeconds(seconds);
    private static double Seconds(DateTimeOffset? at) => at is { } t ? (t - DateTimeOffset.UnixEpoch).TotalSeconds : double.NaN;
    private static JsonNode? Number(double value) => double.IsNaN(value) ? null : JsonValue.Create(Math.Round(value, 12));

    internal static int Write(string path)
    {
        var random = new Random(20261220);
        var memory = new JsonArray();
        string[] ops = ["hover", "known", "unknown", "review", "probe", "skip"];
        for (int run = 0; run < 24; run++)
        {
            int start = run % 3;
            double at = Epoch;
            var m = start switch { 2 => WordMemory.Known(At(at)), 1 => WordMemory.Likely(At(at)), _ => new WordMemory() };
            var steps = new JsonArray();
            for (int step = 0; step < 18; step++)
            {
                at += random.Next(0, 3 * 86400);
                string op = ops[random.Next(ops.Length)];
                bool flag = random.Next(2) == 0;
                double trust = Math.Round(random.NextDouble(), 4), required = Math.Round(0.5 + random.NextDouble() * 2, 4);
                double later = at + random.Next(0, 10 * 86400);
                bool credited = Apply(m, op, At(at), flag, trust, required);
                steps.Add(new JsonObject
                {
                    ["op"] = op, ["at"] = at, ["flag"] = flag, ["trust"] = trust, ["required"] = required, ["later"] = later,
                    ["credited"] = credited, ["halfLife"] = Number(m.HalfLifeDays), ["evidence"] = Number(m.ProbeEvidence), ["confirmed"] = m.Confirmed,
                    ["lastEvidence"] = Number(Seconds(m.LastEvidence)), ["recall"] = Number(m.Recall(At(later))), ["due"] = Number(Seconds(m.DueAt(0.9))),
                    ["help"] = (int)m.Help(At(later)), ["level"] = LearnerModel.LevelOf(m, At(later)), ["passCounts"] = m.PassWouldCount(At(later)),
                });
            }
            memory.Add(new JsonObject { ["start"] = start, ["at"] = Epoch, ["steps"] = steps });
        }

        var behaviour = new SkipReliabilityModel();
        var sessions = new JsonArray();
        for (int i = 0; i < 160; i++)
        {
            var f = new SentenceFeatures
            {
                WordCount = random.Next(0, 30), ExpectedUnknown = random.Next(0, 6), DwellSeconds = Math.Round(random.NextDouble() * 20, 3), ExitSpeed = Math.Round(random.NextDouble() * 15, 3),
                ForwardShare = Math.Round(random.NextDouble(), 3), Regressions = random.Next(0, 8), LeftByScroll = random.Next(4) == 0, HoveredWords = random.Next(0, 3), MeanSpeed = Math.Round(random.NextDouble() * 0.5, 3),
            };
            var x = behaviour.Features(f);
            double trust = behaviour.Trust(x);
            bool? train = random.Next(3) == 0 ? random.Next(2) == 0 : null;
            if (train is { } lookedUp) behaviour.Train(x, lookedUp);
            behaviour.Observe(f);
            sessions.Add(new JsonObject
            {
                ["words"] = f.WordCount, ["unknown"] = f.ExpectedUnknown, ["dwell"] = f.DwellSeconds, ["exit"] = f.ExitSpeed, ["forward"] = f.ForwardShare,
                ["regressions"] = f.Regressions, ["scrolled"] = f.LeftByScroll, ["hovered"] = f.HoveredWords, ["speed"] = f.MeanSpeed,
                ["parked"] = SkipReliabilityModel.IsParked(f), ["train"] = train, ["features"] = new JsonArray(x.Select(v => Number(v)).ToArray()), ["trust"] = Number(trust),
            });
        }
        var weights = new JsonArray(behaviour.Weights().Values.Select(v => Number(v)).ToArray());

        var ability = new JsonArray();
        double a = LearnerModel.StartingAbility;
        for (int i = 0; i < 60; i++)
        {
            int rank = random.Next(-1, 20000); double trust = Math.Round(random.NextDouble(), 4); bool lookedUp = random.Next(3) == 0;
            double next = LearnerModel.AbilityStep(a, rank, trust, lookedUp);
            ability.Add(new JsonObject { ["ability"] = Number(a), ["rank"] = rank, ["trust"] = trust, ["lookedUp"] = lookedUp, ["next"] = Number(next),
                ["prior"] = Number(new LearnerModel(rank: _ => rank).Prior("w") ?? double.NaN) });
            a = next;
        }
        var requiredCases = new JsonArray();
        foreach (double? prior in new double?[] { null, 0, 0.0005, 0.1, 0.5, 0.8, 0.9, 0.97, 0.999, 1 })
            requiredCases.Add(new JsonObject { ["prior"] = prior, ["required"] = Number(WordMemory.RequiredEvidence(prior)) });

        var calibration = new PrecisionCalibration();
        var cal = new JsonArray();
        for (int i = 0; i < 400; i++)
        {
            bool lookedUp = random.NextDouble() < (i < 200 ? 0.2 : 0.01); double trust = Math.Round(random.NextDouble() - 0.05, 4); bool update = i % 5 == 0;
            calibration.Add(lookedUp, trust); if (update) calibration.Update();
            cal.Add(new JsonObject { ["lookedUp"] = lookedUp, ["trust"] = trust, ["update"] = update, ["margin"] = Number(calibration.Margin) });
        }

        // A whole event stream, written as the Windows client writes events,
        // replayed by the full model: catches drift in the replay itself.
        string[] vocabulary = [.. Enumerable.Range(0, 24).Select(i => "ord" + i), "og", "en"];
        var ranks = new JsonObject();
        foreach (var w in vocabulary.Where((_, i) => i % 3 != 0)) ranks[w] = random.Next(1, 8000);
        string[] structuralWords = ["og", "en"];
        int? RankOf(string w) => ranks[w]?.GetValue<int>();
        var model = new LearnerModel(w => structuralWords.Contains(w), RankOf);
        var lines = new JsonArray();
        long sequence = 0;
        var clock = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 700; i++)
        {
            clock = clock.AddSeconds(random.Next(5, 4 * 3600));
            string device = random.Next(4) == 0 ? "device-mac0001" : "device-win0001";
            string word = vocabulary[random.Next(vocabulary.Length)];
            LearningEvent e = random.Next(10) switch
            {
                < 4 => new() { Kind = LearningEventKind.Hover, Word = word },
                < 7 => new()
                {
                    Kind = LearningEventKind.SentenceSession,
                    Features = new SentenceFeatures
                    {
                        WordCount = random.Next(3, 20), ExpectedUnknown = random.Next(0, 4), DwellSeconds = Math.Round(random.NextDouble() * 15, 3), ExitSpeed = Math.Round(random.NextDouble() * 10, 3),
                        ForwardShare = Math.Round(random.NextDouble(), 3), Regressions = random.Next(0, 5), HoveredWords = random.Next(0, 3), MeanSpeed = Math.Round(random.NextDouble(), 3),
                    },
                    Skipped = [.. Enumerable.Range(0, random.Next(0, 6)).Select(_ => vocabulary[random.Next(vocabulary.Length)]).Distinct()],
                },
                7 => new() { Kind = random.Next(2) == 0 ? LearningEventKind.Known : LearningEventKind.Unknown, Word = word },
                8 => new() { Kind = LearningEventKind.Review, Word = word, Success = random.Next(3) > 0 },
                _ => new() { Kind = LearningEventKind.ProbeOutcome, Word = word, Success = random.Next(4) > 0, Explore = random.Next(10) == 0 ? true : null,
                    Features = random.Next(3) == 0 ? null : new SentenceFeatures { WordCount = 10, DwellSeconds = 4, ForwardShare = 0.8, MeanSpeed = 0.5, HoveredWords = 1 } },
            };
            e = e with { Device = device, Sequence = ++sequence, At = clock };
            model.Apply(e);
            lines.Add(JsonSerializer.Serialize(e));
        }
        var end = clock.AddDays(1);
        var expectedWords = new JsonObject();
        foreach (var w in vocabulary)
            expectedWords[w] = new JsonObject { ["help"] = (int)model.Help(w, end), ["level"] = model.Level(w, end), ["due"] = Number(Seconds(model.ReviewDue(w, end))) };
        var replay = new JsonObject
        {
            ["structural"] = new JsonArray(structuralWords.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray()), ["ranks"] = ranks, ["events"] = lines,
            ["at"] = Seconds(end), ["ability"] = Number(model.Ability), ["margin"] = Number(model.Calibration.Margin), ["words"] = expectedWords,
        };

        var root = new JsonObject
        {
            ["replay"] = replay,
            ["about"] = "Generated by Tests/CoreChecks --write-learner-fixture from the C# learner model. Times are seconds since 1970; null means never.",
            ["startingAbility"] = Number(LearnerModel.StartingAbility),
            ["memory"] = memory, ["behaviour"] = new JsonObject { ["sessions"] = sessions, ["weights"] = weights },
            ["ability"] = ability, ["required"] = requiredCases, ["calibration"] = cal,
        };
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }) + "\n");
        return 0;
    }

    private static bool Apply(WordMemory m, string op, DateTimeOffset at, bool flag, double trust, double required)
    {
        switch (op)
        {
            case "hover": m.Hovered(at); return false;
            case "known": m.MarkedKnown(at); return false;
            case "unknown": m.MarkedUnknown(at); return false;
            case "review": m.Reviewed(flag, at); return false;
            case "probe": m.Probed(flag, at, trust, required); return false;
            default: return m.Skipped(trust, at);
        }
    }

    /// Replays the fixture against the C# model.
    internal static int Verify()
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception("learner-model.json: " + message); checks++; }
        static bool Near(JsonNode? expected, double actual) => expected is null ? double.IsNaN(actual) : Math.Abs(expected.GetValue<double>() - actual) <= 1e-9 * Math.Max(1, Math.Abs(actual));
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Shared", "learner-model.json")))!;
        Check(Near(root["startingAbility"], LearnerModel.StartingAbility), "starting ability");
        foreach (var run in root["memory"]!.AsArray())
        {
            double at0 = run!["at"]!.GetValue<double>();
            var m = run["start"]!.GetValue<int>() switch { 2 => WordMemory.Known(At(at0)), 1 => WordMemory.Likely(At(at0)), _ => new WordMemory() };
            foreach (var s in run["steps"]!.AsArray())
            {
                var later = At(s!["later"]!.GetValue<double>());
                bool credited = Apply(m, s["op"]!.GetValue<string>(), At(s["at"]!.GetValue<double>()), s["flag"]!.GetValue<bool>(), s["trust"]!.GetValue<double>(), s["required"]!.GetValue<double>());
                Check(credited == s["credited"]!.GetValue<bool>() && Near(s["halfLife"], m.HalfLifeDays) && Near(s["evidence"], m.ProbeEvidence) && m.Confirmed == s["confirmed"]!.GetValue<bool>()
                    && Near(s["lastEvidence"], Seconds(m.LastEvidence)) && Near(s["recall"], m.Recall(later)) && Near(s["due"], Seconds(m.DueAt(0.9)))
                    && (int)m.Help(later) == s["help"]!.GetValue<int>() && LearnerModel.LevelOf(m, later) == s["level"]!.GetValue<int>() && m.PassWouldCount(later) == s["passCounts"]!.GetValue<bool>(), "word memory step");
            }
        }
        var behaviour = new SkipReliabilityModel();
        foreach (var s in root["behaviour"]!["sessions"]!.AsArray())
        {
            var f = new SentenceFeatures
            {
                WordCount = s!["words"]!.GetValue<int>(), ExpectedUnknown = s["unknown"]!.GetValue<int>(), DwellSeconds = s["dwell"]!.GetValue<double>(), ExitSpeed = s["exit"]!.GetValue<double>(),
                ForwardShare = s["forward"]!.GetValue<double>(), Regressions = s["regressions"]!.GetValue<int>(), LeftByScroll = s["scrolled"]!.GetValue<bool>(), HoveredWords = s["hovered"]!.GetValue<int>(), MeanSpeed = s["speed"]!.GetValue<double>(),
            };
            var x = behaviour.Features(f);
            var expected = s["features"]!.AsArray();
            Check(SkipReliabilityModel.IsParked(f) == s["parked"]!.GetValue<bool>() && Enumerable.Range(0, x.Length).All(i => Near(expected[i], x[i])) && Near(s["trust"], behaviour.Trust(x)), "behaviour session");
            if (s["train"] is { } train) behaviour.Train(x, train.GetValue<bool>());
            behaviour.Observe(f);
        }
        var weights = behaviour.Weights().Values.ToArray();
        var expectedWeights = root["behaviour"]!["weights"]!.AsArray();
        Check(Enumerable.Range(0, weights.Length).All(i => Near(expectedWeights[i], weights[i])), "learned weights");
        foreach (var s in root["ability"]!.AsArray())
        {
            int rank = s!["rank"]!.GetValue<int>();
            Check(Near(s["next"], LearnerModel.AbilityStep(s["ability"]!.GetValue<double>(), rank, s["trust"]!.GetValue<double>(), s["lookedUp"]!.GetValue<bool>()))
                && Near(s["prior"], new LearnerModel(rank: _ => rank).Prior("w") ?? double.NaN), "ability step");
        }
        foreach (var s in root["required"]!.AsArray())
            Check(Near(s!["required"], WordMemory.RequiredEvidence(s["prior"]?.GetValue<double>())), "required evidence");
        var calibration = new PrecisionCalibration();
        foreach (var s in root["calibration"]!.AsArray())
        {
            calibration.Add(s!["lookedUp"]!.GetValue<bool>(), s["trust"]!.GetValue<double>());
            if (s["update"]!.GetValue<bool>()) calibration.Update();
            Check(Near(s["margin"], calibration.Margin), "calibration margin");
        }
        var replay = root["replay"]!;
        var structural = replay["structural"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet();
        var rankTable = replay["ranks"]!.AsObject();
        var model = new LearnerModel(structural.Contains, w => rankTable[w]?.GetValue<int>());
        foreach (var line in replay["events"]!.AsArray())
            model.Apply(JsonSerializer.Deserialize<LearningEvent>(line!.GetValue<string>())!);
        var end = At(replay["at"]!.GetValue<double>());
        Check(Near(replay["ability"], model.Ability) && Near(replay["margin"], model.Calibration.Margin), "replayed ability and margin");
        foreach (var (word, expected) in replay["words"]!.AsObject())
            Check((int)model.Help(word, end) == expected!["help"]!.GetValue<int>() && model.Level(word, end) == expected["level"]!.GetValue<int>()
                && Near(expected["due"], Seconds(model.ReviewDue(word, end))), "replayed word " + word);
        return checks;
    }
}
