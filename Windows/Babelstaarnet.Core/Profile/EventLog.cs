using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Babelstaarnet.Core.Profile;

/// Appends this device's events to its own monthly file.
public sealed class EventLogWriter
{
    private readonly ProfileFolder folder;
    private readonly object gate = new();
    private long sequence;

    public EventLogWriter(ProfileFolder folder)
    {
        this.folder = folder;
        sequence = LastSequence(folder);
    }

    public LearningEvent Append(LearningEvent draft)
    {
        lock (gate)
        {
            var e = draft with { Version = LearningEvent.CurrentVersion, Device = folder.DeviceId, Sequence = ++sequence };
            string line = JsonSerializer.Serialize(e, ProfileJson.Default.LearningEvent) + "\n";
            string file = folder.EventFile(e.At);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return e;
        }
    }

    private static long LastSequence(ProfileFolder folder)
    {
        long last = 0;
        foreach (var file in folder.EventFiles(folder.DeviceId))
            foreach (var e in EventLogReader.ReadComplete(file, 0, out _))
                if (e.Device == folder.DeviceId) last = Math.Max(last, e.Sequence);
        return last;
    }
}

/// Reads every device's events incrementally. A sync service may deliver an
/// append in pieces, so a trailing line without its newline is left for the
/// next read instead of being treated as damage.
public sealed class EventLogReader
{
    private readonly ProfileFolder folder;
    private readonly Dictionary<string, long> offsets;
    private readonly HashSet<EventId> seen = [];

    public EventLogReader(ProfileFolder folder, IReadOnlyDictionary<string, long>? offsets = null)
    {
        this.folder = folder;
        this.offsets = offsets is null ? new(StringComparer.Ordinal) : new(offsets, StringComparer.Ordinal);
    }

    /// Byte offsets already consumed, keyed by path relative to the folder,
    /// so a local cache can resume without rereading everything.
    public IReadOnlyDictionary<string, long> Offsets => offsets;

    /// Events not returned before, in the deterministic replay order.
    public List<LearningEvent> ReadNew()
    {
        var fresh = new List<LearningEvent>();
        foreach (var device in folder.Devices())
        foreach (var file in folder.EventFiles(device))
        {
            string key = Path.GetRelativePath(folder.Root, file).Replace('\\', '/');
            long offset = offsets.GetValueOrDefault(key);
            long length;
            try { length = new FileInfo(file).Length; }
            catch (IOException) { continue; }
            // A shorter file was replaced (restored from the sync service's
            // history, say); read it again and let duplicate ids drop out.
            if (length < offset) offset = 0;
            if (length == offset) continue;
            List<LearningEvent> read;
            try { read = ReadComplete(file, offset, out offset); }
            catch (IOException) { continue; } // not downloaded yet, or locked: try next time
            offsets[key] = offset;
            foreach (var e in read)
                if (e.Device == device && seen.Add(e.Id)) fresh.Add(e);
        }
        fresh.Sort(LearningEventOrder.Instance);
        return fresh;
    }

    internal static List<LearningEvent> ReadComplete(string file, long offset, out long consumed)
    {
        var events = new List<LearningEvent>();
        consumed = offset;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        long available = stream.Length - offset;
        if (available <= 0) return events;
        stream.Seek(offset, SeekOrigin.Begin);
        // One pooled buffer for what is new, instead of copying it through a
        // growing MemoryStream and again into an array: years of events are
        // read at start-up, so the copies were most of the memory it took.
        byte[] bytes = ArrayPool<byte>.Shared.Rent((int)Math.Min(available, int.MaxValue));
        try
        {
            int length = stream.ReadAtLeast(bytes.AsSpan(0, (int)Math.Min(available, bytes.Length)), (int)Math.Min(available, bytes.Length), throwOnEndOfStream: false);
            int start = 0;
            ReadOnlySpan<byte> data = bytes.AsSpan(0, length);
            while (start < data.Length)
            {
                int newline = data[start..].IndexOf((byte)'\n');
                if (newline < 0) break; // the rest of this line has not arrived yet
                var line = data.Slice(start, newline);
                start += newline + 1;
                consumed = offset + start;
                if (line.IsEmpty) continue;
                try
                {
                    var e = JsonSerializer.Deserialize(line, ProfileJson.Default.LearningEvent);
                    // Events from a newer format are kept out rather than misread.
                    if (e is not null && e.Version <= LearningEvent.CurrentVersion && e.Sequence > 0) events.Add(e);
                }
                catch (JsonException) { /* one damaged line never costs the rest */ }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(bytes); }
        return events;
    }
}

/// Compile-time JSON for the event log, so reading years of events does not
/// go through reflection. The format is the same as the reflection-based
/// serializer's.
[JsonSerializable(typeof(LearningEvent))]
internal sealed partial class ProfileJson : JsonSerializerContext;
