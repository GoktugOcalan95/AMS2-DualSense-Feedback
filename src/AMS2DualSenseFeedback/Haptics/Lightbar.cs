using System.Diagnostics;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal readonly record struct LightColor(byte Red, byte Green, byte Blue);

internal enum LightKind { ShiftUp, Tc, Abs }

// Picks the colour from the lights that are switched on: shift before ABS before TC.
internal sealed class Lightbar
{
    public static readonly LightColor Shift = new(0, 90, 255);
    public static readonly LightColor Tc = new(255, 220, 0);
    public static readonly LightColor Abs = new(255, 0, 0);
    // Temporary, for the first drives with understeer: shows each warning, to judge by eye
    // whether it belongs there, whatever lights are switched on.
    public static readonly LightColor Understeer = new(255, 0, 255);

    // Keeps a very short TC cut or ABS pulse visible.
    private static readonly long HoldTicks = (long)(0.150 * Stopwatch.Frequency);

    public static LightColor Color(LightKind light) => light switch
    {
        LightKind.ShiftUp => Shift,
        LightKind.Tc => Tc,
        _ => Abs
    };

    // The lights that are switched on.
    public static LightKind[] Chosen(AppSettings settings) =>
    [
        .. settings.ShiftLight ? [LightKind.ShiftUp] : Array.Empty<LightKind>(),
        .. settings.TcLight ? [LightKind.Tc] : Array.Empty<LightKind>(),
        .. settings.AbsLight ? [LightKind.Abs] : Array.Empty<LightKind>()
    ];

    // The test shows each chosen light in turn. Progress runs from 0 to 1.
    public static LightKind? InTest(AppSettings settings, float progress)
    {
        LightKind[] chosen = Chosen(settings);
        return chosen.Length == 0 ? null : chosen[Math.Min((int)(progress * chosen.Length), chosen.Length - 1)];
    }

    private long _tcUntil;
    private long _absUntil;

    // Telemetry is null unless the car is live.
    public LightColor Compute(long now, AppSettings settings, TelemetrySnapshot? telemetry, bool timeToShift, bool understeer)
    {
        if (telemetry is null)
        {
            _tcUntil = _absUntil = 0;
            return default;
        }
        if (telemetry.TractionControlActive) _tcUntil = now + HoldTicks;
        if (telemetry.AntiLockActive) _absUntil = now + HoldTicks;

        if (understeer) return Understeer;
        if (settings.ShiftLight && timeToShift) return Shift;
        if (settings.AbsLight && now < _absUntil) return Abs;
        return settings.TcLight && now < _tcUntil ? Tc : default;
    }
}
