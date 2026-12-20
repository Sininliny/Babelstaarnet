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
- **Recording stays off the folder.** Each first lookup in a line records an
  event, so recording applies its own event in memory and appends one line
  without forcing it to disk or rereading the folder. Other devices' events
  are read every 30 seconds (Windows timer; on Mac while recording). An app
  crash loses nothing; power loss can drop the last few lines, which a torn
  last line already tolerates.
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

`Profile/Models/LearnerModel` is rebuilt from the events above. It has a
prior and two layers.

- **Prior**: the chance the reader knows a word before there is any evidence
  about it, σ(ability − 1.5·ln(frequency rank)). The rank comes from the
  language pack (none ships yet; without one every word starts unknown, as
  before). Ability is learnt from words met for the first time, which the
  model did not choose: a first-met word is looked up with chance
  trust × (1 − prior). Only 70% of the prior's log-odds count towards
  confirmation: a rank list is one curve for the whole language, a reader's
  own curve is flatter, and taken at face value the prior is overconfident on
  the common words probes are most often spent on. Research finds frequency × learner level the strongest
  single predictor of which words a learner knows. Very likely words start as
  probe candidates; the prior alone never puts a word back in Danish.
- **Behaviour layer** (`SkipReliabilityModel`): for a sentence session, the
  chance that this reader would have hovered a word there had it been unknown.
  Its labels are words the reader looked up between an hour and a week
  earlier, which are almost certainly still unknown: when one comes up again,
  was it looked up again? That label is unbiased in both directions, so the
  layer learns both how this reader's pointer looks when giving up and how
  diligent the reader is overall. Lookup counts in the sentence itself are not
  features, because they would leak the label. It is an online Bayesian
  logistic regression around hand-set weights (an extended Kalman filter): it
  keeps how uncertain each weight is, so early examples move it a lot and later
  ones little, and a little uncertainty is added back per example so it can
  follow changing habits. A constant step size kept reacting to the last few
  dozen examples, and noisy trust means overconfident probes. Until it has 40 or so examples
  its output is blended with a cautious 0.3. A sentence over which the pointer
  sat still with no lookup (mean speed under 0.1 line-heights a second) counts
  for nothing: the reader was not using the pointer to read it.
- **Word layer** (`WordMemory`): a half-life per word. A lookup shortens it;
  a skip lengthens it in proportion to trust, but skips alone stop at a probe
  candidate. A word goes back to Danish only through Knew, a remembered
  review, or quiet probes: each passed probe adds `-ln(1 - trust)` of
  evidence, and a word is confirmed once prior and evidence together reach
  90% (between 0.5 and 2.2 nats; 1.6 when the rank is unknown). A reader who
  rarely looks words up therefore needs passes on several separate days. A
  failed probe or a lookup resets the evidence, and a lookup always ends
  confirmation: a word looked up while shown in Danish goes back at once.
  A sentence holds one probe, so `ChooseProbe` spends it where a pass would
  count (not on a word passed in the last 20 hours) and on the candidate
  nearest confirmation, which turns the same passes into confirmed words
  sooner.

## Learning loop

One loop, one state. Events are the only record; `LearnerModel` rebuilt from
them is the only judge of what the reader knows; `ReadingPlan` is the only
place that turns it into what the reader sees. The Word Book's familiarity
(`LearnerModel.Level`, 0–5) and review schedule (`ReviewDue`: when recall
falls to 90%) are views of the same model and are never written back. The
reader simulation plans its lines with `ReadingPlan` too, so what it checks is
the code that ships. Its invariants, each checked in
`Tests/CoreChecks/LearningLoopChecks.cs`:

- Looking a word up is never progress. Skips alone stop at a probe candidate;
  only Knew, a remembered review or passed probes confirm.
- Every Danish word is a test: one looked up goes back at once.
- A word looked up in the last day is never the probe (`LookupRest`): its
  meaning was just on screen.
- A plan is made when the line opens and only ever gains help: the focus word
  always has its meaning, full support has no probe, a word asked about twice
  in ten minutes is not challenged, and asking about the probe fails it.
- `SentenceHelp` (whole-sentence meaning) is recorded and changes no word.
- `PrecisionCalibration` raises the evidence confirmation needs (up to 2.5×)
  when recent Danish words are looked up more than 10% of the time even on an
  optimistic reading, and lets it fall back slowly once they are not. In the
  simulation it never has to act; it is a safety net for real readers.
- `LegacyImport` turns an old Level vocabulary into seed events once per
  device: Knew and remembered reviews carry over, saved words stay saved, and
  Levels reached by meeting words carry nothing.

**In the Windows app.** `LearningProfile` holds the profile folder
(`learning-profile` beside the vocabulary; the device id and the one-time
import marker live in `learning-device`, which a sync service should not
share) and is the only writer: every event goes through `Record`, and
`Sync` (every 30 seconds and after each write) applies new events from any
device exactly once. `ReadingTracker` follows the hover loop: settling on a
word in a new line closes the previous line (probe outcome, then the sentence
session with every word not looked up) and makes the new line's plan; each
first lookup in a line is a `Hover`. Lines also close when reading pauses or
is turned off. With a profile attached, `VocabularyStore` reads familiarity,
"leave in Danish" and review dates from the model, records Knew, More English,
reviews, saves and Reset as events, and stops raising Levels when words are
met; `vocabulary.json` is still written, so an older version keeps working.
If the profile folder cannot be opened the app falls back to the Level rules.
The bridge follows the open line's plan alone (`BridgePresentation`'s `plan`).

**In the Mac app.** `Sources/BabelstaarnetKit/Services/Learning` is the
same loop in Swift: the event format (read and written exactly as Windows
does, times included), the profile folder and replay, `ReadingPlan`,
`ReadingTracker` and `LegacyImport`. `LearnerModel.swift` keeps the per-word
state and calls the shared C arithmetic (`Shared/BabelPolicy/LearnerModel.c`)
in the same order as the C# model; `Tests/Shared/learner-model.json` carries
an event stream written by the C# model with its results, and the Mac checks
replay it. `LearnerProfileStore` hands its words over once
(`learning-device/legacy-imported` marks it), then reads levels and review
dates from the model and records Knew, More English, reviews, imports and
Reset as events; meeting a word no longer raises it. The overlay asks the open
line's plan which words stay Danish. The profile lives beside the news data
(`learning-profile`), not yet in a sync folder.

**Measuring it on real reading.** `ChooseProbe` gives one probe in twenty to a
word picked at random (met before, not Danish, not looked up in three days),
marked `Explore` in its event, so the model also hears about words it would not
have picked. Every Danish word in an opened bridged line is a probe as well:
`ModelTally.DanishPrecision` estimates, per word occurrence, the share of
Danish words the reader really knows (lookups divided by the summed trust).
Read it at the end of the recording period.

`dotnet run --project Tests/CoreChecks -- --simulate` replays a month by three
synthetic readers (careful, lazy, gives up on hard sentences), with and without
frequency ranks. They learn a word from one look at its meaning one time in
ten, close to what studies of reading for meaning find, forget unused words,
and read one sentence in ten with the pointer parked. `SIM_SEEDS=30` runs more
seeds; the last column is how far the trust put on each probe is from the
synthetic reader's real lookup chance (RMS). `SIM_TRACE=Lazy:10` prints one run day by day and `SIM_TRACE=Lazy:bad`
prints every day below 85%. The tuning targets (at least 90% of Danish words
really known on every day, a careful reader gets 20 words back within about a
week, giving up earns no trust) are checked in
`Tests/CoreChecks/SimulationChecks.cs`. These readers are caricatures; the
recording mode supplies real behaviour.
