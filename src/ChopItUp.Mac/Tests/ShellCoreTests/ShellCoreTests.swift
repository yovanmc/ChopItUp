import Foundation
import Testing
import WebKit
@testable import ShellCore

// MARK: - Launch settings

@Suite struct ShellSettingsTests {
    let bundle = URL(fileURLWithPath: "/Users/someone/Agent Projects/ChopItUp/ChopItUp.app")

    @Test func the_deployed_layout_puts_data_beside_the_app_and_the_hub_inside_it() throws {
        let s = try ShellSettings.parse([], bundle: bundle)
        #expect(s.dataDir.path == "/Users/someone/Agent Projects/ChopItUp/data")
        #expect(s.logDir.path == "/Users/someone/Agent Projects/ChopItUp/data/logs")
        #expect(s.hubExecutable.path == "/Users/someone/Agent Projects/ChopItUp/ChopItUp.app/Contents/Resources/hub/ChopItUp.Hub")
        #expect(s.port == 8790)
        #expect(s.requestedOrigin.absoluteString == "http://127.0.0.1:8790/")
    }

    @Test func dev_flags_override_every_path_relative_to_the_working_directory() throws {
        let s = try ShellSettings.parse(["--data", ".data", "--hub", "bin/ChopItUp.Hub", "--port", "9123"],
                                        bundle: bundle, cwd: URL(fileURLWithPath: "/repo"))
        #expect(s.dataDir.path == "/repo/.data")
        #expect(s.hubExecutable.path == "/repo/bin/ChopItUp.Hub")
        #expect(s.port == 9123)
    }

    @Test func launch_services_arguments_are_ignored() throws {
        // Finder can pass -psn_0_12345 and -NSDocumentRevisionsDebugMode YES; neither is ours.
        let s = try ShellSettings.parse(["-psn_0_12345", "-NSDocumentRevisionsDebugMode", "YES"], bundle: bundle)
        #expect(s.port == 8790)
    }

    @Test(arguments: [["--port", "0"], ["--port", "70000"], ["--port", "x"], ["--data"], ["--bogus"]])
    func bad_arguments_are_refused(_ args: [String]) {
        #expect(throws: ShellSettings.ArgumentError.self) { try ShellSettings.parse(args, bundle: bundle) }
    }
}

// MARK: - Navigation lock

@Suite struct NavigationPolicyTests {
    let hub = URL(string: "http://127.0.0.1:8790/")!

    @Test(arguments: ["http://127.0.0.1:8790/", "http://127.0.0.1:8790/?room=lab", "http://127.0.0.1:8790/api/rooms#x", "about:blank"])
    func the_hub_origin_and_the_boot_page_stay_in_the_window(_ url: String) {
        #expect(NavigationPolicy.decide(url, hubOrigin: hub) == .allow)
    }

    @Test(arguments: ["https://example.com/", "http://127.0.0.1:9999/", "http://localhost:8790/"])
    func other_web_origins_go_to_the_default_browser(_ url: String) {
        #expect(NavigationPolicy.decide(url, hubOrigin: hub) == .openExternally)
    }

    @Test(arguments: ["data:text/html,<script>1</script>", "file:///etc/passwd", "javascript:alert(1)", "", "not a url"])
    func everything_else_is_blocked(_ url: String) {
        #expect(NavigationPolicy.decide(url, hubOrigin: hub) == .block)
    }
}

// MARK: - Owner token script

@Suite struct OwnerTokenScriptTests {
    @Test func the_script_sets_a_read_only_global_only_on_the_hub_origin() throws {
        let js = try OwnerTokenScript.source(origin: URL(string: "http://127.0.0.1:8790/")!, token: "abc-_123")
        #expect(js.contains("location.origin!=='http://127.0.0.1:8790'"))
        #expect(js.contains("'__chopitupShellToken'"))
        #expect(js.contains("value:\"abc-_123\""))
        #expect(js.contains("writable:false"))
        #expect(js.contains("enumerable:false"))
    }

    @Test func a_token_cannot_close_the_string_it_sits_in() throws {
        let js = try OwnerTokenScript.source(origin: URL(string: "http://127.0.0.1:8790/")!, token: "a\"b</script>c")
        #expect(!js.contains("a\"b"))
        #expect(!js.contains("</script>"))
    }

    @Test func an_empty_token_or_an_odd_origin_is_refused() {
        #expect(throws: (any Error).self) { try OwnerTokenScript.source(origin: URL(string: "http://127.0.0.1:8790/")!, token: "") }
        #expect(throws: (any Error).self) { try OwnerTokenScript.source(origin: URL(string: "http://a'b:1/")!, token: "t") }
    }

    @Test func a_minted_token_is_43_url_safe_characters_and_never_repeats() {
        let a = OwnerTokenScript.mintToken(), b = OwnerTokenScript.mintToken()
        #expect(a.count == 43)
        #expect(a != b)
        #expect(a.allSatisfy { $0.isLetter || $0.isNumber || $0 == "-" || $0 == "_" })
    }
}

