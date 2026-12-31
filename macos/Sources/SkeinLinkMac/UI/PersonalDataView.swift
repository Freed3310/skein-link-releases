import AppKit
import SwiftUI

struct PersonalDataView: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var store: PersonalDataStore
    let onBack: () -> Void
    @State private var contactDraft: ContactDraft?
    @State private var composing = false
    @State private var newAddress = ""
    @State private var contactPendingDeletion: ContactInfo?
    @State private var conversationPendingDeletion: SmsConversation?

    @Environment(\.locale) private var locale

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                Button(action: onBack) {
                    Image(systemName: "chevron.left").font(.system(size: 14))
                        .frame(width: 34, height: 34)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                .accessibilityLabel(Text("Back"))
                Text("Messages & Contacts").font(.system(size: 19, weight: .semibold)).skeinLinkHeadingInset()
                Spacer()
                if store.section == .messages {
                    Button(action: store.markAllRead) {
                        Label("Mark all as read", systemImage: "checkmark.message")
                            .font(.system(size: 12, weight: .medium))
                            .padding(.horizontal, 12).frame(minHeight: 34)
                            .skeinLinkRowSurface(cornerRadius: 11)
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                    .disabled(store.unreadThreadCount == 0)
                    .help("Mark all loaded conversations as read on this Mac")
                }
            }
            .foregroundStyle(SkeinLinkPalette.onSurface)
            .padding(.horizontal, 20)
            .padding(.top, 30)
            .padding(.bottom, 18)
            SettingsDivider()
            HStack(spacing: 0) {
                sidebar.frame(width: 250)
                SettingsDivider()
                if store.section == .googleMessages {
                    googleMessages.frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    list
                        .frame(width: 300)
                        .overlay(alignment: .bottomTrailing) { createButton }
                    SettingsDivider()
                    detail.frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
        }
        .frame(minWidth: 900, minHeight: 600)
        .skeinLinkWindowGlassSurface()
        .onChange(of: store.selectedThreadID) { selectedID in
            guard store.section == .messages,
                  let selectedID,
                  let thread = store.threads.first(where: { $0.id == selectedID }) else { return }
            server.requestSmsThread(thread)
        }
        .sheet(item: $contactDraft) { draft in
            ContactEditorSheet(
                initialDraft: draft,
                onCancel: { contactDraft = nil },
                onSave: { savedDraft in
                    server.saveContact(
                        contactId: savedDraft.contactId,
                        displayName: savedDraft.displayName.trimmingCharacters(in: .whitespacesAndNewlines),
                        phones: savedDraft.cleanedPhones
                    )
                    contactDraft = nil
                }
            )
        }
        .sheet(isPresented: $composing) {
            NewMessageView(
                contacts: store.contacts,
                address: $newAddress,
                onCancel: { composing = false },
                onStart: {
                    server.startSmsThread(with: newAddress.trimmingCharacters(in: .whitespacesAndNewlines))
                    composing = false
                }
            )
        }
        .alert("Delete contact?", isPresented: Binding(
            get: { contactPendingDeletion != nil },
            set: { if !$0 { contactPendingDeletion = nil } }
        )) {
            Button("Cancel", role: .cancel) { contactPendingDeletion = nil }
            Button("Delete", role: .destructive) {
                if let contactPendingDeletion { server.deleteContact(contactPendingDeletion.contactId) }
                contactPendingDeletion = nil
            }
        } message: {
            Text("The contact will be deleted from Android.")
        }
        .alert("Delete conversation?", isPresented: Binding(
            get: { conversationPendingDeletion != nil },
            set: { if !$0 { conversationPendingDeletion = nil } }
        )) {
            Button("Cancel", role: .cancel) { conversationPendingDeletion = nil }
            Button("Delete", role: .destructive) {
                if let conversationPendingDeletion {
                    server.deleteConversation(conversationPendingDeletion.threadId)
                }
                conversationPendingDeletion = nil
            }
        } message: {
            Text("The conversation will be deleted from Android.")
        }
    }

    @ViewBuilder
    private var createButton: some View {
        Button {
            if store.section == .contacts {
                contactDraft = ContactDraft()
            } else {
                newAddress = ""
                composing = true
            }
        } label: {
            Image(systemName: "square.and.pencil")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
                .frame(width: 44, height: 44)
                .background(Circle().fill(SkeinLinkPalette.primaryActionFill))
                .contentShape(Circle())
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 22, primary: true))
        .padding(18)
        .accessibilityLabel(Text(store.section == .contacts ? LocalizedStringKey("New contact") : LocalizedStringKey("New message")))
        .help(Text(store.section == .contacts ? LocalizedStringKey("New contact") : LocalizedStringKey("New message")))
    }

    private var googleMessages: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Text("Google Messages uses this Mac's network connection")
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                Spacer()
                SettingsActionButton(title: "Reload") { store.googleMessagesReload += 1 }
                SettingsActionButton(title: "Sign out") {
                    Task {
                        await GoogleMessagesWebView.signOut()
                        store.googleMessagesReload += 1
                    }
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            SettingsDivider()
            GoogleMessagesWebView(reloadToken: $store.googleMessagesReload)
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(server.androidDeviceName.uppercased())
                .font(.system(size: 11, weight: .semibold)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .padding(.horizontal, 12).skeinLinkHeadingInset()
            VStack(spacing: 5) {
                sidebarButton(.messages, title: "Messages", symbol: "message", badge: store.unreadThreadCount)
                sidebarButton(.contacts, title: "Contacts", symbol: "person", badge: 0)
                sidebarButton(.googleMessages, title: "Google Messages", symbol: "globe", badge: 0)
            }
            Spacer()
        }
        .padding(10)
        .skeinLinkRowSurface(cornerRadius: 13)
        .padding(16)
    }

    private func sidebarButton(_ section: PersonalSection, title: LocalizedStringKey, symbol: String, badge: Int) -> some View {
        Button {
            store.section = section
            reload()
        } label: {
            HStack(spacing: 8) {
                Image(systemName: symbol).frame(width: 22)
                Text(title)
                    .font(.system(size: 12, weight: .semibold))
                    .lineLimit(1)
                    .fixedSize(horizontal: false, vertical: true)
                    .layoutPriority(1)
                Spacer(minLength: 6)
                if badge > 0 {
                    Text(badge > 99 ? "99+" : "\(badge)")
                        .font(.system(size: 10.5, weight: .bold))
                        .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
                        .padding(.horizontal, 6)
                        .fixedSize(horizontal: true, vertical: false)
                        .frame(minWidth: 24, minHeight: 20)
                        .background(Capsule().fill(SkeinLinkPalette.primaryActionFill))
                }
            }
            .padding(.horizontal, 12)
            .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
            .contentShape(RoundedRectangle(cornerRadius: 12))
            .background(
                RoundedRectangle(cornerRadius: 12)
                    .fill(store.section == section ? SkeinLinkPalette.onSurface.opacity(0.08) : .clear)
            )
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 12))
        .foregroundStyle(SkeinLinkPalette.onSurface)
    }

    @ViewBuilder private var list: some View {
        if store.section == .contacts {
            VStack(spacing: 0) {
                DesktopTextField(title: "Search", text: $store.searchText, symbol: "magnifyingglass").padding(14)
                if store.filteredContacts.isEmpty { listPlaceholder } else {
                    List(selection: $store.selectedContactID) {
                        ForEach(store.groupedContacts, id: \.letter) { group in
                            Section {
                                ForEach(group.contacts) { contact in
                                    personRow(
                                        name: contact.displayName,
                                        subtitle: contact.phones.first?.number ?? "",
                                        photoThumbnail: contact.photoThumbnail
                                    )
                                        .modifier(DesktopRowHover(selected: store.selectedContactID == contact.id))
                                        .tag(contact.id)
                                        .listRowSeparator(.hidden)
                                        .listRowBackground(Color.clear.background(DesktopNativeListStyle()))
                                        .listRowInsets(EdgeInsets(top: 2, leading: 10, bottom: 2, trailing: 10))
                                }
                            } header: {
                                Text(group.letter).font(.system(size: 11, weight: .semibold))
                                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                            }
                        }
                    }.listStyle(.sidebar).scrollContentBackground(.hidden)
                }
            }
        } else {
            VStack(spacing: 0) {
                DesktopTextField(title: "Search", text: $store.messageSearchText, symbol: "magnifyingglass")
                    .padding(14)
                if store.filteredThreads.isEmpty {
                    listPlaceholder
                } else {
                    List(store.filteredThreads, selection: $store.selectedThreadID) { thread in
                        personRow(
                            name: thread.displayName,
                            subtitle: thread.preview,
                            photoThumbnail: thread.photoThumbnail,
                            unread: store.isUnread(thread)
                        )
                            .modifier(DesktopRowHover(selected: store.selectedThreadID == thread.id))
                            .tag(thread.id)
                            .listRowSeparator(.hidden)
                            .listRowBackground(Color.clear.background(DesktopNativeListStyle()))
                            .listRowInsets(EdgeInsets(top: 2, leading: 10, bottom: 2, trailing: 14))
                            .contextMenu {
                                Button(role: .destructive) {
                                    conversationPendingDeletion = thread
                                } label: {
                                    Label("Delete conversation", systemImage: "trash")
                                }
                            }
                    }
                    .listStyle(.plain)
                    .scrollContentBackground(.hidden)
                }
            }
        }
    }

    private func personRow(
        name: String,
        subtitle: String,
        photoThumbnail: Data? = nil,
        unread: Bool = false
    ) -> some View {
        HStack(spacing: 12) {
            ContactAvatarView(name: name, photoThumbnail: photoThumbnail, size: 42, fontSize: 12)
            VStack(alignment: .leading, spacing: 3) {
                Text(name).font(.system(size: 12, weight: unread ? .bold : .semibold)).lineLimit(1)
                Text(subtitle)
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(unread ? 1 : 0.74))
                    .lineLimit(1)
            }
            Spacer(minLength: 6)
            if unread {
                Circle().fill(SkeinLinkPalette.brandInk).frame(width: 8, height: 8)
                    .padding(.trailing, 4)
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, minHeight: 62, alignment: .leading)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .contentShape(Rectangle())
    }

    @ViewBuilder private var detail: some View {
        if let error = store.error {
            SkeinLinkEmptyState(
                symbol: "lock.trianglebadge.exclamationmark",
                title: "Unavailable",
                detail: LocalizedStringKey(errorText(error))
            )
        } else if store.section == .contacts, let contact = store.selectedContact {
            contactDetail(contact)
        } else if store.section == .messages, let thread = store.selectedThread {
            messageDetail(thread)
        } else { emptyState }
    }

    private func contactDetail(_ contact: ContactInfo) -> some View {
        VStack(spacing: 22) {
            Spacer().frame(height: 28)
            ContactAvatarView(
                name: contact.displayName,
                photoThumbnail: contact.photoThumbnail,
                size: 92,
                fontSize: 28,
                fallbackStyle: .contactDetail
            )
            Text(contact.displayName).font(.system(size: 19, weight: .semibold)).multilineTextAlignment(.center)
            VStack(spacing: 10) {
                ForEach(contact.phones) { phone in
                    HStack {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(phone.label.uppercased()).font(.system(size: 11))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            Text(phone.number).font(.system(size: 12, weight: .semibold))
                        }
                        Spacer()
                        Button { openMessages(phone.number) } label: {
                            Image(systemName: "message").frame(width: 34, height: 34)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .accessibilityLabel(Text("Message"))
                        .help("Message")
                        Button { server.placeCall(to: phone.number) } label: {
                            Image(systemName: "phone").frame(width: 34, height: 34)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .accessibilityLabel(Text("Call"))
                        .help("Call")
                    }
                    .padding(13).skeinLinkRowSurface(cornerRadius: 13)
                }
            }.frame(maxWidth: 520)
            HStack(spacing: 10) {
                Button { contactDraft = ContactDraft.editing(contact) } label: {
                    Label("Edit", systemImage: "pencil").font(.system(size: 12, weight: .medium)).padding(10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                Button(role: .destructive) { contactPendingDeletion = contact } label: {
                    Label("Delete", systemImage: "trash").font(.system(size: 12, weight: .medium)).padding(10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                .foregroundStyle(SkeinLinkPalette.dangerInk)
            }
            Spacer()
            Text("Changes are written to Android.").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
        }.padding(24).foregroundStyle(SkeinLinkPalette.onSurface)
    }

    private func composer(for thread: SmsConversation) -> some View {
        let isEmpty = store.draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        return VStack(spacing: 8) {
            HStack(spacing: 10) {
                Button { attach(to: thread.address) } label: {
                    Image(systemName: "paperclip")
                        .font(.system(size: 15))
                        .frame(width: 34, height: 34)
                        .contentShape(Rectangle())
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .help("Send as MMS")

                ZStack(alignment: .topLeading) {
                    SmsComposerTextView(text: $store.draft) {
                        server.sendSms(to: thread.address)
                    }
                    if store.draft.isEmpty {
                        Text("Message…")
                            .font(.system(size: 13.5))
                            .foregroundStyle(.secondary)
                            .padding(.leading, 14)
                            .padding(.top, 10)
                            .allowsHitTesting(false)
                    }
                }
                .frame(height: 46)
                .background(RoundedRectangle(cornerRadius: 11, style: .continuous).fill(SkeinLinkPalette.surfaceFill))
                .overlay(
                    RoundedRectangle(cornerRadius: 11, style: .continuous)
                        .stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1)
                )

                Button { server.sendSms(to: thread.address) } label: {
                    Image(systemName: "paperplane.fill")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
                        .frame(width: 38, height: 38)
                        .background(Circle().fill(SkeinLinkPalette.primaryActionFill))
                        .contentShape(Circle())
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 19, primary: true))
                .accessibilityLabel(Text("Send"))
                .disabled(isEmpty)
            }
            Text(String(format: SkeinLinkUILocalization.string("Sending from %@ as SMS · carrier rates apply", locale: locale), server.androidDeviceName))
                .font(.caption2)
                .foregroundStyle(.secondary).skeinLinkHeadingInset()
        }
        .padding(.horizontal, 16)
        .padding(.top, 12)
        .padding(.bottom, 12)
    }

    private func attach(to address: String) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        server.sendMms(to: address, fileURL: url)
    }

    private func messageDetail(_ thread: SmsConversation) -> some View {
        VStack(spacing: 0) {
            HStack {
                personRow(
                    name: thread.displayName,
                    subtitle: thread.address,
                    photoThumbnail: thread.photoThumbnail
                )
                Spacer()
            }
            .padding(.horizontal, 18)
            SettingsDivider()
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(spacing: 10) {
                        ForEach(store.messages) { message in
                            HStack {
                                if message.outgoing { Spacer() }
                                messageBubble(message)
                                if !message.outgoing { Spacer() }
                            }
                            .id(message.id)
                        }
                    }.padding(20)
                }.onChange(of: store.messages) { values in if let last = values.last { proxy.scrollTo(last.id) } }
            }
            SettingsDivider()
            composer(for: thread)
        }
    }

    private func messageBubble(_ message: SmsItem) -> some View {
        VStack(alignment: .leading, spacing: 7) {
            if let data = message.attachmentData, let image = NSImage(data: data) {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFit()
                    .frame(maxWidth: 280, maxHeight: 220)
                    .clipShape(RoundedRectangle(cornerRadius: 11, style: .continuous))
            } else if message.attachmentMimeType != nil {
                Label(message.attachmentName ?? String(localized: "Attachment"), systemImage: "paperclip")
                    .font(.caption)
            }
            if !message.body.isEmpty { Text(message.body).font(.system(size: 13)).textSelection(.enabled) }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(
            RoundedRectangle(cornerRadius: 13, style: .continuous)
                .fill(message.outgoing ? SkeinLinkPalette.brandInk.opacity(0.13) : SkeinLinkPalette.surfaceFill)
        )
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .frame(maxWidth: 460, alignment: message.outgoing ? .trailing : .leading)
    }

    @ViewBuilder private var listPlaceholder: some View {
        if store.isLoading {
            SkeinLinkLoadingState(
                title: store.section == .contacts ? "Loading contacts…" : "Loading conversations…"
            )
        } else if let error = store.error {
            SkeinLinkEmptyState(
                symbol: "lock.trianglebadge.exclamationmark",
                title: "Unavailable",
                detail: LocalizedStringKey(errorText(error))
            )
        } else {
            emptyState
        }
    }

    private var isSearching: Bool {
        store.section == .contacts
            ? !store.searchText.isEmpty
            : !store.messageSearchText.isEmpty
    }

    private var emptyState: some View {
        if isSearching {
            return SkeinLinkEmptyState(
                symbol: "magnifyingglass",
                title: "No matches",
                detail: "Try a different search"
            )
        }
        return SkeinLinkEmptyState(
            symbol: store.section == .contacts ? "person.2" : "message",
            title: store.section == .contacts ? "No contacts yet" : "No conversations yet",
            detail: store.section == .contacts
                ? "Android has not shared any contacts"
                : "Conversations appear here once Android shares them"
        )
    }
    private func reload() {
        switch store.section {
        case .contacts: server.requestContacts()
        case .messages: server.requestSmsThreads()
        case .googleMessages: break
        }
    }
    private func openMessages(_ number: String) {
        store.section = .messages
        if let existing = store.thread(matching: number) {
            let wasAlreadySelected = store.selectedThreadID == existing.id
            store.selectedThreadID = existing.id
            if wasAlreadySelected {
                server.requestSmsThread(existing)
            }
        } else {
            server.startSmsThread(with: number)
        }
    }
    private func errorText(_ code: String) -> String {
        switch code { case "feature_disabled": return String(localized: "Enable this section in Skein Link settings on Android.")
        case "permission_required": return String(localized: "Grant the required permission in Skein Link settings on Android.")
        case "default_sms_app_required": return String(localized: "Set Skein Link as the default SMS app on Android to delete messages.")
        default: return String(localized: "Check permissions and the connection to Android.") }
    }
}

private struct ContactAvatarView: View {
    enum FallbackStyle { case row, contactDetail }

    let name: String
    let photoThumbnail: Data?
    let size: CGFloat
    let fontSize: CGFloat
    var fallbackStyle: FallbackStyle = .row

    var body: some View {
        Group {
            if let image = ContactAvatarImageCache.image(for: photoThumbnail) {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFill()
            } else {
                Circle()
                    .fill(SkeinLinkPalette.surfaceFill)
                    .overlay(
                        Text(initials)
                            .font(.system(size: fontSize, weight: .bold))
                            .foregroundStyle(SkeinLinkPalette.onSurface)
                    )
            }
        }
        .frame(width: size, height: size)
        .clipShape(Circle())
    }

    private var initials: String {
        name.split(separator: " ").prefix(2).compactMap(\.first).map(String.init).joined().uppercased()
    }

}

private enum ContactAvatarImageCache {
    private static let images: NSCache<NSData, NSImage> = {
        let cache = NSCache<NSData, NSImage>()
        cache.countLimit = 512
        return cache
    }()

    static func image(for data: Data?) -> NSImage? {
        guard let data, !data.isEmpty else { return nil }
        let key = data as NSData
        if let cached = images.object(forKey: key) { return cached }
        guard let decoded = NSImage(data: data) else { return nil }
        images.setObject(decoded, forKey: key)
        return decoded
    }
}

private struct CallPopupHeightKey: PreferenceKey {
    static var defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) {
        value = max(value, nextValue())
    }
}

