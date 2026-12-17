import AppKit
import ShellCore

// One shell at a time. A second launch brings the first one forward and exits.
let me = ProcessInfo.processInfo.processIdentifier
if let bundleId = Bundle.main.bundleIdentifier,
   let other = NSRunningApplication.runningApplications(withBundleIdentifier: bundleId).first(where: { $0.processIdentifier != me }) {
    other.activate()
    exit(0)
}

let settings: ShellSettings
do {
    settings = try ShellSettings.parse(Array(CommandLine.arguments.dropFirst()), bundle: Bundle.main.bundleURL)
} catch {
    FileHandle.standardError.write(Data("ChopItUp: \(error)\n".utf8))
    exit(2)
}

MainActor.assumeIsolated {
    let app = NSApplication.shared
    app.setActivationPolicy(.regular)
    let delegate = AppDelegate(settings: settings)
    app.delegate = delegate
    withExtendedLifetime(delegate) { app.run() }
}
