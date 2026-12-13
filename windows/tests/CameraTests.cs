using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Concurrent;

namespace FiveDIIIRemote.Tests;

/// <summary>A camera whose behaviour each test sets up.</summary>
sealed class FakeCamera : ICamera, ICameraSession
{
    public readonly ConcurrentQueue<string> Calls = new();
    public Func<byte[]> Frames = () => [0xFF, 0xD8, 1];
    public Func<IReadOnlyList<PhotoFile>> Photo = () => [new("CR2", [1, 2]), new("JPG", [3])];
    public Action OnNudge = () => { };
    public Exception? ConnectError;

    public UsbStatus Status() => UsbStatus.Ready;
    public ICameraSession Connect() => ConnectError is null ? this : throw ConnectError;
    public byte[] LiveFrame() { Thread.Sleep(2); return Frames(); }
    public void Autofocus(PicturePoint p) => Calls.Enqueue($"focus {p.X} {p.Y}");
    public bool IsAutofocusing => false;
    public void SetZoom(bool on, PicturePoint p) => Calls.Enqueue($"zoom {on}");
    public void Nudge(FocusStep step) { Calls.Enqueue("nudge"); OnNudge(); }
    public ExposureInfo Exposure() { Calls.Enqueue("exposure"); return new("AV", new Dictionary<ExposureSetting, SettingState>()); }
    public void Set(ExposureSetting s, ushort code) => Calls.Enqueue($"set {s} {code}");
    public IReadOnlyList<PhotoFile> TakePhoto() { Calls.Enqueue("photo"); return Photo(); }
    public void Dispose() => Calls.Enqueue("dispose");
}

