import Foundation

// The profile folder, the event log and replay, as on Windows
// (ProfileFolder.cs, EventLog.cs, ProfileReplay.cs, LearningProfile.cs):
// a folder that may sit in a sync service, one append-only log per device,
// and the model rebuilt from every device's events in one shared order.

struct ProfileFolder {
    static let formatVersion = 1
    let root: URL
    let deviceId: String

    var deviceDirectory: URL { root.appendingPathComponent("devices").appendingPathComponent(deviceId) }

    init?(root: URL, deviceId: String) {
        guard Self.isValidDeviceId(deviceId) else { return nil }
        self.root = root.standardizedFileURL
        self.deviceId = deviceId
    }

    static func isValidDeviceId(_ id: String) -> Bool {
        (8...64).contains(id.count) && id.unicodeScalars.allSatisfy { $0.isASCII && (CharacterSet.alphanumerics.contains($0) || $0 == "-") }
    }

    /// This device's id, kept in local state outside any sync folder.
    static func localDeviceId(in localState: URL) throws -> String {
        try FileManager.default.createDirectory(at: localState, withIntermediateDirectories: true)
        let file = localState.appendingPathComponent("device-id")
        if let existing = try? String(contentsOf: file, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines),
           isValidDeviceId(existing) {
            return existing
        }
        let id = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
        try Data(id.utf8).write(to: file, options: .atomic)
        return id
    }

    func initialize(deviceName: String, now: LearningTime) throws {
        try FileManager.default.createDirectory(at: deviceDirectory, withIntermediateDirectories: true)
        let marker = root.appendingPathComponent("profile.json")
        if !FileManager.default.fileExists(atPath: marker.path) {
            try Data("{\"format\":\(Self.formatVersion)}".utf8).write(to: marker, options: .atomic)
        }
        let device = deviceDirectory.appendingPathComponent("device.json")
        if !FileManager.default.fileExists(atPath: device.path) {
            let body = try JSONSerialization.data(withJSONObject: ["name": deviceName, "firstSeen": now.iso8601])
            try body.write(to: device, options: .atomic)
        }
    }

    /// A newer app version wrote this folder: read it, do not write to it.
    func isNewerFormat() -> Bool {
        let marker = root.appendingPathComponent("profile.json")
        guard let data = try? Data(contentsOf: marker),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let format = object["format"] as? Int else { return false }
        return format > Self.formatVersion
    }

    func eventFile(at time: LearningTime) -> URL {
        let parts = time.iso8601.prefix(7) // yyyy-MM
        return deviceDirectory.appendingPathComponent("events-\(parts).jsonl")
    }

    func devices() -> [String] {
        let directory = root.appendingPathComponent("devices")
        let names = (try? FileManager.default.contentsOfDirectory(atPath: directory.path)) ?? []
        return names.filter(Self.isValidDeviceId).sorted()
    }

    /// Only exact names count: sync services leave conflict copies and
    /// partial downloads beside the real files.
    func eventFiles(of device: String) -> [URL] {
        let directory = root.appendingPathComponent("devices").appendingPathComponent(device)
        let names = (try? FileManager.default.contentsOfDirectory(atPath: directory.path)) ?? []
        return names.filter { name in
            let c = Array(name.utf8)
            guard c.count == 20, name.hasPrefix("events-"), name.hasSuffix(".jsonl"), c[11] == 45 else { return false }
            return [7, 8, 9, 10, 12, 13].allSatisfy { c[$0] >= 48 && c[$0] <= 57 }
        }.sorted().map { directory.appendingPathComponent($0) }
    }
}

enum EventLog {
    /// Complete lines from `offset` on; the last line may still be arriving.
    static func readComplete(_ file: URL, from offset: Int) -> (events: [LearningEvent], consumed: Int)? {
        guard let handle = try? FileHandle(forReadingFrom: file) else { return nil }
        defer { try? handle.close() }
        do {
            try handle.seek(toOffset: UInt64(offset))
            guard let data = try handle.readToEnd(), !data.isEmpty else { return ([], offset) }
            var events: [LearningEvent] = []
            var start = data.startIndex, consumed = offset
            let decoder = JSONDecoder()
            while let newline = data[start...].firstIndex(of: 10) {
                let line = data[start..<newline]
                start = data.index(after: newline)
                consumed = offset + (start - data.startIndex)
                guard !line.isEmpty else { continue }
                // A damaged line never costs the rest; a newer format is kept out.
                if let event = try? decoder.decode(LearningEvent.self, from: line),
                   event.version <= LearningEvent.currentVersion, event.sequence > 0 {
                    events.append(event)
                }
            }
            return (events, consumed)
        } catch {
            return nil
        }
    }
}

