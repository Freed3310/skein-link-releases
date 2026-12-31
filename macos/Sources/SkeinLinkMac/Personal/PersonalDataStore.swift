import Foundation

enum PersonalSection { case messages, contacts, googleMessages }

struct RemoteCall: Equatable {
    var state: String = "idle"
    var phoneNumber: String = ""
    var displayName: String = ""
    var startedAt: Int64 = 0
    var isDoNotDisturbActive = false
}

@MainActor
final class PersonalDataStore: ObservableObject {
    @Published var section: PersonalSection = .messages
    @Published private(set) var contacts: [ContactInfo] = []
    @Published private(set) var threads: [SmsConversation] = []
    @Published private(set) var messages: [SmsItem] = []
    @Published var selectedContactID: String?
    @Published var selectedThreadID: String?
    @Published var searchText = ""
    @Published var messageSearchText = ""
    @Published var draft = ""
    @Published var googleMessagesReload = 0
    @Published private(set) var isLoading = false
    @Published private(set) var error: String?
    @Published private(set) var call = RemoteCall()
    private var callConnectionAvailable = false

    private static let readMarksKey = "skeinlink.personal.readMarks.v1"
    private static let readBaselineKey = "skeinlink.personal.readBaseline.v1"
    private let defaults: UserDefaults

