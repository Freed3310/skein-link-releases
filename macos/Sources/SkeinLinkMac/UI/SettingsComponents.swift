import SwiftUI

struct SettingsCard<Content: View>: View {
    @ViewBuilder var content: Content

    var body: some View {
        RedesignList { content }
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(SkeinLinkPalette.onSurface)
    }
}

struct SettingsDivider: View {
    var body: some View { Divider().opacity(0.2) }
}

struct SettingsCaption: View {
    let title: LocalizedStringKey

    var body: some View {
        Text(title)
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            .skeinLinkHeadingInset().padding(.trailing, 4)
    }
}

struct SettingsRow<Trailing: View>: View {
    var title: String
    var subtitle: String?
    var stacksTrailing = false
    var labelsTrailing = true
    var localizeSubtitle = true
    @ViewBuilder var trailing: Trailing

    var body: some View {
        Group {
            if stacksTrailing {
                VStack(alignment: .leading, spacing: 9) {
                    labels
                    accessibleTrailing
                }
            } else {
                HStack(spacing: 14) {
                    labels
                    accessibleTrailing.fixedSize(horizontal: true, vertical: false)
                }
            }
        }
        .padding(13)
        .frame(maxWidth: .infinity, minHeight: 58, alignment: .leading)
    }

    @ViewBuilder
    private var accessibleTrailing: some View {
        if labelsTrailing { trailing.accessibilityLabel(Text(LocalizedStringKey(title))) }
        else { trailing }
    }

    private var labels: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(LocalizedStringKey(title))
                .font(.system(size: 12, weight: .semibold))
                .fixedSize(horizontal: false, vertical: true)
            if let subtitle {
                Group {
                    if localizeSubtitle {
                        Text(LocalizedStringKey(subtitle))
                    } else {
                        Text(verbatim: subtitle)
                    }
                }
                .font(.system(size: 11))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .fixedSize(horizontal: false, vertical: true)
            }
        }
        .skeinLinkHeadingInset()
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

struct SettingsChoiceRow<Content: View>: View {
    let title: LocalizedStringKey
    @ViewBuilder var content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .fixedSize(horizontal: false, vertical: true)
                .skeinLinkHeadingInset()
            content
                .environment(\.skeinLinkSettingsUI, true)
                .frame(maxWidth: .infinity, alignment: .leading)
                .environment(\.settingsChoiceTitle, title)
        }
        .padding(13)
    }
}

struct SettingsActionButton: View {
    let title: LocalizedStringKey
    var destructive = false
    var fullWidth = false
    var action: () -> Void

    var body: some View {
        Button(role: destructive ? .destructive : nil, action: action) {
            Text(title)
                .font(.system(size: 12, weight: .medium))
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 10)
                .padding(.vertical, 8)
                .frame(maxWidth: fullWidth ? .infinity : nil, minHeight: fullWidth ? 42 : 34)
                .background {
                    if fullWidth {
                        RoundedRectangle(cornerRadius: 11, style: .continuous)
                            .fill(SkeinLinkPalette.surfaceFill)
                    }
                }
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
        .foregroundStyle(destructive ? SkeinLinkPalette.dangerInk : SkeinLinkPalette.onSurface)
    }
}

struct SettingsSecureField: View {
    @Binding var text: String
    var onSubmit: () -> Void
    @FocusState private var focused: Bool

    var body: some View {
        SecureField("Enter your macOS login password", text: $text)
            .textFieldStyle(.plain)
            .font(.system(size: 12))
            .padding(12)
            .skeinLinkRowSurface(cornerRadius: 11)
            .focused($focused)
            .overlay {
                RoundedRectangle(cornerRadius: 11, style: .continuous)
                    .inset(by: 1).stroke(SkeinLinkPalette.selectionInk, lineWidth: 2)
                    .opacity(focused ? 1 : 0).allowsHitTesting(false)
            }
            .onSubmit(onSubmit)
    }
}