public sealed class CameraEngineTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), $"5d-{Guid.NewGuid():N}");
    readonly FakeCamera camera = new();
    readonly CameraEngine engine;
    readonly ConcurrentQueue<string> status = new();
    readonly ManualResetEventSlim live = new();
    string? ended = "not ended";

    public CameraEngineTests()
    {
        engine = new(camera, new(folder));
        engine.Status += status.Enqueue;
        engine.Live += live.Set;
        engine.Ended += e => ended = e;
    }

    public void Dispose()
    {
        engine.Stop();
        engine.WaitUntilEnded(TimeSpan.FromSeconds(5));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    void StartLive() { engine.Start(); Assert.True(live.Wait(5000)); }

    static void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, 8000));

    [Fact]
    public void StopsAndReleasesTheCamera()
    {
        StartLive();
        engine.Stop();
        Until(() => ended is null);
        Assert.Equal("dispose", camera.Calls.Last());
    }

    [Fact]
    public void TenQuickFocusStepsLeaveAtMostTwoWaiting()
    {
        var busy = new ManualResetEventSlim(); var go = new ManualResetEventSlim();
        camera.OnNudge = () => { busy.Set(); go.Wait(5000); };
        StartLive();
        engine.Nudge(default); Assert.True(busy.Wait(5000));  // the lens is moving
        var accepted = Enumerable.Range(0, 10).Count(_ => engine.Nudge(default));
        go.Set();
        Assert.Equal(2, accepted);
        Until(() => camera.Calls.Count(c => c == "nudge") == 3);
        Assert.True(engine.Nudge(default));  // there is room again
    }

    [Fact]
    public void SavesRawAndJpeg()
    {
        IReadOnlyList<string>? saved = null;
        engine.PhotoFinished += f => saved = f;
        StartLive(); engine.TakePhoto();
        Until(() => saved is not null);
        Assert.Equal([".CR2", ".JPG"], saved!.Select(Path.GetExtension));
        Assert.All(saved!, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void FailedPhotoKeepsLiveViewRunning()
    {
        camera.Photo = () => throw new CameraException(CameraProblem.Refused, false, "no card");
        IReadOnlyList<string>? saved = null;
        engine.PhotoFinished += f => saved = f;
        StartLive(); engine.TakePhoto();
        Until(() => saved is not null);
        Assert.Empty(saved!);
        Assert.Contains(status, s => s.Contains("no card"));
        engine.SetZoom(5, PicturePoint.Centre);
        Until(() => camera.Calls.Contains("zoom True"));
    }

    [Fact]
    public void PhotoInProgressIsSavedWhenStopping()
    {
        camera.Photo = () => { Thread.Sleep(500); return [new("CR2", [1])]; };
        StartLive(); engine.TakePhoto();
        Until(() => camera.Calls.Contains("photo"));
        engine.Stop();
        Assert.True(engine.WaitUntilEnded(TimeSpan.FromSeconds(5)));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public void PulledCableEndsWithAPlainMessage()
    {
        StartLive();
        camera.Frames = () => throw new CameraException(CameraProblem.Disconnected, true, "camera disconnected");
        Until(() => ended != "not ended");
        Assert.Contains("Lost the connection", ended);
        Assert.Equal("dispose", camera.Calls.Last());
    }

    [Fact]
    public void AFewBadFramesAreSurvived()
    {
        var n = 0;
        camera.Frames = () => ++n is > 5 and < 12 ? throw new CameraException(CameraProblem.Timeout, false, "slow") : [0xFF, 0xD8];
        StartLive();
        Until(() => n > 30);
        Assert.Equal("not ended", ended);
    }

    [Fact]
    public void ExposureIsReadAgainAfterEveryChange()
    {
        engine.ExposureRead += _ => { };
        StartLive();
        engine.Set(ExposureSetting.Iso, new(50, "100"));
        Until(() => camera.Calls.Count(c => c == "exposure") == 2);
        Assert.Equal(["exposure", "set Iso 50", "exposure"], camera.Calls);
    }

    [Fact]
    public void MissingCameraGivesAHint()
    {
        camera.ConnectError = new CameraException(CameraProblem.NotFound, true, "x");
        engine.Start();
        Until(() => ended != "not ended");
        Assert.Contains("Switch it on", ended);
    }
}

public class BridgeTests
{
    /// <summary>Loads the real eos_bridge.dll. Works with and without a camera on USB.</summary>
    [Fact]
    public void DllLoadsAndReadsUsb() => Assert.True(Enum.IsDefined(new EosCamera().Status()));
}

public sealed class InvertedCopyTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("5d-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    /// <summary>Left half red, right half white.</summary>
    static byte[] Jpeg()
    {
        const int w = 64, h = 32;
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
            new byte[] { (byte)(i % w < w / 2 ? 0 : 255), (byte)(i % w < w / 2 ? 0 : 255), 255, 255 }.CopyTo(pixels, i * 4);
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4)));
        using var stream = new MemoryStream(); encoder.Save(stream);
        return stream.ToArray();
    }

    static byte[] Raw(byte[] jpeg, ushort orientation)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write("II*\0"u8); w.Write(8); w.Write((ushort)3);
        void Entry(ushort tag, int value) { w.Write(tag); w.Write((ushort)4); w.Write(1); w.Write(value); }
        Entry(0x111, 50); Entry(0x112, orientation); Entry(0x117, jpeg.Length); w.Write(0);
        w.Write(jpeg);
        return stream.ToArray();
    }

    static (int W, int H, byte[] Bgr) Pixel(string file, double x, double y)
    {
        using var stream = File.OpenRead(file);
        var f = new FormatConvertedBitmap(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgr32, null, 0);
        var p = new byte[4];
        f.CopyPixels(new((int)(x * f.PixelWidth), (int)(y * f.PixelHeight), 1, 1), p, 4, 0);
        return (f.PixelWidth, f.PixelHeight, p[..3]);
    }

    static void Near(byte[] expected, byte[] actual) =>
        Assert.All(expected.Zip(actual), p => Assert.InRange(p.Second, p.First - 6, p.First + 6));

    [Fact]
    public void JpegIsInvertedAndTheOriginalStays()
    {
        var photo = Path.Combine(folder, "IMG_1.JPG"); var original = Jpeg(); File.WriteAllBytes(photo, original);
        var copy = InvertedCopy.Save(photo, new(folder));
        Assert.Equal("IMG_1_inverted.JPG", Path.GetFileName(copy));
        Near([255, 255, 0], Pixel(copy, 0.2, 0.5).Bgr);
        Near([0, 0, 0], Pixel(copy, 0.8, 0.5).Bgr);
        Assert.Equal(original, File.ReadAllBytes(photo));
    }

    [Fact]
    public void RawUsesThePictureInsideAndTurnsItUpright()
    {
        var photo = Path.Combine(folder, "IMG_2.CR2"); File.WriteAllBytes(photo, Raw(Jpeg(), 6));
        var copy = InvertedCopy.Save(photo, new(folder));
        Assert.Equal((32, 64), (Pixel(copy, 0, 0).W, Pixel(copy, 0, 0).H));
        Near([255, 255, 0], Pixel(copy, 0.5, 0.2).Bgr);  // the left side is now on top
        Near([0, 0, 0], Pixel(copy, 0.5, 0.8).Bgr);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(60)]
    public void DamagedRawGivesAPlainError(int length)
    {
        var raw = Raw(Jpeg(), 1)[..length];
        Assert.Throws<InvalidDataException>(() => Cr2.Jpeg(raw, out _));
    }

    /// <summary>A real file: set FIVED_TEST_CR2 to its path.</summary>
    [Fact]
    public void RealRawFile()
    {
        if (Environment.GetEnvironmentVariable("FIVED_TEST_CR2") is not { Length: > 0 } source) { Assert.Skip("FIVED_TEST_CR2 is not set"); return; }
        var photo = Path.Combine(folder, "real.CR2"); File.Copy(source, photo);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var copy = InvertedCopy.Save(photo, new(folder));
        TestContext.Current.TestOutputHelper!.WriteLine($"{clock.ElapsedMilliseconds} ms, {new FileInfo(copy).Length} bytes");
        Assert.Equal((5760, 3840), (Pixel(copy, 0, 0).W, Pixel(copy, 0, 0).H));
    }
}
