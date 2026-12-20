import CryptoKit
import Foundation

// The event profile shared with the Windows client (docs/PROFILE_SYNC.md).
// The JSON written here is read by Windows/Babelstaarnet.Core/Profile and the
// other way round, so field names, kinds and the time format must not drift.

/// A moment, in 100 ns ticks since 1970: the resolution the Windows client
/// orders events by, so both clients sort the same events the same way.
struct LearningTime: Comparable, Hashable, Sendable {
    static let ticksPerSecond: Int64 = 10_000_000
    var ticks: Int64

    init(ticks: Int64) { self.ticks = ticks }
    init(_ date: Date) { ticks = Int64((date.timeIntervalSince1970 * Double(Self.ticksPerSecond)).rounded()) }

    var date: Date { Date(timeIntervalSince1970: seconds) }
    /// Seconds since 1970, the shared C policy's clock.
    var seconds: Double { Double(ticks) / Double(Self.ticksPerSecond) }

    func adding(seconds: Double) -> LearningTime {
        LearningTime(ticks: ticks + Int64((seconds * Double(Self.ticksPerSecond)).rounded()))
    }
    func seconds(since other: LearningTime) -> Double { Double(ticks - other.ticks) / Double(Self.ticksPerSecond) }

    static func < (a: LearningTime, b: LearningTime) -> Bool { a.ticks < b.ticks }

    // MARK: ISO 8601 as .NET writes DateTimeOffset: 2026-12-20T09:00:00.1234567+00:00

    /// Days from 1970-01-01 to a civil date (proleptic Gregorian).
    private static func days(year: Int, month: Int, day: Int) -> Int {
        let y = month <= 2 ? year - 1 : year
        let era = (y >= 0 ? y : y - 399) / 400
        let yoe = y - era * 400
        let mp = (month + 9) % 12
        let doy = (153 * mp + 2) / 5 + day - 1
        let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
        return era * 146_097 + doe - 719_468
    }

    private static func civil(days: Int) -> (year: Int, month: Int, day: Int) {
        let z = days + 719_468
        let era = (z >= 0 ? z : z - 146_096) / 146_097
        let doe = z - era * 146_097
        let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146_096) / 365
        let doy = doe - (365 * yoe + yoe / 4 - yoe / 100)
        let mp = (5 * doy + 2) / 153
        let day = doy - (153 * mp + 2) / 5 + 1
        let month = mp < 10 ? mp + 3 : mp - 9
        return (yoe + era * 400 + (month <= 2 ? 1 : 0), month, day)
    }

    var iso8601: String {
        let perDay = 86_400 * Self.ticksPerSecond
        var dayIndex = ticks / perDay, rest = ticks % perDay
        if rest < 0 { dayIndex -= 1; rest += perDay }
        let (year, month, day) = Self.civil(days: Int(dayIndex))
        let second = rest / Self.ticksPerSecond, fraction = rest % Self.ticksPerSecond
        var text = String(format: "%04ld-%02ld-%02ldT%02ld:%02ld:%02ld", year, month, day, Int(second / 3600), Int(second / 60 % 60), Int(second % 60))
        if fraction != 0 { text += String(format: ".%07ld", Int(fraction)) }
        return text + "+00:00"
    }

    init?(iso8601 text: String) {
        let c = Array(text.utf8)
        func number(_ start: Int, _ length: Int) -> Int? {
            guard start + length <= c.count else { return nil }
            var value = 0
            for i in start..<start + length {
                guard c[i] >= 48, c[i] <= 57 else { return nil }
                value = value * 10 + Int(c[i] - 48)
            }
            return value
        }
        guard c.count >= 19, c[4] == 45, c[7] == 45, c[10] == 84 || c[10] == 116, c[13] == 58, c[16] == 58,
              let year = number(0, 4), let month = number(5, 2), let day = number(8, 2),
              let hour = number(11, 2), let minute = number(14, 2), let second = number(17, 2),
              (1...12).contains(month), (1...31).contains(day), hour < 24, minute < 60, second < 61 else { return nil }
        var index = 19
        var fraction: Int64 = 0
        if index < c.count, c[index] == 46 {
            index += 1
            var digits = 0
            while index < c.count, c[index] >= 48, c[index] <= 57 {
                if digits < 7 { fraction = fraction * 10 + Int64(c[index] - 48); digits += 1 }
                index += 1
            }
            guard digits > 0 else { return nil }
            for _ in digits..<7 { fraction *= 10 }
        }
        var offset = 0
        if index < c.count, c[index] == 90 || c[index] == 122 {
            index += 1
        } else if index < c.count, c[index] == 43 || c[index] == 45 {
            guard let oh = number(index + 1, 2), index + 3 < c.count, c[index + 3] == 58, let om = number(index + 4, 2) else { return nil }
            offset = (oh * 60 + om) * 60 * (c[index] == 45 ? -1 : 1)
            index += 6
        }
        guard index == c.count else { return nil }
        let total = Int64(Self.days(year: year, month: month, day: day)) * 86_400 + Int64(hour * 3600 + minute * 60 + second) - Int64(offset)
        ticks = total * Self.ticksPerSecond + fraction
    }
}

enum LearningEventKind: Int, Sendable {
    case hover = 0, sentenceSession = 1, known = 2, unknown = 3, review = 4, probeShown = 5, probeOutcome = 6, saved = 7, sentenceHelp = 8, reset = 9
}

