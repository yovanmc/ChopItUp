import Foundation

/// The environment the shell starts the hub with.
///
/// An app opened from the Dock or Finder inherits launchd's PATH (`/usr/bin:/bin:/usr/sbin:/sbin`),
/// which has none of the folders the model CLIs, node and pwsh live in. The hub finds the CLIs itself,
/// but what it starts inherits its PATH, and a `#!/usr/bin/env node` script dies without node on it. So
/// the usual tool folders are appended (never prepended, so a PATH the owner set still wins).
public enum HubEnvironment {
    public static func usualFolders(home: String) -> [String] {
        ["\(home)/.local/bin", "/opt/homebrew/bin", "/usr/local/bin", "\(home)/.dotnet/tools"]
    }

    /// `token` is the launch's owner token, or nil for a hub the shell did not mint one for. A token
    /// already in the shell's own environment is always dropped.
    public static func make(base: [String: String], home: String, token: String?,
                            fileExists: (String) -> Bool = FileManager.default.fileExists(atPath:)) -> [String: String] {
        var env = base
        var path = (env["PATH"] ?? "").split(separator: ":").map(String.init)
        for folder in usualFolders(home: home) where !path.contains(folder) { path.append(folder) }
        env["PATH"] = path.joined(separator: ":")
        // A dotnet tool (pwsh, which runs background jobs) needs DOTNET_ROOT when the SDK is in home.
        if env["DOTNET_ROOT"] == nil, fileExists("\(home)/.dotnet/dotnet") { env["DOTNET_ROOT"] = "\(home)/.dotnet" }
        env[OwnerTokenScript.environmentVariable] = token
        return env
    }
}
