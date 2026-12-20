import BabelPolicy
import Foundation

/// How much help a word gets in the reading line.
enum WordHelp: Int, Sendable { case english = 0, probe = 1, danish = 2 }

/// The learner model rebuilt from events, as on Windows
/// (Profile/Models/LearnerModel.cs, the reference). The arithmetic is the
/// shared C policy (Shared/BabelPolicy/LearnerModel.c); this class keeps the
/// per-word state and turns each event into the same calls in the same order.
final class LearnerModel {
    private static let relookupMinimum: Double = 3600
    private static let relookupMaximum: Double = 7 * 86400
    private static let defaultProbeTrust = 0.5
    static let likelyPrior = 0.8
    static let explorationShare = 0.05
    private static let explorationRest: Double = 3 * 86400
    static let lookupRest: Double = 86400
    private static let danishThreshold = 0.9

    /// Lookups since a device's last sentence session, in the order they
    /// happened (the order the Windows model walks them in).
    private struct OpenSentence {
        var all: [String] = [], first: [String] = [], wasDanish = 0
        var members = Set<String>()
    }

    private(set) var words: [String: bp_word_memory] = [:]
    private var lastLookup: [String: LearningTime] = [:]
    private var lastHover: [String: LearningTime] = [:]
    private var open: [String: OpenSentence] = [:]
    private var behaviour = bp_behaviour()
    private(set) var ability = bp_starting_ability()
    private var calibration = bp_calibration()
    private let structural: (String) -> Bool
    private let rank: (String) -> Int?

    init(structural: @escaping (String) -> Bool = { _ in false }, rank: @escaping (String) -> Int? = { _ in nil }) {
        self.structural = structural
        self.rank = rank
        bp_behaviour_init(&behaviour)
        bp_calibration_init(&calibration)
    }

    func reset() {
        words.removeAll(); lastLookup.removeAll(); lastHover.removeAll(); open.removeAll()
        bp_behaviour_init(&behaviour)
        ability = bp_starting_ability()
        bp_calibration_init(&calibration)
    }

    var margin: Double { calibration.margin }

    func help(_ word: String, at now: LearningTime) -> WordHelp {
        if var memory = words[word] { return WordHelp(rawValue: Int(bp_memory_help(&memory, now.seconds))) ?? .english }
        if structural(word) { return .danish }
        return (prior(word) ?? 0) >= Self.likelyPrior ? .probe : .english
    }

    /// The 0–5 familiarity the Word Book, news and the shared policy use;
    /// only a view of the model.
    func level(_ word: String, at now: LearningTime) -> Int {
        guard var memory = words[word] else { return structural(word) ? 4 : 0 }
        return Int(bp_memory_level(&memory, now.seconds))
    }

    /// When recall falls to 90%; now for a word with no evidence.
    func reviewDue(_ word: String, at now: LearningTime) -> LearningTime {
        guard var memory = words[word] else { return now }
        let due = bp_memory_due(&memory, Self.danishThreshold)
        return due.isNaN ? now : LearningTime(ticks: Int64((due * Double(LearningTime.ticksPerSecond)).rounded()))
    }

    func prior(_ word: String) -> Double? {
        guard let r = rank(word), r > 0 else { return nil }
        return bp_prior(ability, Int32(clamping: r))
    }

    func trust(_ features: SentenceFeatures) -> Double {
        if bp_behaviour_parked(Int32(clamping: features.hoveredWords), features.meanSpeed) != 0 { return 0 }
        let x = self.features(features)
        return bp_behaviour_trust(&behaviour, x)
    }

    private func features(_ f: SentenceFeatures) -> [Double] {
        var x = [Double](repeating: 0, count: Int(BP_BEHAVIOUR_FEATURES))
        bp_behaviour_features(&behaviour, Int32(clamping: f.wordCount), Int32(clamping: f.expectedUnknown), f.dwellSeconds, f.exitSpeed,
                              f.forwardShare, Int32(clamping: f.regressions), f.leftByScroll ? 1 : 0, &x)
        return x
    }

    func requiredEvidence(_ word: String) -> Double {
        bp_required_evidence(prior(word) ?? .nan) * calibration.margin
    }

    private func recentlyLookedUp(_ word: String, at now: LearningTime, rest: Double) -> Bool {
        guard let at = lastHover[word] else { return false }
        return now.seconds(since: at) < rest
    }

    /// The word, if any, left in Danish as a sentence's quiet probe (see
    /// LearnerModel.ChooseProbe on Windows). `random` returns values in [0, 1).
    func chooseProbe(_ sentence: [String], at now: LearningTime, random: () -> Double) -> (word: String, explore: Bool)? {
        if random() < Self.explorationShare {
            var pool: [String] = []
            for w in sentence where !w.isEmpty && !structural(w) && !pool.contains(w) {
                guard var memory = words[w], bp_memory_help(&memory, now.seconds) != 2,
                      !recentlyLookedUp(w, at: now, rest: Self.explorationRest) else { continue }
                pool.append(w)
            }
            if !pool.isEmpty { return (pool[min(pool.count - 1, Int(random() * Double(pool.count)))], true) }
        }
        var best: String?
        var bestCounts = false, bestRemaining = 0.0
        for w in sentence {
            guard !w.isEmpty, help(w, at: now) == .probe, !recentlyLookedUp(w, at: now, rest: Self.lookupRest) else { continue }
            let required = requiredEvidence(w)
            var counts = true, remaining = required
            if var memory = words[w] {
                counts = bp_memory_pass_counts(&memory, now.seconds) != 0
                remaining = max(0, required - memory.probe_evidence)
            }
            if best == nil || (counts && !bestCounts) || (counts == bestCounts && remaining < bestRemaining - 1e-9) {
                best = w; bestCounts = counts; bestRemaining = remaining
            }
        }
        return best.map { ($0, false) }
    }

