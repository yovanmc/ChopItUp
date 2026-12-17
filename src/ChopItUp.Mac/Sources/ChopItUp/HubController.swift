import Foundation
import ShellCore

/// Where the hub stands, as the window and the menu bar show it.
enum HubState: Equatable {
    case starting
    /// A hub this shell started, at `origin`, with the launch's owner token.
    case ready(origin: URL, token: String)
    /// A hub someone else started on the same data folder. The shell holds no credential for it.
    case attached(origin: URL)
    case failed(reason: String)
    case stopped

    var origin: URL? {
        switch self {
        case .ready(let origin, _), .attached(let origin): origin
        default: nil
        }
    }

    var summary: String {
        switch self {
        case .starting: "Hub starting"
        case .ready(let origin, _): "Hub ready on port \(origin.port ?? 0)"
        case .attached(let origin): "Attached to a hub on port \(origin.port ?? 0)"
        case .failed: "Hub failed"
        case .stopped: "Hub stopped"
        }
    }
}

/// Starts the hub (or attaches to one already running on the data folder), keeps its output in
/// `<data>/logs/hub.log`, and stops it when the shell quits.
@MainActor
final class HubController {
    static let readyBudget: TimeInterval = 20
    static let pollInterval: UInt64 = 250_000_000
    static let stopGrace: TimeInterval = 5

    let settings: ShellSettings
    private let log: ShellLog
    private(set) var state: HubState = .starting { didSet { if state != oldValue { onChange?(state) } } }
    private(set) var tail = LogTail(capacity: 40)
    var onChange: ((HubState) -> Void)?

    private var process: Process?
    private var logHandle: FileHandle?
    private let health: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 2
        config.connectionProxyDictionary = [:]
        return URLSession(configuration: config)
    }()

    init(settings: ShellSettings, log: ShellLog) {
        self.settings = settings
        self.log = log
    }

    var hubLogPath: String { settings.logDir.appendingPathComponent("hub.log").path }

    func start() async {
        state = .starting
        let deadline = Date().addingTimeInterval(Self.readyBudget)
        do {
            try FileManager.default.createDirectory(at: settings.logDir, withIntermediateDirectories: true)
        } catch {
            return fail("cannot create \(settings.logDir.path): \(error.localizedDescription)")
        }

        if HubFiles.lockIsHeld(dataDir: settings.dataDir) {
            // A hub started by hand takes the lock before it binds and writes hub.port after. Poll.
            var port: Int?
            while Date() < deadline {
                port = HubFiles.readPort(dataDir: settings.dataDir)
                if let port, await isHealthy(HubFiles.origin(port: port)) {
                    log.write("HUB ATTACHED port=\(port)")
                    state = .attached(origin: HubFiles.origin(port: port))
                    return
                }
                try? await Task.sleep(nanoseconds: Self.pollInterval)
            }
            return fail("another hub holds \(settings.dataDir.path) but "
                + (port == nil ? "wrote no hub.port" : ":\(port!)/health does not answer") + " within \(Int(Self.readyBudget)) s")
        }

        guard FileManager.default.isExecutableFile(atPath: settings.hubExecutable.path) else {
            return fail("hub not found: \(settings.hubExecutable.path)")
        }

        let token = OwnerTokenScript.mintToken()
        let process = Process()
        process.executableURL = settings.hubExecutable
        process.arguments = ["--data", settings.dataDir.path, "--port", String(settings.port)]
        process.environment = HubEnvironment.make(base: ProcessInfo.processInfo.environment,
                                                  home: NSHomeDirectory(), token: token)
        process.currentDirectoryURL = settings.dataDir
        let output = Pipe()
        process.standardOutput = output
        process.standardError = output
        process.standardInput = FileHandle.nullDevice

        let logURL = settings.logDir.appendingPathComponent("hub.log")
        HubFiles.rotateLog(logURL)
        if !FileManager.default.fileExists(atPath: logURL.path) { FileManager.default.createFile(atPath: logURL.path, contents: nil) }
        let logHandle = try? FileHandle(forWritingTo: logURL)
        _ = try? logHandle?.seekToEnd()
        self.logHandle = logHandle

        output.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let data = handle.availableData
            guard !data.isEmpty else { handle.readabilityHandler = nil; return }
            logHandle?.write(data)
            let text = String(decoding: data, as: UTF8.self)
            Task { @MainActor in
                for line in text.split(whereSeparator: \.isNewline) { self?.tail.add(String(line)) }
            }
        }
        process.terminationHandler = { [weak self] p in
            let status = p.terminationStatus
            Task { @MainActor in self?.exited(status: status) }
        }

        do {
            try process.run()
        } catch {
            return fail("cannot start the hub: \(error.localizedDescription)")
        }
        self.process = process
        log.write("HUB START pid=\(process.processIdentifier)")

        let origin = settings.requestedOrigin
        while Date() < deadline {
            if !process.isRunning { return }   // exited() has already reported it
            if await isHealthy(origin) {
                log.write("HUB READY \(origin.absoluteString)")
                state = .ready(origin: origin, token: token)
                return
            }
            try? await Task.sleep(nanoseconds: Self.pollInterval)
        }
        fail("/health did not answer within \(Int(Self.readyBudget)) s (see \(hubLogPath))")
    }

    private func exited(status: Int32) {
        log.write("HUB EXIT status=\(status)")
        process = nil
        switch state {
        case .starting, .ready: fail("the hub exited with status \(status) (see \(hubLogPath))")
        default: break
        }
    }

    private func fail(_ reason: String) {
        log.write("HUB FAILED \(reason)")
        state = .failed(reason: reason)
    }

    /// Stops a hub this shell started: SIGTERM, then SIGKILL after a grace period. An attached hub is
    /// someone else's and is left running. Synchronous on purpose: it runs while AppKit is quitting,
    /// when the run loop is in a modal mode and async work on the main actor does not get to run.
    func stop() {
        guard let process, process.isRunning else {
            if case .attached = state { return }
            state = .stopped
            return
        }
        state = .stopped
        log.write("HUB STOP pid=\(process.processIdentifier)")
        process.terminate()
        let deadline = Date().addingTimeInterval(Self.stopGrace)
        while process.isRunning && Date() < deadline { usleep(50_000) }
        if process.isRunning {
            log.write("HUB KILL pid=\(process.processIdentifier)")
            kill(process.processIdentifier, SIGKILL)
        }
        try? logHandle?.close()
        self.process = nil
    }

    private func isHealthy(_ origin: URL) async -> Bool {
        guard let (data, response) = try? await health.data(from: origin.appendingPathComponent("health")),
              (response as? HTTPURLResponse)?.statusCode == 200 else { return false }
        return HubFiles.isHealthy(data)
    }
}
