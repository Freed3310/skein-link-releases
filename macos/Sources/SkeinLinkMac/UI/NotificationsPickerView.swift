import AppKit
import SwiftUI

private enum NotificationAppIconCache {
    static let images = NSCache<NSString, NSImage>()

    static func image(for app: NotificationMirrorApp) -> NSImage? {
        guard !app.iconPng.isEmpty else { return nil }
        let key = "\(app.appId):\(app.iconPng.count):\(app.iconPng.hashValue)" as NSString
        if let cached = images.object(forKey: key) { return cached }
        guard let decoded = NSImage(data: app.iconPng) else { return nil }
        images.setObject(decoded, forKey: key)
        return decoded
    }
}

struct NotificationsPickerView: View {
    @Environment(\.floatingNavigationInset) private var navigationInset
    @ObservedObject var store: NotificationMirrorSettingsStore
    @Binding var notificationsEnabled: Bool
    @Binding var suppressDuringAndroidDoNotDisturb: Bool
    let androidDeviceName: String
    let permissionRequired: Bool
    var presentation: ContentPresentation = .window
    var embeddedInSettings = false
    var embeddedInHomeSheet = false
    var onRefreshPermission: () -> Void
    var onBack: () -> Void
    @State private var appQuery = ""
    @Environment(\.locale) private var locale

    @ViewBuilder
    var body: some View {
        Group {
            if embeddedInSettings {
                content
            } else {
                nestedLayout
            }
        }
        .onAppear {
            onRefreshPermission()
            store.refreshInstalledMacAppsForSettings()
        }
    }

