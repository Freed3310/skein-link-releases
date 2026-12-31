import Combine
import Foundation

struct AppRelease: Equatable {
    let tag: String

    var version: String { String(tag.drop(while: { $0 == "v" || $0 == "V" })) }
    var url: URL { GitHubReleases.page.appendingPathComponent("tag").appendingPathComponent(tag) }
}

enum AppUpdateResult: Equatable {
    case available(AppRelease)
    case upToDate
    case noPublishedRelease
    case rateLimited(until: Date)
    case unavailable
}

enum GitHubReleases {
    static let repository = URL(string: "https://github.com/Freed3310/skein-link-releases")!
    static let page = repository.appendingPathComponent("releases")
    private static let latest = URL(string: "https://api.github.com/repos/Freed3310/skein-link-releases/releases/latest")!

    private struct Release: Decodable {
        let tag_name: String
        let draft: Bool?
        let prerelease: Bool?
    }

    static func check() async -> AppUpdateResult {
        var request = URLRequest(url: latest, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 5)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("SkeinLink", forHTTPHeaderField: "User-Agent")
        do {
            let (body, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse else { return .unavailable }
            let installedVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
            return result(
                status: http.statusCode, body: body, installedVersion: installedVersion,
                remaining: http.value(forHTTPHeaderField: "X-RateLimit-Remaining"),
                retryAfter: http.value(forHTTPHeaderField: "Retry-After"),
                reset: http.value(forHTTPHeaderField: "X-RateLimit-Reset")
            )
        } catch {
            return .unavailable
        }
    }

    static func result(
        status: Int, body: Data, installedVersion: String,
        remaining: String? = nil, retryAfter: String? = nil, reset: String? = nil
    ) -> AppUpdateResult {
        if status == 429 || (status == 403 && (remaining == "0" || retryAfter != nil ||
            String(decoding: body, as: UTF8.self).localizedCaseInsensitiveContains("rate limit"))) {
            let now = Date()
            var deadlines: [Date] = []
            if let seconds = Int32(retryAfter ?? ""), seconds > 0 {
                deadlines.append(now.addingTimeInterval(Double(seconds)))
            }
            if remaining == "0", let epoch = Int(reset ?? ""), Double(epoch) > now.timeIntervalSince1970 {
                deadlines.append(Date(timeIntervalSince1970: Double(epoch)))
            }
            return .rateLimited(until: deadlines.max() ?? now.addingTimeInterval(60))
        }
        if status == 404 { return .noPublishedRelease }
        guard status == 200, let release = try? JSONDecoder().decode(Release.self, from: body) else { return .unavailable }
        if release.draft == true || release.prerelease == true { return .noPublishedRelease }
        guard let remote = versionComponents(release.tag_name), let installed = versionComponents(installedVersion) else {
            return .unavailable
        }
        return installed.lexicographicallyPrecedes(remote) ? .available(AppRelease(tag: release.tag_name)) : .upToDate
    }

    private static func versionComponents(_ version: String) -> [Int64]? {
        let pattern = #"^[vV]?[0-9]+\.[0-9]+\.[0-9]+(?:\+[0-9A-Za-z.-]+)?$"#
        guard version.range(of: pattern, options: .regularExpression) == version.startIndex..<version.endIndex else {
            return nil
        }
        let number = version.drop(while: { $0 == "v" || $0 == "V" }).prefix(while: { $0 != "+" })
        let parts = number.split(separator: ".").compactMap { Int64($0) }
        return parts.count == 3 ? parts : nil
    }
}

@MainActor
final class AppUpdateStore: ObservableObject {
    @Published private(set) var available: AppRelease?
    @Published private(set) var notice: AppUpdateResult?
    @Published private(set) var checkingManually = false
    private let fetch: () async -> AppUpdateResult
    private var started = false
    private var checking = false
    private var retryAt: Date?

    init(fetch: @escaping () async -> AppUpdateResult = GitHubReleases.check) {
        self.fetch = fetch
    }

    func checkOnLaunch() {
        guard !started else { return }
        started = true
        check(manual: false)
    }

    func checkManually() { check(manual: true) }

    func dismissNotice() { notice = nil }

    private func check(manual: Bool) {
        if let retryAt, retryAt > Date() {
            if manual { notice = .rateLimited(until: retryAt) }
            return
        }
        if manual { checkingManually = true }
        guard !checking else { return }
        checking = true
        Task {
            let result = await fetch()
            let showResult = checkingManually
            checkingManually = false
            checking = false
            if case let .available(release) = result {
                available = release
                notice = result
            } else {
                if case let .rateLimited(until) = result {
                    retryAt = until
                } else if result != .unavailable {
                    available = nil
                }
                if showResult { notice = result }
            }
        }
    }
}
