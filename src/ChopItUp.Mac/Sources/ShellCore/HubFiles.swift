import Foundation

/// The hub's own files in its data folder, read the way the hub writes them, and the small decisions
/// around them.
public enum HubFiles {
    public static let lockFileName = "hub.lock"
    public static let portFileName = "hub.port"
    public static let logRotateBytes = 5 * 1024 * 1024

    public static func origin(port: Int) -> URL { URL(string: "http://127.0.0.1:\(port)/")! }

    /// True when a hub holds `hub.lock`. The hub takes it with .NET's `FileShare.None`, which on Unix
    /// is an exclusive `flock`, so this probes with the same lock and lets go at once.
    public static func lockIsHeld(dataDir: URL) -> Bool {
        let path = dataDir.appendingPathComponent(lockFileName).path
        let fd = open(path, O_RDONLY | O_CLOEXEC)
        if fd < 0 { return false }
        defer { close(fd) }
        if flock(fd, LOCK_EX | LOCK_NB) == 0 {
            flock(fd, LOCK_UN)
            return false
        }
        return errno == EWOULDBLOCK
    }

    /// The port a hub last wrote to `hub.port`, or nil when absent or unparsable.
    public static func readPort(dataDir: URL) -> Int? {
        guard let text = try? String(contentsOf: dataDir.appendingPathComponent(portFileName), encoding: .utf8),
              let port = Int(text.trimmingCharacters(in: .whitespacesAndNewlines)), (1...65535).contains(port) else { return nil }
        return port
    }

    /// Past `limit` bytes, `hub.log` becomes `hub.1.log` (replacing an older one) so the pair stays bounded.
    public static func rotateLog(_ log: URL, limit: Int = logRotateBytes) {
        let fm = FileManager.default
        guard let size = (try? fm.attributesOfItem(atPath: log.path))?[.size] as? Int, size > limit else { return }
        let rotated = log.deletingLastPathComponent().appendingPathComponent("hub.1.log")
        try? fm.removeItem(at: rotated)
        try? fm.moveItem(at: log, to: rotated)
    }

    /// `/health` counts only as a JSON object with `ok: true`.
    public static func isHealthy(_ body: Data) -> Bool {
        guard let object = try? JSONSerialization.jsonObject(with: body) as? [String: Any] else { return false }
        return object["ok"] as? Bool == true
    }
}

/// The last lines the hub wrote, for the failure page.
public struct LogTail: Sendable {
    public let capacity: Int
    public private(set) var lines: [String] = []

    public init(capacity: Int) { self.capacity = capacity }

    public mutating func add(_ line: String) {
        lines.append(line)
        if lines.count > capacity { lines.removeFirst(lines.count - capacity) }
    }
}
