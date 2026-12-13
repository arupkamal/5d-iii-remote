using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FiveDIIIRemote.Core;
using Microsoft.Win32;

namespace FiveDIIIRemote.App;

public partial class UploadWindow : Window
{
    readonly AppModel model;
    readonly UploadSettings typed;
    readonly string oldS3, oldFtp;

    public UploadWindow(AppModel model)
    {
        this.model = model;
        typed = UploadSettings.Load(model.SettingsFile);
        InitializeComponent();
        DataContext = typed;
        S3Secret.Password = oldS3 = model.Secrets.Get(UploadDestination.S3);
        FtpSecret.Password = oldFtp = model.Secrets.Get(UploadDestination.Ftp);
        Port.Text = typed.Ftp.Port.ToString();
        Tls_Changed(this, new());
    }

    void Tls_Changed(object sender, RoutedEventArgs e)
    {
        if (TlsHint is null) return;  // still loading
        TlsHint.Text = Tls.IsChecked == true ? "FTPS encrypts your password and photos."
            : "Plain FTP sends your password unencrypted. Use FTPS if your server supports it.";
    }

    /// <summary>What is on screen, as settings. Trimmed, because pasted text often has spaces.</summary>
    UploadSettings Read()
    {
        // A text box writes to its setting when it loses the focus, which pressing Enter does not cause.
        if (Keyboard.FocusedElement is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        var s = UploadSettings.Parse(typed.ToJson());
        (s.S3.Bucket, s.S3.Prefix, s.S3.Region) = (s.S3.Bucket.Trim(), s.S3.Prefix.Trim(), s.S3.Region.Trim());
        (s.S3.AccessKeyId, s.S3.EndpointUrl) = (s.S3.AccessKeyId.Trim(), s.S3.EndpointUrl.Trim());
        (s.Gcs.Bucket, s.Gcs.Prefix, s.Gcs.CredentialsFile) = (s.Gcs.Bucket.Trim(), s.Gcs.Prefix.Trim(), s.Gcs.CredentialsFile.Trim().Trim('"'));
        (s.Ftp.Host, s.Ftp.Username, s.Ftp.RemoteDir) = (s.Ftp.Host.Trim(), s.Ftp.Username.Trim(), s.Ftp.RemoteDir.Trim());
        s.Ftp.Port = int.TryParse(Port.Text.Trim(), out var port) ? port : 0;  // 0 is reported as a wrong port
        return s;
    }

    async void Test_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var destination = Enum.Parse<UploadDestination>((string)button.Tag);
        var (result, secret) = destination switch
        {
            UploadDestination.S3 => (S3Result, S3Secret.Password),
            UploadDestination.Gcs => (GcsResult, ""),
            _ => (FtpResult, FtpSecret.Password),
        };
        button.IsEnabled = false;
        result.ClearValue(TextBlock.ForegroundProperty);
        result.Text = "Testing…";
        try
        {
            result.Text = "✓ " + await model.Uploader.Test(destination, Read(), secret);
            result.Foreground = Brushes.SeaGreen;
        }
        catch (Exception error)
        {
            result.Text = $"Failed: {Uploader.Short(error).TrimEnd('.')}.";
            result.Foreground = Brushes.OrangeRed;
        }
        finally { button.IsEnabled = true; }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = Read();
        foreach (var destination in settings.Enabled())
        {
            if (settings.Problem(destination) is not { } problem) continue;
            Warn($"{UploadSettings.Label(destination)}: {problem.TrimEnd('.')}.");
            return;
        }
        if (settings.Ftp.Port == 0) settings.Ftp.Port = 21;
        try
        {
            settings.Save(model.SettingsFile);
            if (S3Secret.Password != oldS3) model.Secrets.Set(UploadDestination.S3, S3Secret.Password);
            if (FtpSecret.Password != oldFtp) model.Secrets.Set(UploadDestination.Ftp, FtpSecret.Password);
            DialogResult = true;
        }
        catch (Exception error) { Warn($"Could not save: {error.Message}"); }
    }

    void Warn(string text) => (Message.Text, Message.Foreground, Message.Opacity) = (text, Brushes.OrangeRed, 1);

    void ChooseKey_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose the service account key", Filter = "JSON files|*.json|All files|*.*" };
        if (dialog.ShowDialog(this) == true) KeyFile.Text = typed.Gcs.CredentialsFile = dialog.FileName;
    }
}
