using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using FiveDIIIRemote.Camera;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.App;

public enum SessionState { Off, Connecting, Live, Stopping }

/// <summary>One exposure setting as the window shows it.</summary>
public sealed class ExposureRow(ExposureSetting setting, Action<ExposureSetting, Choice> choose) : Observable
{
    public sealed record Item(Choice Choice, string Text)
    {
        public override string ToString() => Text;
    }

    SettingState? state;
    Item? selected;

    public string Name { get; } = ExposureInfo.Name(setting);
    public IReadOnlyList<Item> Items { get; private set; } = [];
    public bool CanChange => state?.CanChange ?? false;
    public bool IsFixed => !CanChange;
    public string Text => state is null ? "–" : ExposureInfo.Shown(setting, state.Current.Label);

    public Item? Selected
    {
        get => selected;
        set
        {
            if (value is null || value == selected) return;
            selected = value;
            Changed();
            choose(setting, value.Choice);
        }
    }

    public void Update(SettingState? now)
    {
        state = now;
        Item Make(Choice c) => new(c, ExposureInfo.Shown(setting, c.Label));
        IReadOnlyList<Item> items = now is null ? [] : [.. now.Choices.Select(Make)];
        var current = now is null ? null : items.FirstOrDefault(i => i.Choice.Code == now.Current.Code);
        if (current is null && now is { CanChange: true }) items = [current = Make(now.Current), .. items];
        (Items, selected) = (items, current);
        Changed("");
    }
}

/// <summary>What the window shows and what its buttons do. Window thread only.</summary>
public sealed partial class AppModel : Observable
{
    readonly ICamera camera;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer usbTimer;
    readonly PhotoFolder photos;
    CameraEngine? engine;
    bool checkingUsb;
    volatile bool invertPhoto;
    volatile Task copies = Task.CompletedTask;
    string? lastPhoto;

    /// <param name="name">Where settings and passwords are kept. A simulated camera has its own.</param>
    public AppModel(ICamera camera, PhotoFolder photos, string name)
    {
        (this.camera, this.photos) = (camera, photos);
        SettingsFile = UploadSettings.FileFor(name);
        Secrets = new WindowsSecrets(name);
        Display = new(dispatcher);
        Uploader = new(() => UploadSettings.Load(SettingsFile), Secrets);
        Uploader.Status += (text, failed) => dispatcher.BeginInvoke(() => (UploadStatus, UploadFailed) = (text, failed));
        // Messages only: some libraries put request details, such as addresses, in the full text.
        Uploader.Failed += (where, e) => Log.Write($"Upload to {where} failed: {e.Message} ({e.InnerException?.GetType().Name})");
        Exposure = [.. Enum.GetValues<ExposureSetting>().Select(s => new ExposureRow(s, SetExposure))];
        usbTimer = new(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => CheckUsb(), dispatcher);
        CheckUsb();
    }

    public FrameDisplay Display { get; }
    public ISecrets Secrets { get; }
    public string SettingsFile { get; }
    public Uploader Uploader { get; }
    public IReadOnlyList<ExposureRow> Exposure { get; }
    public string PhotosPath => photos.Path;

    // --- State ---

    UsbStatus usb;
    public UsbStatus Usb { get => usb; private set { if (Set(ref usb, value)) StateChanged(); } }

    SessionState session;
    public SessionState Session { get => session; private set { if (Set(ref session, value)) StateChanged(); } }

    string? problem;
    public string? Problem { get => problem; private set { if (Set(ref problem, value)) Changed(nameof(HasProblem)); } }
    public bool HasProblem => Problem is not null;

    string status = "", uploadStatus = "", modeName = "–";
    public string Status { get => status; private set => Set(ref status, value); }
    public string UploadStatus { get => uploadStatus; private set => Set(ref uploadStatus, value); }
    public string ModeName { get => modeName; private set => Set(ref modeName, value); }

    bool uploadFailed, isCapturing, showsFocusFrame;
    public bool UploadFailed { get => uploadFailed; private set => Set(ref uploadFailed, value); }
    public bool ShowsFocusFrame { get => showsFocusFrame; private set => Set(ref showsFocusFrame, value); }
    public bool IsCapturing { get => isCapturing; private set { if (Set(ref isCapturing, value)) StateChanged(); } }

    int zoom = 1;
    public int Zoom
    {
        get => zoom;
        private set
        {
            if (!Set(ref zoom, value)) return;
            foreach (var name in new[] { nameof(Is1x), nameof(Is5x), nameof(Is10x) }) Changed(name);
        }
    }
    public bool Is1x { get => Zoom == 1; set { if (value) SetZoom(1); } }
    public bool Is5x { get => Zoom == 5; set { if (value) SetZoom(5); } }
    public bool Is10x { get => Zoom == 10; set { if (value) SetZoom(10); } }

