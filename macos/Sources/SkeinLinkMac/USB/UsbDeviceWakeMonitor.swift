import Foundation
import IOKit
import IOUSBHost
import OSLog

final class UsbDeviceWakeMonitor {
    private let queue = DispatchQueue(label: "com.skeinlink.mac.usb.events")
    private let queueKey = DispatchSpecificKey<Bool>()
    private var port: IONotificationPortRef?
    private var iterators: [io_iterator_t] = []
    private let callback: Callback

    private final class Callback {
        let onChange: () -> Void
        init(_ onChange: @escaping () -> Void) { self.onChange = onChange }
    }

    init(onChange: @escaping () -> Void) {
        callback = Callback(onChange)
        queue.setSpecific(key: queueKey, value: true)
        let logger = Logger(subsystem: "com.skeinlink.mac", category: "UsbTransport")
        guard let port = IONotificationPortCreate(kIOMainPortDefault) else {
            logger.error("USB event observation unavailable; using periodic retry")
            return
        }
        self.port = port
        IONotificationPortSetDispatchQueue(port, queue)
        for notification in [kIOFirstMatchNotification, kIOTerminatedNotification] {
            var iterator: io_iterator_t = 0
            let result = IOServiceAddMatchingNotification(
                port, notification, IOServiceMatching(kIOUSBHostDeviceClassName),
                { context, iterator in
                    guard let context else { return }
                    let callback = Unmanaged<Callback>.fromOpaque(context).takeUnretainedValue()
                    if UsbDeviceWakeMonitor.drain(iterator) { callback.onChange() }
                },
                Unmanaged.passUnretained(callback).toOpaque(), &iterator
            )
            if result == KERN_SUCCESS {
                iterators.append(iterator)
                _ = Self.drain(iterator)
            } else {
                logger.error("USB event registration failed: \(result); periodic retry remains active")
            }
        }
    }

    private static func drain(_ iterator: io_iterator_t) -> Bool {
        var changed = false
        while case let service = IOIteratorNext(iterator), service != 0 {
            changed = true
            IOObjectRelease(service)
        }
        return changed
    }

    deinit {
        if let port { IONotificationPortSetDispatchQueue(port, nil) }
        let iterators = self.iterators
        let port = self.port
        let dispose = {
            iterators.forEach { IOObjectRelease($0) }
            if let port { IONotificationPortDestroy(port) }
        }
        if DispatchQueue.getSpecific(key: queueKey) == true {
            dispose()
        } else {
            queue.sync(execute: dispose)
        }
    }
}
