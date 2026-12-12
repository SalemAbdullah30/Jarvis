// swift-tools-version:5.9
// JARVIS Mobile's pure logic: what you said -> which command, times, app links, phone numbers. No iPhone APIs here, so
// it builds and tests on a Mac with `swift test` (GitHub runs this on every change).
import PackageDescription

let package = Package(
    name: "JarvisMobileCore",
    platforms: [.iOS(.v16), .macOS(.v13)],
    products: [
        .library(name: "JarvisMobileCore", targets: ["JarvisMobileCore"]),
    ],
    targets: [
        .target(name: "JarvisMobileCore"),
        .testTarget(name: "JarvisMobileCoreTests", dependencies: ["JarvisMobileCore"]),
    ]
)
