using System.Windows;
using FiveDIIIRemote.Camera;
using FiveDIIIRemote.Core;

namespace FiveDIIIRemote.App;

public partial class App : Application
{
    Mutex? single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // "--simulate" runs everything with a simulated camera and a temporary photo folder.
        var simulate = e.Args.Contains("--simulate");
        var name = simulate ? "5D III Remote simulated" : "5D III Remote";
        single = new Mutex(true, name, out var first);
        if (!first)
        {
            MessageBox.Show("5D III Remote is already running. Only one program can use the camera at a time.", "5D III Remote");
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, error) =>
        {
            Log.Write($"Unexpected error: {error.Exception}");
            MessageBox.Show($"Something unexpected went wrong: {error.Exception.Message}\n\nThe details are in {Log.Folder}.", "5D III Remote");
            error.Handled = true;
        };
        Log.Write($"Started, version {typeof(App).Assembly.GetName().Version}{(simulate ? ", simulated camera" : "")}");

        ICamera camera = simulate ? new SimulatedCamera() : new EosCamera();
        var photos = simulate ? new PhotoFolder(Path.Combine(Path.GetTempPath(), name)) : PhotoFolder.Default;
        var window = new MainWindow(new AppModel(camera, photos, name)) { IsFullScreen = !e.Args.Contains("--window") };
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        single?.Dispose();
        base.OnExit(e);
    }
}