    PicturePoint focus = PicturePoint.Centre;
    public PicturePoint Focus { get => focus; private set { if (Set(ref focus, value)) Display.Processor.SetFocus(value); } }

    bool peaking = true;
    public bool Peaking { get => peaking; set { if (Set(ref peaking, value)) ApplyPeaking(); } }

    bool inverted;
    /// <summary>Live view as a negative, and an inverted copy of every photo taken meanwhile.</summary>
    public bool Inverted { get => inverted; set { if (Set(ref inverted, value)) Display.Processor.SetInverted(value); } }

    PeakingSensitivity sensitivity = PeakingSensitivity.Medium;
    public PeakingSensitivity Sensitivity { get => sensitivity; set { if (Set(ref sensitivity, value)) ApplyPeaking(); } }
    public IReadOnlyList<PeakingSensitivity> Sensitivities { get; } = Enum.GetValues<PeakingSensitivity>();

    void ApplyPeaking() => Display.Processor.SetPeaking(peaking, sensitivity);

    void StateChanged()
    {
        foreach (var name in new[] { nameof(IsConnected), nameof(IsLive), nameof(IsConnecting), nameof(ShowsPicture),
            nameof(ShowsWelcome), nameof(CanToggle), nameof(CanStart), nameof(CanShoot), nameof(ToggleText), nameof(PhotoText),
            nameof(Title), nameof(Detail), nameof(ConnectionText), nameof(NeedsDriver) }) Changed(name);
    }

    public bool IsConnected => Usb is UsbStatus.Ready || Session is SessionState.Live or SessionState.Stopping;
    public bool IsLive => Session == SessionState.Live;
    public bool IsConnecting => Session == SessionState.Connecting;
    public bool ShowsPicture => Session is SessionState.Live or SessionState.Stopping;
    public bool ShowsWelcome => Session == SessionState.Off;
    public bool NeedsDriver => Usb == UsbStatus.NoDriver;
    public bool CanStart => Session == SessionState.Off && Usb == UsbStatus.Ready;
    public bool CanToggle => CanStart || Session is SessionState.Connecting or SessionState.Live;
    public bool CanShoot => IsLive && !IsCapturing;
    public string ToggleText => Session == SessionState.Off ? "Start live view" : "Stop live view";
    public string PhotoText => IsCapturing ? "Taking photo…" : "Take photo";
    public string ConnectionText => IsConnected ? "Connected" : NeedsDriver ? "Driver needed" : "Not connected";

    public string Title => Usb switch
    {
        UsbStatus.Ready => "Canon EOS 5D Mark III connected",
        UsbStatus.NoDriver => "The camera needs another USB driver",
        UsbStatus.OtherCanon => "Different Canon device",
        _ => "Camera not connected",
    };

    public string Detail => Usb switch
    {
        UsbStatus.Ready => "Set the lens switch to AF to focus from here.",
        UsbStatus.NoDriver => "Windows uses its photo import driver for the camera. This app needs the WinUSB driver. Camera setup explains how to switch.",
        UsbStatus.OtherCanon => "A Canon device is connected, but this app only works with the 5D Mark III.",
        _ => "Switch the camera on and plug its USB cable into this PC. If it was connected before, it may have switched itself off: half-press the shutter button to wake it.",
    };

    async void CheckUsb()
    {
        if (checkingUsb || Session != SessionState.Off) return;
        checkingUsb = true;
        try
        {
            var now = await Task.Run(camera.Status);
            if (Session != SessionState.Off) return;
            if (now != Usb && now == UsbStatus.Ready) Problem = null;
            Usb = now;
        }
        finally { checkingUsb = false; }
    }

    // --- Live view ---

    public void ToggleLiveView()
    {
        if (Session == SessionState.Off) Start(); else Stop();
    }