// MARK: - Run notices

@Suite struct RunNoticeReaderTests {
    @Test func a_run_event_yields_one_notice_on_the_blank_line() {
        var r = RunNoticeReader()
        #expect(r.feed("event: run") == nil)
        #expect(r.feed(#"data: {"kind":"presented","roomId":"lab","roomName":"Lab","runId":7,"text":"done"}"#) == nil)
        let n = r.feed("")
        #expect(n == RunNotice(kind: "presented", roomId: "lab", roomName: "Lab", runId: 7, text: "done"))
        #expect(n?.title == "Run #7 in Lab presented")
    }

    @Test func comments_other_events_bad_json_and_unknown_kinds_yield_nothing() {
        var r = RunNoticeReader()
        for line in [": keepalive", "", "event: other", #"data: {"kind":"presented","roomId":"lab","runId":1}"#, "",
                     "event: run", "data: {not json", "",
                     "event: run", #"data: {"kind":"exploded","roomId":"lab","runId":1}"#, ""] {
            #expect(r.feed(line) == nil)
        }
    }

    @Test func a_missing_room_name_falls_back_to_the_room_id_and_titles_follow_the_kind() {
        var r = RunNoticeReader()
        _ = r.feed("event: run")
        _ = r.feed(#"data: {"kind":"held","roomId":"lab","runId":3}"#)
        let n = r.feed("")
        #expect(n?.roomName == "lab")
        #expect(n?.text == "")
        #expect(n?.title == "Run #3 in lab held for a usage limit")
        #expect(RunNotice(kind: "parked", roomId: "r", roomName: "R", runId: 2, text: "").title == "Run #2 in R parked")
    }

    @Test func retries_double_up_to_thirty_seconds() {
        #expect(RunNoticeReader.nextRetry(after: 1) == 2)
        #expect(RunNoticeReader.nextRetry(after: 16) == 30)
        #expect(RunNoticeReader.nextRetry(after: 30) == 30)
    }

    @Test func a_room_link_is_the_hub_origin_with_the_room_query() {
        let url = RunNotice.roomURL(origin: URL(string: "http://127.0.0.1:8790/")!, roomId: "a b&c")
        #expect(url.absoluteString == "http://127.0.0.1:8790/?room=a%20b%26c")
    }
}

// MARK: - Hub lock and port files

@Suite struct HubFilesTests {
    func scratch() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("shellcore-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    @Test func no_lock_file_or_an_unheld_one_reads_as_free() throws {
        let dir = try scratch()
        #expect(HubFiles.lockIsHeld(dataDir: dir) == false)
        FileManager.default.createFile(atPath: dir.appendingPathComponent("hub.lock").path, contents: nil)
        #expect(HubFiles.lockIsHeld(dataDir: dir) == false)
    }

    @Test func a_lock_held_with_flock_reads_as_held() throws {
        // .NET's FileShare.None on Unix is an exclusive flock, which is what HubLock takes.
        let dir = try scratch()
        let path = dir.appendingPathComponent("hub.lock").path
        let fd = open(path, O_RDWR | O_CREAT, 0o644)
        #expect(fd >= 0)
        defer { close(fd) }
        #expect(flock(fd, LOCK_EX | LOCK_NB) == 0)
        #expect(HubFiles.lockIsHeld(dataDir: dir) == true)
    }

    @Test func the_port_file_is_read_when_it_holds_a_port() throws {
        let dir = try scratch()
        #expect(HubFiles.readPort(dataDir: dir) == nil)
        try "9123\n".write(to: dir.appendingPathComponent("hub.port"), atomically: true, encoding: .utf8)
        #expect(HubFiles.readPort(dataDir: dir) == 9123)
        try "nope".write(to: dir.appendingPathComponent("hub.port"), atomically: true, encoding: .utf8)
        #expect(HubFiles.readPort(dataDir: dir) == nil)
    }

    @Test func the_log_rotates_past_five_megabytes() throws {
        let dir = try scratch()
        let log = dir.appendingPathComponent("hub.log")
        try Data(count: 10).write(to: log)
        HubFiles.rotateLog(log, limit: 5)
        #expect(FileManager.default.fileExists(atPath: dir.appendingPathComponent("hub.1.log").path))
        #expect(!FileManager.default.fileExists(atPath: log.path))
        try Data(count: 3).write(to: log)
        HubFiles.rotateLog(log, limit: 5)
        #expect(FileManager.default.fileExists(atPath: log.path))
    }

