import AppKit
import CameraKit
import SwiftUI

/// Single-key shortcuts for the main window: ; and ' step focus, space takes a photo,
/// P toggles peaking. They are not menu shortcuts because those would also fire while
/// typing these characters into a text field, such as a password in Settings.
@MainActor
final class Hotkeys {
    private var monitor: Any?

    func install() {
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            MainActor.assumeIsolated { Self.handle(event) } ? nil : event
        }
    }

    /// Returns true if the key was used.
    static func handle(_ event: NSEvent) -> Bool {
        guard let window = event.window, window === WindowFinder.mainWindow, window.attachedSheet == nil,
              !(window.firstResponder is NSText) else { return false }
        let model = AppModel.shared
        let modifiers = event.modifierFlags.intersection([.command, .control, .option, .shift])
        switch event.charactersIgnoringModifiers {
        case ";", "'":
            let size: FocusStep.Size
            switch modifiers {
            case []: size = .small
            case .command: size = .medium
            case .control: size = .big
            default: return false
            }
            guard model.session == .live else { return false }
            model.nudge(FocusStep(event.charactersIgnoringModifiers == ";" ? .near : .far, size))
        case " " where modifiers.isEmpty && model.session == .live:
            if !event.isARepeat { model.takePhoto() }
        case "p" where modifiers.isEmpty:
            if !event.isARepeat { model.peaking.toggle() }
        default:
            return false
        }
        return true
    }
}

/// Remembers which window is the live view window, and opens it in full screen.
struct WindowFinder: NSViewRepresentable {
    @MainActor static weak var mainWindow: NSWindow?

    private final class Finder: NSView {
        override func viewDidMoveToWindow() {
            guard let window, window !== WindowFinder.mainWindow else { return }
            WindowFinder.mainWindow = window
            window.isRestorable = false  // a restored full screen window would be toggled back out
            window.collectionBehavior.insert(.fullScreenPrimary)
            DispatchQueue.main.async {
                if !window.styleMask.contains(.fullScreen) { window.toggleFullScreen(nil) }
            }
        }
    }

    func makeNSView(context: Context) -> NSView { Finder() }
    func updateNSView(_ view: NSView, context: Context) {}
}
