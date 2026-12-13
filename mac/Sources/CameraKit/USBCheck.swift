import Foundation
import IOKit

/// Looks for the camera in the Mac's USB device tree, without talking to it.
public enum USBStatus: Equatable, Sendable {
    case connected(serial: String?)
    case otherCanon(String)
    case missing

    public var isConnected: Bool {
        if case .connected = self { return true }
        return false
    }

    private static let canonVendorID = 0x04A9
    private static let eos5DMarkIIIProductID = 0x323A

    public static func current() -> USBStatus {
        guard let matching = IOServiceMatching("IOUSBHostDevice") as NSMutableDictionary? else { return .missing }
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, matching, &iterator) == KERN_SUCCESS else {
            return .missing
        }
        defer { IOObjectRelease(iterator) }
        var other: String?
        while case let device = IOIteratorNext(iterator), device != 0 {
            defer { IOObjectRelease(device) }
            func property(_ key: String) -> Any? {
                IORegistryEntryCreateCFProperty(device, key as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue()
            }
            guard property("idVendor") as? Int == canonVendorID else { continue }
            if property("idProduct") as? Int == eos5DMarkIIIProductID {
                return .connected(serial: property("USB Serial Number") as? String)
            }
            other = property("USB Product Name") as? String ?? "Canon device"
        }
        return other.map { .otherCanon($0) } ?? .missing
    }
}
