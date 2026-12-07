// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "ElevatePrintClient",
    platforms: [.macOS(.v13)],
    products: [.executable(name: "ElevatePrintClient", targets: ["ElevatePrintClient"])],
    targets: [
        .executableTarget(name: "ElevatePrintClient", path: "Sources/Client", resources: [.copy("install-printer.sh"), .copy("elevate-pdf.ppd")])
    ]
)
