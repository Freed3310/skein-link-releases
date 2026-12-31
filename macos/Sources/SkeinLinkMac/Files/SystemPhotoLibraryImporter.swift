import Foundation
import Photos

enum SystemPhotoLibraryImportError: LocalizedError {
    case accessNotRequested
    case accessDenied
    case accessRestricted
    case unsupportedMedia
    case mismatchedMedia

    var errorDescription: String? {
        switch self {
        case .accessNotRequested: String(localized: "Allow Skein Link to add photos")
        case .accessDenied: String(localized: "Allow Skein Link to add photos in System Settings")
        case .accessRestricted: String(localized: "Photos access is restricted on this Mac")
        case .unsupportedMedia: String(localized: "Photos cannot import this media type")
        case .mismatchedMedia: String(localized: "The file contents do not match its media type. Automatic import was skipped to avoid repeated copies.")
        }
    }
}

final class SystemPhotoLibraryImporter {
    var authorizationStatus: PHAuthorizationStatus {
        PHPhotoLibrary.authorizationStatus(for: .addOnly)
    }

    var hasAddAccess: Bool {
        authorizationStatus == .authorized
    }

    var accessError: SystemPhotoLibraryImportError? {
        Self.accessError(for: authorizationStatus)
    }

    static func accessError(for status: PHAuthorizationStatus) -> SystemPhotoLibraryImportError? {
        switch status {
        case .authorized: nil
        case .notDetermined: .accessNotRequested
        case .restricted: .accessRestricted
        case .denied, .limited: .accessDenied
        @unknown default: .accessDenied
        }
    }

    func requestAddAccess() async -> PHAuthorizationStatus {
        await PHPhotoLibrary.requestAuthorization(for: .addOnly)
    }

    func importFile(at url: URL, fileName: String, mimeType: String) async throws {
        guard hasAddAccess else { throw accessError ?? SystemPhotoLibraryImportError.accessDenied }
        guard let resourceType = Self.resourceType(for: mimeType) else {
            throw SystemPhotoLibraryImportError.unsupportedMedia
        }
        try Self.validateResource(at: url, mimeType: mimeType)
        try await PHPhotoLibrary.shared().performChanges {
            let request = PHAssetCreationRequest.forAsset()
            let options = PHAssetResourceCreationOptions()
            options.originalFilename = fileName
            request.addResource(with: resourceType, fileURL: url, options: options)
        }
    }

    static func validateResource(at url: URL, mimeType: String) throws {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        let header = try handle.read(upToCount: 32) ?? Data()
        let bytes = Array(header)
        let isJPEG = bytes.starts(with: [0xff, 0xd8, 0xff])
        let isPNG = bytes.starts(with: [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])
        let isISO = bytes.count >= 12 && String(bytes: bytes[4..<8], encoding: .ascii) == "ftyp"
        let brand = isISO ? String(bytes: bytes[8..<12], encoding: .ascii) : nil
        let isVideo = ["isom", "iso2", "mp41", "mp42", "avc1", "M4V ", "qt  "].contains(brand ?? "")
        if (mimeType == "image/jpeg" && !isJPEG) || (mimeType == "image/png" && !isPNG) ||
            (mimeType.hasPrefix("image/") && isVideo) ||
            (mimeType.hasPrefix("video/") && (isJPEG || isPNG)) {
            throw SystemPhotoLibraryImportError.mismatchedMedia
        }
    }

    static func resourceType(for mimeType: String) -> PHAssetResourceType? {
        if mimeType.hasPrefix("image/") { return .photo }
        if mimeType.hasPrefix("video/") { return .video }
        return nil
    }
}
