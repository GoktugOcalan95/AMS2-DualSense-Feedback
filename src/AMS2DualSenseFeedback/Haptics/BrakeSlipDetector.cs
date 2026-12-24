using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal enum BrakeSlipMode
{
    // Without ABS: a wheel starts to lock.
    Lockup,
    // With ABS: it works while the car is steered, so the brake takes the grip
    // the front tyres need to turn. In a straight line ABS costs nothing.
    AbsTurning
}

// Decides when easing off the brake would make the car faster or easier to turn.
// The thresholds were chosen by replaying eight recorded cars.
internal sealed class BrakeSlipDetector
{
    private const double StaleSeconds = 0.120;
    private const float MinBrake = 0.15f;
    private const float EngageSpeed = 25f, ReleaseSpeed = 20f; // km/h
    // One update adds at most a ~64 Hz frame, so a lone spike after a stalled
    // packet cannot engage on its own.
    private const double MaxPersistCredit = 0.020;
    private const double MinHoldSeconds = 0.100;
    private const double GapSeconds = 0.024;

    private const float EngageSlip = 0.18f, ReleaseSlip = 0.12f, FullSlip = 0.60f;
    private const double LockupPersistSeconds = 0.030;
    private const double DownshiftBlankSeconds = 0.160;
    private const float LiftRelease = 0.15f;
    // After a lift-release, slip that still grows past this factor brings the
    // warning back: the lift was not enough.
    private const float RegrowFactor = 1.15f;

    private const float TurnBrake = 0.25f;
    private const float EngageSteering = 0.10f, ReleaseSteering = 0.07f, FullSteering = 0.35f;
    private const double TurnPersistSeconds = 0.060;
    // Bridges the gaps between ABS pulses, which are 7-36 ms.
    private const double AbsBridgeSeconds = 0.080;

    private bool _absSeen;
    private bool _started;
    private double _lastTime;
    private double _aboveSeconds;
    private double _engagedAt;
    private double _quietSince;
    private double _absUntil;
    private int _lastForwardGear;
    private double _blankUntil;
    private float _peakBrake;
    private readonly SlipHistory _slipHistory = new();
    private bool _liftLatched;
    private float _liftBrake;
    private float _liftSlip;

    public BrakeSlipDetector() => Reset();

    public bool Active { get; private set; }
    public BrakeSlipMode Mode { get; private set; }
    // How much a warning matters, from 0 to 1. ABS holds the slip steady, so there it
    // is the steering: the more the car has to turn, the more the brake costs.
    public float Severity { get; private set; }
    // 0 is rolling freely, 1 is locked.
    public float FrontSlip { get; private set; }
    public float RearSlip { get; private set; }

    // For a new car or session.
    public void Reset()
    {
        _absSeen = false;
        _started = false;
        ClearDetection();
    }

    public bool ActiveAt(double time)
        => Active && time >= _lastTime && time - _lastTime <= StaleSeconds;

    // Call once per new telemetry update.
    public void Update(TelemetrySnapshot t, double time, in WheelCalibration wheels)
    {
        // -1 means the game doesn't say, for example with ABS from the driving
        // assists. ABS then counts from the first time it works. 0 is switched off.
        _absSeen |= t.AntiLockActive;
        BrakeSlipMode mode = t.AntiLockSetting > 0 || (t.AntiLockSetting < 0 && _absSeen)
            ? BrakeSlipMode.AbsTurning : BrakeSlipMode.Lockup;
        bool gap = !_started || time < _lastTime || time - _lastTime > StaleSeconds;
        if (gap || mode != Mode)
            ClearDetection();
        double dt = gap ? 0 : Math.Min(time - _lastTime, MaxPersistCredit);
        _started = true;
        _lastTime = time;
        Mode = mode;
        (FrontSlip, RearSlip) = wheels.Ready ? AxleSlip(t, wheels) : default;

        Severity = mode == BrakeSlipMode.AbsTurning
            ? Between(EngageSteering, FullSteering, MathF.Abs(t.Steering))
            : Between(EngageSlip, FullSlip, MathF.Max(FrontSlip, RearSlip));

        float speed = MathF.Abs(t.SpeedMetersPerSecond) * 3.6f;
        if (mode == BrakeSlipMode.AbsTurning) UpdateAbsTurning(t, time, dt, speed);
        else UpdateLockup(t, time, dt, speed);
    }

    private void UpdateAbsTurning(TelemetrySnapshot t, double time, double dt, float speed)
    {
        if (t.AntiLockActive) _absUntil = time + AbsBridgeSeconds;
        bool abs = time < _absUntil;
        // What the driver asks for, not how the car turns: understeer hides that.
        float steering = MathF.Abs(t.Steering);
        if (!Active)
            Engage(abs && steering >= EngageSteering && t.Brake >= TurnBrake && speed >= EngageSpeed,
                TurnPersistSeconds, time, dt);
        else if (t.Brake < MinBrake || speed < ReleaseSpeed || steering < ReleaseSteering)
            Release();
        else
            ReleaseWhenQuiet(quiet: !abs, time);
    }

