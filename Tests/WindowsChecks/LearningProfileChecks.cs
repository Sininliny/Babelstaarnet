using Babelstaarnet.Core;
using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.IO;
using System.Linq;

/// The vocabulary store and the bridge once a learner profile is attached:
/// the legacy import, Word Book actions as events, and the plan deciding
/// which words stay Danish.
internal static class LearningProfileChecks
{
    internal static int Run(string temporary)
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
        var now = DateTimeOffset.UtcNow;
        string root = Path.Combine(temporary, "learning-profile"), localA = Path.Combine(root, "local-a");

        // The legacy vocabulary is carried over once, guarded by the marker.
        string vocabularyPath = Path.Combine(root, "vocabulary.json"), marker = Path.Combine(localA, "legacy-imported");
        var legacy = new VocabularyStore(vocabularyPath);
        legacy.Mark("æble", true, now.AddDays(-3)); legacy.Mark("æble", true, now.AddDays(-2));
        legacy.Observe("bil", "Bilen er rød.", now.AddDays(-3));
        legacy.Flush();
        var profile = LearningProfile.Open(Path.Combine(root, "shared-2"), localA, "first", now);
        var store = new VocabularyStore(vocabularyPath);
        store.AttachProfile(profile, marker, now);
        int seeded = profile.EventCount;
        Check(seeded > 0 && File.Exists(marker) && store.EffectiveLevel("æble") >= 4, "A well known legacy word arrives in the model as Danish.");
        var again = new VocabularyStore(vocabularyPath);
        again.AttachProfile(profile, marker, now);
        Check(profile.EventCount == seeded, "The legacy import runs only once per device.");

        // Hovering a word, however often, is not progress once the model decides.
        for (int day = 0; day < 10; day++) store.Observe("bil", $"Bilen kører {day}.", now.AddDays(day));
        Check(store.EffectiveLevel("bil") <= 2 && !store.LeaveInDanish("bil"), "Meeting a word does not raise it once a profile is attached.");

        // Word Book actions become events.
        store.Mark("bil", true, now);
        Check(store.LeaveInDanish("bil") && profile.Model.Words.ContainsKey("bil"), "Marking a word known records a Known event.");
        store.Save("vej", "road", "Vejen er lang.", now);
        Check(store.DueAt(store.Saved.First(e => e.Key == "vej")) <= DateTimeOffset.Now && store.Familiarity(store.Saved.First(e => e.Key == "vej")) == "New word", "Saving is not knowledge: a saved word is new and due for review.");
        store.ResetLearning();
        Check(profile.Model.Words.Count == 0 && store.EffectiveLevel("æble") == 0 && store.Saved.Any(e => e.Key == "vej"), "Reset clears the model and keeps the Word Book.");


        // A plan decides the bridge: planned Danish stays Danish even where the
        // level rules would have shown English, and the gloss shows otherwise.
        var hit = new HoveredText(new RecognizedWord("ser", new PixelRect(0, 0, 10, 10)), new RecognizedLine("Jeg ser et hus", []));
        var glosses = new System.Collections.Generic.Dictionary<string, string> { ["ser"] = "see", ["hus"] = "house", ["jeg"] = "I", ["et"] = "a" };
        var tokens = BridgePresentation.Tokens(hit, glosses, _ => false, _ => 0, plan: key => key == "hus" ? PlannedHelp.Danish : PlannedHelp.English);
        Check(tokens.Count == 4 && !tokens[3].English && tokens[1].English && tokens[1].Text == "see", "The plan alone decides which words stay Danish.");
        return checks;
    }
}
