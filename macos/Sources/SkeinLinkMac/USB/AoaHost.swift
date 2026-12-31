import Foundation
import IOKit
import IOUSBHost
import os

enum AoaError: Error, CustomStringConvertible {
    case noDeviceFound
    case accessoryModeUnsupported(Int)
    case controlRequestFailed(UInt8, Error)
    case reenumerationTimedOut
    case noBulkEndpoints
    case transferTimedOut
    case transferFailed(Error)
    case shortWrite(expected: Int, actual: Int)
    case peerSilent

    var description: String {
        switch self {
        case .noDeviceFound:
            return "No Android device on the USB bus"
        case let .accessoryModeUnsupported(version):
            return "Device reported AOA protocol \(version) – accessory mode unsupported"
        case let .controlRequestFailed(request, error):
            return "AOA control request \(request) failed: \(error)"
        case .reenumerationTimedOut:
            return "Device did not come back in accessory mode"
        case .noBulkEndpoints:
            return "Accessory interface exposes no bulk endpoint pair"
        case .transferTimedOut:
            return "USB bulk transfer timed out"
        case let .transferFailed(error):
            return "USB bulk transfer failed: \(error)"
        case let .shortWrite(expected, actual):
            return "USB bulk write moved \(actual) of \(expected) bytes"
        case .peerSilent:
            return "Android sent nothing over the cable for too long"
        }
    }
}

final class AoaHost {
    private static let controlTimeout: TimeInterval = 1.0

    private let lock = NSLock()

    private let log = Logger(subsystem: "com.skeinlink.mac", category: "AOA")
    private var device: IOUSBHostDevice?
    private var interface: IOUSBHostInterface?

    func connect(reenumerationTimeout: TimeInterval = 5.0) throws -> UsbBulkStream {
        if let alreadyAccessory = try? findDevice(matching: { AoaProtocol.isAccessoryMode(vendorID: $0, productID: $1) }) {
            return try openStream(on: alreadyAccessory)
        }

        let candidates = try findDevices(matching: AoaProtocol.isAccessorySwitchCandidate)
        defer { candidates.forEach { IOObjectRelease($0) } }
        var lastError: Error = AoaError.noDeviceFound
        var switched = false
        for candidate in candidates {
            do {
                try switchToAccessoryMode(candidate)
                switched = true
                break
            } catch {
                lastError = error
            }
        }
        guard switched else { throw lastError }

        let deadline = Date().addingTimeInterval(reenumerationTimeout)
        while Date() < deadline {
            if let accessory = try? findDevice(matching: { AoaProtocol.isAccessoryMode(vendorID: $0, productID: $1) }) {
                return try openStream(on: accessory)
            }
            Thread.sleep(forTimeInterval: 0.2)
        }
        throw AoaError.reenumerationTimedOut
    }

    func disconnect() {
        lock.lock()
        let doomedInterface = interface
        let doomedDevice = device
        interface = nil
        device = nil
        lock.unlock()
        doomedInterface?.destroy()
        doomedDevice?.destroy()
    }


    private func switchToAccessoryMode(_ service: io_service_t) throws {
        let hostDevice = try IOUSBHostDevice(__ioService: service, options: [], queue: nil, interestHandler: nil)
        defer { hostDevice.destroy() }

        let version = try protocolVersion(of: hostDevice)
        guard AoaProtocol.supportsAccessoryMode(protocolVersion: version) else {
            throw AoaError.accessoryModeUnsupported(version)
        }
        log.info("Device reports AOA protocol \(version)")

        for entry in AoaProtocol.identifyingStrings {
            try sendString(entry.value, at: entry.index, to: hostDevice)
        }
        try sendStart(to: hostDevice)
        log.info("Sent AOA start; waiting for the device to come back as an accessory")
    }

    private func protocolVersion(of hostDevice: IOUSBHostDevice) throws -> Int {
        var request = IOUSBDeviceRequest()
        request.bmRequestType = AoaProtocol.requestTypeIn
        request.bRequest = AoaProtocol.requestGetProtocol
        request.wValue = 0
        request.wIndex = 0
        request.wLength = 2

        guard let buffer = NSMutableData(length: 2) else { throw AoaError.noDeviceFound }
        var moved = 0
        do {
            try hostDevice.__send(request, data: buffer, bytesTransferred: &moved, completionTimeout: Self.controlTimeout)
        } catch {
            throw AoaError.controlRequestFailed(AoaProtocol.requestGetProtocol, error)
        }
        return AoaProtocol.parseProtocolVersion(buffer as Data) ?? 0
    }