/// What the pointer did over one bridged sentence (see SentenceFeatures.cs).
struct SentenceFeatures: Codable, Equatable, Sendable {
    var dwellSeconds: Double = 0
    var wordCount = 0
    var expectedUnknown = 0
    var hoveredWords = 0
    var rehovers = 0
    var forwardShare: Double = 0
    var regressions = 0
    var meanSpeed: Double = 0
    var exitSpeed: Double = 0
    var leftByScroll = false
    var firstHoverLatency: Double?

    enum CodingKeys: String, CodingKey {
        case dwellSeconds = "dwell", wordCount = "words", expectedUnknown = "unk", hoveredWords = "hov", rehovers = "rehov",
             forwardShare = "fwd", regressions = "back", meanSpeed = "speed", exitSpeed = "exit", leftByScroll = "scroll", firstHoverLatency = "lat"
    }

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        dwellSeconds = try c.decodeIfPresent(Double.self, forKey: .dwellSeconds) ?? 0
        wordCount = try c.decodeIfPresent(Int.self, forKey: .wordCount) ?? 0
        expectedUnknown = try c.decodeIfPresent(Int.self, forKey: .expectedUnknown) ?? 0
        hoveredWords = try c.decodeIfPresent(Int.self, forKey: .hoveredWords) ?? 0
        rehovers = try c.decodeIfPresent(Int.self, forKey: .rehovers) ?? 0
        forwardShare = try c.decodeIfPresent(Double.self, forKey: .forwardShare) ?? 0
        regressions = try c.decodeIfPresent(Int.self, forKey: .regressions) ?? 0
        meanSpeed = try c.decodeIfPresent(Double.self, forKey: .meanSpeed) ?? 0
        exitSpeed = try c.decodeIfPresent(Double.self, forKey: .exitSpeed) ?? 0
        leftByScroll = try c.decodeIfPresent(Bool.self, forKey: .leftByScroll) ?? false
        firstHoverLatency = try c.decodeIfPresent(Double.self, forKey: .firstHoverLatency)
    }
}

struct LearningEvent: Codable, Equatable, Sendable {
    static let currentVersion = 1

    var version = LearningEvent.currentVersion
    var device = ""
    var sequence: Int64 = 0
    var at: LearningTime
    /// Kept as written, so a kind added by a newer version is carried, not lost.
    var kindValue: Int
    var word: String?
    var context: String?
    var success: Bool?
    var features: SentenceFeatures?
    var skipped: [String]?
    var explore: Bool?

    var kind: LearningEventKind? { LearningEventKind(rawValue: kindValue) }

    init(at: LearningTime, kind: LearningEventKind, word: String? = nil, context: String? = nil, success: Bool? = nil,
         features: SentenceFeatures? = nil, skipped: [String]? = nil, explore: Bool? = nil) {
        self.at = at; kindValue = kind.rawValue; self.word = word; self.context = context; self.success = success
        self.features = features; self.skipped = skipped; self.explore = explore
    }

    enum CodingKeys: String, CodingKey {
        case version = "v", device = "d", sequence = "n", at = "t", kindValue = "k", word = "w", context = "c", success = "ok", features = "f", skipped = "skip", explore = "x"
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        version = try c.decodeIfPresent(Int.self, forKey: .version) ?? 0
        device = try c.decodeIfPresent(String.self, forKey: .device) ?? ""
        sequence = try c.decodeIfPresent(Int64.self, forKey: .sequence) ?? 0
        let text = try c.decode(String.self, forKey: .at)
        guard let time = LearningTime(iso8601: text) else {
            throw DecodingError.dataCorruptedError(forKey: .at, in: c, debugDescription: "Not an ISO 8601 time")
        }
        at = time
        kindValue = try c.decodeIfPresent(Int.self, forKey: .kindValue) ?? 0
        word = try c.decodeIfPresent(String.self, forKey: .word)
        context = try c.decodeIfPresent(String.self, forKey: .context)
        success = try c.decodeIfPresent(Bool.self, forKey: .success)
        features = try c.decodeIfPresent(SentenceFeatures.self, forKey: .features)
        skipped = try c.decodeIfPresent([String].self, forKey: .skipped)
        explore = try c.decodeIfPresent(Bool.self, forKey: .explore)
    }

    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(version, forKey: .version)
        try c.encode(device, forKey: .device)
        try c.encode(sequence, forKey: .sequence)
        try c.encode(at.iso8601, forKey: .at)
        try c.encode(kindValue, forKey: .kindValue)
        try c.encodeIfPresent(word, forKey: .word)
        try c.encodeIfPresent(context, forKey: .context)
        try c.encodeIfPresent(success, forKey: .success)
        try c.encodeIfPresent(features, forKey: .features)
        try c.encodeIfPresent(skipped, forKey: .skipped)
        try c.encodeIfPresent(explore, forKey: .explore)
    }

    /// The order every device replays events in: time, then device, then sequence.
    static func ordered(_ a: LearningEvent, _ b: LearningEvent) -> Bool {
        if a.at != b.at { return a.at < b.at }
        if a.device != b.device { return a.device.utf8.lexicographicallyPrecedes(b.device.utf8) }
        return a.sequence < b.sequence
    }
}

/// A short one-way fingerprint of a sentence, the same on both clients.
enum ContextHash {
    static func of(_ sentence: String) -> String {
        let compact = sentence.precomposedStringWithCanonicalMapping.lowercased()
            .split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
        let digest = SHA256.hash(data: Data(compact.utf8))
        return digest.prefix(8).map { String(format: "%02x", $0) }.joined()
    }
}
