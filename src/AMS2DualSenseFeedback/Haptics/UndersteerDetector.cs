using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Decides when the front tyres are at their limit, so more steering no longer helps. AMS 2
// gives no slip per tyre: this compares how much the car turns with how much this car
// normally turns for the same steering, or a typical car until it has learned that.
internal sealed class UndersteerDetector
{
    private const double StaleSeconds = 0.120;
    private const double FrameSeconds = 0.015;
    private const double SteeringSmoothSeconds = 0.060;
    // Generic distances. The rear one matches KinematicSlipWall.
    private const float Wheelbase = 2.6f, RearLever = 1.30f;
    private const float G = 9.81f;

    private const float MinSpeed = 35f; // km/h
    // In a spin the car hardly moves forwards, and dividing by that means nothing.
    private const float MinForward = 8f; // m/s
    private const float MinSteering = 0.035f;
    // Excess and front slip angle, where 1 is the tyre type's assumed limit. The angle keeps
    // countersteer and changes of direction out: the car turns less than steered there too,
    // but with the front tyres well below their limit.
    private const float EngageExcess = 0.40f, ReleaseExcess = 0.30f, FullExcess = 0.65f;
    private const float EngageAngle = 1.15f, ReleaseAngle = 1.0f;
    private const double PersistSeconds = 0.100, MinHoldSeconds = 0.100;
    // One update adds at most a ~64 Hz frame, so a stalled packet cannot engage on its own.
    private const double MaxPersistCredit = 0.020;
    // While yaw still grows this much, the car is only following the steering with its usual delay.
    private const double GrowthSeconds = 0.100;
    private const float MaxGrowth = 0.05f;
    // A front wheel on a kerb makes the car turn less for a moment, whatever the driver does.
    private const double KerbSeconds = 0.200;
    // Front tyres spinning under power push the car wide, so it seems to need more steering.
    private const float MaxFrontSpin = 0.03f;

    private readonly SteeringRatio _ratio = new();
    private readonly Queue<(double Time, float Yaw)> _yaws = new();
    private SlipPrior _prior;
    private bool _started;
    private double _lastTime;
    private double _lastFrame;
    private float _steering;
    private double _aboveSeconds;
    private double _engagedAt;
    private double _kerbUntil;

    public UndersteerDetector(SlipPrior prior) => Reset(prior);

    public bool Active { get; private set; }
    // How far the car is from turning as steered, where 1 is the tyre type's assumed limit angle.
    public float Excess { get; private set; }
    // From 0, where the warning starts, to 1.
    public float Severity => Math.Clamp((Excess - EngageExcess) / (FullExcess - EngageExcess), 0f, 1f);
    // What the car's steering was learned to be, or the default until then.
    public float C1 => _ratio.C1;
    public float C2 => _ratio.C2;

    public void Reset(SlipPrior prior)
    {
        _prior = prior;
        _ratio.Reset();
        _started = false;
        _lastFrame = _kerbUntil = double.NegativeInfinity;
        Release();
        Excess = 0f;
    }

    public bool ActiveAt(double time)
        => Active && time >= _lastTime && time - _lastTime <= StaleSeconds;

    public void Update(TelemetrySnapshot t, double time, bool brakeWarning, in WheelCalibration wheels)
    {
        bool gap = !_started || time < _lastTime || time - _lastTime > StaleSeconds;
        double dt = gap ? 0 : time - _lastTime;
        if (gap)
        {
            Release();
            _yaws.Clear();
            _steering = t.Steering;
            _lastFrame = _kerbUntil = double.NegativeInfinity;
        }
        _started = true;
        _lastTime = time;
        _steering += (float)(1 - Math.Exp(-dt / SteeringSmoothSeconds)) * (t.Steering - _steering);
        float yaw = t.AngularVelocity.Y;
        _yaws.Enqueue((time, yaw));
        while (time - _yaws.Peek().Time > GrowthSeconds) _yaws.Dequeue();

        if (time - _lastFrame >= FrameSeconds)
        {
            _lastFrame = time;
            if (FrontSpin(t, wheels) < MaxFrontSpin) Learn(t, time);
        }

        (float Excess, float FrontAngle)? reading = Read(t);
        (Excess, float frontAngle) = reading ?? default;
        if (Kerb(t.Terrain.FrontLeft) || Kerb(t.Terrain.FrontRight)) _kerbUntil = time + KerbSeconds;
        // Grass and gravel say nothing about the limit on tarmac. The brake warning says to
        // ease off too, and its steady rumble would fill the gaps between the understeer pulses.
        bool silent = reading is null || brakeWarning || OffTrack(t) || time < _kerbUntil;
        if (Active)
        {
            if (silent || ((Excess < ReleaseExcess || frontAngle < ReleaseAngle) && time - _engagedAt >= MinHoldSeconds))
                Release();
            return;
        }
        float growth = -MathF.Sign(_steering) * (yaw - _yaws.Peek().Yaw) / MathF.Max(MathF.Abs(yaw), 0.05f);
        bool candidate = !silent && Excess >= EngageExcess && frontAngle >= EngageAngle && growth <= MaxGrowth;
        _aboveSeconds = candidate ? _aboveSeconds + Math.Min(dt, MaxPersistCredit) : 0;
        if (_aboveSeconds < PersistSeconds - 0.0005) return;
        Active = true;
        _engagedAt = time;
    }

