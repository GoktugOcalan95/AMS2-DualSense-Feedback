using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Haptics;

// Hand-picked curves: the hardware only has eight whole force levels, so every
// preset has to differ in actual levels. Standard matches the ACC app's 50.
internal static class PedalResistance
{
    public static ReadOnlySpan<byte> BrakeZones(PedalPreset preset) => preset switch
    {
        PedalPreset.Lightest => [1, 1, 1, 1, 2, 2, 2, 2, 3, 3],
        PedalPreset.Lighter => [1, 2, 2, 2, 3, 3, 3, 4, 4, 4],
        PedalPreset.Light => [2, 3, 3, 4, 4, 5, 5, 6, 6, 6],
        PedalPreset.Standard => [3, 4, 4, 5, 6, 6, 7, 7, 8, 8],
        PedalPreset.Hard => [4, 5, 5, 6, 7, 7, 8, 8, 8, 8],
        PedalPreset.Harder => [5, 6, 6, 7, 8, 8, 8, 8, 8, 8],
        PedalPreset.Hardest => [6, 7, 8, 8, 8, 8, 8, 8, 8, 8],
        _ => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
    };

    public static ReadOnlySpan<byte> ThrottleZones(PedalPreset preset) => preset switch
    {
        PedalPreset.Lightest => [1, 1, 1, 1, 1, 1, 1, 1, 2, 2],
        PedalPreset.Lighter => [1, 1, 1, 1, 2, 2, 2, 2, 2, 3],
        PedalPreset.Light => [1, 1, 2, 2, 2, 2, 3, 3, 3, 4],
        PedalPreset.Standard => [2, 2, 2, 3, 3, 3, 4, 4, 5, 5],
        PedalPreset.Hard => [2, 3, 3, 4, 4, 4, 5, 5, 6, 6],
        PedalPreset.Harder => [3, 4, 4, 5, 5, 6, 6, 7, 7, 7],
        PedalPreset.Hardest => [4, 5, 5, 6, 6, 7, 7, 8, 8, 8],
        _ => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
    };

    public static TriggerEffect Brake(PedalPreset preset) => TriggerEffect.FeedbackZones(BrakeZones(preset));

    public static TriggerEffect Throttle(PedalPreset preset) => TriggerEffect.FeedbackZones(ThrottleZones(preset));
}
