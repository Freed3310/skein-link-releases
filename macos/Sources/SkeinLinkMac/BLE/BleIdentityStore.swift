import Foundation
import Security

enum BleIdentityStoreError: Error, CustomStringConvertible {
    case keychain(OSStatus)
    case corruptValue
    case peerIdentityMismatch

    var description: String {
        switch self {
        case let .keychain(status): return "BLE Keychain operation failed: OSStatus \(status)"
        case .corruptValue: return "Stored BLE identity has an invalid length"
        case .peerIdentityMismatch: return "Android BLE identity does not match the enrolled key"
        }
    }
}

private enum BleKeychain {
    static func read(service: String, account: String) throws -> Data? {
        var query = baseQuery(service: service, account: account)
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data else {
            throw BleIdentityStoreError.keychain(status)
        }
        return data
    }

    static func write(_ data: Data, service: String, account: String, label: String) throws {
        let base = baseQuery(service: service, account: account)
        let deleteStatus = SecItemDelete(base as CFDictionary)
        guard deleteStatus == errSecSuccess || deleteStatus == errSecItemNotFound else {
            throw BleIdentityStoreError.keychain(deleteStatus)
        }
        var item = base
        item[kSecValueData as String] = data
        item[kSecAttrLabel as String] = label
        let status = SecItemAdd(item as CFDictionary, nil)
        guard status == errSecSuccess else { throw BleIdentityStoreError.keychain(status) }
    }

    static func delete(service: String, account: String) throws {
        let status = SecItemDelete(baseQuery(service: service, account: account) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw BleIdentityStoreError.keychain(status)
        }
    }

    private static func baseQuery(service: String, account: String) -> [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
    }
}

final class BleLocalIdentityStore {
    private let service: String
    private let account: String

    init(
        service: String = "com.skeinlink.mac.ble-identity",
        account: String = "x25519-private-key-v1"
    ) {
        self.service = service
        self.account = account
    }

    func loadOrCreate() throws -> BleX25519KeyPair {
        if let raw = try BleKeychain.read(service: service, account: account) {
            guard raw.count == 32 else { throw BleIdentityStoreError.corruptValue }
            return try BleX25519KeyPair(privateKeyRaw: raw)
        }
        let identity = BleX25519KeyPair()
        try BleKeychain.write(
            identity.privateKeyRaw,
            service: service,
            account: account,
            label: "SkeinLink Mac BLE X25519 identity"
        )
        return identity
    }

    func clear() throws {
        try BleKeychain.delete(service: service, account: account)
    }
}

final class BlePeerIdentityStore {
    private let file: PinnedRecordFile
    private var cached: Data?

    init(
        service: String = "com.skeinlink.mac.ble-peer",
        account: String = "android-x25519-public-key-v1"
    ) throws {
        file = try PinnedRecordFile(service: service, account: account)
        cached = try file.read()
        if let cached, cached.count != 32 { throw BleIdentityStoreError.corruptValue }
    }

    var pinnedPublicKey: Data? { cached }

    var pinCreationDate: Date? { cached == nil ? nil : file.creationDate }

    func verifyOrEnroll(_ publicKey: Data) throws {
        guard publicKey.count == 32 else { throw BleIdentityStoreError.corruptValue }
        if let cached {
            guard cached == publicKey else { throw BleIdentityStoreError.peerIdentityMismatch }
            return
        }
        try file.write(publicKey)
        cached = publicKey
    }

    func enrollAfterSasConfirmation(_ publicKey: Data) throws {
        guard publicKey.count == 32 else { throw BleIdentityStoreError.corruptValue }
        try file.write(publicKey)
        cached = publicKey
    }

    func clear() throws {
        try file.clear()
        cached = nil
    }
}
