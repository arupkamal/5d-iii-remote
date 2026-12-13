namespace FiveDIIIRemote.Core;

/// <summary>A problem with an upload, in plain words.</summary>
public sealed class UploadException(string message, Exception? inner = null) : Exception(message, inner);

public interface IUploadClient
{
    /// <summary>Checks the sign-in and the bucket or folder. Returns what to tell the user.</summary>
    Task<string> Test(CancellationToken stop);
    Task Upload(string file, CancellationToken stop);
}

/// <summary>Uploads photos in the background, one at a time, so that live view keeps running.</summary>
public sealed class Uploader(Func<UploadSettings> settings, ISecrets secrets,
    Func<UploadDestination, UploadSettings, string, IUploadClient>? create = null)
{
    readonly Func<UploadDestination, UploadSettings, string, IUploadClient> create = create ?? CreateClient;
    readonly Lock gate = new();
    Task last = Task.CompletedTask;
    int jobs;

    public bool IsBusy => Volatile.Read(ref jobs) > 0;

    /// <summary>Text for the status bar, and whether a destination failed. Raised on a background thread.</summary>
    public event Action<string, bool>? Status;

    /// <summary>The full details of a failure, for the log.</summary>
    public event Action<UploadDestination, Exception>? Failed;

    public Task Upload(IReadOnlyList<string> files)
    {
        if (files.Count == 0 || !settings().Enabled().Any()) return Task.CompletedTask;
        Interlocked.Increment(ref jobs);
        lock (gate)
        {
            var before = last;
            return last = Task.Run(async () =>
            {
                await before;
                string text; bool failed;
                try { (text, failed) = await Run(files); }
                finally { Interlocked.Decrement(ref jobs); }
                Status?.Invoke(text, failed);
            });
        }
    }

    async Task<(string, bool)> Run(IReadOnlyList<string> files)
    {
        var now = settings();  // picks up changes made since the photo was taken
        var results = new List<string>();
        var failed = false;
        foreach (var destination in now.Enabled())
        {
            var label = UploadSettings.Label(destination);
            Status?.Invoke($"Uploading to {label}…", false);
            try
            {
                var client = Client(destination, now, secrets.Get(destination));
                foreach (var file in files) await client.Upload(file, CancellationToken.None);
                results.Add($"{label} ✓");
            }
            catch (Exception e)
            {
                failed = true;
                results.Add($"{label} failed ({Short(e)})");
                Failed?.Invoke(destination, e);
            }
        }
        return ($"{string.Join(", ", files.Select(Path.GetFileName))}: {string.Join("; ", results)}", failed);
    }

    /// <summary>Tests what is typed in the settings window, without saving it.</summary>
    public Task<string> Test(UploadDestination destination, UploadSettings typed, string secret) =>
        Task.Run(() => Client(destination, typed, secret).Test(CancellationToken.None));

    IUploadClient Client(UploadDestination destination, UploadSettings from, string secret) =>
        from.Problem(destination) is { } problem ? throw new UploadException(problem) : create(destination, from, secret);

    static IUploadClient CreateClient(UploadDestination destination, UploadSettings from, string secret) => destination switch
    {
        UploadDestination.S3 => new S3Upload(from.S3, secret),
        UploadDestination.Gcs => new GcsUpload(from.Gcs),
        _ => new FtpUpload(from.Ftp, secret),
    };

    public static string Short(Exception e)
    {
        var text = e.Message.ReplaceLineEndings(" ").Trim();
        return text.Length <= 160 ? text : string.Concat(text.AsSpan(0, 157), "…");
    }
}
