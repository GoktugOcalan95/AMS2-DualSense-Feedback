using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Decides when to ask for an upshift: just before the RPM where the next gear
// starts pulling at least as hard. It learns that point for each gear from the
// engine's full-throttle torque and the gear ratios. RPM is handled as a share of
// the car's maximum.
internal sealed class ShiftLight
{
    // Until a gear is learned.
    private const float DefaultPoint = 0.96f;
    // The engine cuts out at its maximum RPM, which the reported torque doesn't show.
    private const float LatestPoint = 0.985f;
    // An engine that still pulls harder here should be revved to the latest point.
    private const float TopSeen = 0.97f;

    // Time to react, turned into RPM by how fast it climbs. The limit is for wheelspin.
    private const float LeadSeconds = 0.3f, MaxLead = 0.04f;
    private const float ClimbSmoothingSeconds = 0.12f;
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

    // Torque in steps of 1% of maximum RPM, and engine RPM per wheel speed by gear.
    private readonly Average[] _torque = new Average[110];
    private readonly Average[] _ratio = new Average[16];
    private string _car = "";
    private float _maxRpm;

    private TelemetrySnapshot? _previous;
    private int _gear;
    private long _gearSince;
    private float _climb;
    private bool _lit;

    // The learned shift point of the current gear, if there is one.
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
            _climb = 0;
            _lit = false;
        }
        else if (Seconds(t.ObservedTimestamp - previous.ObservedTimestamp) is > 0 and var elapsed)
        {
            float climb = (t.Rpm - previous.Rpm) / t.MaxRpm / elapsed;
            _climb += (climb - _climb) * Math.Min(1f, elapsed / ClimbSmoothingSeconds);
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
        ShiftRpm = learned * t.MaxRpm;
        float point = learned ?? DefaultPoint;
        float rpm = t.Rpm / t.MaxRpm;
        if (_lit)
            return rpm >= point - Release && t.UnfilteredThrottle >= ThrottleEnd;

        float lead = learned is null ? 0f : Math.Clamp(_climb * LeadSeconds, 0f, MaxLead);
        return rpm + lead >= point && t.UnfilteredThrottle >= ThrottleStart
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
        }

        // Only undisturbed full throttle: no TC, clutch, brake or pit limiter.
        if (t.Gear <= 0 || t.Gear >= _ratio.Length || t.UnfilteredThrottle < 0.98f || t.Throttle < 0.98f
            || t.TractionControlActive || t.Clutch > 0.02f || t.Brake > 0.02f || t.PitMode != Ams2PitMode.None
            || t.SpeedMetersPerSecond < 5.5f || Seconds(t.ObservedTimestamp - _gearSince) < SettleSeconds)
            return;

        int step = (int)(t.Rpm / t.MaxRpm * 100f);
        if (step < _torque.Length) _torque[step].Add(t.EngineTorque);
        float wheels = Math.Abs(drivetrain == Drivetrain.Front
            ? t.TyreRps.FrontLeft + t.TyreRps.FrontRight
            : t.TyreRps.RearLeft + t.TyreRps.RearRight) / 2f;
        if (wheels > 10f) _ratio[t.Gear].Add(t.Rpm / wheels);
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
                return best is { } point ? Math.Min(point, LatestPoint) : rpm >= TopSeen ? LatestPoint : null;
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
