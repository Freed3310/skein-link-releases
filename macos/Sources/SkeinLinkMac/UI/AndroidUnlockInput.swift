import SwiftUI

struct AndroidUnlockInput: View {
    let onSend: (String) -> Void
    let onCancel: () -> Void
    @State private var secret = ""
    @FocusState private var inputFocused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Unlock Android")
                .font(.system(size: 17, weight: .semibold)).skeinLinkHeadingInset()
            Text("Android hides the unlock screen. Enter your Android's PIN or password here; your Android will check it as usual. For a pattern, unlock on Android.")
                .font(.system(size: 12))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66))
                .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            SecureField("Android PIN or password", text: $secret)
                .textFieldStyle(.plain)
                .font(.system(size: 14))
                .padding(12)
                .skeinLinkRowSurface(cornerRadius: 11)
                .focused($inputFocused)
                .onSubmit(send)
            Text("Used only for this attempt. Skein Link doesn't save your password.")
                .font(.system(size: 11))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66)).skeinLinkHeadingInset()
            HStack(spacing: 12) {
                RedesignActionButton(title: "Cancel") {
                    secret = ""
                    onCancel()
                }
                RedesignActionButton(title: "Send to Android", primary: true, action: send)
                    .disabled(secret.isEmpty || secret.count > 128)
            }
        }
        .padding(20)
        .frame(width: 360)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .skeinLinkWindowGlassSurface()
        .onAppear { inputFocused = true }
        .onDisappear { secret = "" }
    }

    private func send() {
        guard !secret.isEmpty, secret.count <= 128 else { return }
        let entered = secret
        secret = ""
        onSend(entered)
    }
}
