using Babelstaarnet.Core.Profile;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal static class ProfileSyncChecks
{
    private sealed class Tally : ILearningProjection
    {
        public readonly List<string> Order = [];
        public void Reset() => Order.Clear();
        public void Apply(LearningEvent e) => Order.Add($"{e.Device}:{e.Sequence}:{e.Word}");
    }

    internal static int Run(string directory)
    {
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }

        string shared = Path.Combine(directory, "profile-sync", "OneDrive", "Babelstaarnet");
        string idA = ProfileFolder.LocalDeviceId(Path.Combine(directory, "profile-sync", "local-a"));
        string idB = ProfileFolder.LocalDeviceId(Path.Combine(directory, "profile-sync", "local-b"));
        Check(idA != idB, "Each device keeps its own local id.");
        Check(idA == ProfileFolder.LocalDeviceId(Path.Combine(directory, "profile-sync", "local-a")), "A device id is stable across launches.");

        var a = new ProfileFolder(shared, idA); var b = new ProfileFolder(shared, idB);
        var t0 = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        a.Initialize("Mac", t0); b.Initialize("PC", t0);
        var writeA = new EventLogWriter(a); var writeB = new EventLogWriter(b);
        writeA.Append(new LearningEvent { At = t0, Kind = LearningEventKind.Hover, Word = "hus" });
        writeA.Append(new LearningEvent { At = t0.AddMinutes(2), Kind = LearningEventKind.Known, Word = "bil" });

        var tallyA = new Tally(); var replayA = new ProfileReplay(tallyA); var readA = new EventLogReader(a);
        replayA.Add(readA.ReadNew());
        Check(tallyA.Order.Count == 2, "A device reads its own events.");

        // B was offline and recorded an earlier event; it syncs in late.
        writeB.Append(new LearningEvent { At = t0.AddMinutes(1), Kind = LearningEventKind.Unknown, Word = "hus" });
        Check(replayA.Add(readA.ReadNew()), "A late event from the other device forces a rebuild.");
        var tallyB = new Tally(); var replayB = new ProfileReplay(tallyB); replayB.Add(new EventLogReader(b).ReadNew());
        Check(tallyA.Order.SequenceEqual(tallyB.Order), "Both devices replay the same events in the same order.");
        Check(tallyA.Order[1].EndsWith(":hus") && tallyA.Order[1].StartsWith(idB), "Replay order follows event time, not arrival.");

        // A sync service delivers half an append: it waits for the rest.
        string fileB = b.EventFile(t0);
        var full = File.ReadAllText(fileB);
        writeB.Append(new LearningEvent { At = t0.AddMinutes(3), Kind = LearningEventKind.Saved, Word = "kat" });
        string complete = File.ReadAllText(fileB);
        string partial = complete[..(full.Length + (complete.Length - full.Length) / 2)];
        File.WriteAllText(fileB, partial);
        Check(readA.ReadNew().Count == 0, "Half a line is not read as an event.");
        File.WriteAllText(fileB, complete);
        Check(readA.ReadNew().Single().Word == "kat", "The rest of the line is read once it arrives.");

        // Conflict copies and temporary files are ignored, damaged lines skipped.
        File.WriteAllText(Path.Combine(b.DeviceDirectory, "events-2026-12-PC.jsonl"), complete);
        File.AppendAllText(fileB, "{not json\n");
        writeB.Append(new LearningEvent { At = t0.AddMinutes(4), Kind = LearningEventKind.Hover, Word = "hund" });
        var after = readA.ReadNew();
        Check(after.Count == 1 && after[0].Word == "hund", "Conflict copies are ignored and one damaged line costs nothing else.");

        // The compiled serializer writes exactly what the reflection-based
        // one wrote, so existing event files and other app versions agree.
        var sample = new EventLogWriter(b).Append(new LearningEvent { At = t0.AddMinutes(4.5), Kind = LearningEventKind.SentenceSession, Skipped = ["kat", "æble"],
            Features = new SentenceFeatures { DwellSeconds = 4.25, WordCount = 9, ForwardShare = 0.9, FirstHoverLatency = 1.5 } });
        string lastLine = File.ReadAllLines(fileB)[^1];
        Check(lastLine == System.Text.Json.JsonSerializer.Serialize(sample), "Event lines keep the reflection serializer's exact format.");
        Check(readA.ReadNew().Single().Skipped![1] == "æble", "Non-ASCII word keys survive the round trip.");

        // A restarted writer continues the sequence rather than reusing it.
        var again = new EventLogWriter(b).Append(new LearningEvent { At = t0.AddMinutes(5), Kind = LearningEventKind.Hover, Word = "fisk" });
        Check(again.Sequence == 5, "Sequences survive a restart.");

        // Snapshots are only used when they were built from the same events.
        replayA.Add(readA.ReadNew());
        var snapshot = new ModelSnapshot { Model = "behaviour", ModelVersion = 1, EventCount = replayA.History.Count, LastEvent = replayA.History[^1].Id, BuiltAt = t0, Weights = new() { ["bias"] = 0.5 } };
        ModelSnapshot.Save(a, snapshot);
        Check(ModelSnapshot.Best(b, "behaviour", 1, replayA.History)?.Weights["bias"] == 0.5, "The other device can start from a matching snapshot.");
        Check(ModelSnapshot.Best(b, "behaviour", 1, replayA.History.Take(2).ToList()) is null, "A snapshot from different events is not used.");
        Check(!Directory.EnumerateFiles(shared, "*.tmp", SearchOption.AllDirectories).Any(), "No temporary files are left in the shared folder.");

        // Pointer features: steady reading along the line vs a quick flick away.
        var reading = new PointerSessionRecorder(lineHeight: 20);
        for (int i = 0; i <= 40; i++) reading.Move(100 + i * 10, 200, t0.AddMilliseconds(i * 150));
        reading.Hover("hus", t0.AddSeconds(2)); reading.Hover("bil", t0.AddSeconds(3)); reading.Hover("hus", t0.AddSeconds(4));
        var read = reading.Finish(wordCount: 12, expectedUnknown: 3, leftByScroll: false);
        Check(read.ForwardShare > 0.95 && read.Regressions == 0, "Reading along the line moves forward.");
        Check(read.HoveredWords == 2 && read.Rehovers == 1, "Hovers and returns to a word are counted.");
        Check(Math.Abs(read.DwellSeconds - 6) < 0.01 && read.FirstHoverLatency == 2, "Dwell and hover latency are measured.");

        var flick = new PointerSessionRecorder(lineHeight: 20);
        flick.Move(300, 200, t0); flick.Move(300, 190, t0.AddMilliseconds(100)); flick.Move(300, 20, t0.AddMilliseconds(250));
        var gone = flick.Finish(wordCount: 12, expectedUnknown: 9, leftByScroll: false);
        Check(gone.ForwardShare < 0.1 && gone.ExitSpeed > 30 && gone.HoveredWords == 0, "A fast vertical exit looks nothing like reading.");

        // Raw traces stay local and expire.
        string traces = Path.Combine(directory, "profile-sync", "local-a", "traces");
        var store = new RawTraceStore(traces, TimeSpan.FromDays(14), t0);
        var recorder = new PointerSessionRecorder(20);
        recorder.Move(1, 2, t0); recorder.Move(3, 4, t0.AddMilliseconds(40));
        store.Write("abc", recorder.Samples, t0.AddDays(-20));
        store.Write("abc", recorder.Samples, t0);
        Check(Directory.GetFiles(traces).Length == 2, "Raw traces are written locally.");
        store.Prune(t0);
        Check(Directory.GetFiles(traces).Single().EndsWith("trace-2026-12-12.txt"), "Expired raw traces are deleted.");
        Check(!Directory.EnumerateFiles(shared, "trace-*", SearchOption.AllDirectories).Any(), "Raw traces never enter the synced folder.");

        Check(ContextHash.Of("Jeg  har en Bil.") == ContextHash.Of("jeg har en bil."), "Sentence fingerprints ignore case and spacing.");
        Check(!ContextHash.Of("Jeg har en bil.").Contains("bil"), "Sentence fingerprints do not contain the text.");
        return checks;
    }
}
