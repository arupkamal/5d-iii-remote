import CameraKit
import SwiftUI
import UniformTypeIdentifiers

@MainActor
final class UploadForm: ObservableObject {
    enum Result: Equatable { case testing, ok(String), failed(String) }

    @Published var settings = UploadSettings()
    @Published var secrets: [UploadDestination: String] = [:]
    @Published var results: [UploadDestination: Result] = [:]
    @Published var saveError: String?
    private var savedSettings = UploadSettings()
    private var savedSecrets: [UploadDestination: String] = [:]

    var hasChanges: Bool { settings != savedSettings || secrets != savedSecrets }

    func load() {
        settings = .load()
        secrets = [.s3: Secrets.get(.s3), .ftp: Secrets.get(.ftp)]
        savedSettings = settings
        savedSecrets = secrets
        results = [:]
        saveError = nil
    }

    @discardableResult func save() -> Bool {
        do {
            settings = trimmed(settings)
            try settings.save()
            savedSettings = settings
            for (destination, value) in secrets where savedSecrets[destination] != value {
                try Secrets.set(destination, value)
                savedSecrets[destination] = value
            }
            saveError = nil
            return true
        } catch {
            saveError = "Could not save: \(error.localizedDescription)"
            return false
        }
    }

    /// Tests what is on screen, without saving it.
    func test(_ destination: UploadDestination) {
        results[destination] = .testing
        let settings = trimmed(settings), secret = secrets[destination] ?? ""
        Task.detached {
            let result: Result
            do { result = .ok(try Uploader.test(destination, settings, secret: secret)) } catch {
                result = .failed("Failed: \(Uploader.short(error)).")
            }
            await MainActor.run { self.results[destination] = result }
        }
    }

    func secret(_ destination: UploadDestination) -> Binding<String> {
        Binding(get: { self.secrets[destination] ?? "" }, set: { self.secrets[destination] = $0 })
    }

    private func trimmed(_ input: UploadSettings) -> UploadSettings {
        var s = input
        for path in [\UploadSettings.s3.bucket, \.s3.prefix, \.s3.region, \.s3.accessKeyID, \.s3.endpointURL,
                     \.gcs.bucket, \.gcs.prefix, \.gcs.credentialsFile, \.ftp.host, \.ftp.username, \.ftp.remoteDir] {
            s[keyPath: path] = s[keyPath: path].trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return s
    }
}

struct UploadSettingsView: View {
    @StateObject private var form = UploadForm()

    var body: some View {
        VStack(spacing: 0) {
            TabView {
                s3.tabItem { Label("Amazon S3", systemImage: "shippingbox") }
                gcs.tabItem { Label("Google Cloud", systemImage: "cloud") }
                ftp.tabItem { Label("FTP", systemImage: "server.rack") }
            }
            HStack {
                if let error = form.saveError {
                    Text(error).foregroundStyle(.red)
                } else {
                    Text("Photos are always saved to Pictures/5D Mark III too.").foregroundStyle(.secondary)
                }
                Spacer()
                Button("Revert") { form.load() }.disabled(!form.hasChanges)
                Button("Save") { form.save() }.keyboardShortcut("s").buttonStyle(.borderedProminent)
                    .disabled(!form.hasChanges)
            }
            .font(.callout).padding()
        }
        .frame(width: 540, height: 530)
        .onAppear { form.load() }
    }

    private var s3: some View {
        Form {
            Section { Toggle("Upload every photo to Amazon S3", isOn: $form.settings.s3.enabled) }
            Section {
                TextField("Bucket", text: $form.settings.s3.bucket)
                TextField("Folder", text: $form.settings.s3.prefix, prompt: Text("Optional"))
                TextField("Region", text: $form.settings.s3.region, prompt: Text("us-east-1"))
                TextField("Access key ID", text: $form.settings.s3.accessKeyID)
                SecureField("Secret access key", text: form.secret(.s3))
                TextField("Endpoint URL", text: $form.settings.s3.endpointURL, prompt: Text("Only for S3-compatible services"))
            } footer: { hint("Leave the access key empty to use the keys saved by “aws configure”.") }
            test(.s3)
        }
        .formStyle(.grouped)
    }

    private var gcs: some View {
        Form {
            Section { Toggle("Upload every photo to Google Cloud Storage", isOn: $form.settings.gcs.enabled) }
            Section {
                TextField("Bucket", text: $form.settings.gcs.bucket)
                TextField("Folder", text: $form.settings.gcs.prefix, prompt: Text("Optional"))
                HStack {
                    TextField("Key file", text: $form.settings.gcs.credentialsFile, prompt: Text("Service account JSON"))
                    Button("Choose…", action: chooseKeyFile)
                }
            } footer: { hint("Leave the key file empty to use your gcloud application-default sign-in.") }
            test(.gcs)
        }
        .formStyle(.grouped)
    }

    private var ftp: some View {
        Form {
            Section { Toggle("Upload every photo to an FTP server", isOn: $form.settings.ftp.enabled) }
            Section {
                TextField("Server", text: $form.settings.ftp.host, prompt: Text("ftp.example.com"))
                TextField("Port", value: $form.settings.ftp.port, format: .number.grouping(.never))
                TextField("Username", text: $form.settings.ftp.username)
                SecureField("Password", text: form.secret(.ftp))
                TextField("Folder", text: $form.settings.ftp.remoteDir, prompt: Text("Optional"))
                Toggle("Use FTPS (encrypted)", isOn: $form.settings.ftp.tls)
            } footer: {
                hint(form.settings.ftp.tls ? "FTPS encrypts your password and photos."
                     : "Plain FTP sends your password unencrypted. Turn this on if your server supports it.")
            }
            test(.ftp)
        }
        .formStyle(.grouped)
    }

    private func hint(_ text: String) -> some View {
        Text(text).font(.caption).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading)
    }

    private func test(_ destination: UploadDestination) -> some View {
        Section {
            HStack {
                Button("Test Connection") { form.test(destination) }.disabled(form.results[destination] == .testing)
                switch form.results[destination] {
                case .testing: ProgressView().controlSize(.small)
                case .ok(let text): Label(text, systemImage: "checkmark.circle.fill").foregroundStyle(.green)
                case .failed(let text): Label(text, systemImage: "xmark.circle.fill").foregroundStyle(.red)
                case nil: EmptyView()
                }
                Spacer()
            }
        }
    }

    private func chooseKeyFile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.message = "Choose the service account key (JSON)"
        if panel.runModal() == .OK, let url = panel.url { form.settings.gcs.credentialsFile = url.path }
    }
}
