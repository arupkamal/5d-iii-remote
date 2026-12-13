using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiveDIIIRemote.Core;

public enum UploadDestination { S3, Gcs, Ftp }

public sealed class S3Settings
{
    public bool Enabled { get; set; }
    public string Bucket { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Region { get; set; } = "";
    public string AccessKeyId { get; set; } = "";
    public string EndpointUrl { get; set; } = "";
}

public sealed class GcsSettings
{
    public bool Enabled { get; set; }
    public string Bucket { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string CredentialsFile { get; set; } = "";
}

public sealed class FtpSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 21;
    public string Username { get; set; } = "";
    public string RemoteDir { get; set; } = "";
    public bool Tls { get; set; } = true;
}

/// <summary>Saved as JSON, in the same format as the Mac app. Secrets are never in it.</summary>
public sealed class UploadSettings
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public static string FileFor(string name) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name, "uploads.json");

    [JsonPropertyName("s3")] public S3Settings S3 { get; set; } = new();
    [JsonPropertyName("gcs")] public GcsSettings Gcs { get; set; } = new();
    [JsonPropertyName("ftp")] public FtpSettings Ftp { get; set; } = new();

    /// <summary>A missing or damaged file gives the defaults.</summary>
    public static UploadSettings Load(string file)
    {
        try { return Parse(File.ReadAllText(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static UploadSettings Parse(string json)
    {
        var settings = JsonSerializer.Deserialize<UploadSettings>(json, Json) ?? new();
        // A "null" in the file must not become a crash later.
        settings.S3 ??= new();
        settings.Gcs ??= new();
        settings.Ftp ??= new();
        return settings;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".new";
        File.WriteAllText(temporary, ToJson());
        File.Move(temporary, file, overwrite: true);
    }

    public IEnumerable<UploadDestination> Enabled()
    {
        if (S3.Enabled) yield return UploadDestination.S3;
        if (Gcs.Enabled) yield return UploadDestination.Gcs;
        if (Ftp.Enabled) yield return UploadDestination.Ftp;
    }

    /// <summary>What is still missing for this destination, or null.</summary>
    public string? Problem(UploadDestination destination) => destination switch
    {
        UploadDestination.S3 when string.IsNullOrWhiteSpace(S3.Bucket) => "enter a bucket name",
        UploadDestination.S3 when S3.EndpointUrl is { Length: > 0 } url
            && !(Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme is "http" or "https")
            => "the endpoint URL is not valid",
        UploadDestination.Gcs when string.IsNullOrWhiteSpace(Gcs.Bucket) => "enter a bucket name",
        UploadDestination.Ftp when string.IsNullOrWhiteSpace(Ftp.Host) => "enter the server address",
        UploadDestination.Ftp when Ftp.Port is < 1 or > 65535 => "the port must be from 1 to 65535",
        _ => null,
    };

    public static string Label(UploadDestination destination) => destination switch
    {
        UploadDestination.S3 => "Amazon S3",
        UploadDestination.Gcs => "Google Cloud Storage",
        _ => "FTP",
    };

    public static string RemoteName(string prefix, string file)
    {
        var folder = prefix.Trim('/', ' ');
        return folder.Length == 0 ? Path.GetFileName(file) : $"{folder}/{Path.GetFileName(file)}";
    }
}
