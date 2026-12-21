import Foundation

/// Writes the newest of a series of snapshots on a background queue.
///
/// Encoding a whole store is the expensive part of saving it, so it never runs
/// on the caller's thread, and a snapshot that a newer one overtakes before the
/// queue reaches it is dropped instead of encoded: a burst of changes costs one
/// write, not one per change. At most one write is waiting at any time.
final class LatestSnapshotWriter<Value: Sendable>: @unchecked Sendable {
    private let queue: DispatchQueue
    private let lock = NSLock()
    private var pending: Value?
    private let write: @Sendable (Value) -> Void

    init(label: String, write: @escaping @Sendable (Value) -> Void) {
        queue = DispatchQueue(label: label, qos: .utility)
        self.write = write
    }

    /// Queues `value`, replacing any snapshot still waiting to be written.
    func submit(_ value: Value) {
        lock.lock()
        let needsWrite = pending == nil
        pending = value
        lock.unlock()
        guard needsWrite else {
            return
        }
        queue.async { [self] in
            lock.lock()
            let next = pending
            pending = nil
            lock.unlock()
            if let next {
                write(next)
            }
        }
    }

    /// Drops a snapshot that has not started writing yet.
    func discardPending() {
        lock.lock()
        pending = nil
        lock.unlock()
    }

    /// Returns once every snapshot submitted so far is written.
    func flush() {
        queue.sync {}
    }
}
