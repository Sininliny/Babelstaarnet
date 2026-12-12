using System.Text.Json;

namespace Babelstaarnet.Core.Profile;

/// One folder the reader chooses (it may sit inside OneDrive or any other
/// file-sync service) holding everything that should follow them between
/// devices:
///
///     profile.json                       folder format marker
///     devices/{device}/device.json       name and first-seen time
///     devices/{device}/events-YYYY-MM.jsonl
///     devices/{device}/model.json        that device's latest model snapshot
///
/// Each device writes only under its own <c>devices/{device}</c> folder, so a
/// sync service never sees two devices change the same file and never makes
/// conflict copies. Nothing derived (word state, caches) is kept here; it is
/// rebuilt from the events into a local cache folder outside the sync folder.
public sealed class ProfileFolder
{
    public const int FormatVersion = 1;
    private const string Marker = "profile.json";

    public string Root { get; }
    public string DeviceId { get; }
    public string DeviceDirectory => Path.Combine(Root, "devices", DeviceId);

    public ProfileFolder(string root, string deviceId)
    {
        if (!IsValidDeviceId(deviceId)) throw new ArgumentException("A device id must be 8–64 letters, digits or dashes.", nameof(deviceId));
        Root = Path.GetFullPath(root);
        DeviceId = deviceId;
    }

    public static bool IsValidDeviceId(string id) =>
        id.Length is >= 8 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// The id is stored in local application data, never in the shared
    /// folder: copying the shared folder to a second machine must not make the
    /// two machines one device.
    public static string LocalDeviceId(string localStateDirectory)
    {
        Directory.CreateDirectory(localStateDirectory);
        string file = Path.Combine(localStateDirectory, "device-id");
        if (File.Exists(file))
        {
            string existing = File.ReadAllText(file).Trim();
            if (IsValidDeviceId(existing)) return existing;
        }
        string id = Guid.NewGuid().ToString("N");
        AtomicFile.WriteAllText(file, id);
        return id;
    }

    public void Initialize(string deviceName, DateTimeOffset now)
    {
        Directory.CreateDirectory(DeviceDirectory);
        string marker = Path.Combine(Root, Marker);
        if (!File.Exists(marker))
            AtomicFile.WriteAllText(marker, JsonSerializer.Serialize(new { format = FormatVersion }));
        string device = Path.Combine(DeviceDirectory, "device.json");
        if (!File.Exists(device))
            AtomicFile.WriteAllText(device, JsonSerializer.Serialize(new { name = deviceName, firstSeen = now }));
    }

    /// A folder written by a newer app version is read-only to this one.
    public bool IsNewerFormat()
    {
        string marker = Path.Combine(Root, Marker);
        if (!File.Exists(marker)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(marker));
            return doc.RootElement.TryGetProperty("format", out var f) && f.GetInt32() > FormatVersion;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { return false; }
    }

    public string EventFile(DateTimeOffset at) =>
        Path.Combine(DeviceDirectory, $"events-{at.UtcDateTime:yyyy-MM}.jsonl");

    public string ModelFile(string device) => Path.Combine(Root, "devices", device, "model.json");

    public IEnumerable<string> Devices()
    {
        string devices = Path.Combine(Root, "devices");
        if (!Directory.Exists(devices)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(devices))
        {
            string name = Path.GetFileName(dir);
            if (IsValidDeviceId(name)) yield return name;
        }
    }

    public IEnumerable<string> EventFiles(string device)
    {
        string dir = Path.Combine(Root, "devices", device);
        if (!Directory.Exists(dir)) return [];
        // Sync services leave conflict copies and partial downloads under other
        // names ("events-2026-12-PC.jsonl", "~$…", ".tmp"); only exact names count.
        return Directory.EnumerateFiles(dir, "events-*.jsonl")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^events-\d{4}-\d{2}\.jsonl$"))
            .OrderBy(f => f, StringComparer.Ordinal);
    }
}

internal static class AtomicFile
{
    /// Write beside the target, then rename over it, so a sync service or the
    /// other device never picks up half a file.
    public static void WriteAllText(string path, string contents)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(contents);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
