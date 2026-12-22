using System.Diagnostics;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Haptics;

// Scales the game's own rumble and silences it while it is faint.
internal sealed class GameVibration
{
    private const float ReleaseSeconds = 0.150f;
    private float _level;
    private long _lastAt;

    // Motor levels are 0-1.
    public (float Large, float Small) Process(long now, float large, float small, AppSettings settings)
    {
        float scale = settings.GameVibrationPercent / 100f;
        large = Math.Clamp(large * scale, 0f, 1f);
        small = Math.Clamp(small * scale, 0f, 1f);

        // Peak hold, so a pulsing texture isn't chopped between its peaks.
        float elapsed = (float)(now - _lastAt) / Stopwatch.Frequency;
        _lastAt = now;
        float peak = MathF.Max(large, small);
        _level = MathF.Max(peak, peak + (_level - peak) * MathF.Exp(-elapsed / ReleaseSeconds));

        float threshold = (float)settings.QuietThresholdPercent / 100f;
        if (threshold <= 0f)
            return (large, small);
        float gate = SmoothStep(threshold, threshold * 1.5f, _level);
        return (large * gate, small * gate);
    }

    private static float SmoothStep(float start, float end, float value)
    {
        float t = Math.Clamp((value - start) / (end - start), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
