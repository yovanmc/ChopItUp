// swift-tools-version:6.0
import PackageDescription

// The Mac shell: a window and a menu bar icon around the hub. ShellCore holds every decision that can
// be tested without a window (paths, the navigation lock, the owner-token script, the run-notice
// stream, the hub lock probe). ChopItUp is the AppKit app that wires them to real windows.
let package = Package(
    name: "ChopItUpMac",
    platforms: [.macOS(.v14)],
    products: [.executable(name: "ChopItUp", targets: ["ChopItUp"])],
    targets: [
        .target(name: "ShellCore"),
        .executableTarget(name: "ChopItUp", dependencies: ["ShellCore"]),
        .testTarget(name: "ShellCoreTests", dependencies: ["ShellCore"]),
    ]
)
