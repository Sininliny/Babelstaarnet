namespace Babelstaarnet.Core.Profile;

/// Turns a vocabulary file kept by the Level 0–5 system into seed events, once,
/// so moving to the event profile keeps every word the reader had confirmed
/// and every word in their Word Book.
///
/// Only the evidence the old system really had is carried over. Knew and a
/// remembered review are strong evidence and become <see cref="LearningEventKind.Known"/>;
/// a Level reached by meeting a word, which counted lookups as progress,
/// carries nothing, so such a word starts like any other met word.
///
/// Each device keeps its own old vocabulary file, so each device imports its
/// own: append the returned drafts with that device's <see cref="EventLogWriter"/>.
public static class LegacyImport
{
    public static List<LearningEvent> Events(IEnumerable<VocabularyEntry> entries, DateTimeOffset now)
    {
        var events = new List<LearningEvent>();
        foreach (var e in entries.Where(e => e.Key.Length > 0).OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var reviewed = e.ReviewedAt ?? (e.LastSeen == default ? now : e.LastSeen);
            if (e.Saved) events.Add(new LearningEvent { At = e.SavedAt == default ? reviewed : e.SavedAt, Kind = LearningEventKind.Saved, Word = e.Key });
            if (!e.Tracked) continue;
            bool confirmed = e.KnownConfirmationCount > 0 || e.ReviewedAt is not null;
            if (e.Level >= 4 && confirmed)
            {
                // Level 5 came from Knew again on a later day: two Known
                // events a day apart give the longer half-life it earned.
                if (e.Level >= 5) events.Add(new LearningEvent { At = reviewed.AddDays(-1), Kind = LearningEventKind.Known, Word = e.Key });
                events.Add(new LearningEvent { At = reviewed, Kind = LearningEventKind.Known, Word = e.Key });
            }
            else if (e.Level == 0 && e.MoreEnglishCount > 0 && e.ReviewedAt is { } at)
                events.Add(new LearningEvent { At = at, Kind = LearningEventKind.Unknown, Word = e.Key });
        }
        events.Sort((a, b) => a.At.UtcTicks != b.At.UtcTicks ? a.At.UtcTicks.CompareTo(b.At.UtcTicks) : string.CompareOrdinal(a.Word, b.Word));
        return events;
    }
}
