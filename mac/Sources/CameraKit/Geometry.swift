import CoreGraphics

/// Canon EOS live view coordinates for the 5D Mark III. Points are 0...1 fractions of
/// the full frame. The camera's AF / magnify frame is a fifth of the sensor each way.
public enum FrameGeometry {
    static let sensor = CGSize(width: 5760, height: 3840)
    static let zoomBox = CGSize(width: 1152, height: 768)

    /// Camera coordinates of the frame's top-left corner when centred on `point`.
    static func topLeft(_ point: CGPoint) -> (x: Int, y: Int) {
        let x = min(max(point.x * sensor.width - zoomBox.width / 2, 0), sensor.width - zoomBox.width)
        let y = min(max(point.y * sensor.height - zoomBox.height / 2, 0), sensor.height - zoomBox.height)
        return (Int(x), Int(y))
    }

    /// Where the camera really centres the frame, after it is kept inside the picture.
    public static func center(_ point: CGPoint) -> CGPoint {
        let (x, y) = topLeft(point)
        return CGPoint(x: (CGFloat(x) + zoomBox.width / 2) / sensor.width,
                       y: (CGFloat(y) + zoomBox.height / 2) / sensor.height)
    }

    /// Turns a click at `click` (0...1 of the view) into a point on the full frame.
    public static func framePoint(click: CGPoint, zoom: Int, focus: CGPoint) -> CGPoint {
        func clamp(_ v: CGFloat) -> CGFloat { min(max(v, 0), 1) }
        guard zoom != 1 else { return CGPoint(x: clamp(click.x), y: clamp(click.y)) }
        let c = center(focus)
        return CGPoint(x: clamp(c.x + (click.x - 0.5) / CGFloat(zoom)),
                       y: clamp(c.y + (click.y - 0.5) / CGFloat(zoom)))
    }
}
