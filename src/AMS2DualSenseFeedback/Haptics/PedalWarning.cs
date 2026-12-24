using System.Diagnostics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Haptics;

// What a warning feels like in the trigger, the same on both pedals. One instance
// per pedal.
internal sealed class PedalWarning
{
    private const double CycleSeconds = 0.100, TapSeconds = 0.050;

    private static readonly TriggerEffect Wall = TriggerEffect.SimpleVibration(frequency: 90, amplitude: 3);

    private long? _since;

    // Replaces the pedal's resistance; null leaves it as it is, also between taps:
    // a pedal that turns lighter lets the finger sink in.
    public TriggerEffect? Compute(long now, bool active, FeedbackType type)
    {
        if (!active || type == FeedbackType.Off)
        {
            _since = null;
            return null;
        }
        _since ??= now;
        double phase = (now - _since.Value) / (double)Stopwatch.Frequency % CycleSeconds;
        return type == FeedbackType.Wall || phase < TapSeconds ? Wall : null;
    }
}
