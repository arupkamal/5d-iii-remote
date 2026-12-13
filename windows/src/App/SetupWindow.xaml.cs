using System.Diagnostics;
using System.Windows;

namespace FiveDIIIRemote.App;

public partial class SetupWindow : Window
{
    public SetupWindow() => InitializeComponent();

    void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "driver")) { UseShellExecute = true });
}
