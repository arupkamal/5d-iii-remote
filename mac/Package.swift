// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "FiveDMarkIII",
    platforms: [.macOS("27.0")],
    targets: [
        .systemLibrary(name: "CGPhoto2", pkgConfig: "libgphoto2", providers: [.brew(["libgphoto2"])]),
        // Camera, focus peaking and uploads: no user interface.
        .target(name: "CameraKit", dependencies: ["CGPhoto2"]),
        .executableTarget(name: "FiveDMarkIII", dependencies: ["CameraKit"], path: "Sources/App"),
        // Command-line check of CameraKit against a real camera or test servers.
        .executableTarget(name: "enginetest", dependencies: ["CameraKit"]),
    ]
)
