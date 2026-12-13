using System.Windows.Input;

namespace FiveDIIIRemote.Tests;

public class GeometryTests
{
    [Theory]
    [InlineData(0.5, 0.5, 0.5, 0.5)]
    [InlineData(0, 0, 0.1, 0.1)]
    [InlineData(1, 0, 0.9, 0.1)]
    [InlineData(0, 1, 0.1, 0.9)]
    [InlineData(1, 1, 0.9, 0.9)]
    [InlineData(0.3, 0.7, 0.3, 0.7)]
    [InlineData(-4, 9, 0.1, 0.9)]
    public void FrameStaysInsideThePicture(double x, double y, double centreX, double centreY)
    {
        var centre = FrameGeometry.FrameCentre(new(x, y));
        Assert.Equal(centreX, centre.X, 3);
        Assert.Equal(centreY, centre.Y, 3);
    }

    [Fact]
    public void ClickAtOneTimesIsTheSpotItself() =>
        Assert.Equal(new(0.2, 0.9), FrameGeometry.FromClick(new(0.2, 0.9), 1, new(0.7, 0.7)));

    [Theory]
    [InlineData(5, 0.1)]
    [InlineData(10, 0.05)]
    public void ClickWhileZoomedCountsFromTheFrame(int zoom, double half)
    {
        var right = FrameGeometry.FromClick(new(1, 0.5), zoom, new(0.4, 0.6));
        Assert.Equal(0.4 + half, right.X, 3);
        Assert.Equal(0.6, right.Y, 3);
        // In a corner the frame is not centred on the focus point.
        var corner = FrameGeometry.FromClick(new(0.5, 0.5), zoom, new(0, 1));
        Assert.Equal(0.1, corner.X, 3);
        Assert.Equal(0.9, corner.Y, 3);
    }

    [Fact]
    public void MagnifiedFramesAreKnownBySize()
    {
        Assert.True(FrameGeometry.IsMagnified(1152, 768));
        Assert.False(FrameGeometry.IsMagnified(960, 640));
    }
}

public class FrameProcessorTests
{
    const int W = 960, H = 640;

    /// <summary>Vertical stripes whose edges are <paramref name="soft"/> pixels wide.</summary>
    static byte[] Stripes(int soft)
    {
        var pixels = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
        for (var x = 0; x < W; x++)
        {
            var d = x % 40;
            var v = (byte)Math.Clamp(d < 20 ? 30 + 200 * d / Math.Max(soft, 1) : 230 - 200 * (d - 20) / Math.Max(soft, 1), 30, 230);
            pixels.AsSpan((y * W + x) * 4, 4).Fill(v);
        }
        return pixels;
    }

    static double Score(byte[] pixels) => new FrameProcessor().Process(pixels, W, H)!.Current;

    [Fact]
    public void FlatPictureScoresZeroAndHasNoPeaking()
    {
        var flat = Enumerable.Repeat((byte)120, W * H * 4).ToArray();
        Assert.Equal(0, Score(flat), 6);
        Assert.All(flat, v => Assert.Equal(120, v));
    }

    [Fact]
    public void BlurredPictureScoresLower() => Assert.True(Score(Stripes(1)) > 2 * Score(Stripes(8)));

    [Fact]
    public void PeakingPaintsRedAndDoesNotChangeTheScore()
    {
        var plain = Stripes(1); var painted = Stripes(1);
        var off = new FrameProcessor(); off.SetPeaking(false, PeakingSensitivity.Medium);
        var without = off.Process(plain, W, H)!.Current;
        var with = new FrameProcessor().Process(painted, W, H)!.Current;
        Assert.Equal(without, with);
        Assert.Equal(Stripes(1), plain);
        Assert.Contains(Enumerable.Range(0, W), x => painted.AsSpan((300 * W + x) * 4, 4) is [40, 40, 255, 255]);
    }

    [Fact]
    public void InvertingChangesTheColoursButNotTheScoreOrPeaking()
    {
        byte[] Run(bool invert, bool peaking, out double score)
        {
            var p = Stripes(1); p[0] = 10; p[1] = 20; p[2] = 30; p[3] = 255;
            var f = new FrameProcessor(); f.SetInverted(invert); f.SetPeaking(peaking, PeakingSensitivity.Medium);
            score = f.Process(p, W, H)!.Current;
            return p;
        }
        var normal = Run(false, false, out var a); var negative = Run(true, false, out var b);
        Assert.Equal([245, 235, 225, 255], negative[..4]);
        Assert.All(Enumerable.Range(0, W * 4).Where(i => i % 4 != 3), i => Assert.Equal(255 - normal[i], negative[i]));
        Assert.Equal(a, b);
        int Red(byte[] p) => p.Chunk(4).Count(c => c is [40, 40, 255, 255]);
        Assert.Equal(Red(Run(false, true, out _)), Red(Run(true, true, out _)));
    }

