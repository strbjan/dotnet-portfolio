// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "MacAudioMixer",
    platforms: [.macOS(.v26)],
    targets: [.executableTarget(name: "MacAudioMixer")],
    swiftLanguageModes: [.v5]
)