    public void Start()
    {
        if (!CanStart) return;
        Session = SessionState.Connecting;
        (Problem, Zoom, Focus, ShowsFocusFrame) = (null, 1, PicturePoint.Centre, false);
        ApplyPeaking();
        Display.Processor.ResetScore();
        Display.FramesShown = 0;
        KeepAwake(true);

        var started = new CameraEngine(camera, photos);
        // Events come from the camera thread. Late ones of an old session are ignored.
        void On(Action action) => dispatcher.BeginInvoke(() => { if (engine == started) action(); });
        started.Frame += Display.Show;
        var clock = Stopwatch.StartNew();
        started.Live += clock.Restart;
        started.Live += () => On(() => { if (Session == SessionState.Connecting) Session = SessionState.Live; });
        started.Status += text => On(() => Status = text);
        started.ExposureRead += info => On(() =>
        {
            ModeName = info.ModeName;
            foreach (var (row, setting) in Exposure.Zip(Enum.GetValues<ExposureSetting>()))
                row.Update(info.Settings.GetValueOrDefault(setting));
        });
        started.PhotoFinished += files =>
        {
            // Not through On: a photo saved while closing must still be copied and uploaded.
            _ = Uploader.Upload(files);
            if (invertPhoto && files.Count > 0) MakeInvertedCopy(files);
            On(() => { IsCapturing = false; if (files.Count > 0) lastPhoto = files[0]; });
        };
        started.Ended += error =>
        {
            var seconds = clock.Elapsed.TotalSeconds;
            Log.Write($"Live view ended: {error ?? "normally"}. {Display.FramesShown} pictures shown in {seconds:0} s ({Display.FramesShown / seconds:0.0} per second), memory {Environment.WorkingSet >> 20} MB");
            On(() => Finished(error));
        };
        engine = started;
        started.Start();
    }

    public void Stop()
    {
        if (Session is not (SessionState.Live or SessionState.Connecting)) return;
        Session = SessionState.Stopping;
        engine?.Stop();
    }

    /// <summary>For closing the app. Long enough for a photo in progress to be saved.</summary>
    public void StopAndWait()
    {
        usbTimer.Stop();
        engine?.Stop();
        engine?.WaitUntilEnded(TimeSpan.FromSeconds(12));
    }

    /// <summary>A photo or its inverted copy is not on the disk yet.</summary>
    public bool IsSaving => IsCapturing || !copies.IsCompleted;

    /// <summary>Ends live view and waits until everything is on the disk.</summary>
    public void FinishSaving()
    {
        engine?.Stop();
        engine?.WaitUntilEnded(TimeSpan.FromSeconds(12));
        copies.Wait(TimeSpan.FromSeconds(12));
    }

    /// <summary>In the background, because a full-size picture takes a moment. One at a time.</summary>
    void MakeInvertedCopy(IReadOnlyList<string> files)
    {
        // With RAW + JPEG, the JPEG is the better start.
        var photo = files.FirstOrDefault(f => f.EndsWith(".JPG")) ?? files[0];
        copies = copies.ContinueWith(_ =>
        {
            string text;
            try
            {
                var copy = InvertedCopy.Save(photo, photos);
                _ = Uploader.Upload([copy]);
                text = $"Saved {Path.GetFileName(photo)} and {Path.GetFileName(copy)}.";
            }
            catch (Exception e)
            {
                Log.Write($"Inverted copy failed: {e}");
                text = $"Saved {Path.GetFileName(photo)}, but could not make the inverted copy: {e.Message}";
            }
            dispatcher.BeginInvoke(() => Status = text);
        }, TaskScheduler.Default);
    }

    void Finished(string? error)
    {
        engine = null;
        KeepAwake(false);
        Session = SessionState.Off;
        (IsCapturing, Status, Problem, ModeName) = (false, "", error, "–");
        foreach (var row in Exposure) row.Update(null);
        Display.Clear();
        CheckUsb();
    }

    // --- Controls ---

    /// <param name="click">0 to 1 across the picture on screen.</param>
    public void FocusAt(PicturePoint click)
    {
        if (!IsLive) return;
        Focus = FrameGeometry.FromClick(click, Zoom, Focus);
        ShowsFocusFrame = true;
        Display.Processor.ResetScore();
        engine?.Focus(Focus);
    }

    public void SetZoom(int level)
    {
        if (!IsLive || level == Zoom) return;
        if (level == 1 || Zoom == 1) Display.Processor.ResetScore();  // the two scales differ
        Zoom = level;
        engine?.SetZoom(level, Focus);
    }

    public void Nudge(FocusStep step) { if (IsLive) engine?.Nudge(step); }

    public void TakePhoto()
    {
        if (!CanShoot) return;
        IsCapturing = true;
        invertPhoto = Inverted;  // as it was when the button was pressed
        engine?.TakePhoto();
    }

    void SetExposure(ExposureSetting setting, Choice choice) => engine?.Set(setting, choice);
    public void RefreshExposure() => engine?.RefreshExposure();

    public void OpenPhotosFolder()
    {
        Directory.CreateDirectory(photos.Path);
        if (lastPhoto is not null && File.Exists(lastPhoto))
            Process.Start("explorer.exe", $"/select,\"{lastPhoto}\"");
        else
            Process.Start(new ProcessStartInfo(photos.Path) { UseShellExecute = true });
    }

    /// <summary>The screen and the PC stay on during live view.</summary>
    static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);

    [LibraryImport("kernel32")] private static partial uint SetThreadExecutionState(uint flags);
}
