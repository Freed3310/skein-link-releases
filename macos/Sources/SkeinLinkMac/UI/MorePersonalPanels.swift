import SwiftUI

struct MoreContactsPanel: View {
    @ObservedObject var store: PersonalDataStore
    let connected: Bool
    var onCall: (String) -> Void
    var onEditor: () -> Void
    @State private var query = ""
    @State private var expandedContactID: String?
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var contacts: [ContactInfo] {
        let search = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !search.isEmpty else { return store.contacts }
        return store.contacts.filter {
            $0.displayName.localizedCaseInsensitiveContains(search) ||
                $0.phones.contains { $0.number.localizedCaseInsensitiveContains(search) }
        }
    }

    var body: some View {
        let rows = contacts
        return VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 12) {
                Text("Contacts from your Android.").font(.system(size: 12))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .frame(maxWidth: .infinity, alignment: .leading).skeinLinkHeadingInset()
                Button(action: onEditor) {
                    Image(systemName: "square.and.pencil").font(.system(size: 17))
                        .frame(width: 32, height: 32)
                }.buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                    .accessibilityLabel(Text("Open contact editor")).help("Open contact editor")
            }
            if store.contacts.count > 8 {
                RedesignSearchField(title: "Find a contact…", query: $query)
            }
            if store.isLoading {
                SkeinLinkLoadingState(title: "Loading contacts…")
            } else if let error = store.error {
                SkeinLinkEmptyState(symbol: "lock.trianglebadge.exclamationmark", title: "Unavailable",
                                   detail: LocalizedStringKey(errorText(error)))
            } else if rows.isEmpty {
                SkeinLinkEmptyState(symbol: query.isEmpty ? "person.2" : "magnifyingglass",
                                   title: query.isEmpty ? "No contacts yet" : "No matches",
                                   detail: query.isEmpty ? "Android has not shared any contacts" : "Try a different search")
            } else {
                LazyVStack(spacing: 0) {
                    ForEach(rows) { contact in
                        VStack(spacing: 0) {
                            contactRow(contact)
                            if expandedContactID == contact.id {
                                ForEach(contact.phones) { phone in
                                    Button { onCall(phone.number) } label: {
                                        HStack(spacing: 11) {
                                            Image(systemName: "phone").frame(width: 22)
                                            VStack(alignment: .leading, spacing: 4) {
                                                Text(phone.number).font(.system(size: 12, weight: .medium))
                                                Text(phone.label).font(.system(size: 11))
                                                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                            }.frame(maxWidth: .infinity, alignment: .leading)
                                        }.padding(13).frame(maxWidth: .infinity, minHeight: 58)
                                    }.buttonStyle(RedesignButtonStyle(cornerRadius: 0))
                                        .disabled(!connected)
                                }
                            }
                        }
                        if contact.id != rows.last?.id { Divider().opacity(0.2) }
                    }
                }
                .skeinLinkRowSurface(cornerRadius: 13)
                .clipShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: expandedContactID)
    }

    private func contactRow(_ contact: ContactInfo) -> some View {
        Button {
            if contact.phones.count == 1, let number = contact.phones.first?.number { onCall(number) }
            else { expandedContactID = expandedContactID == contact.id ? nil : contact.id }
        } label: {
            HStack(spacing: 12) {
                Image(systemName: "person.2").font(.system(size: 18)).frame(width: 22, height: 22)
                VStack(alignment: .leading, spacing: 4) {
                    Text(contact.displayName).font(.system(size: 12, weight: .semibold))
                        .lineLimit(2)
                    Text(contact.phones.first?.label ?? localized("No number"))
                        .font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }.frame(maxWidth: .infinity, alignment: .leading)
                Image(systemName: contact.phones.count > 1 ? "chevron.down" : "phone")
                    .font(.system(size: 16)).frame(width: 22, height: 22)
            }.padding(13).frame(maxWidth: .infinity, minHeight: 58)
        }.buttonStyle(RedesignButtonStyle(cornerRadius: 0))
            .disabled(!connected || contact.phones.isEmpty)
    }

    private func errorText(_ code: String) -> String {
        switch code {
        case "feature_disabled": localized("Enable this section in Skein Link settings on Android.")
        case "permission_required": localized("Grant the required permission in Skein Link settings on Android.")
        default: localized("Check permissions and the connection to Android.")
        }
    }

    private func localized(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}
