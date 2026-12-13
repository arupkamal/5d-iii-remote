namespace FiveDIIIRemote.Core;

public sealed record PhotoFile(string Extension, byte[] Data);

/// <summary>Saves photos under names of our own; the camera calls every file the same.</summary>
public sealed class PhotoFolder(string path)
{
    /// <summary>OneDrive often moves Pictures, so Windows is asked where it is.</summary>
    public static PhotoFolder Default { get; } = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "5D Mark III"));

    public string Path => path;

    public IReadOnlyList<string> Save(IReadOnlyList<PhotoFile> files, DateTime taken)
    {
        Directory.CreateDirectory(path);
        var saved = new List<string>();
        foreach (var file in files) saved.Add(SaveAs(file, $"IMG_{taken:yyyyMMdd_HHmmss}"));
        return saved;
    }

    /// <summary>Saves under this name, with _2 and so on if it is taken.</summary>
    public string SaveAs(PhotoFile file, string name)
    {
        Directory.CreateDirectory(path);
        // Written under a temporary name first, so a full disk never leaves half a photo.
        var temporary = System.IO.Path.Combine(path, $".{Guid.NewGuid():N}.part");
        try
        {
            File.WriteAllBytes(temporary, file.Data);
            for (var n = 1; ; n++)
            {
                var target = System.IO.Path.Combine(path,
                    $"{name}{(n == 1 ? "" : $"_{n}")}.{file.Extension.ToUpperInvariant()}");
                if (File.Exists(target)) continue;
                try { File.Move(temporary, target, overwrite: false); return target; }
                catch (IOException) when (File.Exists(target)) { }  // taken in the meantime
            }
        }
        finally { File.Delete(temporary); }
    }
}
