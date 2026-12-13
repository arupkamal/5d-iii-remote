import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// Makes a full-size JPEG with opposite colors from a saved photo.
public enum InvertedCopy {
    /// Saves the copy next to the photo, with "_inverted" in its name. The photo itself is never changed.
    public static func save(_ photo: URL) throws -> URL {
        let file = try Data(contentsOf: photo)
        let isRaw = photo.pathExtension.uppercased() == "CR2"
        // A RAW file cannot be inverted, but the camera's own JPEG inside it can.
        let (jpeg, orientation) = try isRaw ? jpegInside(raw: file) : (file, 1)
        guard let source = CGImageSourceCreateWithData(jpeg as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil),
              let inverted = invert(image) else { throw CameraError("the photo could not be read") }

        var details = (CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]) ?? [:]
        if isRaw {
            // The JPEG inside has no details of its own: add the basics.
            details[kCGImagePropertyOrientation] = orientation
            details[kCGImagePropertyTIFFDictionary] = [
                kCGImagePropertyTIFFMake: "Canon",
                kCGImagePropertyTIFFModel: "Canon EOS 5D Mark III",
                kCGImagePropertyTIFFOrientation: orientation,
            ] as [CFString: Any]
            if let taken = try? photo.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate {
                let formatter = DateFormatter()
                formatter.locale = Locale(identifier: "en_US_POSIX")
                formatter.dateFormat = "yyyy:MM:dd HH:mm:ss"
                details[kCGImagePropertyExifDictionary] =
                    [kCGImagePropertyExifDateTimeOriginal: formatter.string(from: taken)] as [CFString: Any]
            }
        }
        details[kCGImageDestinationLossyCompressionQuality] = 0.95

        let result = NSMutableData()
        guard let out = CGImageDestinationCreateWithData(result, UTType.jpeg.identifier as CFString, 1, nil) else {
            throw CameraError("the JPEG could not be made")
        }
        CGImageDestinationAddImage(out, inverted, details as CFDictionary)
        guard CGImageDestinationFinalize(out) else { throw CameraError("the JPEG could not be made") }

        let copy = CameraEngine.freeURL(photo.deletingPathExtension().lastPathComponent + "_inverted", "JPG",
                                        in: photo.deletingLastPathComponent())
        try (result as Data).write(to: copy, options: .atomic)
        return copy
    }

    private static func invert(_ image: CGImage) -> CGImage? {
        var space = CGColorSpaceCreateDeviceRGB()
        if let own = image.colorSpace, own.model == .rgb { space = own }
        guard let context = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8,
                                      bytesPerRow: image.width * 4, space: space,
                                      bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        guard let data = context.data else { return nil }
        let count = image.width * image.height
        let pixels = data.bindMemory(to: UInt32.self, capacity: count)
        for i in 0..<count { pixels[i] ^= 0x00FF_FFFF }  // red, green and blue; the fourth byte is unused
        return context.makeImage()
    }

    /// The finished, full-size JPEG that the camera puts into every RAW file (a TIFF file), and
    /// its EXIF orientation: 1 upright, 3 upside down, 6 and 8 on its side.
    static func jpegInside(raw: Data) throws -> (Data, Int) {
        let unreadable = CameraError("the RAW file has no readable picture in it")
        let bytes = [UInt8](raw)
        func number(at index: Int, size: Int) throws -> Int {
            guard index >= 0, index + size <= bytes.count else { throw unreadable }
            return (0..<size).reduce(0) { $0 | Int(bytes[index + $1]) << (8 * $1) }
        }
        guard bytes.starts(with: [0x49, 0x49, 42, 0]) else { throw unreadable }
        let table = try number(at: 4, size: 4)
        var offset = 0, length = 0, orientation = 1
        for i in 0..<(try number(at: table, size: 2)) {
            let entry = table + 2 + i * 12
            switch try number(at: entry, size: 2) {
            case 0x111: offset = try number(at: entry + 8, size: 4)
            case 0x117: length = try number(at: entry + 8, size: 4)
            case 0x112: orientation = try number(at: entry + 8, size: 2)
            default: break
            }
        }
        guard length > 2, offset + length <= bytes.count, bytes[offset] == 0xFF, bytes[offset + 1] == 0xD8 else {
            throw unreadable
        }
        return (Data(bytes[offset..<(offset + length)]), orientation)
    }
}