struct CallPopupView: View {
    static let panelWidth: CGFloat = 320

    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var store: PersonalDataStore
    @State private var isMuted = false
    var onClose: () -> Void = {}
    var onHeightChange: (CGFloat) -> Void = { _ in }

    var body: some View {
        CallPopupContentView(
            call: store.call,
            deviceName: server.androidDeviceName,
            isMuted: $isMuted,
            onAction: { server.performCallAction($0) },
            onClose: onClose,
            onHeightChange: onHeightChange
        )
    }

    static func panelHeight(forCallState state: String) -> CGFloat {
        state == "ringing" ? 288 : 320
    }
}

struct CallPopupContentView: View {
    let call: RemoteCall
    let deviceName: String
    @Binding var isMuted: Bool
    var onAction: (String) -> Void = { _ in }
    var onClose: () -> Void = {}
    var onHeightChange: (CGFloat) -> Void = { _ in }

    var body: some View {
        let displayedNumber = PhoneNumberInput.formatForDisplay(call.phoneNumber)
        ZStack(alignment: .topTrailing) {
            VStack(spacing: 14) {
                Text(String(
                    format: String(localized: call.state == "ringing" ? "INCOMING CALL · %@" : "ON CALL · %@"),
                    deviceName
                ))
                .font(.system(size: 10.5, weight: .semibold))
                .kerning(0.5)
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.5))
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 20)

