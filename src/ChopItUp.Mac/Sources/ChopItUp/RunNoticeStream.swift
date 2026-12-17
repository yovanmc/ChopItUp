import Foundation
import ShellCore
import UserNotifications

/// Keeps one connection to the hub's `GET /api/runs/events` stream for the shell's whole life, window
/// hidden or not, and turns each run notice into a macOS notification. While the hub is not ready it
/// waits. When the stream drops or the hub restarts it reconnects, waiting one second at first and
/// doubling to thirty while connections keep failing.
@MainActor
final class RunNoticeStream {
    private let origin: () -> URL?
    private let onNotice: (RunNotice) -> Void
    private let log: ShellLog
    private var task: Task<Void, Never>?

    init(origin: @escaping () -> URL?, log: ShellLog, onNotice: @escaping (RunNotice) -> Void) {
        self.origin = origin
        self.log = log
        self.onNotice = onNotice
    }

    func start() {
        task = Task { [weak self] in await self?.run() }
    }

    func stop() {
        task?.cancel()
        task = nil
    }

    private func run() async {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 60 * 60 * 24
        config.connectionProxyDictionary = [:]
        let session = URLSession(configuration: config)
        var retry = RunNoticeReader.firstRetry
        while !Task.isCancelled {
            guard let at = origin() else {
                try? await Task.sleep(nanoseconds: 500_000_000)
                continue
            }
            do {
                let (bytes, response) = try await session.bytes(from: at.appendingPathComponent("api/runs/events"))
                guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
                log.write("NOTICES connected")
                retry = RunNoticeReader.firstRetry
                var reader = RunNoticeReader()
                // `lines` drops empty lines, and a blank line is what ends an event, so split by hand.
                var line = [UInt8]()
                for try await byte in bytes {
                    if byte == UInt8(ascii: "\n") {
                        if line.last == UInt8(ascii: "\r") { line.removeLast() }
                        if let notice = reader.feed(String(decoding: line, as: UTF8.self)) { onNotice(notice) }
                        line.removeAll(keepingCapacity: true)
                    } else {
                        line.append(byte)
                    }
                }
                log.write("NOTICES stream ended")
            } catch is CancellationError {
                return
            } catch {
                if Task.isCancelled { return }
                log.write("NOTICES connect failed (\((error as NSError).code)); retry in \(Int(retry))s")
            }
            try? await Task.sleep(nanoseconds: UInt64(retry * 1_000_000_000))
            retry = RunNoticeReader.nextRetry(after: retry)
        }
    }
}

/// Posts run notices as macOS notifications. A click opens the window on that room.
@MainActor
final class Notifier: NSObject, UNUserNotificationCenterDelegate {
    nonisolated static let roomKey = "roomId"
    private let log: ShellLog
    private let onOpenRoom: (String) -> Void

    init(log: ShellLog, onOpenRoom: @escaping (String) -> Void) {
        self.log = log
        self.onOpenRoom = onOpenRoom
        super.init()
    }

    /// Asks once for permission. `onAnswer` gets whether notifications can be shown, on the main actor.
    func activate(onAnswer: @escaping @MainActor (Bool) -> Void) {
        let center = UNUserNotificationCenter.current()
        center.delegate = self
        center.requestAuthorization(options: [.alert, .sound]) { [log] granted, error in
            log.write("NOTIFY authorization granted=\(granted)\(error.map { " error=\(($0 as NSError).code)" } ?? "")")
            Task { @MainActor in onAnswer(granted) }
        }
    }

    func post(_ notice: RunNotice) {
        let content = UNMutableNotificationContent()
        content.title = notice.title
        content.body = notice.text
        content.sound = .default
        content.userInfo = [Self.roomKey: notice.roomId]
        let request = UNNotificationRequest(identifier: "run-\(notice.runId)-\(notice.kind)-\(UUID().uuidString)",
                                            content: content, trigger: nil)
        UNUserNotificationCenter.current().add(request) { [log] error in
            if let error { log.write("NOTIFY failed \((error as NSError).code)") }
        }
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                            withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .sound])
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                            withCompletionHandler completionHandler: @escaping () -> Void) {
        let room = response.notification.request.content.userInfo[Self.roomKey] as? String
        completionHandler()
        Task { @MainActor in
            if let room { self.onOpenRoom(room) }
        }
    }
}