    private var nestedLayout: some View {
        VStack(spacing: 0) {
            VStack(alignment: .leading) {
                NestedScreenHeader(title: "Notifications", onBack: onBack)
            }
            .padding(.horizontal, presentation == .window ? 28 : 16)
            .frame(maxWidth: presentation == .window ? 680 : .infinity, alignment: .leading)
            .frame(maxWidth: .infinity)
            .padding(.top, 20)
            .padding(.bottom, 12)

            Divider().opacity(0.45)

            ScrollView {
                content
                    .padding(presentation == .window ? 28 : 16)
                    .padding(.bottom, navigationInset)
                    .frame(maxWidth: presentation == .window ? 680 : .infinity)
                    .frame(maxWidth: .infinity)
            }
        }
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: 18) {
            VStack(alignment: .leading, spacing: 4) {
                if embeddedInSettings && !embeddedInHomeSheet {
                    Text("Notifications")
                        .font(.system(size: 19, weight: .semibold))
                }
                Text("Choose which Android apps can show notifications on this Mac.")
                    .font(.system(size: 12))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .skeinLinkHeadingInset()

            notificationControls

            if permissionRequired {
                VStack(alignment: .leading, spacing: 9) {
                    Image(systemName: "exclamationmark.triangle")
                        .foregroundStyle(SkeinLinkPalette.brandInk)
                    Text("Allow Skein Link notifications in macOS System Settings")
                        .font(.system(size: 11, weight: .medium))
                        .skeinLinkHeadingInset()
                    SettingsActionButton(title: "Open Settings", fullWidth: true) {
                        guard let url = URL(
                            string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension"
                        ) else { return }
                        NSWorkspace.shared.open(url)
                    }
                }
                .padding(14)
                .skeinLinkRowSurface(cornerRadius: 14)
            }

            if embeddedInSettings {
                SettingsCaption(title: "Applications")
                RedesignSearchField(title: "Find an app", query: $appQuery)
            }
            if !store.knownApps.isEmpty {
                settingsToggleRow(
                    title: "All apps",
                    subtitle: nil,
                    isOn: Binding(get: { store.allAppsEnabled }, set: store.setAllAppsEnabled)
                )
                .skeinLinkRowSurface(cornerRadius: 13)
                .clipShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
            }
            if store.knownApps.isEmpty {
                VStack(spacing: 6) {
                    SkeinLinkEmptyState(
                        symbol: "app.badge",
                        title: "Waiting for Android app list",
                        detail: "The list is synchronized when Android connects"
                    )
                }
                .frame(maxWidth: .infinity, minHeight: 200)
            } else {
                VStack(spacing: 0) {
                    LazyVStack(spacing: 0) {
                        ForEach(visibleApps) { app in
                            if app.id != visibleApps.first?.id { SettingsDivider() }
                            appRow(app)
                        }
                    }
                }
                .background(
                    RoundedRectangle(cornerRadius: 13, style: .continuous)
                        .fill(SkeinLinkPalette.surfaceFill)
                )
                .clipShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
                .overlay(
                    RoundedRectangle(cornerRadius: 13, style: .continuous)
                        .stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1)
                )
            }
            if !store.knownApps.isEmpty && visibleApps.isEmpty {
                SkeinLinkEmptyState(symbol: "magnifyingglass", title: "No matches", detail: "Try a different search")
            }
        }
    }

    private var visibleApps: [NotificationMirrorApp] {
        store.knownApps.filter { appQuery.isEmpty || $0.appName.localizedCaseInsensitiveContains(appQuery) }
    }

    @ViewBuilder
    private var notificationControls: some View {
        if embeddedInSettings {
            VStack(spacing: 0) {
                settingsToggleRow(
                    title: "Mirror notifications",
                    subtitle: nil,
                    isOn: $notificationsEnabled
                )
                settingsDivider
                settingsToggleRow(
                    title: "Respect Do Not Disturb",
                    subtitle: String(
                        format: SkeinLinkUILocalization.string("Don't notify while Do Not Disturb is active on %@", locale: locale),
                        androidDeviceName
                    ),
                    isOn: $suppressDuringAndroidDoNotDisturb
                )
                settingsDivider
                settingsToggleRow(
                    title: "Show source app icon",
                    subtitle: SkeinLinkUILocalization.string("Attach the Android app icon to mirrored notifications", locale: locale),
                    isOn: $store.showsSourceAppIcon
                )
                settingsDivider
                settingsToggleRow(
                    title: "Play notification sound",
                    subtitle: SkeinLinkUILocalization.string("Play a sound for notifications mirrored from Android", locale: locale),
                    isOn: $store.playsNotificationSound
                )
            }
            .skeinLinkRowSurface(cornerRadius: 13)
            .clipShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
        } else {
            nestedToggleRow(
                symbol: "bell",
                title: "Mirror notifications",
                subtitle: nil,
                isOn: $notificationsEnabled
            )
            nestedToggleRow(
                symbol: "moon.zzz",
                title: "Respect Do Not Disturb",
                subtitle: String(
                    format: SkeinLinkUILocalization.string("Don't notify while Do Not Disturb is active on %@", locale: locale),
                    androidDeviceName
                ),
                isOn: $suppressDuringAndroidDoNotDisturb
            )
            nestedToggleRow(
                symbol: "app.badge",
                title: "Show source app icon",
                subtitle: SkeinLinkUILocalization.string("Attach the Android app icon to mirrored notifications", locale: locale),
                isOn: $store.showsSourceAppIcon
            )
        }
    }

    private var settingsDivider: some View { SettingsDivider() }

    private func settingsToggleRow(
        title: LocalizedStringKey,
        subtitle: String?,
        isOn: Binding<Bool>
    ) -> some View {
        Button {
            isOn.wrappedValue.toggle()
        } label: {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(title)
                        .font(.system(size: 12, weight: .semibold))
                    if let subtitle {
                        Text(subtitle)
                            .font(.system(size: 11))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .skeinLinkHeadingInset()
                .frame(maxWidth: .infinity, alignment: .leading)
                Toggle("", isOn: isOn)
                    .labelsHidden()
                    .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    .allowsHitTesting(false)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .frame(minHeight: 58)
            .contentShape(Rectangle())
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
    }

    private func nestedToggleRow(
        symbol: String,
        title: LocalizedStringKey,
        subtitle: String?,
        isOn: Binding<Bool>
    ) -> some View {
        Button {
            isOn.wrappedValue.toggle()
        } label: {
            HStack(spacing: 12) {
                Image(systemName: symbol)
                    .font(.system(size: 15, weight: .medium))
                    .frame(width: 30, height: 30)
                VStack(alignment: .leading, spacing: 4) {
                    Text(title)
                        .font(.system(size: 13.5, weight: .medium))
                    if let subtitle {
                        Text(subtitle)
                            .font(.system(size: 11.5))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .lineLimit(2)
                    }
                }
                .skeinLinkHeadingInset()
                Spacer(minLength: 8)
                Toggle("", isOn: isOn)
                    .labelsHidden()
                    .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    .allowsHitTesting(false)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 11)
            .contentShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        }
        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 14, fillsWidth: true))
        .skeinLinkRowSurface(cornerRadius: 14)
    }

    private func appRow(_ app: NotificationMirrorApp) -> some View {
        VStack(spacing: 0) {
            Button {
                store.setEnabled(appId: app.appId, !store.isEnabled(appId: app.appId))
            } label: {
                HStack(spacing: 12) {
                    ZStack {
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .fill(SkeinLinkPalette.brandInk.opacity(0.14))
                            .frame(width: 34, height: 34)
                        if let image = NotificationAppIconCache.image(for: app) {
                            Image(nsImage: image)
                                .resizable()
                                .interpolation(.high)
                                .frame(width: 34, height: 34)
                        } else {
                            Text(String(app.appName.prefix(1)).uppercased())
                                .font(.system(size: 14, weight: .semibold))
                                .foregroundStyle(SkeinLinkPalette.onSurface)
                        }
                    }
                    Text(app.appName)
                        .font(.system(size: 12, weight: .semibold))
                        .skeinLinkHeadingInset()
                    Spacer()
                    Toggle("", isOn: Binding(
                        get: { store.isEnabled(appId: app.appId) },
                        set: { store.setEnabled(appId: app.appId, $0) }
                    ))
                    .labelsHidden()
                    .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    .allowsHitTesting(false)
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 11)
                .contentShape(Rectangle())
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 0))

            if let match = store.matchedMacApp(for: app) {
                SettingsDivider().padding(.leading, 62)
                Button {
                    store.setDeduplicationEnabled(
                        appId: app.appId,
                        !store.isDeduplicationEnabled(appId: app.appId)
                    )
                } label: {
                    HStack(spacing: 12) {
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Don't duplicate notifications for this app")
                                .font(.system(size: 11, weight: .medium))
                            Text(macMatchStatus(match, app: app))
                                .font(.system(size: 11))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        }
                        .skeinLinkHeadingInset()
                        Spacer(minLength: 8)
                        Toggle("", isOn: Binding(
                            get: { store.isDeduplicationEnabled(appId: app.appId) },
                            set: { store.setDeduplicationEnabled(appId: app.appId, $0) }
                        ))
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                        .allowsHitTesting(false)
                    }
                    .padding(.leading, 62)
                    .padding(.trailing, 16)
                    .padding(.vertical, 9)
                    .contentShape(Rectangle())
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
            }
        }
    }

    private func macMatchStatus(_ match: InstalledMacApplication, app: NotificationMirrorApp) -> String {
        store.isMatchedMacAppRunning(for: app)
            ? String(format: SkeinLinkUILocalization.string("%@ is open on this Mac", locale: locale), match.name)
            : String(format: SkeinLinkUILocalization.string("Matched with %@ on this Mac", locale: locale), match.name)
    }

}
