// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "Aura",
    platforms: [.macOS("14.2")],
    targets: [
        .executableTarget(
            name: "Aura",
            path: "Sources/Aura"
        )
    ]
)
