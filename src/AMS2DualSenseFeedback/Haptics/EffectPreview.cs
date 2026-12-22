using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal enum PreviewEffect
{
    None, BrakeResistance, ThrottleResistance, SlipFeedback, GameVibration, QuietThreshold,
    ShiftLight, TcLight, AbsLight
}

// A timed test of one effect, started from another thread and played by the
// output thread. It never starts, and always stops, while the user is driving.
internal sealed class EffectPreview
{
    private readonly object _lock = new();
    private PreviewEffect _effect;
    private long _startedAt;

    // The running test, for display.
    public (PreviewEffect Effect, double SecondsLeft) GetActive(long now)
    {
        lock (_lock)
        {
            double left = Seconds(_effect) - (now - _startedAt) / (double)Stopwatch.Frequency;
            return _effect == PreviewEffect.None || left <= 0 ? default : (_effect, left);
        }
    }

    public void Start(PreviewEffect effect, long now)
    {
        lock (_lock)
        {
            _effect = effect;
            _startedAt = now;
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
            double length = Seconds(_effect);
            if (driving == DrivingState.Driving || seconds >= length)
            {
                _effect = PreviewEffect.None;
                return default;
            }
            return (_effect, (float)(seconds / length));
        }
    }

    private static double Seconds(PreviewEffect effect) => effect switch
    {
        PreviewEffect.GameVibration => 1.5,
        PreviewEffect.QuietThreshold => 2.5,
        PreviewEffect.ShiftLight or PreviewEffect.TcLight or PreviewEffect.AbsLight => 2,
        _ => 10
    };
}
