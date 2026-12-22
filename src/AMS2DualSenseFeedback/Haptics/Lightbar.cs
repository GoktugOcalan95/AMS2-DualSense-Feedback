using System.Diagnostics;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal readonly record struct LightColor(byte Red, byte Green, byte Blue);

internal sealed class Lightbar
{
    // Shares of the car's maximum RPM.
    public const float ApproachingAt = 0.82f, HighAt = 0.90f, ShiftAt = 0.96f;
    public static readonly LightColor Approaching = new(255, 220, 0);
    public static readonly LightColor High = new(255, 0, 0);
    public static readonly LightColor Shift = new(0, 90, 255);
    public static readonly LightColor Tc = new(0, 0, 255);
    public static readonly LightColor Abs = new(255, 0, 0);

    // A stage ends this far below where it starts, so it doesn't flicker there.
    private const float Hysteresis = 0.01f;
    private const double FlashesPerSecond = 6;
    // Keeps a very short TC cut or ABS pulse visible.
    private static readonly long HoldTicks = (long)(0.150 * Stopwatch.Frequency);

    private int _stage;
    private long _shiftSince;
    private long _tcUntil;
    private long _absUntil;

    // Telemetry is null unless the car is live.
    public LightColor Compute(long now, LightbarMode mode, TelemetrySnapshot? telemetry)
    {
        if (telemetry is null)
        {
            _stage = 0;
            _tcUntil = _absUntil = 0;
            return default;
        }
        if (telemetry.TractionControlActive) _tcUntil = now + HoldTicks;
        if (telemetry.AntiLockActive) _absUntil = now + HoldTicks;
        LightColor rpm = Rpm(now, telemetry);

        if (mode == LightbarMode.Rpm)
            return rpm;
        if (mode is LightbarMode.Abs or LightbarMode.TcAndAbs && now < _absUntil)
            return Abs;
        return mode is LightbarMode.Tc or LightbarMode.TcAndAbs && now < _tcUntil ? Tc : default;
    }

    // Shows every colour of the mode in turn.
    public static LightColor Preview(long now, LightbarMode mode, float progress) => mode switch
    {
        LightbarMode.Rpm => progress < 1 / 3f ? Approaching : progress < 2 / 3f ? High : Flash(now),
        LightbarMode.Tc => Tc,
        LightbarMode.Abs => Abs,
        LightbarMode.TcAndAbs => progress < 0.5f ? Tc : Abs,
        _ => default
    };

    private LightColor Rpm(long now, TelemetrySnapshot telemetry)
    {
        float share = telemetry.MaxRpm > 0 ? telemetry.Rpm / telemetry.MaxRpm : 0f;
        int stage = Math.Max(Stage(share), Math.Min(_stage, Stage(share + Hysteresis)));
        // There is no shift to ask for in neutral or reverse.
        if (telemetry.Gear <= 0) stage = Math.Min(stage, 2);
        if (stage == 3 && _stage != 3) _shiftSince = now;
        _stage = stage;
        return stage switch
        {
            1 => Approaching,
            2 => High,
            3 => Flash(now - _shiftSince),
            _ => default
        };
    }

    private static int Stage(float share)
        => share >= ShiftAt ? 3 : share >= HighAt ? 2 : share >= ApproachingAt ? 1 : 0;

    private static LightColor Flash(long ticks)
        => ticks / (double)Stopwatch.Frequency * FlashesPerSecond % 1 < 0.5 ? Shift : default;
}
