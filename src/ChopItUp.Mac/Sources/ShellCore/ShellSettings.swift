import Foundation

/// The shell's whole command line, resolved to absolute paths so the hub, the log and the window agree
/// on one data folder whatever the launcher's working directory.
///
/// The deployed layout is `<install>/ChopItUp.app` with `<install>/data/` beside it, and the hub inside
/// the bundle at `Contents/Resources/hub/ChopItUp.Hub` with its `wwwroot/` beside it. `--data`, `--hub`
/// and `--port` exist for development runs from the repository.
public struct ShellSettings: Equatable, Sendable {
    public static let defaultPort = 8790
    public static let hubExecutableName = "ChopItUp.Hub"

    public let dataDir: URL
    public let hubExecutable: URL
    public let port: Int

    public var logDir: URL { dataDir.appendingPathComponent("logs") }

    /// The origin `--port` implies. Only starting a hub uses it: an attached hub may be on another port.
    public var requestedOrigin: URL { HubFiles.origin(port: port) }

    public enum ArgumentError: Error, Equatable, CustomStringConvertible {
        case missingValue(String)
        case badPort(String)
        case unknown(String)

        public var description: String {
            switch self {
            case .missingValue(let flag): "\(flag) requires a value."
            case .badPort(let value): "--port needs a number between 1 and 65535, got '\(value)'."
            case .unknown(let arg): "Unknown argument '\(arg)'."
            }
        }
    }

    public static func parse(_ args: [String], bundle: URL, cwd: URL? = nil) throws -> ShellSettings {
        let cwd = cwd ?? URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
        var data: String?, hub: String?, port: String?
        var i = 0
        func next() throws -> String {
            guard i + 1 < args.count else { throw ArgumentError.missingValue(args[i]) }
            i += 1
            return args[i]
        }
        while i < args.count {
            switch args[i] {
            case "--data": data = try next()
            case "--hub": hub = try next()
            case "--port": port = try next()
            case let a where a.hasPrefix("-psn_"): break
            // AppKit's own `-Key Value` defaults (Xcode and Finder add some); never a ChopItUp flag.
            case let a where a.hasPrefix("-NS") || a.hasPrefix("-Apple"): i += 1
            default: throw ArgumentError.unknown(args[i])
            }
            i += 1
        }
        let parsedPort: Int
        if let port {
            guard let p = Int(port), (1...65535).contains(p) else { throw ArgumentError.badPort(port) }
            parsedPort = p
        } else {
            parsedPort = defaultPort
        }
        let install = bundle.deletingLastPathComponent()
        func resolve(_ path: String?, default fallback: URL) -> URL {
            guard let path else { return fallback.standardizedFileURL }
            // Joined rather than resolved with relativeTo: a cwd URL not marked as a directory
            // resolves against its parent.
            let absolute = path.hasPrefix("/") ? URL(fileURLWithPath: path) : cwd.appendingPathComponent(path)
            return absolute.standardizedFileURL
        }
        return ShellSettings(
            dataDir: resolve(data, default: install.appendingPathComponent("data")),
            hubExecutable: resolve(hub, default: bundle.appendingPathComponent("Contents/Resources/hub/\(hubExecutableName)")),
            port: parsedPort)
    }
}
