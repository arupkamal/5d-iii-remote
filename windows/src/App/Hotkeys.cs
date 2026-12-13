using System.Windows.Input;
using FiveDIIIRemote.Camera;

namespace FiveDIIIRemote.App;

public enum HotkeyAction { ToggleLiveView, TakePhoto, TogglePeaking, Zoom1, Zoom5, Zoom10, OpenPhotos, Uploads, FullScreen, Nudge }

/// <summary>
/// Every keyboard shortcut, in one place. ; and ' are the US keys; other keyboards
/// have them elsewhere.
/// </summary>
public static class Hotkeys
{
    const Key NearerKey = Key.OemSemicolon, FartherKey = Key.OemQuotes;

    /// <param name="typing">The focus is in a text box, where single keys are just text.</param>
    public static (HotkeyAction Action, FocusStep Step)? Find(Key key, ModifierKeys modifiers, bool typing)
    {
        switch (key, modifiers)
        {
            case (Key.F11, ModifierKeys.None): return (HotkeyAction.FullScreen, default);
            case (Key.L, ModifierKeys.Control): return (HotkeyAction.ToggleLiveView, default);
            case (Key.T, ModifierKeys.Control): return (HotkeyAction.TakePhoto, default);
            case (Key.D1 or Key.NumPad1, ModifierKeys.Control): return (HotkeyAction.Zoom1, default);
            case (Key.D2 or Key.NumPad2, ModifierKeys.Control): return (HotkeyAction.Zoom5, default);
            case (Key.D3 or Key.NumPad3, ModifierKeys.Control): return (HotkeyAction.Zoom10, default);
            case (Key.O, ModifierKeys.Control | ModifierKeys.Shift): return (HotkeyAction.OpenPhotos, default);
            case (Key.OemComma, ModifierKeys.Control): return (HotkeyAction.Uploads, default);
        }
        if (typing) return null;
        if (key is NearerKey or FartherKey)
        {
            StepSize? size = modifiers switch
            {
                ModifierKeys.None => StepSize.Small,
                ModifierKeys.Shift => StepSize.Medium,
                ModifierKeys.Control => StepSize.Big,
                _ => null,
            };
            return size is { } known ? (HotkeyAction.Nudge, new FocusStep(key == FartherKey, known)) : null;
        }
        return (key, modifiers) switch
        {
            (Key.Space, ModifierKeys.None) => (HotkeyAction.TakePhoto, default),
            (Key.P, ModifierKeys.None) => (HotkeyAction.TogglePeaking, default),
            _ => null,
        };
    }
}
