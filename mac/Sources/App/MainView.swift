import CameraKit
import SwiftUI

struct MainView: View {
    @ObservedObject var model: AppModel

    var body: some View {
        VStack(spacing: 0) {
            picture
            Divider()
            StatusBar(model: model)
        }
        .frame(minWidth: 560, minHeight: 420)
        .inspector(isPresented: $model.showsControls) {
            ControlsView(model: model, display: model.display)
                .inspectorColumnWidth(min: 270, ideal: 290, max: 360)
        }
        .toolbar {
            ToolbarItem(placement: .principal) {
                Picker("Zoom", selection: Binding(get: { model.zoom }, set: { model.setZoom($0) })) {
                    ForEach([1, 5, 10], id: \.self) { Text("\($0)×").tag($0) }
                }
                .pickerStyle(.segmented)
                .disabled(model.session != .live)
                .help("Magnify around the focus point (⌘1, ⌘2, ⌘3)")
            }
            ToolbarItemGroup(placement: .primaryAction) {
                Button { model.toggleLiveView() } label: {
                    if model.session == .off {
                        Label("Start Live View", systemImage: "play.fill")
                    } else {
                        Label("Stop Live View", systemImage: "stop.fill")
                    }
                }
                .disabled(!model.canToggleLiveView)
                .help(model.session == .off ? "Start live view (⌘L)" : "Stop live view (⌘L)")
                Button { model.openPhotosFolder() } label: { Label("Photos", systemImage: "folder") }
                    .help("Show saved photos in Finder")
                SettingsLink { Label("Uploads", systemImage: "icloud.and.arrow.up") }
                    .help("Upload settings")
                Button { model.showsControls.toggle() } label: { Label("Controls", systemImage: "sidebar.trailing") }
                    .help("Show or hide the controls")
            }
        }
    }

    private var picture: some View {
        ZStack {
            Color.black
            if model.session == .live || model.session == .stopping {
                LivePicture(display: model.display)
                    .overlay { FocusOverlay(model: model) }
                    .aspectRatio(3 / 2, contentMode: .fit)
            } else {
                WelcomeView(model: model)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

/// Takes clicks on the picture and draws the focus frame.
private struct FocusOverlay: View {
    @ObservedObject var model: AppModel

    var body: some View {
        GeometryReader { area in
            let size = area.size
            Color.clear
                .contentShape(Rectangle())
                .gesture(SpatialTapGesture().onEnded { tap in
                    guard size.width > 0, size.height > 0 else { return }
                    model.focus(click: CGPoint(x: tap.location.x / size.width, y: tap.location.y / size.height))
                })
                .accessibilityLabel("Live view. Click to focus.")
            if model.zoom != 1 {
                frame(40, 40).position(x: size.width / 2, y: size.height / 2)
            } else if model.showsFocusFrame {
                let centre = FrameGeometry.center(model.focusPoint)
                frame(size.width / 5, size.height / 5)
                    .position(x: centre.x * size.width, y: centre.y * size.height)
            }
        }
        .pointerStyle(.rectSelection)
    }

    private func frame(_ width: CGFloat, _ height: CGFloat) -> some View {
        Rectangle().stroke(.green, lineWidth: 1.5).shadow(color: .black, radius: 1)
            .frame(width: width, height: height).allowsHitTesting(false)
    }
}

/// Shown instead of the picture until live view runs.
private struct WelcomeView: View {
    @ObservedObject var model: AppModel

    var body: some View {
        VStack(spacing: 14) {
            if model.session == .connecting {
                ProgressView().controlSize(.large)
                Text(model.status).foregroundStyle(.secondary)
            } else {
                Image(systemName: model.usb.isConnected ? "camera.aperture" : "cable.connector.slash")
                    .font(.system(size: 56, weight: .thin))
                    .foregroundStyle(model.usb.isConnected ? .green : .secondary)
                Text(title).font(.title2)
                Text(detail).foregroundStyle(.secondary).multilineTextAlignment(.center).frame(maxWidth: 420)
                if let problem = model.problem {
                    Label(problem, systemImage: "exclamationmark.triangle.fill")
                        .foregroundStyle(.orange).frame(maxWidth: 460)
                }
                Button("Start Live View") { model.start() }
                    .buttonStyle(.borderedProminent).controlSize(.large)
                    .disabled(!model.usb.isConnected)
            }
        }
        .padding()
        .environment(\.colorScheme, .dark)
    }

    private var title: String {
        switch model.usb {
        case .connected: "Canon EOS 5D Mark III connected"
        case .otherCanon: "Different Canon device"
        case .missing: "Camera not connected"
        }
    }

    private var detail: String {
        switch model.usb {
        case .connected: "Set the lens switch to AF to focus from here."
        case .otherCanon(let name): "\(name) is connected, but this app only works with the 5D Mark III."
        case .missing: "Switch the camera on and plug its USB cable into this Mac. If it was connected before, "
            + "it may have switched itself off: half-press the shutter button to wake it."
        }
    }
}

private struct StatusBar: View {
    @ObservedObject var model: AppModel

    var body: some View {
        HStack(spacing: 8) {
            Circle().fill(model.usb.isConnected ? .green : .red).frame(width: 8, height: 8)
            Text(model.usb.isConnected ? "Connected" : "Not connected")
            if !model.status.isEmpty {
                Divider().frame(height: 12)
                Text(model.status).foregroundStyle(.secondary).help(model.status)
            }
            Spacer()
            if !model.uploadStatus.isEmpty {
                Label(model.uploadStatus, systemImage: model.uploadFailed ? "exclamationmark.icloud" : "icloud.and.arrow.up")
                    .foregroundStyle(model.uploadFailed ? .orange : .secondary).help(model.uploadStatus)
            }
        }
        .font(.callout).lineLimit(1)
        .padding(.horizontal, 12).padding(.vertical, 7)
    }
}
