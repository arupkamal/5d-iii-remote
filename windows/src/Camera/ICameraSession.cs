using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.Camera;

public enum UsbStatus { Missing, Ready, NoDriver, OtherCanon }

/// <summary>What the app needs from a camera, so that a simulated one can replace it.</summary>
public interface ICamera
{
    UsbStatus Status();

    /// <summary>Blocks for up to 12 seconds if another program holds the camera.</summary>
    ICameraSession Connect();
}

/// <summary>An open connection. Only one thread may use it. Dispose hands the camera back.</summary>
public interface ICameraSession : IDisposable
{
    /// <summary>The newest live view JPEG. The first call starts live view.</summary>
    byte[] LiveFrame();

    /// <summary>Focuses during the next two seconds of <see cref="LiveFrame"/> calls.</summary>
    void Autofocus(PicturePoint point);
    bool IsAutofocusing { get; }
    void SetZoom(bool magnified, PicturePoint point);
    void Nudge(FocusStep step);
    ExposureInfo Exposure();
    void Set(ExposureSetting setting, ushort code);
    IReadOnlyList<PhotoFile> TakePhoto();
}

public enum StepSize { Small = 1, Medium, Big }

public readonly record struct FocusStep(bool Farther, StepSize Size);

public enum CameraProblem
{
    None, NotFound, InUse, Disconnected, Timeout, Busy, Refused, NotAvailable, NoPhoto, Protocol, Usb, Other,
}

public sealed class CameraException(CameraProblem problem, bool isFatal, string message) : Exception(message)
{
    public CameraProblem Problem => problem;

    /// <summary>The session is over.</summary>
    public bool IsFatal => isFatal;
}
