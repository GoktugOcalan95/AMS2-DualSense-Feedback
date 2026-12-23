using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Haptics;

// One force for the whole pedal, updated as it moves. Tuned in hand; both
// pedals use the same values.
internal static class PedalResistance
{
    // Out of 255, at a pedal travel of 0 to 1.
    public static byte Force(ResistanceCurve curve, ResistanceStrength strength, float travel)
    {
        (int low, int high) = strength switch
        {
            ResistanceStrength.Lightest => (1, 15),
            ResistanceStrength.Lighter => (1, 30),
            ResistanceStrength.Standard => (10, 45),
            ResistanceStrength.Heavier => (20, 55),
            _ => (30, 65)
        };
        float level = curve switch
        {
            ResistanceCurve.Progressive => travel,
            ResistanceCurve.Plateau => MathF.Min(1f, 2f * travel),
            _ => 1f - MathF.Abs(2f * travel - 1f)
        };
        return curve switch
        {
            ResistanceCurve.Off => 0,
            ResistanceCurve.Constant => (byte)Math.Max(1, 15 * (int)strength),
            _ => (byte)MathF.Round(low + (high - low) * level)
        };
    }

    public static TriggerEffect Effect(ResistanceCurve curve, ResistanceStrength strength, byte position)
        => curve == ResistanceCurve.Off ? TriggerEffect.Off : TriggerEffect.Resistance(Force(curve, strength, position / 255f));
}
