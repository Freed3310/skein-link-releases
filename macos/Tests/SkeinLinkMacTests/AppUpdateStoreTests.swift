import Combine
import XCTest
@testable import SkeinLinkMac

@MainActor
final class AppUpdateStoreTests: XCTestCase {
    func testRateLimitHeadersAndFallback() {
        let reset = Int(Date().timeIntervalSince1970) + 180
        let primary = GitHubReleases.result(status: 403, body: Data(), installedVersion: "0.2.0",
                                            remaining: "0", reset: String(reset))
        XCTAssertEqual(primary, .rateLimited(until: Date(timeIntervalSince1970: Double(reset))))
        let start = Date()
        let secondary = GitHubReleases.result(status: 403, body: Data(), installedVersion: "0.2.0", retryAfter: "120")
        guard case let .rateLimited(until) = secondary else { return XCTFail("Expected Retry-After") }
        XCTAssertGreaterThanOrEqual(until.timeIntervalSince(start), 120)
        let message = Data("secondary rate limit".utf8)
        guard case .rateLimited = GitHubReleases.result(status: 403, body: message, installedVersion: "0.2.0") else {
            return XCTFail("Expected secondary rate limit")
        }
    }

    func testManualChecksReuseLimitUntilReset() async {
        var requests = 0
        let store = AppUpdateStore {
            requests += 1
            return GitHubReleases.result(status: 429, body: Data(), installedVersion: "0.2.0")
        }
        let completed = expectation(description: "rate limit")
        let observer = store.$notice.compactMap { $0 }.prefix(1).sink { _ in completed.fulfill() }
        store.checkManually()
        await fulfillment(of: [completed], timeout: 3)
        guard case .rateLimited? = store.notice else { return XCTFail("Expected 429 rate limit") }
        store.dismissNotice()
        store.checkManually()
        XCTAssertNotNil(store.notice)
        XCTAssertFalse(store.checkingManually)
        XCTAssertEqual(requests, 1)
        observer.cancel()
    }

    func testExpiredLimitAllowsRecheckAndPreservesTheLastRelease() async {
        let release = AppRelease(tag: "v0.3.0")
        let limit = AppUpdateResult.rateLimited(until: .distantPast)
        var responses: [AppUpdateResult] = [.available(release), limit, .upToDate]
        let store = AppUpdateStore { responses.removeFirst() }
        for expected in responses {
            let completed = expectation(description: "manual check")
            let observer = store.$notice.compactMap { $0 }.prefix(1).sink { _ in completed.fulfill() }
            store.checkManually()
            await fulfillment(of: [completed], timeout: 3)
            XCTAssertEqual(store.notice, expected)
            XCTAssertEqual(store.available, expected == .upToDate ? nil : release)
            observer.cancel()
            store.dismissNotice()
        }
    }

    func testComparesVersionPartsNumerically() {
        XCTAssertEqual(
            GitHubReleases.result(status: 200, body: Data(#"{"tag_name":"v0.10.0"}"#.utf8), installedVersion: "0.9.9"),
            .available(AppRelease(tag: "v0.10.0"))
        )
        XCTAssertEqual(
            GitHubReleases.result(status: 200, body: Data(#"{"tag_name":"v1.0.0+build.3"}"#.utf8), installedVersion: "1.0.0"),
            .upToDate
        )
        XCTAssertEqual(
            GitHubReleases.result(status: 200, body: Data(#"{"tag_name":"v1.0.0"}"#.utf8), installedVersion: "1.0.1"),
            .upToDate
        )
    }

    func testUnpublishedReleaseAndRequestFailureAreDistinct() {
        XCTAssertEqual(GitHubReleases.result(status: 404, body: Data(), installedVersion: "0.1.0"), .noPublishedRelease)
        XCTAssertEqual(
            GitHubReleases.result(status: 200, body: Data(#"{"tag_name":"v1.0.0","prerelease":true}"#.utf8), installedVersion: "0.1.0"),
            .noPublishedRelease
        )
        XCTAssertEqual(GitHubReleases.result(status: 403, body: Data(), installedVersion: "0.1.0"), .unavailable)
        XCTAssertEqual(GitHubReleases.result(status: 200, body: Data("{".utf8), installedVersion: "0.1.0"), .unavailable)
    }

    func testManualCheckJoinsTheStartupRequestAndShowsItsResult() async {
        var requests = 0
        let store = AppUpdateStore {
            requests += 1
            return .upToDate
        }
        let completed = expectation(description: "manual result")
        let observer = store.$notice.compactMap { $0 }.sink { _ in completed.fulfill() }

        store.checkOnLaunch()
        store.checkOnLaunch()
        store.checkManually()
        await fulfillment(of: [completed], timeout: 3)

        XCTAssertEqual(requests, 1)
        XCTAssertEqual(store.notice, .upToDate)
        XCTAssertFalse(store.checkingManually)
        observer.cancel()
    }

    func testBackgroundUpdateShowsNoticeAndDismissingItKeepsTheBanner() async {
        let release = AppRelease(tag: "v0.1.1")
        let store = AppUpdateStore { .available(release) }
        let completed = expectation(description: "startup result")
        let observer = store.$notice.compactMap { $0 }.sink { _ in completed.fulfill() }

        store.checkOnLaunch()
        await fulfillment(of: [completed], timeout: 3)
        XCTAssertEqual(store.notice, .available(release))
        store.dismissNotice()
        XCTAssertNil(store.notice)
        XCTAssertEqual(store.available, release)
        XCTAssertEqual(release.url.absoluteString, "\(GitHubReleases.page.absoluteString)/tag/v0.1.1")
        observer.cancel()
    }
}
