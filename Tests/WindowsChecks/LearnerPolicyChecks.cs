using Babelstaarnet.Core;
using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.Linq;
using C = Babelstaarnet.Core.SharedLearnerPolicy;

/// The C port of the learner model (Shared/BabelPolicy/LearnerModel.c, run by
/// the Mac client) against the C# reference, over random sequences.
internal static class LearnerPolicyChecks
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
        static bool Near(double a, double b) => double.IsNaN(a) ? double.IsNaN(b) : Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Abs(a));
        var random = new Random(7);

        // Word layer: every operation, from every starting state.
        int compared = 0;
        for (int run = 0; run < 400; run++)
        {
            var at = T0;
            int start = random.Next(3);
            var reference = start switch { 2 => WordMemory.Known(at), 1 => WordMemory.Likely(at), _ => new WordMemory() };
            var port = new C.WordMemory();
            C.bp_memory_init(ref port, start, C.Seconds(at));
            for (int step = 0; step < 60; step++)
            {
                at = at.AddSeconds(random.Next(0, 3 * 86400));
                bool flag = random.Next(2) == 0;
                double trust = random.NextDouble(), required = 0.5 + random.NextDouble() * 2;
                switch (random.Next(6))
                {
                    case 0: reference.Hovered(at); C.bp_memory_hovered(ref port, C.Seconds(at)); break;
                    case 1:
                        if (flag) reference.MarkedKnown(at); else reference.MarkedUnknown(at);
                        C.bp_memory_marked(ref port, flag ? 1 : 0, C.Seconds(at)); break;
                    case 2: reference.Reviewed(flag, at); C.bp_memory_reviewed(ref port, flag ? 1 : 0, C.Seconds(at)); break;
                    case 3: reference.Probed(flag, at, trust, required); C.bp_memory_probed(ref port, flag ? 1 : 0, C.Seconds(at), trust, required); break;
                    default:
                        bool credited = reference.Skipped(trust, at);
                        Check(credited == (C.bp_memory_skipped(ref port, trust, C.Seconds(at)) != 0), "A skip is credited the same way in C.");
                        break;
                }
                var later = at.AddSeconds(random.Next(0, 10 * 86400));
                Check(Near(reference.HalfLifeDays, port.HalfLife) && Near(reference.ProbeEvidence, port.ProbeEvidence) && reference.Confirmed == (port.Confirmed != 0)
                    && Near(C.Seconds(reference.LastEvidence), port.LastEvidence), "Word memory state matches the C port.");
                Check(Near(reference.Recall(later), C.bp_memory_recall(port, C.Seconds(later)))
                    && Near(C.Seconds(reference.DueAt(0.9)), C.bp_memory_due(port, 0.9)), "Recall and due dates match the C port.");
                Check((int)reference.Help(later) == C.bp_memory_help(port, C.Seconds(later)) && LearnerModel.LevelOf(reference, later) == C.bp_memory_level(port, C.Seconds(later))
                    && reference.PassWouldCount(later) == (C.bp_memory_pass_counts(port, C.Seconds(later)) != 0), "Help, level and probe spacing match the C port.");
                compared++;
            }
        }

        // Behaviour layer: features, baseline, training and trust.
        var behaviour = new SkipReliabilityModel();
        var portBehaviour = new C.Behaviour();
        C.bp_behaviour_init(ref portBehaviour);
        var x = new double[C.Features];
        for (int i = 0; i < 3000; i++)
        {
            var f = new SentenceFeatures
            {
                WordCount = random.Next(0, 30), ExpectedUnknown = random.Next(0, 6), DwellSeconds = random.NextDouble() * 20, ExitSpeed = random.NextDouble() * 15,
                ForwardShare = random.NextDouble(), Regressions = random.Next(0, 8), LeftByScroll = random.Next(4) == 0, HoveredWords = random.Next(0, 3), MeanSpeed = random.NextDouble() * 2,
            };
            var expected = behaviour.Features(f);
            C.bp_behaviour_features(portBehaviour, f.WordCount, f.ExpectedUnknown, f.DwellSeconds, f.ExitSpeed, f.ForwardShare, f.Regressions, f.LeftByScroll ? 1 : 0, x);
            Check(expected.Zip(x).All(p => Near(p.First, p.Second)), "Session features match the C port.");
            Check(SkipReliabilityModel.IsParked(f) == (C.bp_behaviour_parked(f.HoveredWords, f.MeanSpeed) != 0), "Parked sessions match the C port.");
            Check(Near(behaviour.Trust(expected), C.bp_behaviour_trust(portBehaviour, expected)) && Near(behaviour.Predict(expected), C.bp_behaviour_predict(portBehaviour, expected)), "Trust matches the C port.");
            if (random.Next(3) == 0)
            {
                bool lookedUp = random.Next(2) == 0;
                behaviour.Train(expected, lookedUp); C.bp_behaviour_train(ref portBehaviour, expected, lookedUp ? 1 : 0);
            }
            behaviour.Observe(f); C.bp_behaviour_observe(ref portBehaviour, f.WordCount, f.DwellSeconds, f.ExitSpeed);
        }
        var weights = behaviour.Weights().Values.ToArray();
        Check(behaviour.Examples == (int)portBehaviour.Examples && Enumerable.Range(0, C.Features).All(i => Near(weights[i], portBehaviour.Weights[i])), "Learned weights match the C port.");

        // Prior, ability and the evidence a confirmation needs.
        Check(Near(LearnerModel.StartingAbility, C.bp_starting_ability()), "Starting ability matches the C port.");
        double ability = LearnerModel.StartingAbility, portAbility = ability;
        for (int i = 0; i < 2000; i++)
        {
            int rank = random.Next(-2, 20000); double trust = random.NextDouble(); bool lookedUp = random.Next(3) == 0;
            ability = LearnerModel.AbilityStep(ability, rank, trust, lookedUp);
            portAbility = C.bp_ability_step(portAbility, rank, trust, lookedUp ? 1 : 0);
            var model = new LearnerModel(rank: _ => rank);
            Check(Near(ability, portAbility) && Near(model.Prior("w") ?? double.NaN, C.bp_prior(LearnerModel.StartingAbility, rank)), "Ability and prior match the C port.");
            double? prior = random.Next(5) == 0 ? null : random.NextDouble();
            Check(Near(WordMemory.RequiredEvidence(prior), C.bp_required_evidence(prior ?? double.NaN)), "Required evidence matches the C port.");
        }

        // Calibration.
        var calibration = new PrecisionCalibration();
        var portCalibration = new C.Calibration();
        C.bp_calibration_init(ref portCalibration);
        for (int i = 0; i < 5000; i++)
        {
            bool lookedUp = random.NextDouble() < (i < 2500 ? 0.2 : 0.01); double trust = random.NextDouble() - 0.05;
            calibration.Add(lookedUp, trust); C.bp_calibration_add(ref portCalibration, lookedUp ? 1 : 0, trust);
            if (i % 5 == 0) { calibration.Update(); C.bp_calibration_update(ref portCalibration); }
            Check(Near(calibration.Margin, portCalibration.Margin), "The calibration margin matches the C port.");
        }
        Check(compared == 400 * 60, "Every word sequence was compared.");
        return checks;
    }
}
