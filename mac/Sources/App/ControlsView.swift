import CameraKit
import SwiftUI

/// The panel on the right: photo, exposure, focus steps and focus assist.
struct ControlsView: View {
    @ObservedObject var model: AppModel
    let display: FrameDisplay

    var body: some View {
        Form {
            Section {
                Button { model.takePhoto() } label: {
                    Label(model.isCapturing ? "Taking Photo…" : "Take Photo", systemImage: "camera.fill")
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent).controlSize(.large)
                .disabled(!model.canShoot)
                .help("Space")
            }
            Section("Exposure") {
                LabeledContent("Mode dial", value: model.exposure?.modeName ?? "–")
                ForEach(ExposureSetting.allCases, id: \.self) { ExposureRow(model: model, setting: $0) }
                Button("Refresh") { model.refreshExposure() }
                    .help("Read the settings again after changing them on the camera")
            }
            .disabled(model.session != .live)
            Section("Focus") {
                LabeledContent("Nearer") { steps(.near) }
                LabeledContent("Farther") { steps(.far) }
                Text("Keys: **;** nearer, **'** farther. Add ⌘ for medium or ⌃ for big steps.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            .disabled(model.session != .live)
            Section("Picture") {
                Toggle("Invert colors", isOn: $model.inverted).toggleStyle(.checkbox)
                Text("Every photo is also saved as an inverted JPEG. The original is not changed.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Focus assist") {
                Toggle("Focus peaking (P)", isOn: $model.peaking)
                Picker("Sensitivity", selection: $model.sensitivity) {
                    ForEach(PeakingSensitivity.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                }
                SharpnessView(display: display) { model.processor.resetScore() }
            }
        }
        .formStyle(.grouped)
    }

    private func steps(_ direction: FocusStep.Direction) -> some View {
        HStack(spacing: 4) {
            ForEach(FocusStep.Size.allCases, id: \.self) { size in
                Button { model.nudge(FocusStep(direction, size)) } label: {
                    Text(String(repeating: direction == .near ? "‹" : "›", count: size.rawValue))
                        .font(.title3.bold()).frame(width: 26)
                }
                .help("\(direction == .near ? "Nearer" : "Farther"), \(size.name) step")
                .accessibilityLabel("\(direction == .near ? "Nearer" : "Farther"), \(size.name) step")
            }
        }
    }
}

private struct ExposureRow: View {
    @ObservedObject var model: AppModel
    let setting: ExposureSetting

    var body: some View {
        let current = model.exposure?.settings[setting]
        if let current, current.choices.count > 1 {
            Picker(setting.label, selection: Binding(get: { current.value }, set: { model.set(setting, to: $0) })) {
                if !current.choices.contains(current.value) { Text(shown(current.value)).tag(current.value) }
                ForEach(current.choices, id: \.self) { Text(shown($0)).tag($0) }
            }
        } else {
            LabeledContent(setting.label, value: current.map { shown($0.value) } ?? "–")
                .help("The mode dial decides this. M = all three, Av = aperture, Tv = shutter speed.")
        }
    }

    private func shown(_ value: String) -> String {
        if value.lowercased() == "auto" { return "Auto" }
        return setting == .aperture && Double(value) != nil ? "f/\(value)" : value
    }
}

/// Live sharpness number with a bar that fills up at the best focus seen so far.
private struct SharpnessView: View {
    @ObservedObject var display: FrameDisplay
    let reset: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                Text("Sharpness")
                Spacer()
                Text(display.score.map { String(format: "%.1f", $0.current) } ?? "–")
                    .font(.title2.monospacedDigit().bold()).foregroundStyle(color)
            }
            ProgressView(value: min(max(display.score?.ratio ?? 0, 0), 1)).tint(color)
            HStack {
                Text("Best \(display.score.map { String(format: "%.1f", $0.best) } ?? "–")")
                    .font(.callout.monospacedDigit()).foregroundStyle(.secondary)
                Spacer()
                Button("Reset Best", action: reset).controlSize(.small)
            }
            Text("Zoom in, then step focus until the bar is full.").font(.caption).foregroundStyle(.secondary)
        }
    }

    private var color: Color {
        guard let ratio = display.score?.ratio else { return .secondary }
        return ratio >= 0.97 ? .green : ratio >= 0.85 ? .orange : .red
    }
}
