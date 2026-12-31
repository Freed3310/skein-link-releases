import SwiftUI

struct AppUpdateDialog: View {
    let notice: AppUpdateResult
    var dismiss: () -> Void
    @Environment(\.openURL) private var openURL

    var body: some View {
        VStack(spacing: 10) {
            Image(systemName: "arrow.down.circle")
                .font(.system(size: 28))
                .foregroundStyle(SkeinLinkPalette.brandInk)
                .accessibilityHidden(true)
            Text(title)
                .font(.system(size: 18, weight: .semibold))
                .accessibilityAddTraits(.isHeader)
            message
                .font(.system(size: 13))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .fixedSize(horizontal: false, vertical: true)

            VStack(spacing: 8) {
                if case let .available(release) = notice {
                    RedesignActionButton(title: "Go to the release page", primary: true) {
                        openURL(release.url)
                        dismiss()
                    }
                    RedesignActionButton(title: "Maybe later", action: dismiss)
                } else if case .rateLimited = notice {
                    RedesignActionButton(title: "Releases on GitHub", primary: true) {
                        openURL(GitHubReleases.page)
                        dismiss()
                    }
                    RedesignActionButton(title: "Maybe later", action: dismiss)
                } else {
                    RedesignActionButton(title: "Got it", primary: true, action: dismiss)
                }
            }
            .padding(.top, 6)
        }
        .multilineTextAlignment(.center)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .padding(22)
        .frame(maxWidth: 350)
        .background(SkeinLinkPalette.backdropMiddle, in: RoundedRectangle(cornerRadius: 22, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 22, style: .continuous)
                .strokeBorder(SkeinLinkPalette.glassBorder, lineWidth: 1)
                .allowsHitTesting(false)
        }
        .padding(24)
        .accessibilityElement(children: .contain)
        .onExitCommand(perform: dismiss)
    }

    private var title: LocalizedStringKey {
        switch notice {
        case .available: "Update available"
        case .unavailable, .rateLimited: "Could not check for updates"
        default: "No new versions found"
        }
    }

    private var message: Text {
        switch notice {
        case let .available(release): Text("Version \(release.version) is available on GitHub.")
        case .upToDate: Text("You have the latest version of Skein Link.")
        case .noPublishedRelease: Text("There are no releases available on GitHub yet.")
        case .rateLimited: Text("GitHub has temporarily limited update checks. Open the releases page or try again later.")
        case .unavailable: Text("Check your internet connection and try again.")
        }
    }
}

struct AppUpdateBanner: View {
    let release: AppRelease
    @Environment(\.locale) private var locale
    @Environment(\.openURL) private var openURL

    var body: some View {
        RedesignRow(
            symbol: "arrow.down.circle",
            title: "Update available",
            detail: String(
                localized: "Version \(release.version) is available on GitHub.",
                bundle: SkeinLinkUILocalization.bundle(for: locale)
            )
        ) { openURL(release.url) }
            .skeinLinkRowSurface(cornerRadius: 15)
    }
}
