using System.Runtime.InteropServices;
using System.Text;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.Camera;

/// <summary>The real camera, through eos_bridge.dll and the eos-5d3 library.</summary>
public sealed unsafe partial class EosCamera : ICamera
{
    public UsbStatus Status() => eos_usb_status() switch
    {
        1 => UsbStatus.Ready,
        2 => UsbStatus.NoDriver,
        3 => UsbStatus.OtherCanon,
        _ => UsbStatus.Missing,
    };

    public ICameraSession Connect()
    {
        Check(eos_connect(out var handle));
        return new Session(handle);
    }

    sealed class Session(nint handle) : ICameraSession
    {
        nint handle = handle;

        nint Handle => handle != 0 ? handle : throw new ObjectDisposedException(nameof(Session));

        public bool IsAutofocusing => eos_is_autofocusing(Handle) != 0;

        public byte[] LiveFrame()
        {
            Check(eos_live_frame(Handle, out var data, out var length));
            return Copy(data, length);
        }

        public void Autofocus(PicturePoint point) => Check(eos_autofocus(Handle, point.X, point.Y));
        public void SetZoom(bool magnified, PicturePoint point) =>
            Check(eos_set_zoom(Handle, magnified ? 1 : 0, point.X, point.Y));
        public void Nudge(FocusStep step) => Check(eos_nudge(Handle, step.Farther ? 1 : 0, (int)step.Size));
        public void Set(ExposureSetting setting, ushort code) => Check(eos_set(Handle, (int)setting, code));

        public ExposureInfo Exposure()
        {
            Check(eos_exposure(Handle, out var data, out var length));
            return ExposureInfo.Parse(Encoding.UTF8.GetString(data, checked((int)length)));
        }

        public IReadOnlyList<PhotoFile> TakePhoto()
        {
            Check(eos_take_photo(Handle, out var count));
            try
            {
                var files = new List<PhotoFile>();
                for (var i = 0; i < count; i++)
                {
                    Check(eos_photo(Handle, i, out var isRaw, out var data, out var length));
                    files.Add(new(isRaw != 0 ? "CR2" : "JPG", Copy(data, length)));
                }
                return files;
            }
            finally { eos_free_photos(Handle); }
        }

        public void Dispose()
        {
            var old = handle;
            handle = 0;
            // The session is gone either way, so a failure here changes nothing.
            if (old != 0) _ = eos_disconnect(old);
        }
    }

    static byte[] Copy(byte* data, nuint length) => new ReadOnlySpan<byte>(data, checked((int)length)).ToArray();

    static void Check(int code)
    {
        if (code == 0) return;
        eos_last_error(out var data, out var length);
        var text = Encoding.UTF8.GetString(data, checked((int)length));
        var kind = code % 100;
        var problem = kind < (int)CameraProblem.Other ? (CameraProblem)kind : CameraProblem.Other;
        throw new CameraException(problem, code >= 100, text);
    }

    const string Library = "eos_bridge";

    [LibraryImport(Library)] private static partial int eos_usb_status();
    [LibraryImport(Library)] private static partial void eos_last_error(out byte* data, out nuint length);
    [LibraryImport(Library)] private static partial int eos_connect(out nint handle);
    [LibraryImport(Library)] private static partial int eos_disconnect(nint handle);
    [LibraryImport(Library)] private static partial int eos_live_frame(nint handle, out byte* data, out nuint length);
    [LibraryImport(Library)] private static partial int eos_autofocus(nint handle, double x, double y);
    [LibraryImport(Library)] private static partial int eos_is_autofocusing(nint handle);
    [LibraryImport(Library)] private static partial int eos_set_zoom(nint handle, int magnify, double x, double y);
    [LibraryImport(Library)] private static partial int eos_nudge(nint handle, int farther, int size);
    [LibraryImport(Library)] private static partial int eos_exposure(nint handle, out byte* data, out nuint length);
    [LibraryImport(Library)] private static partial int eos_set(nint handle, int setting, ushort code);
    [LibraryImport(Library)] private static partial int eos_take_photo(nint handle, out int count);
    [LibraryImport(Library)] private static partial int eos_photo(nint handle, int index, out int isRaw, out byte* data, out nuint length);
    [LibraryImport(Library)] private static partial void eos_free_photos(nint handle);
}
