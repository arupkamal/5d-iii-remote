import CameraKit
import SwiftUI

// Views here use ObservableObject instead of @State: in the current SDK @State is a
// macro that only ships with the full Xcode, and this app builds with the command line tools.

@main
struct FiveDMarkIIIApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @ObservedObject private var model = AppModel.shared

    var body: some Scene {
        Window("5D III Remote", id: "main") {
            MainView(model: model)
                .background(WindowFinder())
        }
        .defaultSize(width: 1240, height: 760)
        .commands { CameraCommands(model: model) }

        Settings { UploadSettingsView() }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let hotkeys = Hotkeys()

    func applicationDidFinishLaunching(_ notification: Notification) {
        CameraLibrary.useBundledDrivers()
        NSWindow.allowsAutomaticWindowTabbing = false
        hotkeys.install()
        AppModel.shared.watchUSB()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        let model = AppModel.shared
        if model.uploader.isBusy {
            let alert = NSAlert()
            alert.messageText = "A photo is still uploading"
            alert.informativeText = "If you quit now the upload is cancelled. The photo stays in Pictures/5D Mark III."
            alert.addButton(withTitle: "Keep Uploading")
            alert.addButton(withTitle: "Quit Anyway")
            if alert.runModal() == .alertFirstButtonReturn { return .terminateCancel }
        }
        // Hand the camera back properly (live view off, USB released) before quitting.
        model.stopAndWait()
        return .terminateNow
    }
}

struct CameraCommands: Commands {
    @ObservedObject var model: AppModel

    var body: some Commands {
        CommandGroup(replacing: .newItem) {}
        CommandMenu("Camera") {
            Button(model.session == .off ? "Start Live View" : "Stop Live View") { model.toggleLiveView() }
                .keyboardShortcut("l")
                .disabled(!model.canToggleLiveView)
            Button("Take Photo") { model.takePhoto() }
                .keyboardShortcut("t")
                .disabled(!model.canShoot)
            Divider()
            ForEach(Array([1, 5, 10].enumerated()), id: \.element) { index, level in
                Button("Zoom \(level)×") { model.setZoom(level) }
                    .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")))
                    .disabled(model.session != .live)
            }
            Divider()
            Toggle("Focus Peaking", isOn: $model.peaking)
            Toggle("Invert Colors", isOn: $model.inverted)
            Button("Reset Best Sharpness") { model.processor.resetScore() }
            Divider()
            Button("Open Photos Folder") { model.openPhotosFolder() }
                .keyboardShortcut("o", modifiers: [.command, .shift])
        }
    }
}
