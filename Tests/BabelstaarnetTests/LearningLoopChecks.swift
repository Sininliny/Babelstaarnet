import BabelPolicy
import Foundation
@testable import BabelCore
@testable import BabelstaarnetKit
@testable import LanguageDanish

/// The Mac side of the learning loop: the event format shared with Windows,
/// the replayed model against the C# reference, the profile folder, the
/// reading tracker and the vocabulary store once a profile is attached.
@main
enum LearningLoopChecks {
    static func main() throws {
        var count = 0
        func check(_ value: Bool, _ message: String) { precondition(value, message); count += 1 }

        // Times as .NET writes them, both ways.
        let nine = LearningTime(iso8601: "2026-12-20T09:00:00.5+00:00")
        check(nine?.ticks == 17_977_572_005_000_000, "A .NET time parses to the same ticks.")
        check(LearningTime(iso8601: "2026-12-20T10:00:00.5000000+01:00") == nine && LearningTime(iso8601: "2026-12-20T09:00:00.5Z") == nine, "Offsets and Z parse to the same moment.")
        check(nine?.iso8601 == "2026-12-20T09:00:00.5000000+00:00" && LearningTime(iso8601: "1999-02-28T23:59:59+00:00")?.iso8601 == "1999-02-28T23:59:59+00:00", "Times are written as .NET writes them.")
        check(LearningTime(iso8601: "2026-13-01T00:00:00Z") == nil && LearningTime(iso8601: "yesterday") == nil, "Damaged times are refused.")
        check(ContextHash.of("Jeg  SER et\tHus.") == "a857aa3bd95a2e02", "The context fingerprint matches Windows.")

        // The whole model, replayed from events the Windows client wrote.
        let shared = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared")
        let root = try JSONSerialization.jsonObject(with: Data(contentsOf: shared.appendingPathComponent("learner-model.json"))) as! [String: Any]
        let replay = root["replay"] as! [String: Any]
        let structural = Set(replay["structural"] as! [String])
        let ranks = replay["ranks"] as! [String: Int]
        let model = LearnerModel(structural: { structural.contains($0) }, rank: { ranks[$0] })
        let decoder = JSONDecoder()
        for line in replay["events"] as! [String] {
            model.apply(try decoder.decode(LearningEvent.self, from: Data(line.utf8)))
        }
        func near(_ expected: Any?, _ actual: Double) -> Bool {
            guard let e = (expected as? NSNumber)?.doubleValue else { return actual.isNaN }
            return abs(e - actual) <= 1e-9 * max(1, abs(actual))
        }
        let end = LearningTime(ticks: Int64(((replay["at"] as! NSNumber).doubleValue * 1e7).rounded()))
        check(near(replay["ability"], model.ability) && near(replay["margin"], model.margin), "Replayed ability and margin match Windows.")
        for (word, value) in replay["words"] as! [String: [String: Any]] {
            check(model.help(word, at: end).rawValue == value["help"] as! Int, "Replayed help for \(word) matches Windows.")
            check(model.level(word, at: end) == value["level"] as! Int, "Replayed level for \(word) matches Windows.")
            check(near(value["due"], model.reviewDue(word, at: end).seconds), "Replayed review date for \(word) matches Windows.")
        }

        // Looking a word up is never progress (I2).
        let t0 = LearningTime(iso8601: "2026-12-20T09:00:00Z")!
        let lookups = LearnerModel()
        for day in 0..<30 {
            let at = t0.adding(seconds: Double(day) * 86400)
            var hover = LearningEvent(at: at, kind: .hover, word: "kat"); hover.device = "device-check1"; hover.sequence = Int64(day * 2 + 1)
            lookups.apply(hover)
            var features = SentenceFeatures(); features.wordCount = 8; features.dwellSeconds = 4; features.forwardShare = 0.9; features.meanSpeed = 0.6; features.hoveredWords = 1
            var session = LearningEvent(at: at.adding(seconds: 5), kind: .sentenceSession, features: features, skipped: []); session.device = "device-check1"; session.sequence = Int64(day * 2 + 2)
            lookups.apply(session)
        }
        check(lookups.help("kat", at: t0.adding(seconds: 30 * 86400)) == .english, "A word looked up every day for a month is still helped.")

        // Two devices sharing one folder, each event applied once.
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("learning-loop-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: directory) }
        let sharedRoot = directory.appendingPathComponent("shared")
        let first = try LearningProfile.open(sharedRoot: sharedRoot, localState: directory.appendingPathComponent("a"), deviceName: "first", now: t0)
        first.record(LearningEvent(at: t0, kind: .known, word: "hus"))
        check(first.eventCount == 1 && first.model.help("hus", at: t0) == .danish, "A recorded event is applied once on its own device.")
        let second = try LearningProfile.open(sharedRoot: sharedRoot, localState: directory.appendingPathComponent("b"), deviceName: "second", now: t0)
        check(second.deviceId != first.deviceId && second.model.help("hus", at: t0) == .danish, "A second device rebuilds the model from the shared folder.")
        second.record(LearningEvent(at: t0.adding(seconds: 1), kind: .unknown, word: "kat"))
        // Recording stays off the folder: the other device's event arrives only through sync.
        first.record(LearningEvent(at: t0.adding(seconds: 2), kind: .hover, word: "hus"))
        check(first.eventCount == 2, "Recording does not walk the shared folder.")
        check(first.sync() && first.eventCount == 3 && !first.sync(), "Sync applies another device's events once, and never this device's own again.")
        let reopened = try LearningProfile.open(sharedRoot: sharedRoot, localState: directory.appendingPathComponent("a"), deviceName: "first", now: t0)
        reopened.record(LearningEvent(at: t0.adding(seconds: 3), kind: .known, word: "bil"))
        check(reopened.deviceId == first.deviceId && reopened.eventCount == 4 && reopened.history.last?.sequence == 3 && !reopened.sync(), "Reopening keeps the device id and continues its sequence.")
        let written = try String(contentsOf: ProfileFolder(root: sharedRoot, deviceId: first.deviceId)!.eventFile(at: t0), encoding: .utf8)
        let firstLine = try JSONSerialization.jsonObject(with: Data(written.split(separator: "\n")[0].utf8)) as! [String: Any]
        check(firstLine["t"] as? String == "2026-12-20T09:00:00+00:00", "Event times are written as .NET writes them.")
        check(firstLine["k"] as? Int == 2 && firstLine["n"] as? Int == 1 && firstLine["v"] as? Int == 1, "Event kind, sequence and version use the shared keys.")
        check(firstLine["d"] as? String == first.deviceId && firstLine["w"] as? String == "hus", "Event device and word use the shared keys.")

        // The reading tracker turns a line into a lookup, an outcome and a session.
        let reading = try LearningProfile.open(sharedRoot: directory.appendingPathComponent("reading"), localState: directory.appendingPathComponent("a"), deviceName: "first", now: t0)
        reading.record(LearningEvent(at: t0.adding(seconds: -8 * 86400), kind: .known, word: "hus"))
        let tracker = ReadingTracker(profile: reading, supported: { false }, random: { 0.5 })
        tracker.focus(line: "Jeg ser et hus", words: ["jeg", "ser", "et", "hus"], focus: "ser", lineHeight: 20, at: t0)
        check(tracker.plan?.help(for: "ser") == .english, "A looked-up word shows its help.")
        tracker.move(x: 10, y: 10, at: t0.adding(seconds: 1))
        tracker.focus(line: "Jeg ser et hus", words: ["jeg", "ser", "et", "hus"], focus: "ser", lineHeight: 20, at: t0.adding(seconds: 2))
        check(reading.eventCount == 2, "The first lookup in a line is recorded once.")
        tracker.focus(line: "En ny linje", words: ["en", "ny", "linje"], focus: "ny", lineHeight: 20, at: t0.adding(seconds: 6))
        let session = reading.history.first { $0.kind == .sentenceSession }
        check(session?.skipped == ["jeg", "et", "hus"], "Closing a line records the words not looked up.")
        tracker.sentenceHelp(at: t0.adding(seconds: 7))
        check(reading.history.last?.kind == .sentenceHelp, "Sentence help is recorded.")

        // The vocabulary store with a profile attached.
        let suiteName = "LearningLoopChecks.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suiteName)!
        defer { defaults.removePersistentDomain(forName: suiteName) }
        let now = Date()
        let legacy = LearnerProfileStore(language: .danish, defaults: defaults, storageKey: "test.words")
        legacy.recordKnown(for: "æble", at: now.addingTimeInterval(-3 * 86400))
        legacy.recordKnown(for: "æble", at: now.addingTimeInterval(-2 * 86400))
        legacy.flushPersistence()
        let store = LearnerProfileStore(language: .danish, defaults: defaults, storageKey: "test.words")
        let profile = try LearningProfile.open(sharedRoot: directory.appendingPathComponent("store"), localState: directory.appendingPathComponent("a"), deviceName: "first", now: LearningTime(now),
                                               structural: { SourceLanguage.danish.structuralWords.contains($0) })
        let marker = directory.appendingPathComponent("a").appendingPathComponent("legacy-imported")
        store.attachLearning(profile, marker: marker, at: now)
        let seeded = profile.eventCount
        check(seeded > 0 && FileManager.default.fileExists(atPath: marker.path) && store.progress(for: "æble").effectiveKnowledgeLevel() >= 4, "A well known legacy word arrives in the model as Danish.")
        let again = LearnerProfileStore(language: .danish, defaults: defaults, storageKey: "test.words")
        again.attachLearning(profile, marker: marker, at: now)
        check(profile.eventCount == seeded, "The legacy import runs only once per device.")
        for day in 0..<10 { store.recordEncounter(for: "bil", context: "Bilen kører \(day).", at: now.addingTimeInterval(Double(day) * 86400)) }
        check(store.progress(for: "bil").effectiveKnowledgeLevel() <= 2, "Meeting a word does not raise it once a profile is attached.")
        store.recordKnown(for: "bil", at: now)
        check(store.isFamiliar("bil") && profile.history.last?.kind == .known, "Marking a word known records a Known event.")
        // An unseen word is due at the asked time, rounded to the shared
        // 100 ns tick, which can land a fraction after the Date it came from.
        let asked = Date()
        check(store.reviewDue(forKey: "bil") != nil && store.reviewDue(forKey: "vej", at: asked)!.timeIntervalSince(asked) <= 1e-6, "Review dates come from the model.")
        store.reset()
        check(profile.model.words.isEmpty && store.progress(for: "æble").effectiveKnowledgeLevel() == 0, "Reset clears the model.")

        print("Passed \(count) learning loop checks.")
    }
}
