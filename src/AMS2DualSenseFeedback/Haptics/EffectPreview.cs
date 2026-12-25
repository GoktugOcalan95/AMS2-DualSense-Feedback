using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal enum PreviewEffect
{
    None, ThrottleResistance, ThrottleFeedback, BrakeResistance, BrakeFeedback, VanillaVibration, FocusedVibration,
    ImmersiveVibration, Lights
}

// A timed test of one effect, started from another thread and played by the
// output thread. It never starts, and always stops, while the user is driving.
internal sealed class EffectPreview
{
    private readonly object _lock = new();
    private PreviewEffect _effect;
    private long _startedAt;
    private double _length;

    // The running test, for display.
    public (PreviewEffect Effect, double SecondsLeft, float Progress) GetActive(long now)
    {
        lock (_lock)
        {
            double left = _length - (now - _startedAt) / (double)Stopwatch.Frequency;
            return _effect == PreviewEffect.None || left <= 0 ? default : (_effect, left, (float)(1 - left / _length));
        }
    }

    // The lights test takes as long as the number of lights needs.
    public void Start(PreviewEffect effect, long now, int lights = 1)
    {
        lock (_lock)
        {
            _effect = effect;
            _startedAt = now;
            _length = effect switch
            {
                PreviewEffect.VanillaVibration => 1.5,
                PreviewEffect.FocusedVibration => GripVibration.TestSeconds,
                PreviewEffect.ImmersiveVibration => ImmersiveVibration.TestSeconds,
                PreviewEffect.Lights => 2 * lights,
                _ => 10
            };
        }
    }

    public void Stop()
    {
        lock (_lock) _effect = PreviewEffect.None;
    }

    // Progress runs from 0 to 1 over the length of the test.
    public (PreviewEffect Effect, float Progress) Update(long now, DrivingState driving)
    {
        lock (_lock)
        {
            if (_effect == PreviewEffect.None)
                return default;
            // A test can start just after the output thread took its timestamp.
            double seconds = Math.Max(0, (now - _startedAt) / (double)Stopwatch.Frequency);
            if (driving == DrivingState.Driving || seconds >= _length)
            {
                _effect = PreviewEffect.None;
                return default;
            }
            return (_effect, (float)(seconds / _length));
        }
    }
}
