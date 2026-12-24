using System.Diagnostics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Haptics;

// What a warning feels like, the same on both pedals. One instance per pedal.
internal sealed class PedalWarning
{
    // Taps and grips repeat together, each starting with its strong part.
    private const double CycleSeconds = 0.100, TapSeconds = 0.030, GripSeconds = 0.050;
    private const float GripLarge = 0.32f, GripSmall = 0.40f;

    private static readonly TriggerEffect Wall = TriggerEffect.SimpleVibration(frequency: 90, amplitude: 3);

    private long? _since;

    // Replaces the pedal's resistance; null leaves it as it is, also between taps:
    // a pedal that turns lighter lets the finger sink in. Large and small pulse both
    // grips for as long as the warning lasts.
    public (TriggerEffect? Trigger, float Large, float Small) Compute(long now, bool active, FeedbackType type)
    {
        if (!active || type == FeedbackType.Off)
        {
            _since = null;
            return default;
        }
        _since ??= now;
        double phase = (now - _since.Value) / (double)Stopwatch.Frequency % CycleSeconds;
        TriggerEffect? trigger = type == FeedbackType.Wall || phase < TapSeconds ? Wall : null;
        return phase < GripSeconds ? (trigger, GripLarge, GripSmall) : (trigger, 0f, 0f);
    }
}
