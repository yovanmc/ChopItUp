import Foundation
import Security

/// How the launch-scoped owner bearer reaches the page.
///
/// The owner's real token is hashed at rest, so the shell cannot read it and must not try. Instead it
/// mints 32 random bytes per launch, hands them to the hub it starts in `CHOPITUP_SHELL_TOKEN` (which
/// the hub deletes from its own environment before any spawn can inherit it), and this script hands
/// the same value to the page. It runs at document start on every document, before any page script,
/// and puts the value on a non-enumerable, non-writable `window` property and nowhere else: not
/// `localStorage`, not a cookie, not the web view's data store on disk. A stored copy would be readable
/// by any process running as this user, a spawn included. This one dies with the window.
///
/// A hub the shell attached to (rather than started) gets no script: the shell holds no credential for it.
public enum OwnerTokenScript {
    /// The page global the client's `readOwnerToken()` consults before storage.
    public static let globalName = "__chopitupShellToken"

    /// Must match `ChopItUp.Hub.Hosting.HubOptions.ShellTokenEnvVar`.
    public static let environmentVariable = "CHOPITUP_SHELL_TOKEN"

    public struct BadInput: Error, CustomStringConvertible {
        public let description: String
    }

    /// 32 random bytes, base64url without padding: 43 characters.
    public static func mintToken() -> String {
        var bytes = [UInt8](repeating: 0, count: 32)
        let status = SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes)
        precondition(status == errSecSuccess, "SecRandomCopyBytes failed (\(status))")
        return Data(bytes).base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }

    /// The per-document script for `origin`. The origin guard means a document from anywhere else
    /// (the navigation lock is the first line of defence) is never handed the credential.
    public static func source(origin: URL, token: String) throws -> String {
        guard !token.isEmpty else { throw BadInput(description: "empty token") }
        let authority = NavigationPolicy.authority(origin)
        // The authority goes into a JS string literal unescaped, so it is validated instead.
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: ".:/-_[]"))
        guard origin.host != nil, authority.unicodeScalars.allSatisfy({ allowed.contains($0) && $0.isASCII }) else {
            throw BadInput(description: "'\(authority)' is not an origin this script can guard on")
        }
        return "(function(){try{if(location.origin!=='\(authority)')return;"
            + "Object.defineProperty(window,'\(globalName)',{value:\(jsString(token)),writable:false,configurable:false,enumerable:false});"
            + "}catch(e){}})();"
    }

    /// A double-quoted JS string literal with every character that could end the literal or the
    /// surrounding markup escaped.
    static func jsString(_ s: String) -> String {
        var out = "\""
        for scalar in s.unicodeScalars {
            switch scalar {
            case "a"..."z", "A"..."Z", "0"..."9", "-", "_", ".", "~": out.unicodeScalars.append(scalar)
            default:
                if scalar.value > 0xFFFF {
                    out += String(format: "\\u{%X}", scalar.value)
                } else {
                    out += String(format: "\\u%04X", scalar.value)
                }
            }
        }
        return out + "\""
    }
}
