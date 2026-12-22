using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMS2DualSenseFeedback.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<PedalPreset>))]
internal enum PedalPreset { Off, Lightest, Lighter, Light, Standard, Hard, Harder, Hardest }

internal sealed record AppSettings
{
    public const int MaxGameVibrationPercent = 200;
    public const double MaxQuietThresholdPercent = 15;

    public PedalPreset BrakeResistance { get; init; } = PedalPreset.Standard;
    public PedalPreset ThrottleResistance { get; init; } = PedalPreset.Standard;
    public int GameVibrationPercent { get; init; } = 100;
    public double QuietThresholdPercent { get; init; } = 5;

    // The file can be edited by hand.
    private AppSettings Sanitize() => this with
    {
        BrakeResistance = Enum.IsDefined(BrakeResistance) ? BrakeResistance : PedalPreset.Standard,
        ThrottleResistance = Enum.IsDefined(ThrottleResistance) ? ThrottleResistance : PedalPreset.Standard,
        GameVibrationPercent = Math.Clamp(GameVibrationPercent, 0, MaxGameVibrationPercent),
        QuietThresholdPercent = Math.Clamp(QuietThresholdPercent, 0, MaxQuietThresholdPercent)
    };

    // Missing or unreadable settings fall back to the defaults.
    public static AppSettings Load(string path)
    {
        try
        {
            return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()).Sanitize();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public bool TrySave(string path)
    {
        try
        {
            File.WriteAllText(path + ".tmp",
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(path + ".tmp", path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
