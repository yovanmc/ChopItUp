import Foundation

/// What the window does with a navigation its web view is about to start.
public enum NavigationDecision: Equatable, Sendable {
    /// Let it run in this window.
    case allow
    /// Cancel it here and hand it to the default browser: a link in a message is a link, not a second shell.
    case openExternally
    /// Cancel it and go nowhere.
    case block
}

/// The navigation lock, as a pure decision so it is testable without a window or a hub. The window
/// holds an owner credential for the hub origin only, so nothing else may load in it.
public enum NavigationPolicy {
    /// `hubOrigin` is the origin the shell actually reached, never the one `--port` asked for.
    public static func decide(_ url: String, hubOrigin: URL) -> NavigationDecision {
        // The boot and failure pages are written with loadHTMLString and arrive as about:blank.
        if url == "about:blank" { return .allow }
        guard let parsed = URL(string: url), let scheme = parsed.scheme?.lowercased(),
              scheme == "http" || scheme == "https", parsed.host != nil else { return .block }
        return authority(parsed) == authority(hubOrigin) ? .allow : .openExternally
    }

    static func authority(_ url: URL) -> String {
        let port = url.port.map { ":\($0)" } ?? ""
        return "\(url.scheme?.lowercased() ?? "")://\(url.host?.lowercased() ?? "")\(port)"
    }
}
