import Foundation

/// A run event from the hub's `GET /api/runs/events` stream. The shape and the three kinds repeat
/// `ChopItUp.Hub.Realtime.RunNotice`.
public struct RunNotice: Equatable, Sendable, Decodable {
    public static let kinds: Set<String> = ["presented", "parked", "held"]

    public let kind: String
    public let roomId: String
    public let roomName: String
    public let runId: Int64
    public let text: String

    public init(kind: String, roomId: String, roomName: String, runId: Int64, text: String) {
        self.kind = kind
        self.roomId = roomId
        self.roomName = roomName
        self.runId = runId
        self.text = text
    }

    enum CodingKeys: String, CodingKey { case kind, roomId, roomName, runId, text }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        kind = try c.decode(String.self, forKey: .kind)
        roomId = try c.decode(String.self, forKey: .roomId)
        runId = try c.decode(Int64.self, forKey: .runId)
        let name = try c.decodeIfPresent(String.self, forKey: .roomName) ?? ""
        roomName = name.isEmpty ? roomId : name
        text = try c.decodeIfPresent(String.self, forKey: .text) ?? ""
    }

    /// The notification title: which run, where, and what happened.
    public var title: String {
        switch kind {
        case "presented": "Run #\(runId) in \(roomName) presented"
        case "held": "Run #\(runId) in \(roomName) held for a usage limit"
        default: "Run #\(runId) in \(roomName) parked"
        }
    }

    /// The page that opens a room: the hub origin with `?room=<id>`.
    public static func roomURL(origin: URL, roomId: String) -> URL {
        var parts = URLComponents(url: origin, resolvingAgainstBaseURL: false)!
        parts.path = "/"
        parts.percentEncodedQuery = "room=" + (roomId.addingPercentEncoding(withAllowedCharacters: .alphanumerics.union(CharacterSet(charactersIn: "-_.~"))) ?? "")
        return parts.url!
    }
}

/// Reads the server-sent event stream one line at a time. A blank line ends an event. An `event: run`
/// whose data is a notice of a known kind yields it. Anything else (comments, other events, malformed
/// JSON, an unknown kind) yields nothing.
public struct RunNoticeReader: Sendable {
    public static let firstRetry: Double = 1
    public static let longestRetry: Double = 30

    private var event: String?
    private var data = ""

    public init() {}

    public static func nextRetry(after seconds: Double) -> Double { min(seconds * 2, longestRetry) }

    public mutating func feed(_ line: String) -> RunNotice? {
        if line.isEmpty { return dispatch() }
        if line.hasPrefix(":") { return nil }
        let field: Substring, value: Substring
        if let colon = line.firstIndex(of: ":") {
            field = line[..<colon]
            var v = line[line.index(after: colon)...]
            if v.first == " " { v = v.dropFirst() }
            value = v
        } else {
            field = Substring(line)
            value = ""
        }
        if field == "event" { event = String(value) }
        else if field == "data" { data += (data.isEmpty ? "" : "\n") + value }
        return nil
    }

    private mutating func dispatch() -> RunNotice? {
        defer { event = nil; data = "" }
        guard event == "run", !data.isEmpty,
              let notice = try? JSONDecoder().decode(RunNotice.self, from: Data(data.utf8)),
              !notice.roomId.isEmpty, notice.runId > 0, RunNotice.kinds.contains(notice.kind) else { return nil }
        return notice
    }
}
