import AppKit
import SwiftUI
import XCTest
@testable import SkeinLinkMac

@MainActor
final class PersonalDataStoreTests: XCTestCase {
    func testThreadListSurvivesFailedRefreshAndMatchesFormattedNumber() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        let values = (0...1000).map { index in
            SmsConversation(threadId: String(index), address: "+7 (999) 123-45-67", displayName: "Test",
                            preview: "", timestamp: 100, unreadCount: 0)
        }
        store.applyThreads(values, error: nil)
        store.messageSearchText = "999123"
        XCTAssertEqual(store.filteredThreads.count, 1001)
        store.applyThreads([], error: "timeout")
        XCTAssertEqual(store.threads.count, 1001)
        XCTAssertEqual(store.error, "timeout")
        store.applyThreads([], error: nil)
        XCTAssertTrue(store.threads.isEmpty)
    }

    func testCallPhoneNumberUsesContactMaskForDisplayOnly() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        let number = "+79123456789"
        store.callConnectionChanged(true)

        for state in ["ringing", "active"] {
            store.applyCall(state: state, phoneNumber: number, displayName: "Test", startedAt: 0,
                            isDoNotDisturbActive: false)
            XCTAssertEqual(PhoneNumberInput.formatForDisplay(store.call.phoneNumber), "+7 912 345-67-89")
            XCTAssertEqual(store.call.phoneNumber, number)
        }
    }

    func testCallDisplayKeepsSpecialNumbersAndEmptyCallerId() {
        for identifier in ["", "*123#", "Private number", "+7 912 ***-**-89"] {
            XCTAssertEqual(PhoneNumberInput.formatForDisplay(identifier), identifier)
        }
    }

    func testContactDraftOmitsPhoneFieldWithOnlyInternationalPrefix() {
        var draft = ContactDraft(displayName: "Test", phones: [PhoneDraft(number: "+")])
        XCTAssertFalse(draft.canSave)
        XCTAssertTrue(draft.cleanedPhones.isEmpty)

        draft.phones.append(PhoneDraft(number: "+1 (202) 555-0123"))
        XCTAssertTrue(draft.canSave)
        XCTAssertEqual(draft.cleanedPhones.map(\.number), ["+1 (202) 555-0123"])
    }

    func testMarkAllReadIncludesSearchHiddenThreadsAndPersistsWithoutChangingSelectionOrDraft() {
        let defaults = isolatedDefaults()
        let store = PersonalDataStore(defaults: defaults)
        let second = SmsConversation(
            threadId: "8", address: "+79990000008", displayName: "Other",
            preview: "Other message", timestamp: 100, unreadCount: 3
        )
        store.applyThreads([thread(timestamp: 100, unread: 7), second], error: nil)
        let newerSecond = SmsConversation(
            threadId: "8", address: second.address, displayName: second.displayName,
            preview: second.preview, timestamp: 101, unreadCount: 3
        )
        let newerFirst = thread(timestamp: 101, unread: 7)
        store.applyThreads([newerFirst, newerSecond], error: nil)
        store.selectedThreadID = newerSecond.id
        store.messageSearchText = "Other"
        store.draft = "Unsent draft"
        XCTAssertEqual(store.filteredThreads.count, 1)
        XCTAssertEqual(store.unreadThreadCount, 2)

        store.markAllRead()

        XCTAssertEqual(store.unreadThreadCount, 0)
        XCTAssertEqual(store.selectedThreadID, newerSecond.id)
        XCTAssertEqual(store.draft, "Unsent draft")
        XCTAssertEqual(store.threads.map(\.unreadCount), [7, 3])
        let restored = PersonalDataStore(defaults: defaults)
        restored.applyThreads([newerFirst, newerSecond], error: nil)
        XCTAssertEqual(restored.unreadThreadCount, 0)
        restored.applyThreads([thread(timestamp: 102, unread: 0), newerSecond], error: nil)
        XCTAssertEqual(restored.unreadThreadCount, 1)
    }

    func testMarkAllReadDoesNotCreateMarksForEmptyOrPlaceholderConversations() {
        let defaults = isolatedDefaults()
        let store = PersonalDataStore(defaults: defaults)
        store.markAllRead()
        XCTAssertNil(defaults.dictionary(forKey: "skeinlink.personal.readMarks.v1"))
        store.beginNewThread(address: "+79990000000")
        let selected = store.selectedThreadID

        store.markAllRead()
        store.markAllRead()

        XCTAssertEqual(store.selectedThreadID, selected)
        XCTAssertEqual(store.unreadThreadCount, 0)
        XCTAssertNil(defaults.dictionary(forKey: "skeinlink.personal.readMarks.v1"))
    }

    func testFirstSnapshotIsReadAndOnlyNewerMessageBecomesUnread() {
        let defaults = isolatedDefaults()
        let store = PersonalDataStore(defaults: defaults)
        let initial = thread(timestamp: 100, unread: 7)

        store.applyThreads([initial], error: nil)
        XCTAssertFalse(store.isUnread(initial))

        let newer = thread(timestamp: 101, unread: 0)
        store.applyThreads([newer], error: nil)
        XCTAssertTrue(store.isUnread(newer))
        store.applyThread(threadID: newer.threadId, address: newer.address, messages: [], error: nil)
        XCTAssertFalse(store.isUnread(newer))
    }

    func testAcceptedOutgoingSmsAppearsImmediately() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.applyThreads([thread(timestamp: 100, unread: 0)], error: nil)
        store.beginSending(requestID: "request", address: "+79990000000", text: "Привет")

        store.applySendResult(requestID: "request", accepted: true, error: nil)

        XCTAssertEqual(store.messages.last?.body, "Привет")
        XCTAssertEqual(store.messages.last?.outgoing, true)
        XCTAssertEqual(store.threads.first?.preview, "Привет")
    }

    func testWaitingCallDoesNotReplaceActiveCaller() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.callConnectionChanged(true)
        store.applyCall(
            state: "active",
            phoneNumber: "1",
            displayName: "Первый",
            startedAt: 10,
            isDoNotDisturbActive: false
        )

        store.applyCall(
            state: "ringing",
            phoneNumber: "2",
            displayName: "Второй",
            startedAt: 0,
            isDoNotDisturbActive: true
        )

        XCTAssertEqual(store.call.phoneNumber, "1")
        XCTAssertEqual(store.call.displayName, "Первый")
    }

    func testWaitingCallDoesNotReplaceRingingCaller() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.callConnectionChanged(true)
        store.applyCall(
            state: "ringing",
            phoneNumber: "1",
            displayName: "Первый",
            startedAt: 0,
            isDoNotDisturbActive: false
        )

        store.applyCall(
            state: "ringing",
            phoneNumber: "2",
            displayName: "Второй",
            startedAt: 0,
            isDoNotDisturbActive: false
        )

        XCTAssertEqual(store.call.phoneNumber, "1")
        XCTAssertEqual(store.call.displayName, "Первый")
    }

    func testDoNotDisturbCallPreferencePersists() {
        let defaults = isolatedDefaults()
        let settings = CallRingtoneSettings(defaults: defaults)

        settings.respectsDoNotDisturb = true

        XCTAssertTrue(CallRingtoneSettings(defaults: defaults).respectsDoNotDisturb)
    }

    func testFormattedPhoneNumberFindsExistingThread() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.applyThreads([
            SmsConversation(
                threadId: "9", address: "+7 (999) 123-45-67", displayName: "Тест",
                preview: "Привет", timestamp: 1, unreadCount: 0
            )
        ], error: nil)

        XCTAssertEqual(store.thread(matching: "8 999 123 45 67")?.threadId, "9")
    }

    func testMessageSearchCoversNameAddressAndPreview() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.applyThreads([
            SmsConversation(
                threadId: "1", address: "+79990000001", displayName: "Анна",
                preview: "Встреча завтра", timestamp: 1, unreadCount: 0
            ),
            SmsConversation(
                threadId: "2", address: "+79990000002", displayName: "Борис",
                preview: "Обычный текст", timestamp: 2, unreadCount: 0
            )
        ], error: nil)

        store.messageSearchText = "встреча"
        XCTAssertEqual(store.filteredThreads.map(\.threadId), ["1"])
        store.messageSearchText = "000002"
        XCTAssertEqual(store.filteredThreads.map(\.threadId), ["2"])
    }

    func testEmptyConversationStaysReadableAndCanReceiveItsThreadResponse() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.beginNewThread(address: "+79991234567")
        let placeholder = try! XCTUnwrap(store.selectedThread)

        XCTAssertFalse(store.isUnread(placeholder))
        store.applyThread(
            threadID: "", address: "+7 (999) 123-45-67",
            messages: [SmsItem(messageId: "1", body: "test", timestamp: 1, outgoing: false)],
            error: nil
        )

        XCTAssertEqual(store.messages.map(\.body), ["test"])
    }

    func testEmptyConversationRemainsSelectedAfterThreadListRefresh() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.beginNewThread(address: "+7 927 176-42-30")
        let placeholderID = store.selectedThreadID

        store.applyThreads([
            SmsConversation(
                threadId: "existing",
                address: "+79990000000",
                displayName: "Existing",
                preview: "Message",
                timestamp: 100,
                unreadCount: 0
            )
        ], error: nil)

        XCTAssertEqual(store.selectedThreadID, placeholderID)
        XCTAssertEqual(store.selectedThread?.address, "+7 927 176-42-30")
        XCTAssertFalse(store.isUnread(try! XCTUnwrap(store.selectedThread)))
    }

    func testLatestContactRequestWinsAndSaveIsVisibleImmediately() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.beginLoadingContacts(requestID: "old")
        store.beginLoadingContacts(requestID: "new")
        store.applyContacts(
            requestID: "old",
            [ContactInfo(contactId: "stale", displayName: "Old", phones: [])], error: nil
        )
        XCTAssertTrue(store.contacts.isEmpty)

        let phones = [ContactPhone(label: "mobile", number: "+79990000000")]
        store.beginSavingContact(requestID: "save", contactId: "", displayName: "Новый", phones: phones)
        store.applyContactSaveResult(requestID: "save", contactId: "42", accepted: true, error: nil)

        XCTAssertEqual(store.contacts.first?.contactId, "42")
        XCTAssertEqual(store.contacts.first?.phones, phones)
    }

    func testDeletingConversationRemovesThreadAndSelectsNextOne() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        let first = thread(timestamp: 100, unread: 0)
        let second = SmsConversation(
            threadId: "8", address: "+79990000008", displayName: "Второй",
            preview: "Сообщение", timestamp: 99, unreadCount: 0
        )
        store.applyThreads([first, second], error: nil)
        store.selectedThreadID = first.threadId
        store.applyThread(
            threadID: first.threadId, address: first.address,
            messages: [SmsItem(messageId: "1", body: "test", timestamp: 1, outgoing: false)],
            error: nil
        )

        store.applySmsDelete(messageId: "thread:\(first.threadId)", accepted: true, error: nil)

        XCTAssertEqual(store.threads.map(\.threadId), [second.threadId])
        XCTAssertEqual(store.selectedThreadID, second.threadId)
        XCTAssertTrue(store.messages.isEmpty)
    }

    func testDisconnectClearsCallAndTimerWithoutChangingPersonalData() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.applyThreads([thread(timestamp: 100, unread: 0)], error: nil)
        store.draft = "Unsent message"
        let previousThreads = store.threads
        store.callConnectionChanged(true)
        store.applyCall(state: "active", phoneNumber: "1", displayName: "Caller",
                        startedAt: 10, isDoNotDisturbActive: false)

        store.callConnectionChanged(false)

        XCTAssertEqual(store.call, RemoteCall())
        XCTAssertEqual(store.threads, previousThreads)
        XCTAssertEqual(store.draft, "Unsent message")
    }

    func testDelayedCallStateCannotReviveAfterDisconnect() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.callConnectionChanged(true)
        store.applyCall(state: "active", phoneNumber: "1", displayName: "Caller",
                        startedAt: 10, isDoNotDisturbActive: false)
        store.callConnectionChanged(false)

        store.applyCall(state: "active", phoneNumber: "1", displayName: "Caller",
                        startedAt: 10, isDoNotDisturbActive: false)
        XCTAssertEqual(store.call, RemoteCall())
        store.applyCall(state: "ringing", phoneNumber: "2", displayName: "Waiting",
                        startedAt: 0, isDoNotDisturbActive: false)
        XCTAssertEqual(store.call, RemoteCall())
    }

    func testReconnectWaitsForFreshSnapshotAndKeepsContinuingCallStartTime() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.callConnectionChanged(true)
        store.applyCall(state: "active", phoneNumber: "1", displayName: "Caller",
                        startedAt: 10, isDoNotDisturbActive: false)
        store.callConnectionChanged(false)
        store.callConnectionChanged(true)
        XCTAssertEqual(store.call, RemoteCall())

        store.applyCall(state: "active", phoneNumber: "1", displayName: "Caller",
                        startedAt: 10, isDoNotDisturbActive: false)
        XCTAssertEqual(store.call.state, "active")
        XCTAssertEqual(store.call.startedAt, 10)

        store.callConnectionChanged(false)
        store.callConnectionChanged(true)
        store.applyCall(state: "idle", phoneNumber: "", displayName: "",
                        startedAt: 0, isDoNotDisturbActive: false)
        XCTAssertEqual(store.call, RemoteCall())
    }

    func testConnectedTransportSwitchKeepsCallAndAllowsNewCallerAfterFullDisconnect() {
        let store = PersonalDataStore(defaults: isolatedDefaults())
        store.callConnectionChanged(true)
        store.applyCall(state: "active", phoneNumber: "1", displayName: "Caller",
                        startedAt: 10, isDoNotDisturbActive: false)
        let active = store.call
        store.callConnectionChanged(true)
        XCTAssertEqual(store.call, active)

        store.callConnectionChanged(false)
        store.callConnectionChanged(true)
        store.applyCall(state: "ringing", phoneNumber: "2", displayName: "New caller",
                        startedAt: 0, isDoNotDisturbActive: false)
        XCTAssertEqual(store.call.state, "ringing")
        XCTAssertEqual(store.call.phoneNumber, "2")
    }

    func testCallPopupExpandsForLongAndroidDeviceNameAndPreservesStableTimerHeight() {
        let shortHeight = measuredCallPopupHeight(
            call: RemoteCall(
                state: "active",
                phoneNumber: "+79990000001",
                displayName: "Иван Иванов",
                startedAt: 1_000
            ),
            deviceName: "Pixel"
        )
        let longHeightWithTimer = measuredCallPopupHeight(
            call: RemoteCall(
                state: "active",
                phoneNumber: "+79990000001",
                displayName: "Иван Иванов",
                startedAt: 1_000
            ),
            deviceName: "Samsung Galaxy S24 Ultra Enterprise Edition"
        )
        let longHeightBeforeTimer = measuredCallPopupHeight(
            call: RemoteCall(
                state: "active",
                phoneNumber: "+79990000001",
                displayName: "Иван Иванов",
                startedAt: 0
            ),
            deviceName: "Samsung Galaxy S24 Ultra Enterprise Edition"
        )

        XCTAssertGreaterThan(longHeightWithTimer, shortHeight + 10)
        XCTAssertEqual(longHeightBeforeTimer, longHeightWithTimer, accuracy: 0.5)
    }

    func testResizedCallPanelFrameKeepsTopEdgePinned() {
        let current = NSRect(x: 1000, y: 500, width: 320, height: 320)
        let resized = AppDelegate.resizedCallPanelFrame(currentFrame: current, targetHeight: 350, anchorTop: true)
        XCTAssertEqual(resized.maxY, 820)
        XCTAssertEqual(resized.minY, 470)
        XCTAssertEqual(resized.height, 350)
        XCTAssertEqual(resized.width, 320)
    }

    private func measuredCallPopupHeight(call: RemoteCall, deviceName: String) -> CGFloat {
        let view = CallPopupContentView(
            call: call,
            deviceName: deviceName,
            isMuted: .constant(false)
        )
        let hosting = NSHostingController(rootView: view)
        return hosting.sizeThatFits(in: NSSize(width: CallPopupView.panelWidth, height: 1000)).height
    }

    private func thread(timestamp: Int64, unread: Int) -> SmsConversation {
        SmsConversation(
            threadId: "7",
            address: "+79990000000",
            displayName: "Тест",
            preview: "Сообщение",
            timestamp: timestamp,
            unreadCount: unread
        )
    }

    private func isolatedDefaults() -> UserDefaults {
        let name = "PersonalDataStoreTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defaults.removePersistentDomain(forName: name)
        addTeardownBlock { defaults.removePersistentDomain(forName: name) }
        return defaults
    }
}
