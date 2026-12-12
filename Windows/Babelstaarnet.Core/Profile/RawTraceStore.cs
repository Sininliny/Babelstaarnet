using System.Globalization;
using System.Text;

namespace Babelstaarnet.Core.Profile;

/// Raw pointer samples, kept only on this device and only for a while, so the
/// replay tool can retrain or compare models on real movement. The folder must
/// be in local application data, never inside the synced profile folder.
/// Files older than the retention period are deleted on every open and once a
/// day while running.
public sealed class RawTraceStore
{
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(14);

    private readonly string directory;
    private readonly TimeSpan retention;
    private readonly object gate = new();
    private DateTimeOffset lastPrune;

    public RawTraceStore(string localDirectory, TimeSpan? retention = null, DateTimeOffset? now = null)
    {
        directory = Path.GetFullPath(localDirectory);
        this.retention = retention ?? DefaultRetention;
        Directory.CreateDirectory(directory);
        Prune(now ?? DateTimeOffset.UtcNow);
    }

    /// One session: a header line with its context fingerprint, then x,y,ms rows.
    public void Write(string context, IReadOnlyList<PointerSessionRecorder.Sample> samples, DateTimeOffset now)
    {
        if (samples.Count == 0) return;
        var text = new StringBuilder();
        text.Append("# ").Append(context).Append(' ').Append(samples[0].At.ToUnixTimeMilliseconds()).Append('\n');
        foreach (var s in samples)
            text.Append(s.X.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                .Append(s.Y.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                .Append((long)(s.At - samples[0].At).TotalMilliseconds).Append('\n');
        lock (gate)
        {
            File.AppendAllText(Path.Combine(directory, $"trace-{now.UtcDateTime:yyyy-MM-dd}.txt"), text.ToString());
            if (now - lastPrune >= TimeSpan.FromDays(1)) Prune(now);
        }
    }

    public void Prune(DateTimeOffset now)
    {
        lastPrune = now;
        foreach (var file in Directory.EnumerateFiles(directory, "trace-*.txt"))
        {
            string stamp = Path.GetFileNameWithoutExtension(file)["trace-".Length..];
            if (!DateTime.TryParseExact(stamp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day)) continue;
            // A day's file is kept until the whole day is past the retention.
            if (now.UtcDateTime - day.AddDays(1) > retention)
                try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// Removes every stored trace, for the "clear recorded data" control.
    public void Clear()
    {
        lock (gate)
            foreach (var file in Directory.EnumerateFiles(directory, "trace-*.txt"))
                try { File.Delete(file); } catch (IOException) { }
    }
}
