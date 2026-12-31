import Foundation

enum EnrollmentStoreError: Error, CustomStringConvertible {
    case storage(Error)
    case invalidFingerprint

    var description: String {
        switch self {
        case let .storage(error): return "Enrollment record unavailable: \(error)"
        case .invalidFingerprint: return "Stored enrollment fingerprint has an invalid length"
        }
    }
}

struct PreparedAndroidEnrollment: Equatable, Sendable {
    let nonce: Data
    let fingerprint: [UInt8]
    let staticKey: Data

    init?(nonce: Data, fingerprint: [UInt8], staticKey: Data) {
        guard nonce.count == 32, fingerprint.count == 32, staticKey.count == 32 else { return nil }
        self.nonce = nonce
        self.fingerprint = fingerprint
        self.staticKey = staticKey
    }

    init?(data: Data) {
        guard data.count == 96 else { return nil }
        self.init(nonce: data.prefix(32), fingerprint: Array(data.dropFirst(32).prefix(32)), staticKey: data.suffix(32))
    }

    var data: Data { nonce + Data(fingerprint) + staticKey }
}

final class EnrollmentStore: @unchecked Sendable {
    private let file: PinnedRecordFile
    private let preparationFile: PinnedRecordFile
    private let lock = NSLock()
    private var storedFingerprint: [UInt8]?
    private var storedPreparation: PreparedAndroidEnrollment?
    private var selectionRevision: UInt64 = 0
    private var featureConnectionAvailable = false

    init(
        service: String = "com.skeinlink.mac.mtls-enrollment",
        account: String = "android-client-certificate-sha256"
    ) throws {
        do {
            file = try PinnedRecordFile(service: service, account: account)
            preparationFile = try PinnedRecordFile(service: service, account: "\(account)-prepared-v1")
        } catch {
            throw EnrollmentStoreError.storage(error)
        }
        storedFingerprint = try Self.read(file)
        if let bytes = try preparationFile.read() {
            guard bytes.count == 104, let preparation = PreparedAndroidEnrollment(data: Data(bytes.prefix(96))),
                  storedFingerprint == nil else {
                throw EnrollmentStoreError.invalidFingerprint
            }
            storedPreparation = preparation
            selectionRevision = bytes.suffix(8).reduce(0) { ($0 << 8) | UInt64($1) }
        }
    }

    var pinnedFingerprint: [UInt8]? {
        lock.withLock { storedFingerprint ?? (selectionRevision > 0 ? storedPreparation?.fingerprint : nil) }
    }

    var pinCreationDate: Date? {
        lock.withLock { storedFingerprint == nil ? nil : file.creationDate }
    }

    var prepared: PreparedAndroidEnrollment? {
        lock.withLock { storedPreparation }
    }

    func authorizesRevocation(fingerprint: [UInt8], nonce: Data?) -> Bool {
        lock.withLock {
            if let storedPreparation {
                return storedPreparation.fingerprint == fingerprint && storedPreparation.nonce == nonce
            }
            return nonce == nil && storedFingerprint == fingerprint
        }
    }

    func prepare(_ value: PreparedAndroidEnrollment) throws {
        try lock.withLock {
            guard storedFingerprint == nil, selectionRevision == 0,
                  storedPreparation == nil || storedPreparation == value else {
                throw EnrollmentStoreError.invalidFingerprint
            }
            try persistPreparation(value, revision: 0)
            storedPreparation = value
        }
    }

    func abortPreparation(_ value: PreparedAndroidEnrollment) throws {
        try lock.withLock {
            guard storedFingerprint == nil, selectionRevision == 0, storedPreparation == value else { return }
            try preparationFile.clear()
            storedPreparation = nil
        }
    }

    func activate(_ value: PreparedAndroidEnrollment, revision: UInt64) throws -> Bool {
        try lock.withLock {
            guard storedPreparation == value, revision > 0, revision >= selectionRevision else { return false }
            if revision > selectionRevision {
                try persistPreparation(value, revision: revision)
                selectionRevision = revision
            }
            return true
        }
    }

    func allowsFeature(_ fingerprint: [UInt8]) -> Bool {
        lock.withLock {
            guard featureConnectionAvailable else { return false }
            if let storedFingerprint { return storedFingerprint == fingerprint }
            return selectionRevision > 0 && storedPreparation?.fingerprint == fingerprint
        }
    }

    func setFeatureConnectionAvailable(_ available: Bool) {
        lock.withLock { featureConnectionAvailable = available }
    }

    private func persistPreparation(_ value: PreparedAndroidEnrollment, revision: UInt64) throws {
        var networkRevision = revision.bigEndian
        try preparationFile.write(value.data + Data(bytes: &networkRevision, count: 8))
    }

    func allows(_ fingerprint: [UInt8]) -> Bool {
        lock.withLock { (storedFingerprint ?? storedPreparation?.fingerprint).map { $0 == fingerprint } ?? true }
    }

    func enroll(_ fingerprint: [UInt8]) throws {
        guard fingerprint.count == fingerprintSizeBytes else { throw EnrollmentStoreError.invalidFingerprint }
        try lock.withLock {
            guard storedPreparation == nil else { throw EnrollmentStoreError.invalidFingerprint }
            do {
                try file.write(Data(fingerprint))
            } catch {
                throw EnrollmentStoreError.storage(error)
            }
            storedFingerprint = fingerprint
        }
    }

    func clear() throws {
        do {
            try preparationFile.clear()
            try file.clear()
        } catch {
            throw EnrollmentStoreError.storage(error)
        }
        lock.withLock {
            storedFingerprint = nil
            storedPreparation = nil
            selectionRevision = 0
            featureConnectionAvailable = false
        }
    }

    private static func read(_ file: PinnedRecordFile) throws -> [UInt8]? {
        let data: Data?
        do {
            data = try file.read()
        } catch {
            throw EnrollmentStoreError.storage(error)
        }
        guard let data else { return nil }
        guard data.count == fingerprintSizeBytes else { throw EnrollmentStoreError.invalidFingerprint }
        return Array(data)
    }
}
