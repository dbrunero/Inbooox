// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "Inbooox",
    platforms: [.macOS(.v14)],
    products: [
        .executable(name: "Inbooox", targets: ["Inbooox"]),
        .library(name: "InboooxCore", targets: ["InboooxCore"]),
    ],
    targets: [
        .target(name: "InboooxCore"),
        .executableTarget(name: "Inbooox", dependencies: ["InboooxCore"]),
        .testTarget(name: "InboooxCoreTests", dependencies: ["InboooxCore"]),
    ],
    swiftLanguageModes: [.v5]
)
