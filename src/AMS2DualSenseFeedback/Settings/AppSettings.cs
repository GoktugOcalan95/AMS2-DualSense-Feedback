using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AMS2DualSenseFeedback.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<ResistanceCurve>))]
internal enum ResistanceCurve { Off, Constant, Progressive, Plateau, Peak }

[JsonConverter(typeof(JsonStringEnumConverter<ResistanceStrength>))]
internal enum ResistanceStrength { Lightest, Lighter, Standard, Heavier, Heaviest }

[JsonConverter(typeof(JsonStringEnumConverter<FeedbackType>))]
internal enum FeedbackType { Off, Pulse, Wall }

[JsonConverter(typeof(JsonStringEnumConverter<VibrationMode>))]
internal enum VibrationMode { Vanilla, Immersive, Focused }

internal sealed record AppSettings
{
    public const int MaxVibrationPercent = 200;

    public ResistanceCurve ThrottleResistanceCurve { get; init; } = ResistanceCurve.Progressive;
    public ResistanceStrength ThrottleResistanceStrength { get; init; } = ResistanceStrength.Standard;
    public FeedbackType ThrottleFeedbackType { get; init; } = FeedbackType.Pulse;
    public ResistanceCurve BrakeResistanceCurve { get; init; } = ResistanceCurve.Progressive;
    public ResistanceStrength BrakeResistanceStrength { get; init; } = ResistanceStrength.Standard;
    public FeedbackType BrakeFeedbackType { get; init; } = FeedbackType.Pulse;
    public VibrationMode VibrationMode { get; init; } = VibrationMode.Immersive;
    public int VibrationPercent { get; init; } = 100;
    public bool ShiftLight { get; init; }
    public bool TcLight { get; init; }
    public bool AbsLight { get; init; }

    // The file can be edited by hand.
    private AppSettings Sanitize() => this with
    {
        ThrottleResistanceCurve = Known(ThrottleResistanceCurve, ResistanceCurve.Progressive),
        ThrottleResistanceStrength = Known(ThrottleResistanceStrength, ResistanceStrength.Standard),
        ThrottleFeedbackType = Known(ThrottleFeedbackType, FeedbackType.Pulse),
        BrakeResistanceCurve = Known(BrakeResistanceCurve, ResistanceCurve.Progressive),
        BrakeResistanceStrength = Known(BrakeResistanceStrength, ResistanceStrength.Standard),
        BrakeFeedbackType = Known(BrakeFeedbackType, FeedbackType.Pulse),
        VibrationMode = Known(VibrationMode, VibrationMode.Immersive),
        VibrationPercent = Math.Clamp(VibrationPercent, 0, MaxVibrationPercent)
    };

    private static T Known<T>(T value, T fallback) where T : struct, Enum
        => Enum.IsDefined(value) ? value : fallback;

    // Missing or unreadable settings fall back to their defaults.
    public static AppSettings Load(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) is JsonObject saved ? Read(saved).Sanitize() : new AppSettings();
        }
        // An ArgumentException is a setting that is in the file twice.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new AppSettings();
        }
    }

    // Leaves out the settings it can't read, such as an unknown word.
    private static AppSettings Read(JsonObject saved)
    {
        while (true)
        {
            try { return saved.Deserialize<AppSettings>()!; }
            catch (JsonException exception) when (exception.Path is ['$', '.', .. string name] && saved.Remove(name)) { }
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