    private func sendString(_ value: String, at index: UInt16, to hostDevice: IOUSBHostDevice) throws {
        let payload = AoaProtocol.stringPayload(value)
        var request = IOUSBDeviceRequest()
        request.bmRequestType = AoaProtocol.requestTypeOut
        request.bRequest = AoaProtocol.requestSendString
        request.wValue = 0
        request.wIndex = index
        request.wLength = UInt16(payload.count)

        let buffer = NSMutableData(data: payload)
        var moved = 0
        do {
            try hostDevice.__send(request, data: buffer, bytesTransferred: &moved, completionTimeout: Self.controlTimeout)
        } catch {
            throw AoaError.controlRequestFailed(AoaProtocol.requestSendString, error)
        }
    }

    private func sendStart(to hostDevice: IOUSBHostDevice) throws {
        var request = IOUSBDeviceRequest()
        request.bmRequestType = AoaProtocol.requestTypeOut
        request.bRequest = AoaProtocol.requestStart
        request.wValue = 0
        request.wIndex = 0
        request.wLength = 0
        do {
            try hostDevice.__send(request, data: nil, bytesTransferred: nil, completionTimeout: Self.controlTimeout)
        } catch {
            throw AoaError.controlRequestFailed(AoaProtocol.requestStart, error)
        }
    }


    private func findDevice(matching: (UInt16, UInt16) -> Bool) throws -> io_service_t {
        guard let matchingDict = IOServiceMatching(kIOUSBHostDeviceClassName) else {
            throw AoaError.noDeviceFound
        }
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, matchingDict, &iterator) == KERN_SUCCESS else {
            throw AoaError.noDeviceFound
        }
        defer { IOObjectRelease(iterator) }

        while case let service = IOIteratorNext(iterator), service != 0 {
            let vendor = numericProperty(service, "idVendor")
            let product = numericProperty(service, "idProduct")
            if let vendor, let product, matching(vendor, product) {
                return service
            }
            IOObjectRelease(service)
        }
        throw AoaError.noDeviceFound
    }

    private func findDevices(matching: (UInt16, UInt16, UInt8?) -> Bool) throws -> [io_service_t] {
        guard let matchingDict = IOServiceMatching(kIOUSBHostDeviceClassName) else {
            throw AoaError.noDeviceFound
        }
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, matchingDict, &iterator) == KERN_SUCCESS else {
            throw AoaError.noDeviceFound
        }
        defer { IOObjectRelease(iterator) }

        var matches: [io_service_t] = []
        while case let service = IOIteratorNext(iterator), service != 0 {
            let vendor = numericProperty(service, "idVendor")
            let product = numericProperty(service, "idProduct")
            let deviceClass = numericProperty(service, "bDeviceClass").map { UInt8(truncatingIfNeeded: $0) }
            if let vendor, let product, matching(vendor, product, deviceClass) {
                matches.append(service)
            } else {
                IOObjectRelease(service)
            }
        }
        guard !matches.isEmpty else { throw AoaError.noDeviceFound }
        return matches
    }

    private func numericProperty(_ service: io_service_t, _ key: String) -> UInt16? {
        guard
            let raw = IORegistryEntryCreateCFProperty(service, key as CFString, kCFAllocatorDefault, 0)?
                .takeRetainedValue() as? NSNumber
        else { return nil }
        return UInt16(truncatingIfNeeded: raw.intValue)
    }

    private func openStream(on service: io_service_t) throws -> UsbBulkStream {
        let hostDevice = try IOUSBHostDevice(__ioService: service, options: [], queue: nil, interestHandler: nil)
        lock.lock()
        device = hostDevice
        lock.unlock()
        try? hostDevice.__configure(withValue: 1, matchInterfaces: true)

        guard let interfaceService = try? firstInterface(of: service) else {
            throw AoaError.noBulkEndpoints
        }
        let hostInterface = try IOUSBHostInterface(__ioService: interfaceService, options: [], queue: nil, interestHandler: nil)
        lock.lock()
        interface = hostInterface
        lock.unlock()

        let (inAddress, outAddress) = try bulkEndpointAddresses(of: hostInterface)
        guard
            let inPipe = try? hostInterface.copyPipe(withAddress: Int(inAddress)),
            let outPipe = try? hostInterface.copyPipe(withAddress: Int(outAddress))
        else {
            throw AoaError.noBulkEndpoints
        }
        log.info("Accessory bulk pipes open (in \(inAddress, format: .hex), out \(outAddress, format: .hex))")
        return UsbBulkStream(inPipe: inPipe, outPipe: outPipe)
    }

    private func firstInterface(of device: io_service_t) throws -> io_service_t {
        var iterator: io_iterator_t = 0
        guard
            IORegistryEntryGetChildIterator(device, kIOServicePlane, &iterator) == KERN_SUCCESS
        else { throw AoaError.noBulkEndpoints }
        defer { IOObjectRelease(iterator) }

        while case let child = IOIteratorNext(iterator), child != 0 {
            if IOObjectConformsTo(child, kIOUSBHostInterfaceClassName) != 0 {
                return child
            }
            IOObjectRelease(child)
        }
        throw AoaError.noBulkEndpoints
    }

    private func bulkEndpointAddresses(of interface: IOUSBHostInterface) throws -> (UInt8, UInt8) {
        let configuration = interface.configurationDescriptor
        let interfaceDescriptor = interface.interfaceDescriptor
        var input: UInt8?
        var output: UInt8?
        var cursor: UnsafePointer<IOUSBEndpointDescriptor>?

        while let next = IOUSBGetNextEndpointDescriptor(
            configuration,
            interfaceDescriptor,
            cursor.map { UnsafeRawPointer($0).assumingMemoryBound(to: IOUSBDescriptorHeader.self) }
        ) {
            cursor = next
            let address = next.pointee.bEndpointAddress
            guard AoaProtocol.isBulkEndpoint(attributes: next.pointee.bmAttributes) else { continue }
            if AoaProtocol.isInputEndpoint(address: address) {
                input = input ?? address
            } else {
                output = output ?? address
            }
        }

        guard let input, let output else { throw AoaError.noBulkEndpoints }
        return (input, output)
    }
}

