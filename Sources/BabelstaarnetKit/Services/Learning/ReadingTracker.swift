import Foundation

/// How one word is shown in the bridged line (ReadingPlan.cs on Windows).
enum PlannedHelp: Int, Sendable { case danish = 0, english = 1, probe = 2 }

/// The decision for one bridged line, made when the line opens and only ever
/// gaining help while it is read (LEARNING_POLICY UX-03).
final class ReadingPlan {
    let words: [String]
    private(set) var help: [PlannedHelp]
    private(set) var probe: String?
    let explore: Bool

    private init(words: [String], help: [PlannedHelp], probe: String?, explore: Bool) {
        self.words = words; self.help = help; self.probe = probe; self.explore = explore
    }

    static func create(model: LearnerModel, words: [String], focus: String?, at now: LearningTime, supported: Bool,
                       random: () -> Double, helpsInSession: (String) -> Int = { _ in 0 }) -> ReadingPlan {
        let help: [PlannedHelp] = words.map { w in
            !w.isEmpty && w != focus && helpsInSession(w) < 2 && model.help(w, at: now) == .danish ? .danish : .english
        }
        var plan = help
        var probe: String?, explore = false
        if !supported {
            let candidates = words.filter { !$0.isEmpty && $0 != focus && helpsInSession($0) == 0 }
            if let chosen = model.chooseProbe(candidates, at: now, random: random) {
                probe = chosen.word; explore = chosen.explore
                for i in words.indices where words[i] == chosen.word { plan[i] = .probe }
            }
        }
        return ReadingPlan(words: words, help: plan, probe: probe, explore: explore)
    }

    func help(for word: String) -> PlannedHelp {
        words.firstIndex(of: word).map { help[$0] } ?? .english
    }

    /// The reader asked about a word: it shows its meaning from now on.
    @discardableResult
    func asked(_ word: String) -> Bool {
        for i in words.indices where words[i] == word { help[i] = .english }
        return word == probe
    }

    func outcome(lookedUp: Set<String>, at: LearningTime, features: SentenceFeatures) -> LearningEvent? {
        guard let probe else { return nil }
        return LearningEvent(at: at, kind: .probeOutcome, word: probe, success: !lookedUp.contains(probe), features: features, explore: explore ? true : nil)
    }
}

/// Pointer samples over one sentence, summarized into SentenceFeatures
/// (PointerSessionRecorder.cs on Windows).
final class PointerSessionRecorder {
    private struct Sample { let x: Double, y: Double, at: LearningTime }
    private var samples: [Sample] = []
    private var hovered = Set<String>()
    private let lineHeight: Double
    private let rightToLeft: Bool
    private var rehovers = 0
    private var firstHover: LearningTime?
    private var lastHovered: String?

    init(lineHeight: Double, rightToLeft: Bool = false) {
        self.lineHeight = lineHeight > 0 ? lineHeight : 1
        self.rightToLeft = rightToLeft
    }

    func move(x: Double, y: Double, at: LearningTime) {
        if let last = samples.last, at < last.at { return }
        if samples.count >= 20_000 { return }
        samples.append(Sample(x: x, y: y, at: at))
    }

    func hover(_ key: String, at: LearningTime) {
        guard !key.isEmpty else { return }
        if firstHover == nil { firstHover = at }
        if !hovered.insert(key).inserted && lastHovered != key { rehovers += 1 }
        lastHovered = key
    }

    func finish(wordCount: Int, expectedUnknown: Int, leftByScroll: Bool) -> SentenceFeatures {
        var dwell = 0.0, travelled = 0.0, forward = 0.0
        var regressions = 0
        if samples.count > 1 {
            dwell = samples[samples.count - 1].at.seconds(since: samples[0].at)
            let direction: Double = rightToLeft ? -1 : 1
            var wasBack = false
            for i in 1..<samples.count {
                let dx = samples[i].x - samples[i - 1].x, dy = samples[i].y - samples[i - 1].y
                travelled += (dx * dx + dy * dy).squareRoot()
                let along = dx * direction
                if along > 0 { forward += along }
                let back = along < -lineHeight / 4
                if back && !wasBack { regressions += 1 }
                wasBack = back || (wasBack && along <= 0)
            }
        }
        var exitSpeed = 0.0
        if samples.count > 1 {
            let end = samples[samples.count - 1].at
            var start = samples.count - 1
            while start > 0 && end.seconds(since: samples[start - 1].at) <= 0.25 { start -= 1 }
            let seconds = end.seconds(since: samples[start].at)
            var distance = 0.0
            if start + 1 < samples.count {
                for i in (start + 1)..<samples.count {
                    let dx = samples[i].x - samples[i - 1].x, dy = samples[i].y - samples[i - 1].y
                    distance += (dx * dx + dy * dy).squareRoot()
                }
            }
            exitSpeed = seconds > 0 ? distance / lineHeight / seconds : 0
        }
        var result = SentenceFeatures()
        result.dwellSeconds = max(0, dwell)
        result.wordCount = max(0, wordCount)
        result.expectedUnknown = min(max(expectedUnknown, 0), max(0, wordCount))
        result.hoveredWords = hovered.count
        result.rehovers = rehovers
        result.forwardShare = travelled > 0 ? min(max(forward / travelled, 0), 1) : 0
        result.regressions = regressions
        result.meanSpeed = dwell > 0 ? travelled / lineHeight / dwell : 0
        result.exitSpeed = exitSpeed
        result.leftByScroll = leftByScroll
        if let h = firstHover, let s = samples.first?.at { result.firstHoverLatency = max(0, h.seconds(since: s)) }
        samples.removeAll(); hovered.removeAll(); rehovers = 0; firstHover = nil; lastHovered = nil
        return result
    }
}