    @Test func the_health_answer_counts_only_with_ok_true() {
        #expect(HubFiles.isHealthy(Data(#"{"ok":true,"schema":15}"#.utf8)))
        #expect(!HubFiles.isHealthy(Data(#"{"ok":false}"#.utf8)))
        #expect(!HubFiles.isHealthy(Data("<html>".utf8)))
    }
}

// MARK: - Log tail

@Suite struct LogTailTests {
    @Test func keeps_the_last_lines_only() {
        var t = LogTail(capacity: 2)
        t.add("a"); t.add("b"); t.add("c")
        #expect(t.lines == ["b", "c"])
    }
}

// MARK: - The hub's environment

@Suite struct HubEnvironmentTests {
    @Test func a_dock_launch_path_gains_the_usual_tool_folders_and_the_token() {
        let env = HubEnvironment.make(base: ["PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "HOME": "/Users/u"],
                                      home: "/Users/u", token: "t", fileExists: { _ in false })
        #expect(env["PATH"] == "/usr/bin:/bin:/usr/sbin:/sbin:/Users/u/.local/bin:/opt/homebrew/bin:/usr/local/bin:/Users/u/.dotnet/tools")
        #expect(env["CHOPITUP_SHELL_TOKEN"] == "t")
        #expect(env["DOTNET_ROOT"] == nil)
    }

    @Test func folders_already_on_path_are_not_repeated_and_an_attached_hub_gets_no_token() {
        let env = HubEnvironment.make(base: ["PATH": "/opt/homebrew/bin:/usr/bin"], home: "/Users/u", token: nil, fileExists: { _ in false })
        #expect(env["PATH"] == "/opt/homebrew/bin:/usr/bin:/Users/u/.local/bin:/usr/local/bin:/Users/u/.dotnet/tools")
        #expect(env["CHOPITUP_SHELL_TOKEN"] == nil)
    }

    @Test func dotnet_tools_get_their_runtime_when_the_sdk_lives_in_home() {
        // pwsh installed as a dotnet tool cannot start without DOTNET_ROOT when dotnet is not in a system folder.
        let env = HubEnvironment.make(base: [:], home: "/Users/u", token: nil, fileExists: { $0 == "/Users/u/.dotnet/dotnet" })
        #expect(env["DOTNET_ROOT"] == "/Users/u/.dotnet")
        let kept = HubEnvironment.make(base: ["DOTNET_ROOT": "/x"], home: "/Users/u", token: nil, fileExists: { _ in true })
        #expect(kept["DOTNET_ROOT"] == "/x")
    }

    @Test func a_token_in_the_shells_own_environment_never_reaches_the_hub_unasked() {
        let env = HubEnvironment.make(base: ["CHOPITUP_SHELL_TOKEN": "stale"], home: "/Users/u", token: nil, fileExists: { _ in false })
        #expect(env["CHOPITUP_SHELL_TOKEN"] == nil)
    }
}

// MARK: - The owner-token script inside real WebKit

@MainActor
@Suite struct OwnerTokenScriptWebKitTests {
    func evaluate(_ origin: String, script: String, _ expression: String) async throws -> Any? {
        let config = WKWebViewConfiguration()
        config.userContentController.addUserScript(WKUserScript(source: script, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        let view = WKWebView(frame: .zero, configuration: config)
        let loaded = LoadWaiter()
        view.navigationDelegate = loaded
        view.loadHTMLString("<!doctype html><p>x</p>", baseURL: URL(string: origin))
        try await loaded.wait()
        return try await view.evaluateJavaScript(expression)
    }

    @Test func the_hub_page_sees_the_token_and_cannot_change_or_list_it() async throws {
        let script = try OwnerTokenScript.source(origin: URL(string: "http://127.0.0.1:8790/")!, token: "tok-123")
        #expect(try await evaluate("http://127.0.0.1:8790/", script: script, "window.__chopitupShellToken") as? String == "tok-123")
        let attempt = "try{window.__chopitupShellToken='x'}catch(e){}; window.__chopitupShellToken + '|' + Object.keys(window).includes('__chopitupShellToken')"
        #expect(try await evaluate("http://127.0.0.1:8790/", script: script, attempt) as? String == "tok-123|false")
    }

    @Test func another_origin_never_sees_the_token() async throws {
        let script = try OwnerTokenScript.source(origin: URL(string: "http://127.0.0.1:8790/")!, token: "tok-123")
        #expect(try await evaluate("http://127.0.0.1:9999/", script: script, "typeof window.__chopitupShellToken") as? String == "undefined")
    }
}

@MainActor
final class LoadWaiter: NSObject, WKNavigationDelegate {
    private var continuation: CheckedContinuation<Void, any Error>?
    private var done: Result<Void, any Error>?

    func wait() async throws {
        if let done { return try done.get() }
        try await withCheckedThrowingContinuation { continuation = $0 }
    }

    private func finish(_ result: Result<Void, any Error>) {
        guard done == nil else { return }
        done = result
        continuation?.resume(with: result)
        continuation = nil
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) { finish(.success(())) }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) { finish(.failure(error)) }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) { finish(.failure(error)) }
}
