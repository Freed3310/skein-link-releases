import SwiftUI

struct MacAccessibilityNotice: View {
    @Binding var granted: Bool
    var embeddedInSettings = false

    @ViewBuilder
    var body: some View {
        if embeddedInSettings {
            SettingsCard {
                SettingsRow(
                    title: "Mac control needs Accessibility access",
                    subtitle: "Allow Skein Link in System Settings → Privacy & Security → Accessibility so your Android can control this Mac.",
                    stacksTrailing: true
                ) {
                    SettingsActionButton(title: "Grant access", fullWidth: true) {
                        granted = MacRemoteControlDispatcher.isAccessibilityTrusted(prompt: true)
                    }
                }
            }
        } else {
            streamingNotice
        }
    }

    private var streamingNotice: some View {
        HStack(spacing: 12) {
            Image(systemName: "hand.raised.fill")
                .font(.system(size: 20, weight: .semibold))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            VStack(alignment: .leading, spacing: 3) {
                Text("Mac control needs Accessibility access")
                    .font(.system(size: 12, weight: .semibold))
                Text("Allow Skein Link in System Settings → Privacy & Security → Accessibility so your Android can control this Mac.")
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66))
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 12)
            SettingsActionButton(title: "Grant access") {
                granted = MacRemoteControlDispatcher.isAccessibilityTrusted(prompt: true)
            }
        }
        .padding(14)
        .skeinLinkRowSurface(cornerRadius: 13)
    }
}

struct MacAccessibilityWatcher: ViewModifier {
    @Binding var granted: Bool

    func body(content: Content) -> some View {
        content.task {
            while !Task.isCancelled {
                granted = MacRemoteControlDispatcher.isAccessibilityTrusted()
                try? await Task.sleep(nanoseconds: 1_000_000_000)
            }
        }
    }
}

extension View {
    func watchingAccessibilityAccess(granted: Binding<Bool>) -> some View {
        modifier(MacAccessibilityWatcher(granted: granted))
    }
}