    [Fact]
    public void HigherSensitivityPaintsMore()
    {
        int Red(PeakingSensitivity level)
        {
            var p = Stripes(12); var f = new FrameProcessor(); f.SetPeaking(true, level); f.Process(p, W, H);
            return p.Chunk(4).Count(c => c is [40, 40, 255, 255]);
        }
        Assert.True(Red(PeakingSensitivity.High) > Red(PeakingSensitivity.Low));
    }

    [Fact]
    public void FastEnoughForThirtyFramesPerSecond()
    {
        var processor = new FrameProcessor(); var pixels = Stripes(3);
        processor.Process(pixels, W, H);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 30; i++) processor.Process(pixels, W, H);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"30 frames took {clock.ElapsedMilliseconds} ms");
    }
}

public class ScoreSmootherTests
{
    sealed class FakeClock : TimeProvider
    {
        public long Now;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => 1000;
    }

    [Fact]
    public void NoScoreForOneSecondAfterReset()
    {
        var clock = new FakeClock(); var s = new ScoreSmoother(clock);
        s.Add(50); s.Reset();
        clock.Now = 900; Assert.Null(s.Add(99));
        clock.Now = 1100; Assert.Equal(new(10, 10), s.Add(10));
    }

    [Fact]
    public void OneSpikeIsIgnoredButALastingChangeCounts()
    {
        var s = new ScoreSmoother(new FakeClock());
        s.Add(10);
        Assert.Equal(new(10, 10), s.Add(500));
        Assert.Equal(new(10, 10), s.Add(10));
        for (var i = 0; i < 5; i++) Assert.Equal(10, s.Add(500)!.Current);
        Assert.True(s.Add(500)!.Current > 100);
    }

    [Fact]
    public void AverageAndBest()
    {
        var s = new ScoreSmoother(new FakeClock());
        s.Add(20);
        var after = s.Add(10)!;
        Assert.Equal(16, after.Current, 6);
        Assert.Equal(20, after.Best);
        Assert.Equal(0.8, after.Ratio, 6);
    }
}

public sealed class PhotoFolderTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), $"5d-{Guid.NewGuid():N}");
    public void Dispose() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    [Fact]
    public void NamesNeverRepeat()
    {
        var photos = new PhotoFolder(folder); var taken = new DateTime(2026, 5, 4, 3, 2, 1);
        Assert.Equal(["IMG_20260504_030201.CR2", "IMG_20260504_030201.JPG"],
            photos.Save([new("cr2", [1]), new("JPG", [2])], taken).Select(Path.GetFileName));
        Assert.Equal("IMG_20260504_030201_2.CR2", Path.GetFileName(photos.Save([new("CR2", [3])], taken)[0]));
        Assert.Equal("IMG_20260504_030201_3.CR2", Path.GetFileName(photos.Save([new("CR2", [4])], taken)[0]));
        Assert.Equal([1], File.ReadAllBytes(Path.Combine(folder, "IMG_20260504_030201.CR2")));
        Assert.Equal(4, Directory.GetFiles(folder).Length);  // no temporary files left
    }
}

public class ExposureTests
{
    [Fact]
    public void ReadsTheBridgeText()
    {
        var info = ExposureInfo.Parse("mode\tAV\niso\t100\t400\t50\t100\t100\t400\nshutter\t7\t1/60");
        Assert.Equal("Av (aperture priority)", info.ModeName);
        Assert.True(info.Settings[ExposureSetting.Iso].CanChange);
        Assert.Equal(new(50, "100"), info.Settings[ExposureSetting.Iso].Choices[0]);
        Assert.False(info.Settings[ExposureSetting.Shutter].CanChange);
        Assert.Equal("1/60", info.Settings[ExposureSetting.Shutter].Current.Label);
        Assert.Throws<FormatException>(() => ExposureInfo.Parse("nonsense"));
    }
}

public class HotkeyTests
{
    [Fact]
    public void FocusSteps()
    {
        Assert.Equal((HotkeyAction.Nudge, new(false, StepSize.Small)), Hotkeys.Find(Key.OemSemicolon, ModifierKeys.None, false));
        Assert.Equal((HotkeyAction.Nudge, new(true, StepSize.Medium)), Hotkeys.Find(Key.OemQuotes, ModifierKeys.Shift, false));
        Assert.Equal((HotkeyAction.Nudge, new(true, StepSize.Big)), Hotkeys.Find(Key.OemQuotes, ModifierKeys.Control, false));
        Assert.Null(Hotkeys.Find(Key.OemQuotes, ModifierKeys.Alt, false));
    }

    [Theory]
    [InlineData(Key.OemSemicolon)]
    [InlineData(Key.OemQuotes)]
    [InlineData(Key.P)]
    [InlineData(Key.Space)]
    public void SingleKeysAreTextWhileTyping(Key key)
    {
        Assert.NotNull(Hotkeys.Find(key, ModifierKeys.None, false));
        Assert.Null(Hotkeys.Find(key, ModifierKeys.None, true));
    }
}
