using System.Diagnostics;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal readonly record struct LightColor(byte Red, byte Green, byte Blue);

// Picks the colour from the lights that are switched on: shift before ABS before TC.
internal sealed class Lightbar
{
    public static readonly LightColor Shift = new(0, 90, 255);
    public static readonly LightColor Tc = new(255, 220, 0);
    public static readonly LightColor Abs = new(255, 0, 0);

    // Keeps a very short TC cut or ABS pulse visible.
    private static readonly long HoldTicks = (long)(0.150 * Stopwatch.Frequency);

    private long _tcUntil;
    private long _absUntil;

    // Telemetry is null unless the car is live.
    public LightColor Compute(long now, AppSettings settings, TelemetrySnapshot? telemetry, bool timeToShift)
    {
        if (telemetry is null)
        {
            _tcUntil = _absUntil = 0;
            return default;
        }
        if (telemetry.TractionControlActive) _tcUntil = now + HoldTicks;
        if (telemetry.AntiLockActive) _absUntil = now + HoldTicks;

        if (settings.ShiftLight && timeToShift) return Shift;
        if (settings.AbsLight && now < _absUntil) return Abs;
        return settings.TcLight && now < _tcUntil ? Tc : default;
    }
}
