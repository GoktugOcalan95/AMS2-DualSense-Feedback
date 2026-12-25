using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Decides when to ask for an upshift: at the RPM where the next gear
// starts pulling at least as hard. It learns that point for each gear from the
// engine's full-throttle torque and the gear ratios. RPM is handled as a share of
// the car's maximum.
internal sealed class ShiftLight
{
    // Until a gear is learned.
    private const float DefaultPoint = 0.97f;
    // The engine cuts out at its maximum RPM, which the reported torque doesn't show.
    private const float LatestPoint = 0.99f;
    // The light comes at least this long before the engine cuts out, as the driver
    // needs 0.25-0.3 s to react. Matters in low gears, where the RPM climbs fast.
    private const float ReactionSeconds = 0.25f;
    // Elsewhere being late costs little, so the light leads the best point only slightly.
    private const float LeadSeconds = 0.1f;
    // An engine that still pulls harder here should be revved to the limiter.
    private const float TopSeen = 0.97f;

    // Once lit it stays on this far below the point, so it doesn't flicker when the
    // RPM hovers or the wheels spin.
    private const float Release = 0.06f;
    // It needs the pedal at least half down, so it doesn't ask for a higher gear
    // while braking, and it goes out on a clear lift.
    private const float ThrottleStart = 0.5f, ThrottleEnd = 0.3f;
    // During a shift AMS 2 can report neutral, or a wrong gear for one update, and
    // the RPM can still be high just after it.
    private const float AfterShiftSeconds = 0.150f;

    // Torque takes a moment to settle after a shift.
    private const float SettleSeconds = 0.25f;
    private const int TorqueSamples = 15, RatioSamples = 60, MemorySamples = 300;

    // Torque in steps of 1% of maximum RPM, engine RPM per wheel speed by gear, and
    // how fast the RPM climbs near the top of each gear (share of itself per second).
    private readonly Average[] _torque = new Average[110];
    private readonly Average[] _ratio = new Average[16];
    private readonly Average[] _climb = new Average[16];
    private string _car = "";
    private float _maxRpm;

    private TelemetrySnapshot? _previous;
    private int _gear;
    private long _gearSince;
    private bool _lit;

    // Where the light comes on in the current gear, once that is learned.
    public float? ShiftRpm { get; private set; }

    // Telemetry is null unless the car is live. Keeps learning while the light is
    // switched off.
    public bool Update(TelemetrySnapshot? telemetry, Drivetrain drivetrain)
    {
        if (telemetry == _previous) return _lit;
        TelemetrySnapshot? previous = _previous;
        _previous = telemetry;
        if (telemetry is not { MaxRpm: > 0 } t)
        {
            _gear = 0;
            _lit = false;
            ShiftRpm = null;
            return false;
        }

        if (t.Gear != _gear || previous is null)
        {
            _gear = t.Gear;
            _gearSince = t.ObservedTimestamp;
            _lit = false;
        }

        Learn(t, drivetrain);
        return _lit = TimeToShift(t);
    }

    private bool TimeToShift(TelemetrySnapshot t)
    {
        ShiftRpm = null;
        // There is no higher gear to ask for in top gear.
        if (t.Gear <= 0 || t.GearCount > 0 && t.Gear >= t.GearCount)
            return false;

        float? learned = BestPoint(t.Gear);
        float climb = t.Gear < _climb.Length && _climb[t.Gear].Count >= RatioSamples ? _climb[t.Gear].Value : 0f;
        float point = learned - climb * LeadSeconds ?? DefaultPoint;
        point = Math.Min(point, Math.Min(LatestPoint, 1f - climb * ReactionSeconds));
        ShiftRpm = learned is null ? null : point * t.MaxRpm;
        float rpm = t.Rpm / t.MaxRpm;
        if (_lit)
            return rpm >= point - Release && t.UnfilteredThrottle >= ThrottleEnd;

        return rpm >= point && t.UnfilteredThrottle >= ThrottleStart
            && Seconds(t.ObservedTimestamp - _gearSince) >= AfterShiftSeconds;
    }

    private void Learn(TelemetrySnapshot t, Drivetrain drivetrain)
    {
        // The name is blank for a moment while a session loads or unloads.
        if (t.Session.CarName.Length != 0 && (t.Session.CarName != _car || t.MaxRpm != _maxRpm))
        {
            _car = t.Session.CarName;
            _maxRpm = t.MaxRpm;
            Array.Clear(_torque);
            Array.Clear(_ratio);
            Array.Clear(_climb);
        }

        // Only undisturbed full throttle: no TC, clutch, brake or pit limiter.
        if (t.Gear <= 0 || t.Gear >= _ratio.Length || t.UnfilteredThrottle < 0.98f || t.Throttle < 0.98f
            || t.TractionControlActive || t.Clutch > 0.02f || t.Brake > 0.02f || t.PitMode != Ams2PitMode.None
            || t.SpeedMetersPerSecond < 5.5f || Seconds(t.ObservedTimestamp - _gearSince) < SettleSeconds)
            return;

        int step = (int)(t.Rpm / t.MaxRpm * 100f);
        if (step >= 0 && step < _torque.Length) _torque[step].Add(t.EngineTorque);
        float wheels = Math.Abs(drivetrain == Drivetrain.Front
            ? t.TyreRps.FrontLeft + t.TyreRps.FrontRight
            : t.TyreRps.RearLeft + t.TyreRps.RearRight) / 2f;
        if (wheels > 10f) _ratio[t.Gear].Add(t.Rpm / wheels);
        // In one gear the RPM climbs as the car speeds up. Forward is -Z.
        if (step is >= 90 and < 99) _climb[t.Gear].Add(-t.LocalAcceleration.Z / t.SpeedMetersPerSecond);
    }

    // At one road speed, the gear with more engine power pulls harder. Searches down
    // from the top, because a turbo can briefly make extra torque at low RPM.
    private float? BestPoint(int gear)
    {
        if (gear + 1 >= _ratio.Length || _ratio[gear].Count < RatioSamples || _ratio[gear + 1].Count < RatioSamples)
            return null;
        float drop = _ratio[gear + 1].Value / _ratio[gear].Value;
        float? best = null;
        for (int halfPercent = 206; halfPercent >= 100; halfPercent--)
        {
            float rpm = halfPercent / 200f;
            if (Power(rpm) is not { } here || Power(rpm * drop) is not { } next)
                continue;
            if (here > next)
                return best ?? (rpm >= TopSeen ? 1f : null);
            best = rpm;
        }
        return null;
    }

    // Relative full-throttle power, or null where the engine hasn't been heard enough.
    private float? Power(float rpm)
    {
        float position = rpm * 100f - 0.5f;
        int step = (int)position;
        if (step < 0 || step + 1 >= _torque.Length
            || _torque[step].Count < TorqueSamples || _torque[step + 1].Count < TorqueSamples)
            return null;
        float torque = _torque[step].Value + (_torque[step + 1].Value - _torque[step].Value) * (position - step);
        return torque * rpm;
    }

    private static float Seconds(long ticks) => (float)(ticks / (double)Stopwatch.Frequency);

    // An average that slowly forgets, so it follows a changed setup.
    private struct Average
    {
        public int Count;
        public float Value;

        public void Add(float value)
        {
            Count = Math.Min(Count + 1, MemorySamples);
            Value += (value - Value) / Count;
        }
    }
}
