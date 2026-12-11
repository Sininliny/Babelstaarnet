# Learning profile folder and sync

The learning profile (behaviour events, the behaviour model and everything
derived from them) lives in one folder the reader chooses. It can sit inside
OneDrive or any other file-sync service, so the same profile follows the
reader between their computers. The code is in
`Windows/Babelstaarnet.Core/Profile`.

## Layout

```
profile.json                          folder format marker
devices/{device}/device.json          device name and first-seen time
devices/{device}/events-YYYY-MM.jsonl append-only events, one JSON per line
devices/{device}/model.json           that device's latest model snapshot
```

## Rules that keep two devices consistent

- **A device writes only its own folder.** No file is ever changed by two
  devices, so a sync service has nothing to conflict on.
- **Events are the source of truth.** Word state and model weights are
  replayed from every device's events in one order (time, then device id,
  then sequence). Events that sync in late trigger a full replay, so both
  devices end in the same state.
- **Derived state stays local.** Caches are kept in local app data, outside the
  sync folder, and can always be rebuilt. A model snapshot in the sync folder
  is used only if it was built from exactly the events the device holds.
- **Partial and foreign files are harmless.** A line without its newline waits
  for the rest; damaged lines are skipped; conflict copies and temporary files
  (anything not named exactly `events-YYYY-MM.jsonl`) are ignored; files not
  yet downloaded are retried on the next read. Whole-file writes go to a
  temporary file first and are then renamed into place.
- **The device id is local.** It is stored in local app data, so copying the
  folder to another computer does not merge two devices into one.
- **No databases in the sync folder.** SQLite and similar files corrupt when a
  sync service copies them mid-write.

## Privacy

Raw pointer samples stay on the device that recorded them: in local app data,
outside the synced folder, deleted after 14 days (`RawTraceStore`). A sentence session is stored as a few
numbers (dwell time, forward share, regressions, speed, hover counts), and
sentences only as a short one-way fingerprint. Putting the folder in a cloud
sync service uploads these summaries to that service, which the reader
chooses by picking the folder; reading itself still sends nothing anywhere.

## Learner model

`Profile/Models/LearnerModel` is rebuilt from the events above and has two
layers.

- **Behaviour layer** (`SkipReliabilityModel`): for a sentence session, the
  chance that this reader would have hovered a word there had it been unknown.
  Its labels are words the reader looked up between an hour and a week
  earlier, which are almost certainly still unknown: when one comes up again,
  was it looked up again? That label is unbiased in both directions, so the
  layer learns both how this reader's pointer looks when giving up and how
  diligent the reader is overall. Lookup counts in the sentence itself are not
  features, because they would leak the label. Until it has 40 or so examples
  its output is blended with a cautious 0.3.
- **Word layer** (`WordMemory`): a half-life per word. A lookup shortens it;
  a skip lengthens it in proportion to the behaviour layer's trust, but skips
  alone stop at a probe candidate. A word goes back to Danish only through
  Knew, a remembered review, or quiet probes: each passed probe adds
  `-ln(1 - trust)` of evidence, and a word is confirmed once that reaches what
  one pass by a careful, engaged reader gives. A reader who rarely looks words
  up therefore needs passes on several separate days. A failed probe or a
  lookup resets the evidence.

`dotnet run --project Tests/CoreChecks -- --simulate` replays a month by three
synthetic readers (careful, lazy, gives up on hard sentences); `SIM_SEEDS=30`
runs more seeds and `SIM_TRACE=Lazy:10` prints one run day by day. The
tuning targets (at least 90% of Danish words really known on every day, a
careful reader gets 20 words back within a week, giving up earns no trust)
are checked in `Tests/CoreChecks/SimulationChecks.cs`. These readers are
caricatures; the recording mode supplies real behaviour.
