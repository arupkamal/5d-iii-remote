using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FiveDIIIRemote.Camera;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.App;

public partial class MainWindow : Window
{
    readonly AppModel model;
    bool isFullScreen;

    public MainWindow(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        DataContext = model;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.Zoom) or nameof(AppModel.Focus) or nameof(AppModel.ShowsFocusFrame)) UpdateOverlay();
        };
        model.Display.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FrameDisplay.IsMagnified)) UpdateOverlay();
        };
    }

    // --- Picture ---

    void Picture_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverlay();

    void UpdateOverlay()
    {
        // 10x is the centre half of the 5x picture, enlarged.
        LiveImage.RenderTransform = model.Display.IsMagnified && model.Zoom == 10 ? new ScaleTransform(2, 2) : Transform.Identity;
        var (width, height) = (Picture.ActualWidth, Picture.ActualHeight);
        var centre = model.Zoom == 1 ? FrameGeometry.FrameCentre(model.Focus) : PicturePoint.Centre;
        (FocusFrame.Width, FocusFrame.Height) = model.Zoom == 1 ? (width / 5, height / 5) : (40, 40);
        Canvas.SetLeft(FocusFrame, centre.X * width - FocusFrame.Width / 2);
        Canvas.SetTop(FocusFrame, centre.Y * height - FocusFrame.Height / 2);
        FocusFrame.Visibility = model.Zoom != 1 || model.ShowsFocusFrame ? Visibility.Visible : Visibility.Collapsed;
    }

    void Picture_Click(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Picture);
        if (Picture.ActualWidth > 0 && Picture.ActualHeight > 0)
            model.FocusAt(new(at.X / Picture.ActualWidth, at.Y / Picture.ActualHeight));
    }

    // --- Buttons ---

    void Toggle_Click(object sender, RoutedEventArgs e) => model.ToggleLiveView();
    void Photo_Click(object sender, RoutedEventArgs e) => model.TakePhoto();
    void Refresh_Click(object sender, RoutedEventArgs e) => model.RefreshExposure();
    void ResetBest_Click(object sender, RoutedEventArgs e) => model.Display.Processor.ResetScore();
    void Photos_Click(object sender, RoutedEventArgs e) => model.OpenPhotosFolder();
    void Uploads_Click(object sender, RoutedEventArgs e) => new UploadWindow(model) { Owner = this }.ShowDialog();
    void Setup_Click(object sender, RoutedEventArgs e) => new SetupWindow { Owner = this }.ShowDialog();
    void FullScreen_Click(object sender, RoutedEventArgs e) => IsFullScreen = !IsFullScreen;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Step_Click(object sender, RoutedEventArgs e)
    {
        var step = int.Parse((string)((FrameworkElement)sender).Tag);
        model.Nudge(new(step > 0, (StepSize)Math.Abs(step)));
    }

    // --- Keys ---

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var focused = Keyboard.FocusedElement;
        // An open list uses letters and Space itself.
        var typing = focused is TextBoxBase or PasswordBox or ComboBoxItem or ComboBox { IsDropDownOpen: true };
        if (Hotkeys.Find(e.Key, Keyboard.Modifiers, typing) is not var (action, step)) return;
        // Always used up, so that Space does not also press the button that has the focus.
        e.Handled = true;
        if (e.IsRepeat && action != HotkeyAction.Nudge) return;
        switch (action)
        {
            case HotkeyAction.ToggleLiveView: if (model.CanToggle) model.ToggleLiveView(); break;
            case HotkeyAction.TakePhoto: model.TakePhoto(); break;
            case HotkeyAction.TogglePeaking: model.Peaking = !model.Peaking; break;
            case HotkeyAction.Zoom1: model.SetZoom(1); break;
            case HotkeyAction.Zoom5: model.SetZoom(5); break;
            case HotkeyAction.Zoom10: model.SetZoom(10); break;
            case HotkeyAction.OpenPhotos: model.OpenPhotosFolder(); break;
            case HotkeyAction.Uploads: Uploads_Click(this, e); break;
            case HotkeyAction.FullScreen: IsFullScreen = !IsFullScreen; break;
            case HotkeyAction.Nudge: model.Nudge(step); break;
        }
    }

    // --- Window ---

    public bool IsFullScreen
    {
        get => isFullScreen;
        set
        {
            isFullScreen = value;
            // Back to normal first: a window that is already maximized would keep the taskbar visible.
            WindowState = WindowState.Normal;
            (WindowStyle, ResizeMode) = value ? (WindowStyle.None, ResizeMode.NoResize) : (WindowStyle.SingleBorderWindow, ResizeMode.CanResize);
            if (value) WindowState = WindowState.Maximized;
            FullScreenButton.Content = value ? "Exit full screen" : "Full screen";
            CloseButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Before the question, because a photo that is still being saved may be uploaded next.
        if (model.IsSaving) { Cursor = Cursors.Wait; model.FinishSaving(); Cursor = null; }
        if (model.Uploader.IsBusy && MessageBox.Show(this,
                $"A photo is still uploading. Keep the app open until it is done?\n\nIf you choose No, the upload is cancelled. The photo stays in {model.PhotosPath}.",
                "5D III Remote", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
        // Hand the camera back properly (live view off, USB released) before leaving.
        if (!e.Cancel) { Cursor = Cursors.Wait; model.StopAndWait(); }
    }
}