final class UsbBulkStream: ByteStream {
    private let log = Logger(subsystem: "com.skeinlink.mac", category: "AOA")
    private let inPipe: IOUSBHostPipe
    private let outPipe: IOUSBHostPipe
    private var pending = Data()

    private let readChunkSize = 16 * 1024

    var ioTimeout: TimeInterval = 8.0

    var livenessTimeout: TimeInterval = UsbBulkStream.defaultLivenessTimeout

    static let handshakeLivenessTimeout: TimeInterval = 3.0

    static let defaultLivenessTimeout: TimeInterval = 16.0

    init(inPipe: IOUSBHostPipe, outPipe: IOUSBHostPipe) {
        self.inPipe = inPipe
        self.outPipe = outPipe
    }

    func read(exactly count: Int) throws -> Data? {
        let deadline = Date().addingTimeInterval(livenessTimeout)
        while pending.count < count {
            let chunk: Data
            do {
                chunk = try readChunk()
            } catch AoaError.transferTimedOut {
                guard Date() < deadline else { throw AoaError.peerSilent }
                continue
            }
            if chunk.isEmpty {
                guard Date() < deadline else { throw AoaError.peerSilent }
                continue
            }
            pending.append(chunk)
        }
        let result = Data(pending.prefix(count))
        pending = Data(pending.dropFirst(count))
        return result
    }

    func drainStaleBytes() {
        pending = Data()
        let previousTimeout = ioTimeout
        ioTimeout = 0.25
        defer { ioTimeout = previousTimeout }
        var discarded = 0
        while let chunk = try? readChunk(), !chunk.isEmpty {
            discarded += chunk.count
            if discarded > 1 << 20 { break }
        }
        if discarded > 0 { log.info("drained \(discarded, privacy: .public) stale bytes") }
    }

    func write(_ data: Data) throws {
        guard !data.isEmpty else { return }
        let buffer = NSMutableData(data: data)
        var moved = 0
        do {
            try outPipe.__sendIORequest(with: buffer, bytesTransferred: &moved, completionTimeout: ioTimeout)
        } catch {
            throw AoaError.transferFailed(error)
        }
        log.info("bulk out: \(moved, privacy: .public)/\(data.count, privacy: .public) bytes")
        guard moved == data.count else {
            throw AoaError.shortWrite(expected: data.count, actual: moved)
        }
    }

    private func readChunk() throws -> Data {
        guard let buffer = NSMutableData(length: readChunkSize) else { return Data() }
        var moved = 0
        do {
            try inPipe.__sendIORequest(with: buffer, bytesTransferred: &moved, completionTimeout: ioTimeout)
        } catch {
            if isUsbTransferTimeout(error) { throw AoaError.transferTimedOut }
            throw AoaError.transferFailed(error)
        }
        log.info("bulk in: \(moved, privacy: .public) bytes")
        return Data((buffer as Data).prefix(moved))
    }
}

func isUsbTransferTimeout(_ error: Error) -> Bool {
    containsIOReturn(error, codes: [Int(kIOReturnTimeout)])
}

func isUsbDeviceGone(_ error: Error) -> Bool {
    containsIOReturn(error, codes: [Int(kIOReturnNoDevice), Int(kIOReturnAborted)])
}

private func containsIOReturn(_ error: Error, codes: Set<Int>) -> Bool {
    let nsError = error as NSError
    if codes.contains(nsError.code) { return true }
    guard let underlying = nsError.userInfo[NSUnderlyingErrorKey] as? Error else { return false }
    return containsIOReturn(underlying, codes: codes)
}