    // Both relative to the tyre type's limit. Null where they say nothing.
    private (float Excess, float FrontAngle)? Read(TelemetrySnapshot t)
    {
        float forward = -t.LocalVelocity.Z;
        float steering = MathF.Abs(_steering);
        if (t.SpeedMetersPerSecond * 3.6f < MinSpeed || forward < MinForward || steering < MinSteering
            || !FrontOnGround(t)) return null;

        // Turning left is positive yaw but negative steering.
        float direction = -MathF.Sign(_steering);
        float yaw = direction * t.AngularVelocity.Y;
        float scale = Wheelbase / _ratio.C1;
        float under = scale * (steering - _ratio.C1 * yaw / forward);
        // The second part is negative when the rear slides outward.
        float frontAngle = under - direction * MathF.Atan2(t.LocalVelocity.X - RearLever * t.AngularVelocity.Y, forward);
        float excess = under - scale * _ratio.C2 * forward * yaw;
        return (excess / _prior.Alpha, frontAngle / _prior.Alpha);
    }

    // Only calm cornering on a normal surface shows how much steering the car needs. Tight
    // turns in the pit lane read far too low, and with that much steering one outweighs the
    // fast corners of a whole drive.
    private void Learn(TelemetrySnapshot t, double time)
    {
        const uint runoffRoad = 46;
        float speed = MathF.Abs(t.LocalVelocity.Z), yaw = MathF.Abs(t.AngularVelocity.Y);
        float lateral = speed * yaw / G;
        if (t.PitMode != Ams2PitMode.None || t.SpeedMetersPerSecond * 3.6f < 30f || t.Brake >= 0.03f || lateral is <= 0.18f or >= 0.55f || yaw < 0.05f
            || _steering * t.AngularVelocity.Y >= 0f || MathF.Abs(t.Steering - _steering) >= 0.02f
            || MathF.Abs(MathF.Atan2(t.LocalVelocity.X - RearLever * t.AngularVelocity.Y, speed)) >= 0.025f
            || !FrontOnGround(t) || OffTrack(t)
            || (_prior != SlipPrior.Dirt && (t.Terrain.FrontLeft == runoffRoad || t.Terrain.FrontRight == runoffRoad)))
            return;
        _ratio.Add(time, MathF.Abs(_steering), yaw, speed, left: t.AngularVelocity.Y > 0f);
    }

    private void Release()
    {
        Active = false;
        _aboveSeconds = 0;
    }

    // How much faster the faster front tyre turns than the car moves. 0 until the wheel sizes are known.
    private static float FrontSpin(TelemetrySnapshot t, in WheelCalibration wheels)
    {
        if (!wheels.Ready) return 0f;
        float forward = MathF.Abs(t.LocalVelocity.Z), turn = wheels.HalfTrack * t.AngularVelocity.Y;
        return MathF.Max(Spin(forward + turn, t.TyreRps.FrontLeft, wheels.Scale.FrontLeft),
            Spin(forward - turn, t.TyreRps.FrontRight, wheels.Scale.FrontRight));

        static float Spin(float ground, float rps, float scale) => (MathF.Abs(rps) * scale - ground) / MathF.Max(ground, 5f);
    }

    private static bool FrontOnGround(TelemetrySnapshot t)
    {
        const uint onGround = 1 << 2;
        return (t.TyreFlags.FrontLeft & t.TyreFlags.FrontRight & onGround) != 0;
    }

    // Dirt tyres are made for these surfaces.
    private bool OffTrack(TelemetrySnapshot t)
        => _prior != SlipPrior.Dirt && (Loose(t.Terrain.FrontLeft) || Loose(t.Terrain.FrontRight));

    // Rumble strips and drains.
    private static bool Kerb(uint terrain) => terrain is 10 or 11 or 25 or 40 or 41;

    // Grass, gravel, sand and dirt, as numbered in AMS 2's SharedMemory.h.
    public static bool Loose(uint terrain)
        => terrain is (>= 6 and <= 9) or (>= 15 and <= 18) or 22 or 24 or 27 or 28 or 42 or 43;
}
