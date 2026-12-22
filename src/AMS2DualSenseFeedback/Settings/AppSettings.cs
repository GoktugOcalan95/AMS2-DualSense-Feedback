using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMS2DualSenseFeedback.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<PedalPreset>))]
internal enum PedalPreset { Off, Lightest, Lighter, Light, Standard, Hard, Harder, Hardest }

[JsonConverter(typeof(JsonStringEnumConverter<SlipType>))]
internal enum SlipType { Off, Pulse, Wall }

[JsonConverter(typeof(JsonStringEnumConverter<SlipStrength>))]
internal enum SlipStrength { Low, Medium, High }

[JsonConverter(typeof(JsonStringEnumConverter<SlipActivation>))]
internal enum SlipActivation { Earliest, Earlier, Early, Standard, Late, Later, Latest }

[JsonConverter(typeof(JsonStringEnumConverter<LightbarMode>))]
internal enum LightbarMode { Off, Rpm, Tc, Abs, TcAndAbs }

internal sealed record AppSettings
{
    public const int MaxGameVibrationPercent = 200;
    public const double MaxQuietThresholdPercent = 15;

    public PedalPreset BrakeResistance { get; init; } = PedalPreset.Standard;
    public PedalPreset ThrottleResistance { get; init; } = PedalPreset.Standard;
    public SlipType SlipType { get; init; } = SlipType.Off;
    public SlipStrength SlipStrength { get; init; } = SlipStrength.Medium;
    public SlipActivation SlipActivation { get; init; } = SlipActivation.Standard;
    public int GameVibrationPercent { get; init; } = 100;
    public double QuietThresholdPercent { get; init; } = 5;
    public LightbarMode Lightbar { get; init; } = LightbarMode.Rpm;

    // The file can be edited by hand.
    private AppSettings Sanitize() => this with
    {
        BrakeResistance = Known(BrakeResistance, PedalPreset.Standard),
        ThrottleResistance = Known(ThrottleResistance, PedalPreset.Standard),
        SlipType = Known(SlipType, SlipType.Off),
        SlipStrength = Known(SlipStrength, SlipStrength.Medium),
        SlipActivation = Known(SlipActivation, SlipActivation.Standard),
        Lightbar = Known(Lightbar, LightbarMode.Rpm),
        GameVibrationPercent = Math.Clamp(GameVibrationPercent, 0, MaxGameVibrationPercent),
        QuietThresholdPercent = Math.Clamp(QuietThresholdPercent, 0, MaxQuietThresholdPercent)
    };

    private static T Known<T>(T value, T fallback) where T : struct, Enum
        => Enum.IsDefined(value) ? value : fallback;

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
