using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using FiveDIIIRemote.Camera;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.App;

/// <summary>
/// A camera that exists only in the program (start the app with --simulate). Its lens
/// position blurs the picture, so that focusing, peaking and the score can be tried.
/// </summary>
public sealed class SimulatedCamera : ICamera
{
    public UsbStatus Status() => UsbStatus.Ready;

    public ICameraSession Connect()
    {
        Thread.Sleep(300);
        return new Session();
    }

    sealed class Session : ICameraSession
    {
        const int Sharp = 10;
        readonly Dictionary<(bool, int, int, int), byte[]> cache = [];
        readonly Dictionary<ExposureSetting, Choice> current = new()
        {
            [ExposureSetting.Iso] = new(100, "400"), [ExposureSetting.Aperture] = new(1, "5.6"), [ExposureSetting.Shutter] = new(0, "1/60"),
        };
        int lens = 4;
        bool magnified;
        PicturePoint point = PicturePoint.Centre;
        long? focusing;

        public bool IsAutofocusing => focusing is { } since && Stopwatch.GetElapsedTime(since) < TimeSpan.FromSeconds(1);

        public byte[] LiveFrame()
        {
            Thread.Sleep(25);
            if (focusing is not null) lens += Math.Sign(Sharp - lens);
            if (!IsAutofocusing) focusing = null;
            var centre = FrameGeometry.FrameCentre(point);
            var key = (magnified, lens, (int)(centre.X * 1000), (int)(centre.Y * 1000));
            if (cache.Count > 60) cache.Clear();
            return cache.TryGetValue(key, out var frame) ? frame : cache[key] = Draw(magnified, Math.Abs(Sharp - lens), centre);
        }

        public void Autofocus(PicturePoint at) => (point, focusing) = (at, Stopwatch.GetTimestamp());
        public void SetZoom(bool on, PicturePoint at) => (magnified, point) = (on, at);
        public void Nudge(FocusStep step) => lens = Math.Clamp(lens + (step.Farther ? 1 : -1) * (int)step.Size, 0, 25);
        public void Set(ExposureSetting setting, ushort code) => current[setting] = Choices(setting).First(c => c.Code == code);

        public ExposureInfo Exposure() => new("AV", Enum.GetValues<ExposureSetting>()
            .ToDictionary(s => s, s => new SettingState(current[s], Choices(s))));

        static IReadOnlyList<Choice> Choices(ExposureSetting setting) => setting switch
        {
            ExposureSetting.Iso => [new(50, "100"), new(75, "200"), new(100, "400"), new(125, "800")],
            ExposureSetting.Aperture => [new(0, "4"), new(1, "5.6"), new(2, "8"), new(3, "11")],
            _ => [],
        };

        public IReadOnlyList<PhotoFile> TakePhoto()
        {
            Thread.Sleep(1500);
            return [new("JPG", Draw(false, Math.Abs(Sharp - lens), PicturePoint.Centre))];
        }

        public void Dispose() { }

        static byte[] Draw(bool magnified, int blur, PicturePoint centre)
        {
            var (width, height) = magnified ? (FrameGeometry.BoxWidth, FrameGeometry.BoxHeight) : (960, 640);
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(new LinearGradientBrush(Color.FromRgb(70, 80, 95), Color.FromRgb(150, 140, 125), 60), null, new(0, 0, width, height));
                if (magnified)
                {
                    draw.PushTransform(new TranslateTransform(width / 2.0 - centre.X * width * 5, height / 2.0 - centre.Y * height * 5));
                    draw.PushTransform(new ScaleTransform(width * 5 / 960.0, height * 5 / 640.0));
                }
                for (var i = 0; i < 12; i++)
                {
                    var brush = new SolidColorBrush(Color.FromRgb((byte)(60 + i * 15), (byte)(200 - i * 10), (byte)(90 + i * 8)));
                    draw.DrawEllipse(brush, new Pen(Brushes.Black, 1), new(80 + i % 4 * 265, 110 + i / 4 * 210), 62, 62);
                    draw.DrawText(Text($"{i + 1}", 54), new(60 + i % 4 * 265, 72 + i / 4 * 210));
                }
                draw.DrawText(Text("SIMULATED CAMERA", 30), new(340, 205));
            }
            if (blur > 0) visual.Effect = new BlurEffect { Radius = blur * (magnified ? 4 : 1.5) };
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
            encoder.Frames.Add(BitmapFrame.Create(target));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        static FormattedText Text(string text, double size) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Brushes.White, 1);
    }
}
