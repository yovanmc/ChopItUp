import AppKit
import ShellCore
import WebKit

/// The one window: a web view on the hub, locked to the hub's origin. Closing it hides it; the hub
/// and the menu bar icon stay.
@MainActor
final class MainWindow: NSObject, NSWindowDelegate, WKNavigationDelegate, WKUIDelegate, WKDownloadDelegate {
    let window: NSWindow
    private var webView: WKWebView
    private var origin: URL?
    private let log: ShellLog

    init(log: ShellLog) {
        self.log = log
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1200, height: 800),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable],
                          backing: .buffered, defer: false)
        webView = WKWebView(frame: .zero, configuration: WKWebViewConfiguration())
        super.init()
        window.title = "Chop It Up"
        window.minSize = NSSize(width: 720, height: 480)
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("ChopItUpMain")
        install(webView)
    }

    /// A fresh web view per hub, so a token script from one launch never runs for another origin.
    private func install(_ view: WKWebView) {
        view.navigationDelegate = self
        view.uiDelegate = self
        view.allowsBackForwardNavigationGestures = false
        if #available(macOS 13.3, *) { view.isInspectable = true }
        window.contentView = view
        webView = view
    }

    func show() {
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    func showBoot() {
        origin = nil
        webView.loadHTMLString(Pages.boot, baseURL: nil)
    }

    func showFailure(_ reason: String, tail: [String], logPath: String) {
        origin = nil
        webView.loadHTMLString(Pages.failure(reason: reason, tail: tail, logPath: logPath), baseURL: nil)
    }

    /// Loads the hub. `token` is set only for a hub this shell started.
    func load(origin: URL, token: String?) {
        let config = WKWebViewConfiguration()
        if let token, let source = try? OwnerTokenScript.source(origin: origin, token: token) {
            config.userContentController.addUserScript(
                WKUserScript(source: source, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        }
        install(WKWebView(frame: .zero, configuration: config))
        self.origin = origin
        webView.load(URLRequest(url: origin))
    }

    func open(room url: URL) {
        guard let origin, NavigationPolicy.decide(url.absoluteString, hubOrigin: origin) == .allow else { return }
        webView.load(URLRequest(url: url))
        show()
    }

    // MARK: NSWindowDelegate

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        sender.orderOut(nil)
        return false
    }

    // MARK: WKNavigationDelegate

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping @MainActor (WKNavigationActionPolicy) -> Void) {
        guard let url = action.request.url else { return decisionHandler(.cancel) }
        let hub = origin ?? URL(string: "about:blank")!
        switch NavigationPolicy.decide(url.absoluteString, hubOrigin: hub) {
        case .allow where origin == nil && url.absoluteString != "about:blank":
            decisionHandler(.cancel)   // no hub yet: only the boot page may load
        case .allow:
            decisionHandler(action.shouldPerformDownload ? .download : .allow)
        case .openExternally:
            log.write("NAV external \(url.host ?? "")")
            NSWorkspace.shared.open(url)
            decisionHandler(.cancel)
        case .block:
            log.write("NAV blocked \(url.scheme ?? "")")
            decisionHandler(.cancel)
        }
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse,
                 decisionHandler: @escaping @MainActor (WKNavigationResponsePolicy) -> Void) {
        decisionHandler(response.canShowMIMEType ? .allow : .download)
    }

    func webView(_ webView: WKWebView, navigationAction: WKNavigationAction, didBecome download: WKDownload) {
        download.delegate = self
    }

    func webView(_ webView: WKWebView, navigationResponse: WKNavigationResponse, didBecome download: WKDownload) {
        download.delegate = self
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        log.write("WEB content process ended; reloading")
        webView.reload()
    }

    // MARK: WKUIDelegate

    /// `target="_blank"` links (an image opened full size) go to the default browser.
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = action.request.url, let origin,
           NavigationPolicy.decide(url.absoluteString, hubOrigin: origin) != .block {
            NSWorkspace.shared.open(url)
        }
        return nil
    }

    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping @MainActor () -> Void) {
        let alert = NSAlert()
        alert.messageText = message
        alert.beginSheetModal(for: window) { _ in completionHandler() }
    }

    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping @MainActor (Bool) -> Void) {
        let alert = NSAlert()
        alert.messageText = message
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: "Cancel")
        alert.beginSheetModal(for: window) { completionHandler($0 == .alertFirstButtonReturn) }
    }

    func webView(_ webView: WKWebView, runOpenPanelWith parameters: WKOpenPanelParameters,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping @MainActor ([URL]?) -> Void) {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = parameters.allowsMultipleSelection
        panel.canChooseDirectories = parameters.allowsDirectories
        panel.beginSheetModal(for: window) { completionHandler($0 == .OK ? panel.urls : nil) }
    }

    // MARK: WKDownloadDelegate

    /// Downloads (a room's markdown export) land in ~/Downloads under a name that does not overwrite.
    func download(_ download: WKDownload, decideDestinationUsing response: URLResponse, suggestedFilename: String,
                  completionHandler: @escaping @MainActor (URL?) -> Void) {
        let folder = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        let name = (suggestedFilename as NSString).lastPathComponent
        var target = folder.appendingPathComponent(name.isEmpty ? "download" : name)
        var n = 1
        while FileManager.default.fileExists(atPath: target.path) {
            let base = (name as NSString).deletingPathExtension, ext = (name as NSString).pathExtension
            target = folder.appendingPathComponent(ext.isEmpty ? "\(base) \(n)" : "\(base) \(n).\(ext)")
            n += 1
        }
        log.write("DOWNLOAD \(target.lastPathComponent)")
        completionHandler(target)
    }

    func downloadDidFinish(_ download: WKDownload) {
        NSSound(named: "Glass")?.play()
    }
}

/// The two pages the shell writes itself.
enum Pages {
    private static let style = """
    <style>
    :root{color-scheme:light dark}
    body{margin:0;height:100vh;display:flex;align-items:center;justify-content:center;
    font:14px -apple-system,system-ui,sans-serif;background:#0e1013;color:#e7eaf0}
    @media (prefers-color-scheme: light){body{background:#f6f7f9;color:#171a20}}
    main{max-width:720px;padding:32px}h1{font-size:20px;margin:0 0 12px}
    pre{white-space:pre-wrap;font:12px ui-monospace,Menlo,monospace;opacity:.8;max-height:50vh;overflow:auto}
    </style>
    """

    static let boot = "<!doctype html><html><head><meta charset=utf-8>\(style)</head><body><main><h1>Starting the hub…</h1></main></body></html>"

    static func failure(reason: String, tail: [String], logPath: String) -> String {
        "<!doctype html><html><head><meta charset=utf-8>\(style)</head><body><main>"
            + "<h1>The hub did not start</h1><p>\(escape(reason))</p>"
            + "<p>Log: \(escape(logPath))</p><pre>\(escape(tail.joined(separator: "\n")))</pre>"
            + "<p>Quit Chop It Up from the menu bar and open it again to retry.</p></main></body></html>"
    }

    static func escape(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;").replacingOccurrences(of: "\"", with: "&quot;")
    }
}
