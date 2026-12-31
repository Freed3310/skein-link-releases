import EventKit
import Foundation

@MainActor
final class CalendarSyncCoordinator: ObservableObject {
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

    var onCalendarChanged: (() -> Void)?
    var onEnabledChanged: (() -> Void)?

    private let eventStore = EKEventStore()
    private let technicalEvents = CalendarTechnicalEventRegistry()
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
            return [emptyPage(syncID: syncID, generatedAt: generatedAt, error: "calendar_sync_disabled")]
        }
        guard await ensureReadAccess() else {
            return [emptyPage(syncID: syncID, generatedAt: generatedAt, error: "calendar_permission_denied")]
        }

        let mirrors = Set(mirrorIDs.values)
        let originals = eventStore.calendars(for: .event).filter { !mirrors.contains($0.calendarIdentifier) }
        let calendarRows = originals.map {
            CalendarInfo(calendarId: $0.calendarIdentifier, title: $0.title)
        }
        let calendarsByID = Dictionary(uniqueKeysWithValues: calendarRows.map { ($0.calendarId, $0) })
        let events = occurrences(in: originals).filter { !isAndroidMutation($0) }
        let eventRows = events.compactMap { event -> CalendarEventInfo? in
            guard let calendar = calendarsByID[event.calendar.calendarIdentifier] else { return nil }
            let startAt = Self.eventMilliseconds(event.startDate, allDay: event.isAllDay, timeZone: event.timeZone)
            let externalID = event.calendarItemExternalIdentifier ?? event.calendarItemIdentifier
            let eventID = event.hasRecurrenceRules ? "\(externalID):\(startAt)" : externalID
            return CalendarEventInfo(
                eventId: eventID,
                calendarId: calendar.calendarId,
                calendarTitle: calendar.title,
                title: event.title ?? "",
                notes: event.notes ?? "",
                location: event.location ?? "",
                startAt: startAt,
                endAt: Self.eventMilliseconds(event.endDate, allDay: event.isAllDay, timeZone: event.timeZone),
                allDay: event.isAllDay,
                timeZoneId: event.timeZone?.identifier ?? "",
                updatedAt: event.lastModifiedDate.map(Self.milliseconds) ?? 0
            )
        }

        let eventChunks = eventRows.chunked(into: Self.eventsPerPage)
        let pageCount = max(eventChunks.count, 1)
        let pages = (0..<pageCount).map { index in
            Message.calendarSnapshotPage(
                syncId: syncID,
                pageIndex: index,
                pageCount: pageCount,
                generatedAt: generatedAt,
                calendars: index == 0 ? calendarRows : [],
                events: eventChunks.indices.contains(index) ? eventChunks[index] : [],
                error: nil
            )
        }
        lastSyncDate = Date()
        return pages
    }

    private var incoming = PhoneCalendarPages()
    private let mirrorKey = "skeinlink.phoneCalendars.v1"
    private var mirrorIDs: [String: String] {
        UserDefaults.standard.dictionary(forKey: mirrorKey) as? [String: String] ?? [:]
    }

    private func occurrences(in calendars: [EKCalendar]) -> [EKEvent] {
        guard !calendars.isEmpty else { return [] }
        let calendar = Calendar(identifier: .gregorian)
        var start = Date(timeIntervalSince1970: 1451606400)
        let end = calendar.date(byAdding: .year, value: 2, to: Date())!
        var results = [EKEvent]()
        while start < end {
            let stop = min(end, calendar.date(byAdding: .year, value: 3, to: start)!)
            let predicate = eventStore.predicateForEvents(withStart: start, end: stop, calendars: calendars)
            results += eventStore.events(matching: predicate).filter { $0.startDate >= start && $0.startDate < stop }
            start = stop
        }
        return results
    }

    func receivePhonePage(
        id: String, index: Int, count: Int, calendars: [CalendarInfo], events: [CalendarEventInfo]
    ) async throws {
        guard isEnabled, let snapshot = incoming.accept(
            id: id, index: index, count: count, calendars: calendars, events: events
        ), await ensureReadAccess(), isEnabled else { return }
        guard let source = eventStore.sources.first(where: { $0.sourceType == .local }) else {
            throw MutationError.noLocalSource
        }
        let mirrors = Set(mirrorIDs.values)
        let originals = eventStore.calendars(for: .event).filter { !mirrors.contains($0.calendarIdentifier) }
        let identities = Set(occurrences(in: originals).map { event in
            CalendarEventIdentity(
                title: event.title ?? "",
                startAt: Self.eventMilliseconds(event.startDate, allDay: event.isAllDay, timeZone: event.timeZone),
                endAt: Self.eventMilliseconds(event.endDate, allDay: event.isAllDay, timeZone: event.timeZone),
                allDay: event.isAllDay
            )
        })
        let rows = uniquePhoneEvents(snapshot.events, excluding: identities)
        let byCalendar = Dictionary(grouping: rows, by: \.calendarId)
        var baselines = [String: [String]]()
        do {
            for info in snapshot.calendars {
                let calendar = try localMirror(info, source: source)
                let key = "skeinlink.phoneBaseline." + calendar.calendarIdentifier
                let previous = Set(UserDefaults.standard.stringArray(forKey: key) ?? [])
                let entries = byCalendar[info.calendarId] ?? []
                try reconcilePhoneCalendar(calendar, info: info, rows: entries, previous: previous)
                baselines[key] = entries.map(\.eventId)
            }
            try eventStore.commit()
            for (key, ids) in baselines { UserDefaults.standard.set(ids, forKey: key) }
            NSLog("Skein Link: %d phone calendars, %d occurrences, %d after deduplication",
                  snapshot.calendars.count, snapshot.events.count, rows.count)
        } catch {
            eventStore.reset()
            throw error
        }
    }

    private func localMirror(_ info: CalendarInfo, source: EKSource) throws -> EKCalendar {
        var ids = mirrorIDs
        let title = "Skein Link · " + info.title
        if let identifier = ids[info.calendarId], let existing = eventStore.calendar(withIdentifier: identifier) {
            guard existing.source.sourceType == .local else { throw MutationError.unknownCalendar }
            if existing.title != title {
                existing.title = title
                try eventStore.saveCalendar(existing, commit: true)
            }
            return existing
        }
        let calendar = EKCalendar(for: .event, eventStore: eventStore)
        calendar.source = source
        calendar.title = title
        try eventStore.saveCalendar(calendar, commit: true)
        ids[info.calendarId] = calendar.calendarIdentifier
        UserDefaults.standard.set(ids, forKey: mirrorKey)
        return calendar
    }

    private func reconcilePhoneCalendar(
        _ calendar: EKCalendar, info: CalendarInfo, rows: [CalendarEventInfo], previous: Set<String>
    ) throws {
        let prefix = "skeinlink://phone-event/" + info.calendarId + "/"
        let existing = occurrences(in: [calendar]).filter { $0.url?.absoluteString.hasPrefix(prefix) == true }
        var wanted = Dictionary(rows.map { (prefix + $0.eventId, $0) }, uniquingKeysWith: { first, _ in first })
        for event in existing {
            guard let marker = event.url?.absoluteString else { continue }
            if let row = wanted.removeValue(forKey: marker) {
                try updatePhoneEvent(event, row: row)
            } else {
                try eventStore.remove(event, span: .thisEvent, commit: false)
            }
        }
        for (marker, row) in wanted where !previous.contains(row.eventId) {
            guard let url = URL(string: marker) else { throw MutationError.unknownCalendar }
            let event = EKEvent(eventStore: eventStore)
            event.calendar = calendar
            event.url = url
            try updatePhoneEvent(event, row: row)
        }
    }

    private func updatePhoneEvent(_ event: EKEvent, row: CalendarEventInfo) throws {
        func date(_ ms: Int64) -> Date {
            let instant = Date(timeIntervalSince1970: Double(ms) / 1000)
            guard row.allDay else { return instant }
            var utc = Calendar(identifier: .gregorian)
            utc.timeZone = .gmt
            return Calendar(identifier: .gregorian).date(from: utc.dateComponents([.year, .month, .day], from: instant))!
        }
        let start = date(row.startAt)
        let end = date(max(row.endAt, row.startAt + 1000))
        if !event.isNew, event.title == row.title, (event.notes ?? "") == row.notes,
           (event.location ?? "") == row.location, event.isAllDay == row.allDay,
           event.startDate == start, event.endDate == end { return }
        event.title = row.title
        event.notes = row.notes.isEmpty ? nil : row.notes
        event.location = row.location.isEmpty ? nil : row.location
        event.isAllDay = row.allDay
        event.timeZone = row.allDay ? nil : TimeZone(identifier: row.timeZoneId)
        event.startDate = start
        event.endDate = end
        try eventStore.save(event, span: .thisEvent, commit: false)
    }

    private func isAndroidMutation(_ event: EKEvent) -> Bool {
        (event.url?.scheme == "skeinlink" && (event.url?.host == "android-calendar" || event.url?.host == "phone-event"))
            || technicalEvents.contains(event)
    }

    enum MutationError: LocalizedError {
        case noLocalSource
        case legacyEdit
        case unknownCalendar

        var errorDescription: String? {
            switch self {
            case .noLocalSource: "Create an On My Mac calendar to receive phone calendars locally"
            case .legacyEdit: "Update the phone app to sync local calendar copies"
            case .unknownCalendar: "That calendar no longer exists on this Mac"
            }
        }
    }

    private func ensureReadAccess() async -> Bool {
        let status = EKEventStore.authorizationStatus(for: .event)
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
                granted = try await eventStore.requestFullAccessToEvents()
            } else {
                granted = try await withCheckedThrowingContinuation { continuation in
                    eventStore.requestAccess(to: .event) { allowed, error in
                        if let error { continuation.resume(throwing: error) }
                        else { continuation.resume(returning: allowed) }
                    }
                }
            }
            refreshAuthorizationDescription()
            return granted
        } catch {
            authorizationDescription = String(localized: "Could not request calendar access")
            return false
        }
    }

    private func scheduleChangedSnapshot() {
        guard isEnabled else { return }
        pendingChangeTask?.cancel()
        pendingChangeTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 500_000_000)
            guard !Task.isCancelled, let self else { return }
            self.onCalendarChanged?()
        }
    }

    private func refreshAuthorizationDescription() {
        authorizationDescription =
            switch EKEventStore.authorizationStatus(for: .event) {
            case .notDetermined: String(localized: "Access not requested")
            case .restricted: String(localized: "Access is restricted")
            case .denied: String(localized: "Access denied in System Settings")
            case .authorized: String(localized: "Calendar access granted")
            case .writeOnly: String(localized: "Read access is required")
            case .fullAccess: String(localized: "Calendar access granted")
            @unknown default: String(localized: "Calendar access unavailable")
            }
    }

    private func emptyPage(syncID: String, generatedAt: Int64, error: String) -> Message {
        .calendarSnapshotPage(
            syncId: syncID,
            pageIndex: 0,
            pageCount: 1,
            generatedAt: generatedAt,
            calendars: [],
            events: [],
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

    private static func eventMilliseconds(_ date: Date, allDay: Bool, timeZone: TimeZone?) -> Int64 {
        guard allDay else { return milliseconds(date) }
        var sourceCalendar = Calendar(identifier: .gregorian)
        sourceCalendar.timeZone = timeZone ?? .autoupdatingCurrent
        let components = sourceCalendar.dateComponents([.year, .month, .day], from: date)
        var utcCalendar = Calendar(identifier: .gregorian)
        utcCalendar.timeZone = TimeZone(secondsFromGMT: 0) ?? .gmt
        return milliseconds(utcCalendar.date(from: components) ?? date)
    }

    private static let enabledKey = "calendarSyncEnabled"
    private static let eventsPerPage = 20
}

struct PhoneCalendarPages {
    private var currentID = ""
    private var expected = 0
    private var pages = [Int: [CalendarEventInfo]]()
    private var sources = [CalendarInfo]()

    mutating func accept(
        id: String, index: Int, count: Int, calendars: [CalendarInfo], events: [CalendarEventInfo]
    ) -> (calendars: [CalendarInfo], events: [CalendarEventInfo])? {
        guard id.hasPrefix("phone:"), (1...10000).contains(count), (0..<count).contains(index) else { return nil }
        if currentID != id {
            self = PhoneCalendarPages()
            currentID = id
            expected = count
        }
        guard count == expected else { return nil }
        if index == 0 { sources = calendars }
        pages[index] = events
        guard pages.count == count else { return nil }
        defer { self = PhoneCalendarPages() }
        let rows = (0..<count).flatMap { pages[$0] ?? [] }
        let ids = Set(sources.map(\.calendarId))
        guard !ids.isEmpty, ids.count == sources.count,
              ids.allSatisfy({ $0.range(of: "^[a-zA-Z0-9-]+$", options: .regularExpression) != nil }),
              rows.allSatisfy({
                  ids.contains($0.calendarId) && !$0.eventId.isEmpty &&
                  $0.eventId.allSatisfy { $0.isNumber || $0 == "-" } &&
                  $0.startAt >= 0 && $0.startAt < 4102444800000 && $0.endAt <= 4102444800000
              }) else {
            return nil
        }
        return (sources, rows)
    }
}

func uniquePhoneEvents(
    _ rows: [CalendarEventInfo], excluding originals: Set<CalendarEventIdentity>
) -> [CalendarEventInfo] {
    var seen = originals
    return rows.sorted { ($0.calendarId, $0.eventId) < ($1.calendarId, $1.eventId) }.filter { row in
        seen.insert(CalendarEventIdentity(
            title: row.title, startAt: row.startAt, endAt: row.endAt, allDay: row.allDay
        )).inserted
    }
}

internal struct CalendarEventIdentity: Hashable {
    let title: String
    let startAt: Int64
    let endAt: Int64
    let allDay: Bool
}

internal struct CalendarDuplicateDescriptor {
    let technical: Bool
    let hasProviderIdentifier: Bool
    let creationTime: TimeInterval
    let stableIdentifier: String

    init(event: EKEvent, technical: Bool) {
        self.technical = technical
        let external = event.calendarItemExternalIdentifier ?? ""
        hasProviderIdentifier = !external.isEmpty && UUID(uuidString: external) == nil
        creationTime = event.creationDate?.timeIntervalSince1970 ?? .greatestFiniteMagnitude
        stableIdentifier = external.isEmpty ? event.calendarItemIdentifier : external
    }

    init(
        technical: Bool,
        hasProviderIdentifier: Bool,
        creationTime: TimeInterval,
        stableIdentifier: String
    ) {
        self.technical = technical
        self.hasProviderIdentifier = hasProviderIdentifier
        self.creationTime = creationTime
        self.stableIdentifier = stableIdentifier
    }
}

internal func preferredCalendarDuplicate(
    lhs: CalendarDuplicateDescriptor,
    rhs: CalendarDuplicateDescriptor
) -> Bool {
    if lhs.technical != rhs.technical { return !lhs.technical }
    if lhs.hasProviderIdentifier != rhs.hasProviderIdentifier { return lhs.hasProviderIdentifier }
    if lhs.creationTime != rhs.creationTime { return lhs.creationTime < rhs.creationTime }
    return lhs.stableIdentifier < rhs.stableIdentifier
}

internal final class CalendarTechnicalEventRegistry {
    private let defaults: UserDefaults
    private let key: String

    init(defaults: UserDefaults = .standard, key: String = "calendarTechnicalEventIdentifiers") {
        self.defaults = defaults
        self.key = key
    }

    func contains(_ event: EKEvent) -> Bool {
        !identifiers(of: event).isDisjoint(with: stored)
    }

    func remember(_ event: EKEvent) {
        defaults.set(Array(stored.union(identifiers(of: event))), forKey: key)
    }

    func forget(_ event: EKEvent) {
        defaults.set(Array(stored.subtracting(identifiers(of: event))), forKey: key)
    }

    private var stored: Set<String> {
        Set(defaults.stringArray(forKey: key) ?? [])
    }

    private func identifiers(of event: EKEvent) -> Set<String> {
        Set([event.calendarItemIdentifier, event.calendarItemExternalIdentifier].compactMap { value in
            guard let value, !value.isEmpty else { return nil }
            return value
        })
    }
}

private extension Array {
    func chunked(into size: Int) -> [[Element]] {
        guard !isEmpty else { return [] }
        return stride(from: 0, to: count, by: size).map { start in
            Array(self[start..<Swift.min(start + size, count)])
        }
    }
}
