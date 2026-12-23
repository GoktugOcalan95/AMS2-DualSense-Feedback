using System.Diagnostics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Haptics;

// What a warning feels like, the same on both pedals. One instance per pedal.
internal sealed class PedalWarning
{
    private const double TickSeconds = 0.130;

    private static readonly TriggerEffect Pulse = TriggerEffect.Vibration(position: 2, amplitude: 6, frequency: 40);
    private static readonly TriggerEffect Wall = TriggerEffect.SimpleVibration(frequency: 90, amplitude: 3);

    private long? _since;

    // Replaces the pedal's resistance while it warns; null when it doesn't.
    // Large and small are the short bump in both grips as a Pulse starts. A Wall
    // has none: it clashed with the push.
    public (TriggerEffect? Trigger, float Large, float Small) Compute(long now, bool active, FeedbackType type)
    {
        if (!active || type == FeedbackType.Off)
        {
            _since = null;
            return default;
        }
        _since ??= now;
        if (type == FeedbackType.Wall)
            return (Wall, 0f, 0f);
        double left = 1 - (now - _since.Value) / (TickSeconds * Stopwatch.Frequency);
        float level = left <= 0 ? 0f : MathF.Pow((float)left, 1.35f);
        return (Pulse, 0.32f * level, 0.40f * level);
    }
}
