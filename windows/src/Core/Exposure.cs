namespace FiveDIIIRemote.Core;

public enum ExposureSetting { Iso, Aperture, Shutter }

/// <summary>The code goes to the camera; labels can repeat, so they cannot.</summary>
public sealed record Choice(ushort Code, string Label);

public sealed record SettingState(Choice Current, IReadOnlyList<Choice> Choices)
{
    public bool CanChange => Choices.Count > 1;
}

public sealed record ExposureInfo(string Mode, IReadOnlyDictionary<ExposureSetting, SettingState> Settings)
{
    public string ModeName => Mode switch
    {
        "AV" => "Av (aperture priority)",
        "TV" => "Tv (shutter priority)",
        "Manual" => "M (manual)",
        "P" => "P (program)",
        "Bulb" => "B (bulb)",
        "Auto" or "Green" => "Scene Intelligent Auto",
        "Custom" => "C1 (custom)",
        "C2" => "C2 (custom)",
        "C3" => "C3 (custom)",
        _ => Mode,
    };

    /// <summary>Reads the text that eos_exposure in the bridge writes.</summary>
    public static ExposureInfo Parse(string text)
    {
        var mode = "?";
        var settings = new Dictionary<ExposureSetting, SettingState>();
        foreach (var line in text.Split('\n'))
        {
            var fields = line.Split('\t');
            if (fields is ["mode", var label]) { mode = label; continue; }
            ExposureSetting? setting = fields[0] switch
            {
                "iso" => ExposureSetting.Iso,
                "aperture" => ExposureSetting.Aperture,
                "shutter" => ExposureSetting.Shutter,
                _ => null,
            };
            if (setting is not { } known || fields.Length < 3 || fields.Length % 2 == 0)
                throw new FormatException("Unexpected exposure data from the camera library.");
            var choices = new List<Choice>();
            for (var i = 1; i < fields.Length; i += 2) choices.Add(new(ushort.Parse(fields[i]), fields[i + 1]));
            settings[known] = new(choices[0], choices[1..]);
        }
        return new(mode, settings);
    }

    public static string Name(ExposureSetting setting) => setting switch
    {
        ExposureSetting.Iso => "ISO",
        ExposureSetting.Aperture => "Aperture",
        _ => "Shutter speed",
    };

    public static string Shown(ExposureSetting setting, string label)
    {
        if (label.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "Auto";
        return setting == ExposureSetting.Aperture && label.Length > 0 && char.IsAsciiDigit(label[0]) ? $"f/{label}" : label;
    }
}
