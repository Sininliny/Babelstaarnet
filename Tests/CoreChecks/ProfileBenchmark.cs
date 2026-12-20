using Babelstaarnet.Core.Profile;
using System;
using System.Diagnostics;
using System.IO;

/// Times what the reader pays on every lookup: recording one event into a
/// profile that already holds a year of reading from three devices.
/// Run with `--profile-benchmark`. Numbers are machine- and disk-specific and
/// exclude any sync service; compare before/after on the same machine only.
internal static class ProfileBenchmark
{
    internal static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "babelstaarnet-profile-bench-" + Guid.NewGuid().ToString("N"));
        try
        {
            string shared = Path.Combine(root, "shared");
            var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
            // Two other devices, twelve months each, about 8,000 events per device.
            for (int d = 0; d < 2; d++)
            {
                var other = LearningProfile.Open(shared, Path.Combine(root, "local-" + d), "other", start);
                var drafts = new LearningEvent[8000];
                for (int i = 0; i < drafts.Length; i++)
                    drafts[i] = new LearningEvent { At = start.AddMinutes(i * 65.0 + d), Kind = LearningEventKind.Hover, Word = "ord" + (i % 900), Context = "c" + (i % 50) };
                other.RecordAll(drafts);
            }
            var watch = Stopwatch.StartNew();
            var profile = LearningProfile.Open(shared, Path.Combine(root, "local-me"), "me", start);
            double open = watch.Elapsed.TotalMilliseconds;
            var now = start.AddDays(370);
            const int n = 500;
            var times = new double[n];
            for (int i = 0; i < n; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                profile.Record(new LearningEvent { At = now.AddSeconds(i), Kind = LearningEventKind.Hover, Word = "ny" + (i % 40), Context = "x" });
                times[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }
            Array.Sort(times);
            long t1 = Stopwatch.GetTimestamp();
            profile.Sync();
            double idleSync = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
            Console.WriteLine($"events={profile.EventCount} open_ms={open:F1} record_median_ms={times[n / 2]:F3} record_p95_ms={times[n * 95 / 100]:F3} record_max_ms={times[^1]:F3} idle_sync_ms={idleSync:F3}");
            return 0;
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }
}