    private void UpdateLockup(TelemetrySnapshot t, double time, double dt, float speed)
    {
        float slip = MathF.Max(FrontSlip, RearSlip);
        // A downshift drags the rear wheels like a lock does: blank new rear
        // warnings only, never an active one.
        if (t.Gear >= 1)
        {
            if (t.Gear < _lastForwardGear) _blankUntil = time + DownshiftBlankSeconds;
            _lastForwardGear = t.Gear;
        }
        else if (t.Gear < 0)
            _lastForwardGear = 0;

        if (_liftLatched)
        {
            // Measure the re-application from the deepest lift, not the first.
            _liftBrake = MathF.Min(_liftBrake, t.Brake);
            if (slip < EngageSlip || t.Brake > _liftBrake + LiftRelease || slip > _liftSlip * RegrowFactor)
                _liftLatched = false;
        }

        if (!Active)
        {
            float onset = time < _blankUntil ? FrontSlip : slip;
            Engage(onset >= EngageSlip && !_liftLatched && t.Brake >= MinBrake && speed >= EngageSpeed,
                LockupPersistSeconds, time, dt);
            _peakBrake = t.Brake;
        }
        else
        {
            // Easing off ends the warning at once, as long as it helps.
            _peakBrake = MathF.Max(_peakBrake, t.Brake);
            bool lifted = t.Brake < _peakBrake - LiftRelease && (slip < _slipHistory.Before(time) || slip < EngageSlip);
            if (lifted || t.Brake < MinBrake || speed < ReleaseSpeed)
            {
                Release();
                // Otherwise a slowly decaying lock would start it again.
                _liftLatched = lifted;
                _liftBrake = t.Brake;
                _liftSlip = slip;
            }
            else
                ReleaseWhenQuiet(quiet: slip < ReleaseSlip, time);
        }
        _slipHistory.Add(time, slip);
    }

    private void Engage(bool candidate, double persistSeconds, double time, double dt)
    {
        _aboveSeconds = candidate ? _aboveSeconds + dt : 0;
        if (_aboveSeconds < persistSeconds - 0.0005) return;
        Active = true;
        _engagedAt = time;
        _quietSince = double.NaN;
        _aboveSeconds = 0;
    }

    private void ReleaseWhenQuiet(bool quiet, double time)
    {
        if (!quiet)
        {
            _quietSince = double.NaN;
            return;
        }
        if (double.IsNaN(_quietSince)) _quietSince = time;
        if (time - _engagedAt >= MinHoldSeconds && time - _quietSince >= GapSeconds)
            Release();
    }

    private void Release()
    {
        Active = false;
        _aboveSeconds = 0;
    }

    private static float Between(float start, float full, float value)
        => Math.Clamp((value - start) / (full - start), 0f, 1f);

    private static (float Front, float Rear) AxleSlip(TelemetrySnapshot t, in WheelCalibration wheels)
    {
        float forward = MathF.Abs(t.LocalVelocity.Z);
        float left = forward + wheels.HalfTrack * t.AngularVelocity.Y;
        float right = forward - wheels.HalfTrack * t.AngularVelocity.Y;
        float frontLeft = Slip(left, t.TyreRps.FrontLeft, wheels.Scale.FrontLeft, t.TyreFlags.FrontLeft);
        float frontRight = Slip(right, t.TyreRps.FrontRight, wheels.Scale.FrontRight, t.TyreFlags.FrontRight);
        float rear = MathF.Max(
            Slip(left, t.TyreRps.RearLeft, wheels.Scale.RearLeft, t.TyreFlags.RearLeft),
            Slip(right, t.TyreRps.RearRight, wheels.Scale.RearRight, t.TyreFlags.RearRight));

        // One light front wheel on a kerb or bump while braking straight says
        // little about the car: lean on the planted one.
        float low = MathF.Min(frontLeft, frontRight), high = MathF.Max(frontLeft, frontRight);
        bool kerb = MathF.Abs(t.Steering) < 0.08f && low < 0.03f && high - low > 0.10f;
        return (kerb ? 0.35f * high + 0.65f * low : high, rear);
    }

    // How much slower the wheel turns than the ground passes. A wheel in the air counts as rolling.
    private static float Slip(float ground, float rps, float scale, uint flags)
    {
        const uint onGround = 1 << 2;
        float slip = (ground - MathF.Abs(rps) * scale) / MathF.Max(ground, 5f);
        return (flags & onGround) != 0 && float.IsFinite(slip) ? MathF.Max(0f, slip) : 0f;
    }

    private void ClearDetection()
    {
        Release();
        FrontSlip = RearSlip = 0f;
        _quietSince = double.NaN;
        _absUntil = _blankUntil = double.NegativeInfinity;
        _lastForwardGear = 0;
        _slipHistory.Clear();
        _liftLatched = false;
    }
}
