import SwiftUI

struct AndroidProjectionSetupControls: View {
    @ObservedObject var setup: AndroidProjectionSetup
    let fingerprint: @MainActor () -> String?
    @State private var showsWireless = false
    @State private var address = ""
    @State private var code = ""
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if InstalledAdbClient.locate() == nil {
                Link("Download Android SDK Platform-Tools", destination: URL(string: "https://developer.android.com/tools/releases/platform-tools")!)
            }
            HStack(spacing: 12) {
                RedesignActionButton(title: setup.isBusy ? "Setting up…" : "Set up Mac start", primary: true) {
                    Task { await setup.configure(fingerprint: fingerprint) }
                }
                .frame(width: 200)
                .disabled(setup.isBusy)
                if setup.isBusy { ProgressView().controlSize(.small) }
                if let message = setup.message {
                    Text(LocalizedStringKey(message))
                        .font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66))
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            Button {
                withAnimation(reduceMotion ? nil : RedesignMotion.page) { showsWireless.toggle() }
            } label: {
                HStack(spacing: 7) {
                    Image(systemName: showsWireless ? "chevron.up" : "chevron.down")
                    Text("Connect over Wi-Fi")
                }
                .font(.system(size: 11, weight: .medium))
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
                .skeinLinkRowSurface(cornerRadius: 10)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
            .disabled(setup.isBusy)
            if showsWireless {
                Text("On Android, open Wireless debugging and choose Pair device with pairing code. Enter the address and code shown there.")
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66))
                    .skeinLinkHeadingInset()
                HStack(alignment: .bottom, spacing: 12) {
                    setupField("Android address and port", text: $address, secure: false)
                    setupField("Pairing code", text: $code, secure: true)
                    RedesignActionButton(title: "Connect", primary: true) {
                        let enteredCode = code
                        code = ""
                        Task { await setup.pair(address: address, code: enteredCode, fingerprint: fingerprint) }
                    }
                    .frame(width: 150)
                    .disabled(setup.isBusy || address.isEmpty || code.isEmpty)
                }
                .transition(.opacity)
            }
        }
    }

    private func setupField(_ title: LocalizedStringKey, text: Binding<String>, secure: Bool) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(.system(size: 11)).skeinLinkHeadingInset()
            Group {
                if secure { SecureField(title, text: text) }
                else { TextField(title, text: text) }
            }
            .textFieldStyle(.plain)
            .font(.system(size: 12))
            .padding(10)
            .skeinLinkRowSurface(cornerRadius: 10)
            .disabled(setup.isBusy)
        }
    }
}
