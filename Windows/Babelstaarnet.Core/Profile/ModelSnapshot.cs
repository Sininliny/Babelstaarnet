using System.Text.Json;

namespace Babelstaarnet.Core.Profile;

/// A device's latest trained weights, saved so a start-up does not have to
/// retrain from every event. The weights are a cache of the events: a snapshot
/// is used only when it was built from exactly the events this device now
/// holds, and any device can rebuild it, so the two devices never have to
/// merge weights, only events.
public sealed record ModelSnapshot
{
    public int Format { get; init; } = 1;
    public string Model { get; init; } = "";
    public int ModelVersion { get; init; }
    /// Number of events and the last one in replay order when it was built.
    public int EventCount { get; init; }
    public EventId? LastEvent { get; init; }
    public DateTimeOffset BuiltAt { get; init; }
    public Dictionary<string, double> Weights { get; init; } = [];

    public bool Matches(string model, int version, IReadOnlyList<LearningEvent> history) =>
        Model == model && ModelVersion == version && EventCount == history.Count &&
        (history.Count == 0 ? LastEvent is null : LastEvent == history[^1].Id);

    public static void Save(ProfileFolder folder, ModelSnapshot snapshot) =>
        AtomicFile.WriteAllText(folder.ModelFile(folder.DeviceId), JsonSerializer.Serialize(snapshot));

    /// The newest usable snapshot from any device, which lets a second device
    /// start from the first one's training when their events agree.
    public static ModelSnapshot? Best(ProfileFolder folder, string model, int version, IReadOnlyList<LearningEvent> history)
    {
        ModelSnapshot? best = null;
        foreach (var device in folder.Devices())
        {
            string file = folder.ModelFile(device);
            if (!File.Exists(file)) continue;
            try
            {
                var s = JsonSerializer.Deserialize<ModelSnapshot>(File.ReadAllText(file));
                if (s is not null && s.Matches(model, version, history) && (best is null || s.BuiltAt > best.BuiltAt)) best = s;
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return best;
    }
}
