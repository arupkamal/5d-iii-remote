using System.Runtime.InteropServices;

namespace FiveDIIIRemote.Core;

public enum PeakingSensitivity { Low, Medium, High }

public sealed record SharpnessScore(double Current, double Best)
{
    public double Ratio => Best > 0 ? Current / Best : 0;
}

/// <summary>
/// Measures sharpness and paints focus peaking on decoded frames (BGRA, 4 bytes per
/// pixel). Options may change from any thread; <see cref="Process"/> runs on one thread.
/// </summary>
public sealed class FrameProcessor(TimeProvider? clock = null)
{
    readonly Lock gate = new();
    readonly ScoreSmoother smoother = new(clock ?? TimeProvider.System);
    bool peaking = true, inverted;
    PeakingSensitivity sensitivity = PeakingSensitivity.Medium;
    PicturePoint focus = PicturePoint.Centre;
    float[] gray = [], blurred = [], edges = [];

    public void SetPeaking(bool on, PeakingSensitivity level) { lock (gate) { peaking = on; sensitivity = level; } }
    public void SetInverted(bool on) { lock (gate) inverted = on; }
    public void SetFocus(PicturePoint point) { lock (gate) focus = point; }

    /// <summary>Forgets the best score and pauses scoring while the camera settles.</summary>
    public void ResetScore() => smoother.Reset();

    /// <summary>Returns null while the picture settles. Paints peaking into the pixels.</summary>
    public SharpnessScore? Process(Span<byte> pixels, int width, int height)
    {
        if (width < 8 || height < 8 || pixels.Length < width * height * 4)
            throw new ArgumentException("The frame is too small.");
        bool paint, invert; PeakingSensitivity level; PicturePoint point;
        lock (gate) (paint, invert, level, point) = (peaking, inverted, sensitivity, focus);

        MeasureEdges(pixels, width, height);
        var magnified = FrameGeometry.IsMagnified(width, height);
        double left, top, boxWidth, boxHeight;
        if (magnified)
        {
            // The centre half is what 10x shows, so 5x and 10x give the same number.
            (left, top, boxWidth, boxHeight) = (width / 4.0, height / 4.0, width / 2.0, height / 2.0);
        }
        else
        {
            var centre = FrameGeometry.FrameCentre(point);
            (boxWidth, boxHeight) = (width / 5.0, height / 5.0);
            (left, top) = (centre.X * width - boxWidth / 2, centre.Y * height - boxHeight / 2);
        }
        var score = smoother.Add(Sharpness(left, top, left + boxWidth, top + boxHeight, width, height));
        // Before painting, so that peaking stays red.
        if (invert) Invert(pixels[..(width * height * 4)]);
        // Measured first, then painted, so that the red does not count as detail.
        if (paint) Paint(pixels, width * height, Limit(level) * (magnified ? 0.85f : 1));
        return score;
    }

    /// <summary>Brightness change (0 to 255) across about two pixels that counts as an edge.</summary>
    static float Limit(PeakingSensitivity level) => level switch
    {
        PeakingSensitivity.Low => 70,
        PeakingSensitivity.High => 28,
        _ => 45,
    };

    /// <summary>Turns the colours into their opposites, as on a film negative. Alpha stays.</summary>
    public static void Invert(Span<byte> pixels)
    {
        foreach (ref var pixel in MemoryMarshal.Cast<byte, uint>(pixels)) pixel ^= 0x00FFFFFF;
    }

    void Paint(Span<byte> pixels, int count, float limit)
    {
        var e = edges.AsSpan(0, count);
        for (var i = 0; i < e.Length; i++)
        {
            if (e[i] <= limit) continue;
            var pixel = pixels.Slice(i * 4, 4);
            (pixel[0], pixel[1], pixel[2], pixel[3]) = (40, 40, 255, 255);
        }
    }

    /// <summary>
    /// |horizontal| + |vertical| brightness change after a 3x3 blur, which keeps JPEG
    /// noise from looking like detail. The outer border stays zero.
    /// </summary>
    unsafe void MeasureEdges(ReadOnlySpan<byte> pixels, int w, int h)
    {
        var count = w * h;
        if (gray.Length != count) (gray, blurred, edges) = (new float[count], new float[count], new float[count]);
        fixed (byte* p = pixels)
        fixed (float* g = gray, b = blurred, e = edges)
        {
            for (var i = 0; i < count; i++)
                g[i] = 0.114f * p[i * 4] + 0.587f * p[i * 4 + 1] + 0.299f * p[i * 4 + 2];
            for (var y = 0; y < h; y++)
            {
                float* up = g + Math.Max(y - 1, 0) * w, row = g + y * w, down = g + Math.Min(y + 1, h - 1) * w;
                var result = b + y * w;
                // Three columns slide along the row; the edge pixels are repeated.
                float before = up[0] + row[0] + down[0], here = before;
                for (var x = 0; x < w; x++)
                {
                    var next = Math.Min(x + 1, w - 1);
                    var after = up[next] + row[next] + down[next];
                    result[x] = (before + here + after) / 9;
                    (before, here) = (here, after);
                }
            }
            for (var y = 1; y < h - 1; y++)
            for (int i = y * w + 1, end = y * w + w - 1; i < end; i++)
                e[i] = Math.Abs(b[i + 1] - b[i - 1]) + Math.Abs(b[i + w] - b[i - w]);
        }
    }

    /// <summary>Mean squared edge strength inside the box. Higher is sharper.</summary>
    double Sharpness(double left, double top, double right, double bottom, int w, int h)
    {
        int x0 = Math.Max((int)left, 0) + 1, x1 = Math.Min((int)right, w) - 1;
        int y0 = Math.Max((int)top, 0) + 1, y1 = Math.Min((int)bottom, h) - 1;
        if (x1 <= x0 || y1 <= y0) return 0;
        double total = 0;
        for (var y = y0; y < y1; y++)
        {
            float sum = 0;
            foreach (var edge in edges.AsSpan(y * w + x0, x1 - x0)) sum += edge * edge;
            total += sum;
        }
        return total / ((double)(x1 - x0) * (y1 - y0)) / 10;
    }
}

/// <summary>Steadies the score and remembers the best one. Safe to use from several threads.</summary>
public sealed class ScoreSmoother(TimeProvider clock)
{
    static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);
    readonly Lock gate = new();
    long? settlingSince;
    double? average;
    double best;
    int spikes;

    public void Reset()
    {
        lock (gate) (settlingSince, average, best, spikes) = (clock.GetTimestamp(), null, 0, 0);
    }

    public SharpnessScore? Add(double score)
    {
        lock (gate)
        {
            if (settlingSince is { } since)
            {
                if (clock.GetElapsedTime(since) < SettleTime) return null;
                settlingSince = null;
            }
            if (average is { } steady && score > 3 * steady + 5 && spikes < 5)
            {
                spikes++;  // a short spike is a corrupt frame, not real detail
                return new(steady, best);
            }
            spikes = 0;
            var smoothed = average is { } old ? 0.6 * old + 0.4 * score : score;
            average = smoothed;
            best = Math.Max(best, smoothed);
            return new(smoothed, best);
        }
    }
}
