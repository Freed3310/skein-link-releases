import EventKit
import Foundation

private let COMPLETION_MARK = "\u{2713} "

@MainActor
final class ReminderSyncCoordinator: ObservableObject {
    @Published var isEnabled: Bool {
        didSet {
            UserDefaults.standard.set(isEnabled, forKey: Self.enabledKey)
            if isEnabled != oldValue { onEnabledChanged?() }
            if isEnabled {
                Task { [weak self] in
                    guard let self, await self.ensureReadAccess() else { return }
                    self.scheduleChangedSnapshot()
                }
            } else {
                pendingChangeTask?.cancel()
            }
        }
    }
    @Published private(set) var authorizationDescription = String(localized: "Access not requested")
    @Published private(set) var lastSyncDate: Date?

    var onRemindersChanged: (() -> Void)?
    var onEnabledChanged: (() -> Void)?

    private let eventStore = EKEventStore()
    private var eventStoreObserver: NSObjectProtocol?
    private var pendingChangeTask: Task<Void, Never>?

    init() {
        isEnabled = UserDefaults.standard.bool(forKey: Self.enabledKey)
        refreshAuthorizationDescription()
        eventStoreObserver = NotificationCenter.default.addObserver(
            forName: .EKEventStoreChanged,
            object: eventStore,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.scheduleChangedSnapshot() }
        }
    }

    deinit {
        if let eventStoreObserver { NotificationCenter.default.removeObserver(eventStoreObserver) }
        pendingChangeTask?.cancel()
    }

    func snapshotPages() async -> [Message] {
        let syncID = UUID().uuidString
        let generatedAt = Self.milliseconds(Date())
        guard isEnabled else {
            return [emptyPage(syncID: syncID, generatedAt: generatedAt, error: "reminder_sync_disabled")]
        }
        guard await ensureReadAccess() else {
            return [emptyPage(syncID: syncID, generatedAt: generatedAt, error: "reminder_permission_denied")]
        }

        let listRows = eventStore.calendars(for: .reminder).map {
            ReminderListInfo(
                listId: $0.calendarIdentifier,
                title: Self.boundedUTF8($0.title, maximumBytes: Self.maximumListTitleBytes)
            )
        }
        let listsByID = Dictionary(uniqueKeysWithValues: listRows.map { ($0.listId, $0) })
        let eventKitReminders = await fetchAllReminders()
        let reminderRows = eventKitReminders.compactMap { reminder -> ReminderInfo? in
            guard let list = listsByID[reminder.calendar.calendarIdentifier] else { return nil }
            let due = Self.dueDate(from: reminder.dueDateComponents)
            let externalID = reminder.calendarItemExternalIdentifier ?? reminder.calendarItemIdentifier
            return ReminderInfo(
                reminderId: externalID,
                listId: list.listId,
                listTitle: list.title,
                title: Self.boundedUTF8(reminder.title ?? "", maximumBytes: Self.maximumTitleBytes),
                notes: Self.boundedUTF8(reminder.notes ?? "", maximumBytes: Self.maximumNotesBytes),
                dueAt: due.date.map(Self.milliseconds),
                dueHasTime: due.hasTime,
                dueTimeZoneId: due.timeZoneID,
                completed: reminder.isCompleted,
                completedAt: reminder.completionDate.map(Self.milliseconds),
                priority: reminder.priority,
                updatedAt: reminder.lastModifiedDate.map(Self.milliseconds) ?? 0
            )
        }.sorted { lhs, rhs in
            if lhs.listId != rhs.listId { return lhs.listId < rhs.listId }
            if lhs.completed != rhs.completed { return !lhs.completed }
            return (lhs.dueAt ?? Int64.max, lhs.title) < (rhs.dueAt ?? Int64.max, rhs.title)
        }

        let listChunks = listRows.reminderChunks(into: Self.listsPerPage)
        let reminderChunks = reminderRows.reminderChunks(into: Self.remindersPerPage)
        let pageCount = max(max(listChunks.count, reminderChunks.count), 1)
        let pages = (0..<pageCount).map { index in
            Message.reminderSnapshotPage(
                syncId: syncID,
                pageIndex: index,
                pageCount: pageCount,
                generatedAt: generatedAt,
                lists: listChunks.indices.contains(index) ? listChunks[index] : [],
                reminders: reminderChunks.indices.contains(index) ? reminderChunks[index] : [],
                error: nil
            )
        }
        lastSyncDate = Date()
        return pages
    }

    private func fetchAllReminders() async -> [EKReminder] {
        let predicate = eventStore.predicateForReminders(in: nil)
        return await withCheckedContinuation { continuation in
            eventStore.fetchReminders(matching: predicate) { reminders in
                continuation.resume(returning: reminders ?? [])
            }
        }
    }

    func apply(
        localKey: String,
        reminderId: String,
        listId: String,
        deleted: Bool,
        title: String,
        notes: String,
        dueAt: Int64,
        hasTime: Bool,
        timeZoneId: String
    ) async throws -> String {
        guard isEnabled else { throw MutationError.disabled }
        guard await ensureReadAccess() else { throw MutationError.notAuthorized }

        let existing = reminderId.isEmpty
            ? await locateAndroidMutation(localKey: localKey)
            : eventStore.calendarItems(withExternalIdentifier: reminderId).compactMap { $0 as? EKReminder }.first
        if deleted {
            guard let existing else { return reminderId }
            try eventStore.remove(existing, commit: true)
            return reminderId
        }

        let reminder = existing ?? EKReminder(eventStore: eventStore)
        if existing == nil {
            guard let list = list(for: listId) else { throw MutationError.unknownList }
            reminder.calendar = list
            reminder.url = Self.androidMutationURL(localKey)
        }
        let completed = title.hasPrefix(COMPLETION_MARK)
        reminder.title = completed ? String(title.dropFirst(COMPLETION_MARK.count)) : title
        reminder.notes = notes.isEmpty ? nil : notes
        reminder.isCompleted = completed
        if dueAt > 0 {
            var units: Set<Calendar.Component> = [.year, .month, .day]
            if hasTime { units.formUnion([.hour, .minute, .second]) }
            var calendar = Calendar(identifier: .gregorian)
            if let zone = TimeZone(identifier: timeZoneId) { calendar.timeZone = zone }
            reminder.dueDateComponents = calendar.dateComponents(
                units,
                from: Date(timeIntervalSince1970: Double(dueAt) / 1000)
            )
        } else {
            reminder.dueDateComponents = nil
        }
        try eventStore.save(reminder, commit: true)
        return reminder.calendarItemExternalIdentifier ?? reminder.calendarItemIdentifier
    }

    private func locateAndroidMutation(localKey: String) async -> EKReminder? {
        guard let marker = Self.androidMutationURL(localKey) else { return nil }
        return await fetchAllReminders().first { $0.url == marker }
    }

    private static func androidMutationURL(_ localKey: String) -> URL? {
        var components = URLComponents()
        components.scheme = "skeinlink"
        components.host = "android-reminder"
        components.queryItems = [URLQueryItem(name: "key", value: localKey)]
        return components.url
    }

    private func list(for listId: String) -> EKCalendar? {
        if let match = eventStore.calendar(withIdentifier: listId), match.allowsContentModifications { return match }
        return eventStore.defaultCalendarForNewReminders()
    }

    enum MutationError: LocalizedError {
        case disabled
        case notAuthorized
        case unknownList

        var errorDescription: String? {
            switch self {
            case .disabled: "Reminder sync is off on this Mac"
            case .notAuthorized: "This Mac has no reminder access"
            case .unknownList: "That reminder list no longer exists on this Mac"
            }
        }
    }

    private func ensureReadAccess() async -> Bool {
        let status = EKEventStore.authorizationStatus(for: .reminder)
        if Self.canRead(status) {
            refreshAuthorizationDescription()
            return true
        }
        guard status == .notDetermined else {
            refreshAuthorizationDescription()
            return false
        }
        do {
            let granted: Bool
            if #available(macOS 14.0, *) {
                granted = try await eventStore.requestFullAccessToReminders()
            } else {
                granted = try await withCheckedThrowingContinuation { continuation in
                    eventStore.requestAccess(to: .reminder) { allowed, error in
                        if let error { continuation.resume(throwing: error) }
                        else { continuation.resume(returning: allowed) }
                    }
                }
            }
            refreshAuthorizationDescription()
            return granted
        } catch {
            authorizationDescription = String(localized: "Could not request reminder access")
            return false
        }
    }

    private func scheduleChangedSnapshot() {
        guard isEnabled else { return }
        pendingChangeTask?.cancel()
        pendingChangeTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 500_000_000)
            guard !Task.isCancelled, let self else { return }
            self.onRemindersChanged?()
        }
    }

    private func refreshAuthorizationDescription() {
        authorizationDescription =
            switch EKEventStore.authorizationStatus(for: .reminder) {
            case .notDetermined: String(localized: "Access not requested")
            case .restricted: String(localized: "Access is restricted")
            case .denied: String(localized: "Access denied in System Settings")
            case .authorized: String(localized: "Reminder access granted")
            case .writeOnly: String(localized: "Read access is required")
            case .fullAccess: String(localized: "Reminder access granted")
            @unknown default: String(localized: "Reminder access unavailable")
            }
    }

    private func emptyPage(syncID: String, generatedAt: Int64, error: String) -> Message {
        .reminderSnapshotPage(
            syncId: syncID,
            pageIndex: 0,
            pageCount: 1,
            generatedAt: generatedAt,
            lists: [],
            reminders: [],
            error: error
        )
    }

    private static func canRead(_ status: EKAuthorizationStatus) -> Bool {
        if #available(macOS 14.0, *) { return status == .fullAccess }
        return status == .authorized
    }

    private static func milliseconds(_ date: Date) -> Int64 {
        Int64(date.timeIntervalSince1970 * 1_000)
    }

    private static func dueDate(from components: DateComponents?) -> (
        date: Date?, hasTime: Bool, timeZoneID: String
    ) {
        guard let components else { return (nil, false, "") }
        let hasTime = components.hour != nil || components.minute != nil || components.second != nil
        if !hasTime {
            var utcCalendar = Calendar(identifier: .gregorian)
            utcCalendar.timeZone = TimeZone(secondsFromGMT: 0) ?? .gmt
            let civilDate = DateComponents(
                timeZone: utcCalendar.timeZone,
                year: components.year,
                month: components.month,
                day: components.day
            )
            return (utcCalendar.date(from: civilDate), false, "UTC")
        }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = components.timeZone ?? .autoupdatingCurrent
        return (calendar.date(from: components), true, components.timeZone?.identifier ?? "")
    }

    private static func boundedUTF8(_ value: String, maximumBytes: Int) -> String {
        let data = Data(value.utf8)
        guard data.count > maximumBytes else { return value }
        let ellipsis = "…"
        var prefix = Data(data.prefix(maximumBytes - Data(ellipsis.utf8).count))
        while !prefix.isEmpty, String(data: prefix, encoding: .utf8) == nil {
            prefix.removeLast()
        }
        return (String(data: prefix, encoding: .utf8) ?? "") + ellipsis
    }

    private static let enabledKey = "reminderSyncEnabled"
    private static let remindersPerPage = 10
    private static let listsPerPage = 20
    private static let maximumListTitleBytes = 256
    private static let maximumTitleBytes = 512
    private static let maximumNotesBytes = 2_048
}

private extension Array {
    func reminderChunks(into size: Int) -> [[Element]] {
        guard !isEmpty else { return [] }
        return stride(from: 0, to: count, by: size).map { start in
            Array(self[start..<Swift.min(start + size, count)])
        }
    }
}