                Circle().fill(LinearGradient(colors: [.mint, .teal], startPoint: .top, endPoint: .bottom))
                    .frame(width: 56, height: 56)
                    .overlay(Text(call.displayName.prefix(1)).font(.system(size: 22, weight: .bold)))

                VStack(spacing: 3) {
                    Text(call.displayName.isEmpty ? displayedNumber : call.displayName)
                        .font(.system(size: 17, weight: .semibold))
                        .multilineTextAlignment(.center)
                        .lineLimit(2)
                        .fixedSize(horizontal: false, vertical: true)
                    if !call.displayName.isEmpty {
                        Text(displayedNumber).font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.55))
                    }
                    if call.state == "active" {
                        if call.startedAt > 0 {
                            TimelineView(.periodic(from: .now, by: 1)) { context in
                                Text(callDuration(since: call.startedAt, now: context.date))
                                    .font(.system(size: 12.5, design: .monospaced).weight(.semibold))
                                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.55))
                            }
                        } else {
                            Text("00:00")
                                .font(.system(size: 12.5, design: .monospaced).weight(.semibold))
                                .hidden()
                        }
                    }
                }

                if call.state == "active" {
                    HStack(alignment: .top, spacing: 10) {
                        Image(systemName: "iphone")
                            .font(.system(size: 15, weight: .medium))
                            .foregroundStyle(Color(red: 0.561, green: 0.839, blue: 0.510))
                        VStack(alignment: .leading, spacing: 2) {
                            Text(String(
                                format: String(localized: "Audio is on %@"),
                                deviceName
                            ))
                            .font(.system(size: 12, weight: .semibold))
                            .fixedSize(horizontal: false, vertical: true)
                            Text("Mic and speaker stay on Android or its headset")
                                .font(.system(size: 11))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.55))
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        Spacer(minLength: 0)
                    }
                    .padding(.horizontal, 12)
                    .padding(.vertical, 10)
                    .background(
                        RoundedRectangle(cornerRadius: 11, style: .continuous)
                            .fill(SkeinLinkPalette.onSurface.opacity(0.07))
                            .overlay(
                                RoundedRectangle(cornerRadius: 11, style: .continuous)
                                    .stroke(SkeinLinkPalette.onSurface.opacity(0.12), lineWidth: 1)
                            )
                    )
                }

                if call.state == "ringing" {
                    HStack(spacing: 10) {
                        callButton("Decline", tint: Color.red, textColor: .white) {
                            onAction("decline")
                        }
                        callButton("Answer", tint: Color.green, textColor: .black.opacity(0.85)) {
                            onAction("answer")
                        }
                    }
                } else {
                    HStack(spacing: 10) {
                        Button {
                            isMuted.toggle()
                            onAction(isMuted ? "mute" : "unmute")
                        } label: {
                            Image(systemName: isMuted ? "mic.slash.fill" : "mic.fill")
                                .font(.system(size: 14, weight: .semibold))
                                .frame(width: 38, height: 34)
                                .background(Capsule().fill(SkeinLinkPalette.onSurface.opacity(0.12)))
                        }
                        .buttonStyle(SkeinLinkTileButtonStyle())
                        .help("Mute Android's microphone")
                        callButton("Hang Up", tint: Color.red, textColor: .white) {
                            onAction("hang_up")
                        }
                    }
                }

                if call.state == "ringing" {
                    Text(incomingAudioNote)
                        .font(.system(size: 10.5))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.42))
                        .lineSpacing(1.5)
                        .fixedSize(horizontal: false, vertical: true)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.top, 10)
                        .overlay(alignment: .top) {
                            Rectangle().fill(SkeinLinkPalette.onSurface.opacity(0.1)).frame(height: 1)
                        }
                }
            }
            .padding(.horizontal, 22)
            .padding(.vertical, 20)

            Button(action: onClose) {
                Image(systemName: "xmark")
                    .font(.system(size: 11, weight: .semibold))
                    .frame(width: 28, height: 28)
                    .background(Circle().fill(SkeinLinkPalette.onSurface.opacity(0.1)))
            }
            .buttonStyle(SkeinLinkTileButtonStyle())
            .padding(.top, 6)
            .padding(.trailing, 8)
        }
        .frame(width: CallPopupView.panelWidth)
        .fixedSize(horizontal: false, vertical: true)
        .background { Color.clear.skeinLinkWindowGlassSurface() }
        .background {
            GeometryReader { proxy in
                Color.clear.preference(key: CallPopupHeightKey.self, value: ceil(proxy.size.height))
            }
        }
        .onPreferenceChange(CallPopupHeightKey.self) { height in
            guard height > 0 else { return }
            onHeightChange(height)
        }
        .clipShape(RoundedRectangle(cornerRadius: 22, style: .continuous))
    }

    private var incomingAudioNote: String {
        String(
            format: String(localized:
                            "Answering picks up on %@ – the sound stays on Android or its headset. Skein Link does not carry the call audio."
            ),
            deviceName
        )
    }

    private func callButton(
        _ title: LocalizedStringKey,
        tint: Color,
        textColor: Color,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(textColor)
                .frame(maxWidth: .infinity)
                .frame(height: 34)
                .background(Capsule().fill(tint))
                .contentShape(Capsule())
        }
        .buttonStyle(SkeinLinkTileButtonStyle())
    }

    private func callDuration(since startedAt: Int64, now: Date) -> String {
        let started = Date(timeIntervalSince1970: TimeInterval(startedAt) / 1_000)
        let seconds = max(0, Int(now.timeIntervalSince(started)))
        return String(format: "%02d:%02d", seconds / 60, seconds % 60)
    }
}