/// Follows the reader through bridged lines and records what happens
/// (ReadingTracker.cs on Windows): a new line closes the previous one and
/// gets its plan, each first lookup in a line is a Hover, and closing a line
/// records the probe outcome and the sentence session.
final class ReadingTracker {
    private static let helpWindow: Double = 600

    private let profile: LearningProfile
    private let supported: () -> Bool
    private let random: () -> Double
    private var helps: [String: [LearningTime]] = [:]
    private var lookedUp = Set<String>()
    private var recorder: PointerSessionRecorder?
    private var line: String?
    private var words: [String] = []
    private var expectedUnknown = 0
    private(set) var plan: ReadingPlan?

    init(profile: LearningProfile, supported: @escaping () -> Bool, random: @escaping () -> Double = { Double.random(in: 0..<1) }) {
        self.profile = profile; self.supported = supported; self.random = random
    }

    func focus(line text: String, words lineWords: [String], focus: String, lineHeight: Double, at now: LearningTime) {
        guard !focus.isEmpty else { return }
        if line != text {
            close(at: now)
            line = text
            words = lineWords
            let created = ReadingPlan.create(model: profile.model, words: words, focus: focus, at: now, supported: supported(),
                                             random: random, helpsInSession: { [helps] w in
                                                 (helps[w] ?? []).filter { at in now.seconds(since: at) < Self.helpWindow }.count
                                             })
            plan = created
            expectedUnknown = words.filter { created.help(for: $0) != .danish }.count
            recorder = PointerSessionRecorder(lineHeight: lineHeight)
        } else {
            plan?.asked(focus)
        }
        if lookedUp.insert(focus).inserted {
            var list = (helps[focus] ?? []).filter { now.seconds(since: $0) < Self.helpWindow }
            list.append(now)
            helps[focus] = list
            if helps.count > 512 { helps = helps.filter { entry in entry.value.contains { at in now.seconds(since: at) < Self.helpWindow } } }
            profile.record(LearningEvent(at: now, kind: .hover, word: focus, context: ContextHash.of(text)))
        }
        recorder?.hover(focus, at: now)
    }

    func move(x: Double, y: Double, at now: LearningTime) { recorder?.move(x: x, y: y, at: now) }

    func close(at now: LearningTime, leftByScroll: Bool = false) {
        guard let plan, let recorder, let line else { return }
        let features = recorder.finish(wordCount: words.count, expectedUnknown: expectedUnknown, leftByScroll: leftByScroll)
        if let outcome = plan.outcome(lookedUp: lookedUp, at: now, features: features) { profile.record(outcome) }
        var skipped: [String] = []
        for w in words where !w.isEmpty && !lookedUp.contains(w) && !skipped.contains(w) { skipped.append(w) }
        profile.record(LearningEvent(at: now, kind: .sentenceSession, context: ContextHash.of(line), features: features, skipped: skipped))
        self.plan = nil; self.recorder = nil; self.line = nil; words = []; lookedUp.removeAll()
    }

    func sentenceHelp(at now: LearningTime) {
        guard let line else { return }
        profile.record(LearningEvent(at: now, kind: .sentenceHelp, context: ContextHash.of(line)))
    }

    func resetSession() { helps.removeAll() }
}

/// The Level 0–5 vocabulary as seed events, once per device (LegacyImport.cs
/// on Windows): Knew and remembered reviews carry over; levels reached by
/// meeting words carry nothing.
enum LegacyImport {
    static func events(_ entries: [LearnerWordProgress], now: LearningTime) -> [LearningEvent] {
        var events: [LearningEvent] = []
        for e in entries.sorted(by: { $0.word.utf8.lexicographicallyPrecedes($1.word.utf8) }) where !e.word.isEmpty {
            let reviewed = LearningTime(e.lastReviewedAt ?? e.lastSeen)
            let confirmed = e.knownConfirmationCount > 0 || e.lastReviewedAt != nil
            if e.knowledgeLevel >= 4 && confirmed {
                if e.knowledgeLevel >= 5 { events.append(LearningEvent(at: reviewed.adding(seconds: -86400), kind: .known, word: e.word)) }
                events.append(LearningEvent(at: reviewed, kind: .known, word: e.word))
            } else if e.knowledgeLevel == 0 && e.moreEnglishCount > 0, let at = e.lastReviewedAt {
                events.append(LearningEvent(at: LearningTime(at), kind: .unknown, word: e.word))
            }
        }
        _ = now
        events.sort { a, b in a.at != b.at ? a.at < b.at : (a.word ?? "").utf8.lexicographicallyPrecedes((b.word ?? "").utf8) }
        return events
    }
}