    private var readMarks: [String: Int64]
    private var hasReadBaseline: Bool
    private var pendingOutgoing: [String: PendingOutgoing] = [:]
    private var currentContactsRequestID: String?
    private var pendingContactSaves: [String: ContactInfo] = [:]

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        readMarks = (defaults.dictionary(forKey: Self.readMarksKey) ?? [:])
            .compactMapValues { ($0 as? NSNumber)?.int64Value }
        hasReadBaseline = defaults.bool(forKey: Self.readBaselineKey)
    }

    func isUnread(_ thread: SmsConversation) -> Bool {
        guard !thread.threadId.isEmpty else { return false }
        return thread.timestamp > (readMarks[thread.threadId] ?? 0)
    }

    var unreadThreadCount: Int { threads.filter(isUnread).count }

    func markRead(_ thread: SmsConversation) {
        guard readMarks[thread.threadId] != thread.timestamp else { return }
        readMarks[thread.threadId] = thread.timestamp
        defaults.set(
            readMarks.mapValues(NSNumber.init(value:)),
            forKey: Self.readMarksKey
        )
        objectWillChange.send()
    }

    func markAllRead() {
        let unread = threads.filter(isUnread)
        guard !unread.isEmpty else { return }
        for thread in unread { readMarks[thread.threadId] = thread.timestamp }
        defaults.set(readMarks.mapValues(NSNumber.init(value:)), forKey: Self.readMarksKey)
        objectWillChange.send()
    }

    var selectedContact: ContactInfo? { contacts.first { $0.id == selectedContactID } }
    var selectedThread: SmsConversation? { threads.first { $0.id == selectedThreadID } }
    var filteredContacts: [ContactInfo] {
        guard !searchText.isEmpty else { return contacts }
        return contacts.filter { contact in
            contact.displayName.localizedCaseInsensitiveContains(searchText) ||
                contact.phones.contains { $0.number.localizedCaseInsensitiveContains(searchText) }
        }
    }

    var filteredThreads: [SmsConversation] {
        let query = messageSearchText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !query.isEmpty else { return threads }
        let digits = query.filter(\.isNumber)
        let phoneQuery = digits.count >= 3 && query.allSatisfy { $0.isNumber || "+ ()-.".contains($0) }
        return threads.filter {
            $0.displayName.localizedCaseInsensitiveContains(query) ||
                $0.address.localizedCaseInsensitiveContains(query) ||
                (phoneQuery && $0.address.filter(\.isNumber).contains(digits)) ||
                $0.preview.localizedCaseInsensitiveContains(query)
        }
    }

    func thread(matching phoneNumber: String) -> SmsConversation? {
        let identity = Self.phoneIdentity(phoneNumber)
        return threads.first { Self.phoneIdentity($0.address) == identity }
    }

    var groupedContacts: [(letter: String, contacts: [ContactInfo])] {
        let grouped = Dictionary(grouping: filteredContacts) { contact -> String in
            let trimmed = contact.displayName.trimmingCharacters(in: .whitespacesAndNewlines)
            return trimmed.first.map { String($0).uppercased() } ?? "#"
        }
        return grouped.keys.sorted { $0.localizedStandardCompare($1) == .orderedAscending }
            .map { ($0, grouped[$0, default: []]) }
    }

    func beginLoading() { isLoading = true; error = nil }
    func beginLoadingContacts(requestID: String) {
        currentContactsRequestID = requestID
        beginLoading()
    }

    func applyContacts(requestID: String, _ values: [ContactInfo], error: String?) {
        guard requestID == currentContactsRequestID else { return }
        contacts = values
        selectedContactID = selectedContactID.flatMap { id in values.contains { $0.id == id } ? id : nil }
            ?? values.first?.id
        finish(error)
    }
    func applyThreads(_ values: [SmsConversation], error: String?) {
        if let error {
            finish(error)
            return
        }
        let selectedAddress = selectedThread?.address
        let placeholders = threads.filter { placeholder in
            placeholder.threadId.isEmpty &&
                !values.contains { Self.phoneIdentity($0.address) == Self.phoneIdentity(placeholder.address) }
        }
        threads = values + placeholders
        if !hasReadBaseline {
            for thread in values { readMarks[thread.threadId] = thread.timestamp }
            defaults.set(readMarks.mapValues(NSNumber.init(value:)), forKey: Self.readMarksKey)
            defaults.set(true, forKey: Self.readBaselineKey)
            hasReadBaseline = true
        }
        selectedThreadID = selectedThreadID.flatMap { id in threads.first { $0.id == id }?.id }
            ?? selectedAddress.flatMap { address in
                threads.first { Self.phoneIdentity($0.address) == Self.phoneIdentity(address) }?.id
            }
            ?? threads.first?.id
        finish(error)
    }
    func applyThread(threadID: String, address: String, messages values: [SmsItem], error: String?) {
        let selectedMatches = selectedThreadID == threadID ||
            (threadID.isEmpty && selectedThread.map { Self.phoneIdentity($0.address) == Self.phoneIdentity(address) } == true)
        if selectedMatches {
            messages = values
            if let thread = threads.first(where: {
                $0.threadId == threadID && !threadID.isEmpty ||
                    threadID.isEmpty && Self.phoneIdentity($0.address) == Self.phoneIdentity(address)
            }) { markRead(thread) }
        }
        finish(error)
    }
    func beginSending(requestID: String, address: String, text: String) {
        pendingOutgoing[requestID] = PendingOutgoing(address: address, text: text)
        beginLoading()
    }

    func applySendResult(requestID: String, accepted: Bool, error: String?) {
        let pending = pendingOutgoing.removeValue(forKey: requestID)
        if accepted, let pending {
            let timestamp = Int64(Date().timeIntervalSince1970 * 1_000)
            let local = SmsItem(
                messageId: "local:\(requestID)",
                body: pending.text,
                timestamp: timestamp,
                outgoing: true
            )
            if selectedThread?.address == pending.address || selectedThreadID == "address:\(pending.address)" {
                messages.append(local)
            }
            if let index = threads.firstIndex(where: { $0.address == pending.address }) {
                let old = threads.remove(at: index)
                let updated = SmsConversation(
                    threadId: old.threadId,
                    address: old.address,
                    displayName: old.displayName,
                    preview: pending.text,
                    timestamp: timestamp,
                    unreadCount: 0,
                    photoThumbnail: old.photoThumbnail
                )
                threads.insert(updated, at: 0)
                selectedThreadID = updated.id
                markRead(updated)
            }
            draft = ""
        } else if accepted {
            draft = ""
        }
        finish(error)
    }
    func callConnectionChanged(_ connected: Bool) {
        callConnectionAvailable = connected
        if !connected, call != RemoteCall() { call = RemoteCall() }
    }

    func applyCall(
        state: String,
        phoneNumber: String,
        displayName: String,
        startedAt: Int64,
        isDoNotDisturbActive: Bool
    ) {
        guard callConnectionAvailable else { return }
        if call.state != "idle",
           state == "ringing",
           !call.phoneNumber.isEmpty,
           !phoneNumber.isEmpty,
           phoneNumber != call.phoneNumber { return }
        call = RemoteCall(
            state: state,
            phoneNumber: phoneNumber,
            displayName: displayName,
            startedAt: startedAt,
            isDoNotDisturbActive: isDoNotDisturbActive
        )
    }
    func beginNewThread(address: String) {
        section = .messages
        messages = []
        draft = ""
        let placeholder = SmsConversation(
            threadId: "",
            address: address,
            displayName: address,
            preview: "",
            timestamp: Int64(Date().timeIntervalSince1970 * 1000),
            unreadCount: 0
        )
        if !threads.contains(where: { Self.phoneIdentity($0.address) == Self.phoneIdentity(address) }) {
            threads.insert(placeholder, at: 0)
        }
        selectedThreadID = threads.first {
            Self.phoneIdentity($0.address) == Self.phoneIdentity(address)
        }?.id
        beginLoading()
    }

    func beginSavingContact(requestID: String, contactId: String, displayName: String, phones: [ContactPhone]) {
        pendingContactSaves[requestID] = ContactInfo(
            contactId: contactId,
            displayName: displayName,
            phones: phones
        )
        beginLoading()
    }

    func applyContactSaveResult(
        requestID: String, contactId: String, accepted: Bool, contact: ContactInfo? = nil, error: String?
    ) {
        guard var pending = pendingContactSaves.removeValue(forKey: requestID) else {
            finish(error)
            return
        }
        if accepted {
            pending = contact ?? ContactInfo(
                contactId: contactId.isEmpty ? pending.contactId : contactId,
                displayName: pending.displayName, phones: pending.phones
            )
            contacts.removeAll { $0.id == pending.id }
            contacts.append(pending)
            contacts.sort { $0.displayName.localizedStandardCompare($1.displayName) == .orderedAscending }
            selectedContactID = pending.id
        }
        finish(error)
    }

    func applyContactDelete(contactId: String, accepted: Bool, error: String?) {
        if accepted {
            contacts.removeAll { $0.contactId == contactId }
            if selectedContactID == contactId { selectedContactID = contacts.first?.id }
        }
        finish(error)
    }

    func applySmsDelete(messageId: String, accepted: Bool, error: String?) {
        if accepted {
            if messageId.hasPrefix("thread:") {
                let threadId = String(messageId.dropFirst("thread:".count))
                threads.removeAll { $0.threadId == threadId }
                if selectedThreadID == threadId {
                    selectedThreadID = threads.first?.id
                    messages.removeAll()
                }
            } else {
                messages.removeAll { $0.messageId == messageId }
            }
        }
        finish(error)
    }

    func fail(_ message: String) { finish(message) }
    private func finish(_ message: String?) { isLoading = false; error = message }

    private static func phoneIdentity(_ value: String) -> String {
        let digits = value.filter(\.isNumber)
        return String(digits.suffix(min(10, digits.count)))
    }
}

private struct PendingOutgoing {
    let address: String
    let text: String
}
