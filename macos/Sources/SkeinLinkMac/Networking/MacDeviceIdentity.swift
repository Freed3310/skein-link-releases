import Foundation

enum MacDeviceIdentity {
    private static let defaultsKey = "SkeinLinkMac.deviceId"

    static func getOrCreate() -> String {
        let defaults = UserDefaults.standard
        if let existing = defaults.string(forKey: defaultsKey) {
            return existing
        }
        let newId = "mac-" + UUID().uuidString.lowercased()
        defaults.set(newId, forKey: defaultsKey)
        return newId
    }

    static var machineName: String {
        Host.current().localizedName ?? "Mac"
    }
}