final class LearningProfile {
    let model: LearnerModel
    let readOnly: Bool
    var deviceId: String { folder.deviceId }
    /// Called after events from any device were applied.
    var onChange: [() -> Void] = []

    private let folder: ProfileFolder
    private var sequence: Int64 = 0
    private var offsets: [String: Int] = [:]
    private var seen = Set<String>()
    private(set) var history: [LearningEvent] = []

    private init(folder: ProfileFolder, model: LearnerModel, readOnly: Bool) {
        self.folder = folder; self.model = model; self.readOnly = readOnly
        for file in folder.eventFiles(of: folder.deviceId) {
            for event in EventLog.readComplete(file, from: 0)?.events ?? [] where event.device == folder.deviceId {
                sequence = max(sequence, event.sequence)
            }
        }
    }

    /// Opens (or starts) the profile in `sharedRoot`; the device id lives in
    /// `localState`, outside any sync folder.
    static func open(sharedRoot: URL, localState: URL, deviceName: String, now: LearningTime,
                     structural: @escaping (String) -> Bool = { _ in false }, rank: @escaping (String) -> Int? = { _ in nil }) throws -> LearningProfile {
        let id = try ProfileFolder.localDeviceId(in: localState)
        guard let folder = ProfileFolder(root: sharedRoot, deviceId: id) else { throw CocoaError(.fileReadCorruptFile) }
        let readOnly = folder.isNewerFormat()
        if !readOnly { try folder.initialize(deviceName: deviceName, now: now) }
        let profile = LearningProfile(folder: folder, model: LearnerModel(structural: structural, rank: rank), readOnly: readOnly)
        profile.sync()
        return profile
    }

    /// Appends an event recorded on this device and applies it.
    @discardableResult
    func record(_ draft: LearningEvent) -> LearningEvent? {
        guard !readOnly else { return nil }
        let written = append(draft)
        sync()
        return written
    }

    func recordAll(_ drafts: [LearningEvent]) {
        guard !readOnly, !drafts.isEmpty else { return }
        for draft in drafts { _ = append(draft) }
        sync()
    }

    private func append(_ draft: LearningEvent) -> LearningEvent? {
        var event = draft
        event.version = LearningEvent.currentVersion
        event.device = folder.deviceId
        event.sequence = sequence + 1
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        guard var line = try? encoder.encode(event) else { return nil }
        line.append(10)
        let file = folder.eventFile(at: event.at)
        do {
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            if !FileManager.default.fileExists(atPath: file.path) {
                FileManager.default.createFile(atPath: file.path, contents: nil)
            }
            let handle = try FileHandle(forWritingTo: file)
            defer { try? handle.close() }
            try handle.seekToEnd()
            try handle.write(contentsOf: line)
            try handle.synchronize()
        } catch {
            return nil
        }
        sequence = event.sequence
        return event
    }

    /// Reads events that arrived from any device (this one included) and
    /// applies them in the shared order. Returns true when anything changed.
    @discardableResult
    func sync() -> Bool {
        var fresh: [LearningEvent] = []
        for device in folder.devices() {
            for file in folder.eventFiles(of: device) {
                let key = "devices/\(device)/\(file.lastPathComponent)"
                var offset = offsets[key] ?? 0
                guard let length = (try? FileManager.default.attributesOfItem(atPath: file.path))?[.size] as? Int else { continue }
                if length < offset { offset = 0 } // replaced: read again, duplicates drop out
                if length == offset { continue }
                guard let read = EventLog.readComplete(file, from: offset) else { continue }
                offsets[key] = read.consumed
                for event in read.events where event.device == device && seen.insert("\(event.device)#\(event.sequence)").inserted {
                    fresh.append(event)
                }
            }
        }
        guard !fresh.isEmpty else { return false }
        fresh.sort(by: LearningEvent.ordered)
        let late = history.last.map { LearningEvent.ordered(fresh[0], $0) } ?? false
        history.append(contentsOf: fresh)
        if late {
            history.sort(by: LearningEvent.ordered)
            model.reset()
            for event in history { model.apply(event) }
        } else {
            for event in fresh { model.apply(event) }
        }
        for callback in onChange { callback() }
        return true
    }

    var eventCount: Int { history.count }
}
