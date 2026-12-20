using System.Buffers;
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

    public LearningEvent Append(LearningEvent draft) => Append(draft, out _, out _, out _);

    /// Appends one event and says where its line landed, so the caller can
    /// account for it without reading the file back.
    ///
    /// The line is handed to the operating system, not forced to the disk:
    /// a flush to disk on every lookup cost the most of any step in reading
    /// and woke the drive each time. An app crash loses nothing; only power
    /// loss can drop the last few lines, and a torn last line is already
    /// skipped by the reader.
    public LearningEvent Append(LearningEvent draft, out string file, out long start, out long end)
    {
        lock (gate)
        {
            var e = draft with { Version = LearningEvent.CurrentVersion, Device = folder.DeviceId, Sequence = sequence + 1 };
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(e, ProfileJson.Default.LearningEvent);
            file = folder.EventFile(e.At);
            if (file != knownDirectoryFor) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); knownDirectoryFor = file; }
            using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1);
            start = stream.Position;
            byte[] line = new byte[bytes.Length + 1];
            bytes.CopyTo(line, 0);
            line[^1] = (byte)'\n';
            stream.Write(line);
            end = start + line.Length;
            sequence = e.Sequence;
            return e;
        }
    }

    private string? knownDirectoryFor;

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

    /// An event this device just appended to <paramref name="file"/> between
    /// <paramref name="start"/> and <paramref name="end"/>: counted as read,
    /// so the next <see cref="ReadNew"/> neither rereads nor redecodes it.
    /// Returns false when the event was already seen.
    public bool AcceptOwn(LearningEvent e, string file, long start, long end)
    {
        string key = Path.GetRelativePath(folder.Root, file).Replace('\\', '/');
        // Only advance when everything before the line was already consumed;
        // otherwise leave the file for ReadNew, where the id drops out.
        if (offsets.GetValueOrDefault(key) == start) offsets[key] = end;
        return seen.Add(e.Id);
    }

    /// Events not returned before, in the deterministic replay order.
    public List<LearningEvent> ReadNew()
    {
        var fresh = new List<LearningEvent>();
        foreach (var device in folder.Devices())
        {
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
