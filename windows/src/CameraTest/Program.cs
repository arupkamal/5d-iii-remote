// A diagnostic tool without a window. It changes nothing unless asked to.
//   CameraTest                    USB status, exposure settings, 5 seconds of live view
//   CameraTest --frames <folder>  also saves a live view frame at 1x and at 5x
//   CameraTest --lens             also focuses in the middle and steps the lens (moves the lens)
//   CameraTest --photo <folder>   also takes a photo and saves it there
using System.Diagnostics;
using FiveDIIIRemote.Camera;
using FiveDIIIRemote.Core;

string? Folder(string option) => Array.IndexOf(args, option) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

var camera = new EosCamera();
var status = camera.Status();
Console.WriteLine($"USB: {status}");
if (status != UsbStatus.Ready) return 1;

try
{
    var clock = Stopwatch.StartNew();
    using var session = camera.Connect();
    Console.WriteLine($"Connected in {clock.ElapsedMilliseconds} ms");

    var exposure = session.Exposure();
    Console.WriteLine($"Mode dial: {exposure.ModeName}");
    foreach (var (setting, state) in exposure.Settings)
        Console.WriteLine($"{ExposureInfo.Name(setting)}: {ExposureInfo.Shown(setting, state.Current.Label)} ({state.Choices.Count} choices)");

    clock.Restart();
    var frame = session.LiveFrame();
    Console.WriteLine($"First frame after {clock.ElapsedMilliseconds} ms");
    frame = Run("Live view at 1x", 5);
    Save(frame, "live-1x.jpg");
    session.SetZoom(true, PicturePoint.Centre);
    Run("Zooming to 5x", 1);
    Save(Run("Live view at 5x", 3), "live-5x.jpg");
    session.SetZoom(false, PicturePoint.Centre);
    Run("Back to 1x", 1);

    if (args.Contains("--lens"))
    {
        session.Autofocus(PicturePoint.Centre);
        Run("Focusing", 2.5);
        foreach (var size in Enum.GetValues<StepSize>())
        foreach (var farther in new[] { true, false })
        {
            session.Nudge(new(farther, size));
            Run($"{size} step {(farther ? "farther" : "nearer")}", 0.5);
        }
    }
    if (Folder("--photo") is { } photos)
    {
        clock.Restart();
        var files = new PhotoFolder(photos).Save(session.TakePhoto(), DateTime.Now);
        Console.WriteLine($"Photo after {clock.ElapsedMilliseconds} ms: {string.Join(", ", files)}");
        Run("Live view after the photo", 2);
    }
    return 0;

    byte[] Run(string what, double seconds)
    {
        var time = Stopwatch.StartNew(); int good = 0, bad = 0; byte[] last = [];
        while (time.Elapsed.TotalSeconds < seconds)
        {
            try { last = session.LiveFrame(); if (last is [0xFF, 0xD8, ..]) good++; else bad++; }
            catch (CameraException e) when (!e.IsFatal) { bad++; }
        }
        Console.WriteLine($"{what}: {good / time.Elapsed.TotalSeconds:0.0} frames per second, {bad} bad");
        return last;
    }

    void Save(byte[] jpeg, string name)
    {
        if (Folder("--frames") is not { } folder) return;
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name), jpeg);
    }
}
catch (CameraException e)
{
    Console.WriteLine($"{e.Problem}: {e.Message}");
    return 2;
}
