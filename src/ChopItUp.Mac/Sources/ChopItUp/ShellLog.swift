import Foundation

/// One line per shell event in `<data>/logs/shell.log`. Never a token.
final class ShellLog: @unchecked Sendable {
    private let url: URL
    private let queue = DispatchQueue(label: "chopitup.shell-log")
    private let stamp: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f
    }()

    init(logDir: URL) {
        url = logDir.appendingPathComponent("shell.log")
        try? FileManager.default.createDirectory(at: logDir, withIntermediateDirectories: true)
    }

    func write(_ line: String) {
        let text = "\(stamp.string(from: Date())) \(line)\n"
        queue.async { [url] in
            if let handle = try? FileHandle(forWritingTo: url) {
                _ = try? handle.seekToEnd()
                handle.write(Data(text.utf8))
                try? handle.close()
            } else {
                try? Data(text.utf8).write(to: url)
            }
        }
    }
}
