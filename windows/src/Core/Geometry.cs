namespace FiveDIIIRemote.Core;

/// <summary>A spot on the picture, as fractions from 0 to 1.</summary>
public readonly record struct PicturePoint(double X, double Y)
{
    public static readonly PicturePoint Centre = new(0.5, 0.5);
}

/// <summary>
/// The camera's focus and zoom frame. It is a fifth of the picture each way and
/// cannot leave the picture, so near an edge its centre is not the clicked spot.
/// </summary>
public static class FrameGeometry
{
    public const int PictureWidth = 5760, PictureHeight = 3840;
    public const int BoxWidth = 1152, BoxHeight = 768;

    /// <summary>Where the camera really centres the frame for a point.</summary>
    public static PicturePoint FrameCentre(PicturePoint point) => new(
        Centre(point.X, PictureWidth, BoxWidth), Centre(point.Y, PictureHeight, BoxHeight));

    static double Centre(double at, int whole, int box)
    {
        var corner = Math.Clamp(Math.Round(at * whole - box / 2.0, MidpointRounding.AwayFromZero), 0, whole - box);
        return (corner + box / 2.0) / whole;
    }

    /// <summary>The point on the whole picture for a click on the view.</summary>
    public static PicturePoint FromClick(PicturePoint click, int zoom, PicturePoint focus)
    {
        if (zoom == 1) return new(Math.Clamp(click.X, 0, 1), Math.Clamp(click.Y, 0, 1));
        var centre = FrameCentre(focus);
        return new(Math.Clamp(centre.X + (click.X - 0.5) / zoom, 0, 1),
                   Math.Clamp(centre.Y + (click.Y - 0.5) / zoom, 0, 1));
    }

    /// <summary>Magnified frames are told apart by size: after a zoom change a few old ones still arrive.</summary>
    public static bool IsMagnified(int width, int height) => width == BoxWidth && height == BoxHeight;
}