    private func memory(_ word: String, at: LearningTime) -> bp_word_memory {
        if let existing = words[word] { return existing }
        var created = bp_word_memory()
        let start: Int32 = structural(word) ? 2 : (prior(word) ?? 0) >= Self.likelyPrior ? 1 : 0
        bp_memory_init(&created, start, at.seconds)
        words[word] = created
        return created
    }

    private func update(_ word: String, at: LearningTime, _ change: (inout bp_word_memory) -> Void) {
        var m = memory(word, at: at)
        change(&m)
        words[word] = m
    }

    func apply(_ e: LearningEvent) {
        guard let kind = e.kind else { return }
        let t = e.at.seconds
        switch kind {
        case .hover:
            guard let w = e.word else { return }
            var sentence = open[e.device] ?? OpenSentence()
            if sentence.members.insert(w).inserted {
                sentence.all.append(w)
                if words[w] == nil && !structural(w) { sentence.first.append(w) }
                if help(w, at: e.at) == .danish { sentence.wasDanish += 1 }
            }
            open[e.device] = sentence
            update(w, at: e.at) { bp_memory_hovered(&$0, t) }
            lastHover[w] = e.at
        case .reset:
            words.removeAll(); lastLookup.removeAll(); lastHover.removeAll(); open.removeAll()
            ability = bp_starting_ability()
            bp_calibration_init(&calibration)
        case .known:
            guard let w = e.word else { return }
            update(w, at: e.at) { bp_memory_marked(&$0, 1, t) }
        case .unknown:
            guard let w = e.word else { return }
            update(w, at: e.at) { bp_memory_marked(&$0, 0, t) }
        case .review:
            guard let w = e.word, let remembered = e.success else { return }
            update(w, at: e.at) { bp_memory_reviewed(&$0, remembered ? 1 : 0, t) }
        case .probeOutcome:
            guard let w = e.word, let passed = e.success else { return }
            let trust = e.features.map { self.trust($0) } ?? Self.defaultProbeTrust
            let required = requiredEvidence(w)
            update(w, at: e.at) { bp_memory_probed(&$0, passed ? 1 : 0, t, trust, required) }
        case .sentenceSession:
            guard let f = e.features else { return }
            let closed = open.removeValue(forKey: e.device) ?? OpenSentence()
            if bp_behaviour_parked(Int32(clamping: f.hoveredWords), f.meanSpeed) != 0 { return }
            let x = features(f)
            let reliability = bp_behaviour_trust(&behaviour, x)
            let skipped = e.skipped ?? []

            if !closed.all.isEmpty {
                for _ in 0..<closed.wasDanish { bp_calibration_add(&calibration, 1, reliability) }
                for word in skipped where !structural(word) {
                    if var m = words[word], bp_memory_help(&m, t) == 2 { bp_calibration_add(&calibration, 0, reliability) }
                }
                bp_calibration_update(&calibration)
            }

            // Labels: recently needed words met again in this sentence.
            for word in closed.all where watched(word, at: e.at) { bp_behaviour_train(&behaviour, x, 1) }
            for word in skipped where watched(word, at: e.at) {
                bp_behaviour_train(&behaviour, x, 0); lastLookup.removeValue(forKey: word)
            }
            for word in closed.all { lastLookup[word] = e.at }

            for word in closed.first { learnAbility(word, trust: reliability, lookedUp: true) }
            for word in skipped where !word.isEmpty && words[word] == nil && !structural(word) {
                learnAbility(word, trust: reliability, lookedUp: false)
            }
            for word in skipped {
                if word.isEmpty || (structural(word) && words[word] == nil) { continue }
                update(word, at: e.at) { _ = bp_memory_skipped(&$0, reliability, t) }
            }
            bp_behaviour_observe(&behaviour, Int32(clamping: f.wordCount), f.dwellSeconds, f.exitSpeed)
        case .probeShown, .saved, .sentenceHelp:
            break
        }
    }

    private func learnAbility(_ word: String, trust: Double, lookedUp: Bool) {
        guard let r = rank(word) else { return }
        ability = bp_ability_step(ability, Int32(clamping: r), trust, lookedUp ? 1 : 0)
    }

    private func watched(_ word: String, at: LearningTime) -> Bool {
        guard let last = lastLookup[word] else { return false }
        let elapsed = at.seconds(since: last)
        return elapsed >= Self.relookupMinimum && elapsed <= Self.relookupMaximum
    }
}
