using Babelstaarnet.Core.Profile.Models;

namespace Babelstaarnet.Core.Profile;

/// The learner model with its storage: one profile folder (which may sit in
/// a sync service), this device's event log in it, and the model rebuilt from
/// every device's events. All writes go through <see cref="Record"/>, and all
/// reads of the folder through <see cref="Sync"/>, so an event is applied
/// exactly once whichever device wrote it.
///
/// Recording is on the reading path (every first lookup in a line), so it
/// applies its own event in memory and never walks the folder: other devices'
/// events arrive through <see cref="Sync"/>, which the app runs on a timer.
public sealed class LearningProfile
{
    private readonly ProfileFolder folder;
    private readonly EventLogWriter writer;
    private readonly EventLogReader reader;
    private readonly ProfileReplay replay;
    private readonly object gate = new();

    public LearnerModel Model { get; }
    public string DeviceId => folder.DeviceId;
    /// A newer app version wrote this folder: reading works, recording does not.
    public bool ReadOnly { get; }
    /// Raised after events from any device were applied.
    public event Action? Changed;

    private LearningProfile(ProfileFolder folder, LearnerModel model, bool readOnly)
    {
        this.folder = folder; Model = model; ReadOnly = readOnly;
        writer = new EventLogWriter(folder);
        reader = new EventLogReader(folder);
        replay = new ProfileReplay(model);
    }

    /// Opens (or starts) the profile in <paramref name="sharedRoot"/>. The
    /// device id lives in <paramref name="localState"/>, outside any sync folder.
    public static LearningProfile Open(string sharedRoot, string localState, string deviceName, DateTimeOffset now,
        Func<string, bool>? structural = null, Func<string, int?>? rank = null)
    {
        var folder = new ProfileFolder(sharedRoot, ProfileFolder.LocalDeviceId(localState));
        bool readOnly = folder.IsNewerFormat();
        if (!readOnly) folder.Initialize(deviceName, now);
        var profile = new LearningProfile(folder, new LearnerModel(structural, rank), readOnly);
        profile.Sync();
        return profile;
    }

    /// Appends an event recorded on this device and applies it. Returns null
    /// when the folder is read-only.
    public LearningEvent? Record(LearningEvent draft)
    {
        if (ReadOnly) return null;
        LearningEvent written;
        lock (gate)
        {
            written = writer.Append(draft, out string file, out long start, out long end);
            if (!reader.AcceptOwn(written, file, start, end)) return written;
            replay.Add([written]);
        }
        Changed?.Invoke();
        return written;
    }

    /// Appends several events, then applies them together.
    public void RecordAll(IEnumerable<LearningEvent> drafts)
    {
        if (ReadOnly) return;
        var fresh = new List<LearningEvent>();
        lock (gate)
        {
            foreach (var draft in drafts)
            {
                var written = writer.Append(draft, out string file, out long start, out long end);
                if (reader.AcceptOwn(written, file, start, end)) fresh.Add(written);
            }
            if (fresh.Count == 0) return;
            fresh.Sort(LearningEventOrder.Instance);
            replay.Add(fresh);
        }
        Changed?.Invoke();
    }

    /// Reads events that arrived from any device (this one included) and
    /// applies them in the shared order. Returns true when anything changed.
    public bool Sync()
    {
        List<LearningEvent> fresh;
        lock (gate)
        {
            fresh = reader.ReadNew();
            if (fresh.Count == 0) return false;
            replay.Add(fresh);
        }
        Changed?.Invoke();
        return true;
    }

    public int EventCount { get { lock (gate) return replay.History.Count; } }
}
