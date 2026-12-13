using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.App;

/// <summary>
/// Decodes frames on the camera thread and hands the newest one to the window. If the
/// window falls behind, older frames are dropped, so the picture never lags.
/// </summary>
public sealed class FrameDisplay(Dispatcher dispatcher) : Observable
{
    sealed class Picture
    {
        public byte[] Pixels = [];
        public int Width, Height;
        public SharpnessScore? Score;
    }

    readonly Lock gate = new();
    Picture? waiting, spare;
    bool scheduled;
    WriteableBitmap? bitmap;
    SharpnessScore? score;

    public FrameProcessor Processor { get; } = new();
    public ImageSource? Image => bitmap;

    /// <summary>The frame on screen is magnified. Follows the frames, not the zoom asked for.</summary>
    public bool IsMagnified { get; private set; }
    public long FramesShown { get; set; }

    public SharpnessScore? Score
    {
        get => score;
        private set
        {
            if (!Set(ref score, value)) return;
            foreach (var name in new[] { nameof(Ratio), nameof(CurrentText), nameof(BestText), nameof(ScoreBrush) }) Changed(name);
        }
    }
    public double Ratio => Math.Clamp(Score?.Ratio ?? 0, 0, 1);
    public string CurrentText => Score is { } s ? s.Current.ToString("0.0") : "–";
    public string BestText => $"Best {(Score is { } s ? s.Best.ToString("0.0") : "–")}";
    public Brush ScoreBrush => Score?.Ratio switch
    {
        null => Brushes.Gray,
        >= 0.97 => Brushes.LimeGreen,
        >= 0.85 => Brushes.Orange,
        _ => Brushes.OrangeRed,
    };

    /// <summary>Camera thread.</summary>
    public void Show(byte[] jpeg)
    {
        Picture picture;
        lock (gate) { picture = spare ?? new(); spare = null; }
        try { Decode(jpeg, picture); }
        catch (Exception e) when (e is FileFormatException or NotSupportedException or IOException or ArgumentException
            or OverflowException or COMException)
        {
            lock (gate) spare ??= picture;
            return;  // a garbled frame; the next one is 30 ms away
        }
        picture.Score = Processor.Process(picture.Pixels, picture.Width, picture.Height);
        lock (gate)
        {
            if (waiting is not null) spare = waiting;
            waiting = picture;
            if (scheduled) return;
            scheduled = true;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Render, Flush);
    }

    static void Decode(byte[] jpeg, Picture picture)
    {
        var decoder = new JpegBitmapDecoder(new MemoryStream(jpeg, writable: false),
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        BitmapSource source = decoder.Frames[0];
        if (source.Format != PixelFormats.Bgr32) source = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        (picture.Width, picture.Height) = (source.PixelWidth, source.PixelHeight);
        var size = picture.Width * picture.Height * 4;
        if (picture.Pixels.Length != size) picture.Pixels = new byte[size];
        source.CopyPixels(picture.Pixels, picture.Width * 4, 0);
    }

    void Flush()
    {
        Picture? picture;
        lock (gate) { picture = waiting; waiting = null; scheduled = false; }
        if (picture is null) return;
        if (bitmap is null || bitmap.PixelWidth != picture.Width || bitmap.PixelHeight != picture.Height)
        {
            bitmap = new(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null);
            IsMagnified = FrameGeometry.IsMagnified(picture.Width, picture.Height);
            Changed(nameof(Image));
            Changed(nameof(IsMagnified));
        }
        bitmap.WritePixels(new Int32Rect(0, 0, picture.Width, picture.Height), picture.Pixels, picture.Width * 4, 0);
        FramesShown++;
        Score = picture.Score;
        lock (gate) spare ??= picture;
    }

    public void Clear()
    {
        lock (gate) waiting = null;
        bitmap = null;
        IsMagnified = false;
        Score = null;
        Changed(nameof(Image));
        Changed(nameof(IsMagnified));
    }
}
