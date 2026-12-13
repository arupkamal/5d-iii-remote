using System.Diagnostics;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.Camera;

/// <summary>
/// One live view session. All camera calls happen on its own thread. The public
/// methods only queue commands, and events are raised on the camera thread.
/// </summary>
public sealed class CameraEngine(ICamera camera, PhotoFolder photos)
{
    const int FailuresAllowed = 20, WaitingNudgesAllowed = 2;

    readonly Lock gate = new();
    readonly Queue<Action<ICameraSession>> commands = new();
    readonly ManualResetEventSlim ended = new();
    int waitingNudges;
    volatile bool stopping;

    // Camera thread only.
    int zoom = 1;
    PicturePoint point = PicturePoint.Centre;
    bool announceFocus;

    /// <summary>A live view JPEG.</summary>
    public event Action<byte[]>? Frame;
    public event Action? Live;
    public event Action<string>? Status;
    public event Action<ExposureInfo>? ExposureRead;
    /// <summary>The saved files, or none if the photo failed.</summary>
    public event Action<IReadOnlyList<string>>? PhotoFinished;
    /// <summary>The camera has been released. The text is null after a normal stop.</summary>
    public event Action<string?>? Ended;

    public void Start() => new Thread(Run) { Name = "Camera", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    public void Stop() => stopping = true;
    public bool WaitUntilEnded(TimeSpan timeout) => ended.Wait(timeout);

    public void Focus(PicturePoint at) => Send(s => FocusNow(s, at));
    public void SetZoom(int level, PicturePoint around) => Send(s => Try(() => ZoomNow(s, level, around), "Could not change zoom"));
    public void RefreshExposure() => Send(ReadExposure);
    public void TakePhoto() => Send(TakePhotoNow);

    public void Set(ExposureSetting setting, Choice choice) => Send(session =>
    {
        var name = ExposureInfo.Name(setting);
        var shown = ExposureInfo.Shown(setting, choice.Label);
        if (Try(() => session.Set(setting, choice.Code), $"Could not set {name} to {shown}"))
            Status?.Invoke($"{name} set to {shown}.");
        ReadExposure(session);  // other settings can change with it
    });

    /// <summary>Returns false if the step was dropped because the lens cannot keep up.</summary>
    public bool Nudge(FocusStep step)
    {
        // A held key repeats faster than the lens moves. Steps that pile up would keep
        // the focus moving after the key is released.
        lock (gate)
        {
            if (waitingNudges >= WaitingNudgesAllowed) return false;
            waitingNudges++;
            commands.Enqueue(session =>
            {
                lock (gate) waitingNudges--;
                announceFocus = false;
                if (Try(() => session.Nudge(step), "Could not move focus", "Check the lens switch is on AF."))
                    Status?.Invoke($"Focus moved {(step.Farther ? "farther" : "nearer")} ({step.Size.ToString().ToLowerInvariant()} step).");
            });
            return true;
        }
    }

    void Send(Action<ICameraSession> command) { lock (gate) commands.Enqueue(command); }

    void Run()
    {
        string? failure = null;
        try
        {
            Status?.Invoke("Connecting to camera…");
            using var session = camera.Connect();
            Stream(session);
        }
        catch (CameraException e) { failure = Explain(e); }
        catch (Exception e) { failure = $"Something went wrong: {e.Message}"; }
        finally
        {
            ended.Set();
            Ended?.Invoke(failure);
        }
    }

    static string Explain(CameraException e) => e.Problem switch
    {
        CameraProblem.NotFound => "Camera not found. Switch it on and check its USB cable.",
        CameraProblem.InUse => "Could not open the camera. Close other programs that use it, and check that its WinUSB driver is installed.",
        _ => $"Lost the connection to the camera ({e.Message}). It may have switched itself off. Wake it and start live view again.",
    };

    void Stream(ICameraSession session)
    {
        var failures = 0;
        var announced = false;
        while (!stopping)
        {
            while (!stopping && Next() is { } command) command(session);
            if (stopping) break;
            try
            {
                var frame = session.LiveFrame();
                failures = 0;
                if (frame is [0xFF, 0xD8, ..]) Frame?.Invoke(frame);
            }
            catch (CameraException e) when (!e.IsFatal && ++failures <= FailuresAllowed)
            {
                Thread.Sleep(100);
                continue;
            }
            if (announceFocus && !session.IsAutofocusing)
            {
                announceFocus = false;
                Status?.Invoke("Focus done. Click anywhere to refocus.");
            }
            if (announced) continue;
            announced = true;
            Live?.Invoke();
            Status?.Invoke("Click the picture to focus there.");
            ReadExposure(session);
        }
    }

    Action<ICameraSession>? Next() { lock (gate) return commands.TryDequeue(out var command) ? command : null; }

    /// <summary>Reports a problem that live view can survive. Fatal ones end the session.</summary>
    bool Try(Action action, string what, string hint = "")
    {
        try { action(); return true; }
        catch (CameraException e) when (!e.IsFatal)
        {
            Status?.Invoke($"{what}: {e.Message}. {hint}".TrimEnd());
            return false;
        }
    }

    void FocusNow(ICameraSession session, PicturePoint at)
    {
        Status?.Invoke("Focusing…");
        point = at;
        announceFocus = Try(() => session.Autofocus(at), "Focus failed", "Check the lens switch is on AF.");
    }

    void ZoomNow(ICameraSession session, int level, PicturePoint around)
    {
        announceFocus = false;
        // The camera's own 10x sends the same picture as 5x, so 10x is cropped on screen.
        session.SetZoom(level != 1, around);
        (zoom, point) = (level, around);
        Status?.Invoke(level == 1 ? "Zoom 1×." : $"Zoom {level}×. Click to focus at that spot.");
    }

    void TakePhotoNow(ICameraSession session)
    {
        announceFocus = false;
        Status?.Invoke("Taking photo…");
        IReadOnlyList<string> saved = [];
        try
        {
            var clock = Stopwatch.StartNew();
            var files = session.TakePhoto();
            saved = photos.Save(files, DateTime.Now - clock.Elapsed);
            Status?.Invoke($"Saved {string.Join(", ", saved.Select(Path.GetFileName))} to Pictures\\5D Mark III.");
        }
        catch (CameraException e) when (!e.IsFatal)
        {
            Status?.Invoke($"Could not take the photo: {e.Message}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status?.Invoke($"Could not save the photo: {e.Message}");
        }
        finally { PhotoFinished?.Invoke(saved); }
    }

    void ReadExposure(ICameraSession session) =>
        Try(() => ExposureRead?.Invoke(session.Exposure()), "Could not read the exposure settings");
}
