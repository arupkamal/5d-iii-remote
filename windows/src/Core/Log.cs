namespace FiveDIIIRemote.Core;

/// <summary>A small log file, without secrets. The previous one is kept when it gets too large.</summary>
public static class Log
{
    const long Limit = 1 << 20;
    static readonly Lock Gate = new();

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "5D III Remote", "logs");

    public static void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var file = Path.Combine(Folder, "app.log");
                if (File.Exists(file) && new FileInfo(file).Length > Limit)
                    File.Move(file, Path.Combine(Folder, "app.old.log"), overwrite: true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }  // the app works without a log
        }
    }
}
