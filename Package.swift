// swift-tools-version: 6.2

import PackageDescription

let package = Package(
    name: "CodexAccountSwitcher",
    products: [
        .library(name: "SwitcherCore", targets: ["SwitcherCore"]),
        .executable(name: "SwitcherHost", targets: ["SwitcherHost"]),
    ],
    targets: [
        .target(name: "SwitcherPlatform", linkerSettings: [
            .linkedLibrary("advapi32"),
            .linkedLibrary("ole32"),
        ]),
        .target(name: "SwitcherCore", dependencies: ["SwitcherPlatform"]),
        .executableTarget(name: "SwitcherHost", dependencies: ["SwitcherCore"]),
        .testTarget(name: "SwitcherCoreTests", dependencies: [
            "SwitcherCore", "SwitcherHost", "SwitcherPlatform",
        ]),
    ]
)
