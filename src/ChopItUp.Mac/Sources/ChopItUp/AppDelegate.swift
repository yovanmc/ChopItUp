import AppKit
import ShellCore

/// Wires the hub, the window, the menu bar icon and run notifications together.
@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let settings: ShellSettings
    private let log: ShellLog
    private let hub: HubController
    private let window: MainWindow
    private var statusItem: NSStatusItem?
    private let stateItem = NSMenuItem(title: "Hub starting", action: nil, keyEquivalent: "")
    private let notificationsItem = NSMenuItem(title: "Run Notifications Are Off…", action: nil, keyEquivalent: "")
    private var notices: RunNoticeStream?
    private var notifier: Notifier?
    private var quitting = false
    private var termSource: DispatchSourceSignal?

    init(settings: ShellSettings) {
        self.settings = settings
        log = ShellLog(logDir: settings.logDir)
        hub = HubController(settings: settings, log: log)
        window = MainWindow(log: log)
        super.init()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        log.write("SHELL START data=\(settings.dataDir.path) port=\(settings.port)")
        NSApp.mainMenu = MainMenu.build()
        // SIGTERM (a `kill`, launchctl) quits the same way Cmd-Q does, so the hub is stopped rather
        // than left running with no shell.
        signal(SIGTERM, SIG_IGN)
        let term = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .main)
        term.setEventHandler { NSApp.terminate(nil) }
        term.resume()
        termSource = term
        installStatusItem()

        // UserNotifications needs a real bundle; `swift run` in development has none.
        if Bundle.main.bundleIdentifier != nil {
            let notifier = Notifier(log: log) { [weak self] room in self?.openRoom(room) }
            notifier.activate { [weak self] granted in self?.notificationsItem.isHidden = granted }
            self.notifier = notifier
        }

        hub.onChange = { [weak self] state in self?.apply(state) }
        window.showBoot()
        window.show()
        Task { await hub.start() }

        let notices = RunNoticeStream(origin: { [weak self] in self?.hub.state.origin }, log: log) { [weak self] notice in
            self?.notifier?.post(notice)
        }
        notices.start()
        self.notices = notices
    }

    private func apply(_ state: HubState) {
        stateItem.title = state.summary
        statusItem?.button?.toolTip = "Chop It Up: \(state.summary)"
        switch state {
        case .ready(let origin, let token): window.load(origin: origin, token: token)
        case .attached(let origin): window.load(origin: origin, token: nil)
        case .failed(let reason):
            if !quitting { window.showFailure(reason, tail: hub.tail.lines, logPath: hub.hubLogPath); window.show() }
        case .starting, .stopped: break
        }
    }

    private func openRoom(_ room: String) {
        guard let origin = hub.state.origin else { return window.show() }
        window.open(room: RunNotice.roomURL(origin: origin, roomId: room))
    }

    // MARK: Menu bar icon

    private func installStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = item.button {
            button.image = NSImage(systemSymbolName: "bubble.left.and.bubble.right", accessibilityDescription: "Chop It Up")
            button.image?.isTemplate = true
            button.toolTip = "Chop It Up"
        }
        let menu = NSMenu()
        stateItem.isEnabled = false
        menu.addItem(stateItem)
        menu.addItem(.separator())
        notificationsItem.action = #selector(openNotificationSettings)
        notificationsItem.target = self
        notificationsItem.isHidden = true
        menu.addItem(notificationsItem)
        menu.addItem(withTitle: "Open Chop It Up", action: #selector(showWindow), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Show Logs in Finder", action: #selector(showLogs), keyEquivalent: "").target = self
        menu.addItem(.separator())
        menu.addItem(withTitle: "Quit Chop It Up", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        item.menu = menu
        statusItem = item
    }

    @objc private func showWindow() { window.show() }

    /// Shown only while macOS refuses this app notifications: run events then reach nobody.
    @objc private func openNotificationSettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc private func showLogs() {
        NSWorkspace.shared.activateFileViewerSelecting([settings.logDir.appendingPathComponent("hub.log")])
    }

    // MARK: Lifecycle

    /// The Dock icon reopens the hidden window.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !flag { window.show() }
        return true
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    /// Quitting stops the hub this shell started (at most a few seconds), then exits.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        quitting = true
        notices?.stop()
        hub.stop()
        log.write("SHELL QUIT")
        return .terminateNow
    }
}

/// The app menu, plus the Edit menu that copy, paste and undo in the web view need to reach it.
@MainActor
enum MainMenu {
    static func build() -> NSMenu {
        let main = NSMenu()

        let app = NSMenu()
        app.addItem(withTitle: "About Chop It Up", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        app.addItem(.separator())
        app.addItem(withTitle: "Hide Chop It Up", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        let others = app.addItem(withTitle: "Hide Others", action: #selector(NSApplication.hideOtherApplications(_:)), keyEquivalent: "h")
        others.keyEquivalentModifierMask = [.command, .option]
        app.addItem(withTitle: "Show All", action: #selector(NSApplication.unhideAllApplications(_:)), keyEquivalent: "")
        app.addItem(.separator())
        app.addItem(withTitle: "Quit Chop It Up", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        main.addItem(submenu(app, title: "Chop It Up"))

        let edit = NSMenu(title: "Edit")
        edit.addItem(withTitle: "Undo", action: Selector(("undo:")), keyEquivalent: "z")
        let redo = edit.addItem(withTitle: "Redo", action: Selector(("redo:")), keyEquivalent: "z")
        redo.keyEquivalentModifierMask = [.command, .shift]
        edit.addItem(.separator())
        edit.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        main.addItem(submenu(edit, title: "Edit"))

        let view = NSMenu(title: "View")
        view.addItem(withTitle: "Reload", action: #selector(WKWebViewActions.reload(_:)), keyEquivalent: "r")
        view.addItem(withTitle: "Enter Full Screen", action: #selector(NSWindow.toggleFullScreen(_:)), keyEquivalent: "f")
            .keyEquivalentModifierMask = [.command, .control]
        main.addItem(submenu(view, title: "View"))

        let windowMenu = NSMenu(title: "Window")
        windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowMenu.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        main.addItem(submenu(windowMenu, title: "Window"))
        NSApp.windowsMenu = windowMenu
        return main
    }

    private static func submenu(_ menu: NSMenu, title: String) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.submenu = menu
        return item
    }
}

/// Selector names the responder chain resolves on WKWebView.
@objc protocol WKWebViewActions {
    func reload(_ sender: Any?)
}
