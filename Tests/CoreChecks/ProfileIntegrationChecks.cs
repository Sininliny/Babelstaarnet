using Babelstaarnet.Core;
using Babelstaarnet.Core.Profile;
using Babelstaarnet.Core.Profile.Models;
using System;
using System.IO;
using System.Linq;

/// The app-facing side of the learning loop: the profile service and the
/// reading tracker. The vocabulary store needs the native policy library, so
/// its side is in WindowsChecks (LearningProfileChecks).
internal static class ProfileIntegrationChecks
{
    internal static int Run(string temporary)
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
        var now = DateTimeOffset.UtcNow;
        string root = Path.Combine(temporary, "integration");
        string shared = Path.Combine(root, "shared"), localA = Path.Combine(root, "local-a"), localB = Path.Combine(root, "local-b");

        // Events recorded on one device persist and reach a second device
        // that shares the folder, each applied exactly once.
        var first = LearningProfile.Open(shared, localA, "first", now);
        first.Record(new LearningEvent { At = now, Kind = LearningEventKind.Known, Word = "hus" });
        Check(first.EventCount == 1 && first.Model.Help("hus", now) == WordHelp.Danish, "A recorded event is applied once on its own device.");
        var second = LearningProfile.Open(shared, localB, "second", now);
        Check(second.DeviceId != first.DeviceId && second.Model.Help("hus", now) == WordHelp.Danish, "A second device rebuilds the model from the shared folder.");
        second.Record(new LearningEvent { At = now.AddSeconds(1), Kind = LearningEventKind.Unknown, Word = "kat" });
        // Recording stays off the folder: it applies its own event without
        // picking up the other device's, which only Sync brings in.
        first.Record(new LearningEvent { At = now.AddSeconds(2), Kind = LearningEventKind.Hover, Word = "hus" });
        Check(first.EventCount == 2, "Recording does not walk the shared folder.");
        Check(first.Sync() && first.EventCount == 3 && !first.Sync(), "Sync applies another device's events once, and never this device's own again.");
        var reopened = LearningProfile.Open(shared, localA, "first", now);
        Check(reopened.DeviceId == first.DeviceId && reopened.EventCount == 3, "Reopening keeps the device id and every event.");
        reopened.Record(new LearningEvent { At = now.AddSeconds(4), Kind = LearningEventKind.Known, Word = "kat" });
        Check(LearningProfile.Open(shared, localB, "second", now).EventCount == 4 && !reopened.Sync(), "A reopened device continues its sequence without rereading its own events.");

        // The reading tracker turns a line into a lookup, an outcome and a session.
        var reading = LearningProfile.Open(Path.Combine(root, "shared-3"), localA, "first", now);
        reading.Record(new LearningEvent { At = now.AddDays(-8), Kind = LearningEventKind.Known, Word = "hus" });
        var tracker = new ReadingTracker(reading, () => false, new Random(1));
        string[] line = ["jeg", "ser", "et", "hus"];
        tracker.Focus("Jeg ser et hus", line, "ser", 20, now);
        Check(tracker.Plan is { } plan && plan.For("ser") == PlannedHelp.English, "A looked-up word shows its help.");
        tracker.Move(10, 10, now.AddSeconds(1));
        tracker.Focus("Jeg ser et hus", line, "ser", 20, now.AddSeconds(2));
        int hovers = reading.Model.Words.Count;
        tracker.Close(now.AddSeconds(5));
        var sessions = reading.EventCount;
        Check(tracker.Plan is null && sessions >= 3, "Closing a line records its session.");
        tracker.Focus("En ny linje", ["en", "ny", "linje"], "ny", 20, now.AddSeconds(6));
        Check(reading.EventCount == sessions + 1, "A new line records one lookup for its focus.");
        tracker.SentenceHelp(now.AddSeconds(7));
        Check(reading.EventCount == sessions + 2, "Sentence help is recorded.");

        return checks;
    }
}
