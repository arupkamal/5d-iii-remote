using System.Windows.Media;
using System.Windows.Media.Imaging;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.App;

/// <summary>Makes a full-size JPEG with opposite colours from a saved photo.</summary>
public static class InvertedCopy
{
    /// <summary>Saves the copy next to the photo and returns its path. The photo itself is never changed.</summary>
    public static string Save(string photo, PhotoFolder folder) =>
        folder.SaveAs(new("JPG", Make(File.ReadAllBytes(photo), photo)), Path.GetFileNameWithoutExtension(photo) + "_inverted");

    static byte[] Make(byte[] file, string name)
    {
        // A RAW file cannot be inverted, but the camera's own JPEG inside it can.
        var isRaw = Path.GetExtension(name).Equals(".CR2", StringComparison.OrdinalIgnoreCase);
        var orientation = 1;
        var jpeg = isRaw ? Cr2.Jpeg(file, out orientation) : file;

        var frame = new JpegBitmapDecoder(new MemoryStream(jpeg.ToArray()), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        BitmapSource picture = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
        var stride = picture.PixelWidth * 4;
        var pixels = new byte[stride * picture.PixelHeight];
        picture.CopyPixels(pixels, stride, 0);
        FrameProcessor.Invert(pixels);
        picture = BitmapSource.Create(picture.PixelWidth, picture.PixelHeight, frame.DpiX, frame.DpiY, PixelFormats.Bgr32, null, pixels, stride);

        BitmapMetadata? details;
        if (isRaw)
        {
            // The JPEG inside has no details of its own: turn it upright and add the basics.
            var angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
            if (angle != 0) picture = new TransformedBitmap(picture, new RotateTransform(angle));
            details = new("jpg")
            {
                CameraManufacturer = "Canon", CameraModel = "Canon EOS 5D Mark III",
                DateTaken = File.GetLastWriteTime(name).ToString("s", System.Globalization.CultureInfo.InvariantCulture),
            };
        }
        else details = frame.Metadata as BitmapMetadata;

        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(picture, null, details, frame.ColorContexts));
        using var result = new MemoryStream();
        encoder.Save(result);
        return result.ToArray();
    }
}
