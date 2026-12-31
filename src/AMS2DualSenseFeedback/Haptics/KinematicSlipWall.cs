using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Units: speed km/h, velocity m/s, yaw rad/s, LongitudinalG in G. Gear is
// -1 reverse, 0 neutral, 1+ forward. Wheel speed may be in any unit or sign:
// every wheel learns its own |v / omega| scale. Gas is what the engine gets. Pedal is the
// same without TC's cuts, so they don't look like the driver lifting. Misleading wheels say
// nothing about their size or which are driven: in the pit lane the game makes up their speed, and
// grass and gravel drag them.
internal readonly record struct SlipWallInput(
    float SpeedKmh,
    float VelocityX,
    float VelocityZ,
    float YawRate,
    float LongitudinalG,
    float OmegaFl,
    float OmegaFr,
    float OmegaRl,
    float OmegaRr,
    float Gas,
    float Pedal,
    float Brake,
    int Gear,
    bool MisleadingWheels = false);

// What the wheel speeds mean in m/s: a scale for each wheel, and half the track
// width with the sign of the sim's yaw. Not ready until every wheel has a scale.
internal readonly record struct WheelCalibration(bool Ready, Wheels<float> Scale, float HalfTrack);

internal enum Drivetrain
{
    Unknown,
    Rear,
    Front,
    All
}

// Decides when the driven tyres are past their grip limit, from wheel speeds
// and body motion only, so it works with TC on or off.
internal sealed class KinematicSlipWall
{
    // Calibration runs at ~60 Hz, so sample-count windows mean the same thing at
    // any packet rate.
    private const double FrameSeconds = 0.015;
    private const double StaleSeconds = 0.120;
    public const float EngageSlip = 1.35f;
    private const float ReleaseSlip = 0.95f;
    private const float PersistSeconds = 0.030f;
    // Each sample credits at most one ~64 Hz frame toward persistence, so a
    // lone spike after a stalled packet cannot engage on its own.
    private const float MaxPersistCredit = 0.020f;
    private const double MinHoldSeconds = 0.100;
    private const double GapSeconds = 0.024;
    private const double ShiftBlankSeconds = 0.160;
    private const float LiftRelease = 0.15f;
    // After a lift-release, a slide that keeps growing past this factor of
    // its release slip brings the wall back: the lift was not enough.
    private const float RegrowFactor = 1.15f;
    private const float OnsetSlipFloor = 0.03f;
    // Generic CG-to-rear-axle distance; the sign matches AMS 2's axes.
    private const float RearLever = 1.30f;
    // The slip angle says little at walking pace, so below this only wheelspin counts.
    private const float AngleSpeed = 20f; // km/h
    // Digging in on grass or gravel: the wheels spin on little throttle, and keep spinning
    // after a small lift.
    private const float StuckSpeed = 40f; // km/h
    private const float StuckSlip = 0.30f;
    private const float MinGas = 0.25f, MinGasStuck = 0.10f;
    private const float RearSlideSpeed = 30f; // km/h
    private const float PriorWeight = 5f;
    // Single slides differ by a factor of two, so the first few give a worse limit than the prior.
    private const int SlidesToLearn = 15;

    private const int EnvelopeSize = 300;
    private const int EnvelopePrimeSamples = 15;
    private const int TrackSize = 80;
    private const int DriveSize = 20;
    private const int ObservationSize = 64;
    private const int HistorySize = 4;
    private const int RelearnSamples = 20;

    // A locked wheel needs a moment after braking to turn at the car's speed again.
    private const double AfterBrakeSeconds = 0.3;
    // Sideways, the wheels turn slower than the car moves.
    private const float MaxSideways = 0.05f; // rad
    // A wheel still spinning in a gear change, or dragged by engine braking, isn't driven but
    // doesn't roll freely either. It shows in its speed changing against the car's.
    private const float MaxRatioChange = 0.1f; // per second

    private readonly float[] _ema = new float[4];
    private readonly float[] _envelopeScale = new float[4];
    private readonly int[] _zeroTorqueSamples = new int[4];
    private readonly float[] _lastRatio = new float[4];
    private readonly float[] _rejectedRatio = new float[4];
    private readonly int[] _rejectedCount = new int[4];
    private readonly float[][] _envelope = [new float[EnvelopeSize], new float[EnvelopeSize], new float[EnvelopeSize], new float[EnvelopeSize]];
    private readonly int[] _envelopeCount = new int[4];
    private readonly int[] _envelopeNext = new int[4];
    private readonly float[] _scratch = new float[EnvelopeSize];

    private readonly float[] _track = new float[TrackSize];
    private int _trackCount, _trackNext;
    private float _halfTrack;

    private readonly float[] _frontDrive = new float[DriveSize];
    private readonly float[] _rearDrive = new float[DriveSize];
    private int _driveCount;

    private readonly float[] _observations = new float[ObservationSize];
    private int _observationCount, _observationNext;
    private double _lastObservation;
    private float _multiplier = 1f;
    private SlipPrior _prior;

    private readonly double[] _historyTime = new double[HistorySize];
    private readonly float[][] _historyWheel = [new float[HistorySize], new float[HistorySize], new float[HistorySize], new float[HistorySize]];
    private readonly float[] _historyForward = new float[HistorySize];
    private readonly float[] _historySlip = new float[HistorySize];
    private readonly float[] _historyAngle = new float[HistorySize];
    private int _historyCount, _historyNext;
    private double _lastFrame;
    private double _brakedAt;

    private bool _started;
    private double _lastTime;
    private int _lastForwardGear;
    private double _blankUntil;
    private float _aboveSeconds;
    private double _engagedAt;
    private double _quietSince;
    private float _peakPedal;
    private readonly SlipHistory _slipHistory = new();
    private bool _liftLatched;
    private float _liftPedal;
    private float _liftSlip;

    public KinematicSlipWall(SlipPrior prior) => Reset(prior);

    public bool Active { get; private set; }
    public Drivetrain Drivetrain { get; private set; }
    // Combined slip S (1 = at the limit) and the learned slip limit.
    public float CombinedSlip { get; private set; }
    // The rear slip angle alone (1 = at the tyre type's assumed limit), also off the
    // throttle. Not the learned limit: that follows wheelspin, so it moves within a lap and
    // says nothing about the rear tyres of a front-wheel drive car.
    public float RearSlide { get; private set; }
    public float SlipScale => Math.Clamp(_multiplier * _prior.Kappa, 0.04f, 0.30f);

    private float AngleLimit => Math.Clamp(_multiplier * _prior.Alpha, 0.04f, 0.30f);

    public WheelCalibration Calibration
    {
        get
        {
            var scale = new Wheels<float>(EffectiveScale(0), EffectiveScale(1), EffectiveScale(2), EffectiveScale(3));
            return new(scale is { FrontLeft: > 0, FrontRight: > 0, RearLeft: > 0, RearRight: > 0 }, scale, _halfTrack);
        }
    }

    public void Reset(SlipPrior prior)
    {
        _prior = prior;
        Array.Clear(_ema);
        Array.Clear(_envelopeScale);
        Array.Clear(_zeroTorqueSamples);
        Array.Clear(_rejectedCount);
        Array.Clear(_envelopeCount);
        Array.Clear(_envelopeNext);
        _trackCount = _trackNext = 0;
        _halfTrack = 0f;
        _driveCount = 0;
        Drivetrain = Drivetrain.Unknown;
        _observationCount = _observationNext = 0;
        _lastObservation = double.NegativeInfinity;
        _started = false;
        ClearDetection();
        _multiplier = 1f;
    }

    public bool ActiveAt(double time)
        => Active && time >= _lastTime && time - _lastTime <= StaleSeconds;

    // limit scales engage/release (1 = default).
    public bool Update(in SlipWallInput input, double time, float limit = 1f)
    {
        bool gap = !_started || time < _lastTime || time - _lastTime > StaleSeconds;
        if (gap)
            ClearDetection();
        float dt = gap ? 0f : (float)Math.Clamp(time - _lastTime, 0, 0.050);
        _started = true;
        _lastTime = time;

        float vx = Finite(input.VelocityX);
        float vf = MathF.Abs(Finite(input.VelocityZ));
        float yaw = Finite(input.YawRate);
        float gas = Clamp01(input.Gas);
        float brake = Clamp01(input.Brake);
        float speed = MathF.Abs(Finite(input.SpeedKmh));
        int gear = input.Gear;
        if (!float.IsFinite(limit) || limit <= 0f) limit = 1f;
        Span<float> omega = stackalloc float[4]
        {
            MathF.Abs(Finite(input.OmegaFl)), MathF.Abs(Finite(input.OmegaFr)),
            MathF.Abs(Finite(input.OmegaRl)), MathF.Abs(Finite(input.OmegaRr))
        };

        // Upshift driveline shock looks like wheelspin: blank onsets only,
        // unconditionally, never an already-active wall.
        if (gear >= 1)
        {
            if (_lastForwardGear >= 1 && gear > _lastForwardGear)
                _blankUntil = time + ShiftBlankSeconds;
            _lastForwardGear = gear;
        }
        else if (gear < 0)
            _lastForwardGear = 0;
        bool blanked = time < _blankUntil;

        Span<float> scale = stackalloc float[4];
        bool scalesReady = true;
        for (int i = 0; i < 4; i++)
        {
            scale[i] = EffectiveScale(i);
            scalesReady &= scale[i] > 0f;
        }

        Span<float> wheelSpeed = stackalloc float[4];
        Span<float> kappa = stackalloc float[4];
        float vLeft = vf + _halfTrack * yaw;
        float vRight = vf - _halfTrack * yaw;
        for (int i = 0; i < 4; i++)
        {
            float ground = i % 2 == 0 ? vLeft : vRight;
            wheelSpeed[i] = omega[i] * scale[i];
            kappa[i] = scalesReady ? (wheelSpeed[i] - ground) / MathF.Max(ground, 5f) : 0f;
        }
        float rearAngle = speed >= AngleSpeed ? MathF.Abs(MathF.Atan2(vx - RearLever * yaw, vf)) : 0f;
        // Forward is -Z. Signed, so a spin past 90 degrees keeps counting as a slide; driving
        // in reverse would then read 180.
        float slideAngle = MathF.Abs(MathF.Atan2(vx - RearLever * yaw, -Finite(input.VelocityZ)));
        RearSlide = speed >= RearSlideSpeed && gear >= 0 ? slideAngle / _prior.Alpha : 0f;

        float slip = 0f, slipEffective = 0f, slipAngle = 0f;
        bool kerb = false;
        if (scalesReady)
        {
            float kappa0 = SlipScale;
            float alpha0 = AngleLimit;
            if (Drivetrain != Drivetrain.Front)
            {
                float k = AxleSlip(kappa[2], kappa[3], rearAngle, out kerb);
                slip = Combined(k, rearAngle, kappa0, alpha0);
                slipEffective = k;
                slipAngle = rearAngle;
            }
            if (Drivetrain != Drivetrain.Rear)
            {
                // Front: longitudinal only; FWD throttle excess is spin/understeer.
                float k = AxleSlip(kappa[0], kappa[1], 0f, out bool frontKerb);
                float front = Combined(k, 0f, kappa0, alpha0);
                if (front > slip)
                {
                    slip = front;
                    slipEffective = k;
                    slipAngle = 0f;
                    kerb = frontKerb;
                }
            }
        }
        CombinedSlip = slip;

        UpdateWall(time, dt, slip, slipEffective, Clamp01(input.Pedal), brake, speed, gear, blanked, scalesReady, limit);

        if (time - _lastFrame >= FrameSeconds)
        {
            double frameDt = Math.Clamp(time - _lastFrame, FrameSeconds, 0.050);
            _lastFrame = time;
            CalibrateFrame(time, frameDt, omega, wheelSpeed, kappa, scalesReady, vx, vf, yaw,
                Finite(input.LongitudinalG), gas, brake, speed, gear, blanked, slipEffective, slipAngle, kerb,
                input.MisleadingWheels);
        }
        return Active;
    }

    private void UpdateWall(double time, float dt, float slip, float slipEffective, float pedal,
        float brake, float speed, int gear, bool blanked, bool scalesReady, float limit)
    {
        float engage = EngageSlip * limit;
        float release = ReleaseSlip * limit;
        bool stuck = speed < StuckSpeed && slipEffective >= StuckSlip;
        bool driving = scalesReady && pedal >= (stuck ? MinGasStuck : MinGas) && brake <= 0.10f;
        if (_liftLatched)
        {
            // Measure the re-application from the deepest lift, not the first.
            _liftPedal = MathF.Min(_liftPedal, pedal);
            if (stuck || slip < engage || pedal > _liftPedal + LiftRelease || slip > _liftSlip * RegrowFactor)
                _liftLatched = false;
        }

        if (!Active)
        {
            bool candidate = driving && gear >= 1 && !blanked && !_liftLatched &&
                slipEffective > OnsetSlipFloor && slip >= engage;
            _aboveSeconds = candidate ? _aboveSeconds + MathF.Min(dt, MaxPersistCredit) : 0f;
            if (_aboveSeconds >= PersistSeconds - 0.0005f)
            {
                Active = true;
                _engagedAt = time;
                _quietSince = double.NaN;
                _peakPedal = pedal;
                _aboveSeconds = 0f;
            }
        }
        else
        {
            // A deliberate lift ends the wall at once, so it never holds R2
            // hostage while slip decays. Peak pedal, because drivers often
            // squeeze further after the wall starts.
            _peakPedal = MathF.Max(_peakPedal, pedal);
            bool lifted = !stuck && pedal < _peakPedal - LiftRelease && (slip < _slipHistory.Before(time) || slip < engage);
            if (!driving || lifted)
                Release(lifted, pedal, slip);
            else if (slip < release)
            {
                if (double.IsNaN(_quietSince)) _quietSince = time;
                if (time - _engagedAt >= MinHoldSeconds && time - _quietSince >= GapSeconds)
                    Release(false, pedal, slip);
            }
            else
                _quietSince = double.NaN;
        }
        _slipHistory.Add(time, slip);
    }

    private void Release(bool lifted, float pedal, float slip)
    {
        Active = false;
        _quietSince = double.NaN;
        _aboveSeconds = 0f;
        // After a lift, wait for slip to settle or the throttle to come back
        // before re-engaging; otherwise a slowly decaying slide pogos.
        _liftLatched = lifted;
        _liftPedal = pedal;
        _liftSlip = slip;
    }

    private void CalibrateFrame(double time, double frameDt, ReadOnlySpan<float> omega,
        ReadOnlySpan<float> wheelSpeed, ReadOnlySpan<float> kappa, bool scalesReady, float vx, float vf,
        float yaw, float gz, float gas, float brake, float speed, int gear, bool blanked,
        float slipEffective, float slipAngle, bool kerb, bool misleadingWheels)
    {
        bool forward = gear >= 1;

        // Wheel scale. Zero-torque frames (shift-cut neutral, lift,
        // steady cruise) give exact zero slip; before three of them arrive the
        // upper envelope of v/omega converges, since drive torque only lowers it.
        if (brake >= 0.02f) _brakedAt = time;
        bool sizesShow = !misleadingWheels && time - _brakedAt > AfterBrakeSeconds
            && MathF.Abs(MathF.Atan2(vx, vf)) < MaxSideways;
        Span<bool> steady = stackalloc bool[4];
        for (int i = 0; i < 4; i++)
        {
            float ratio = omega[i] > 0.5f ? vf / omega[i] : 0f;
            steady[i] = _lastRatio[i] > 0f && MathF.Abs(ratio / _lastRatio[i] - 1f) < MaxRatioChange * (float)frameDt;
            _lastRatio[i] = ratio;
        }
        if (sizesShow && gear >= 0 && vf > 8f && MathF.Abs(yaw) < 0.05f)
        {
            bool zeroTorque = gear == 0 || gas < 0.15f || (MathF.Abs(gz) < 0.05f && vf < 25f);
            // Lifting after a launch can leave the rear wheels spinning for a moment, which must
            // not be their first size. No car has front wheels this much bigger than its rear ones.
            // Later it does little harm, and skipping it then makes the size drift up.
            bool rearSpins = omega[2] + omega[3] > 1.10f * (omega[0] + omega[1]);
            float alpha = 1f - MathF.Exp(-(float)frameDt / (vf > 25f ? 0.056f : 0.19f));
            for (int i = 0; i < 4; i++)
            {
                if (omega[i] <= 0.5f) continue;
                float ratio = vf / omega[i];
                float current = EffectiveScale(i);
                bool rollsFreely = zeroTorque && steady[i] && !(rearSpins && i >= 2 && _zeroTorqueSamples[i] < 3);
                // Outliers only count against an EMA primed by zero-torque frames.
                // The envelope must accept anything: a launch burnout can seed it
                // low, and only later, higher samples can correct it.
                if (_zeroTorqueSamples[i] >= 3 && MathF.Abs(ratio / current - 1f) > 0.40f)
                {
                    if (rollsFreely) Relearn(i, ratio);
                    continue;
                }
                if (rollsFreely)
                {
                    _rejectedCount[i] = 0;
                    float start = _ema[i] > 0f ? _ema[i] : current > 0f ? current : ratio;
                    _ema[i] = start + (ratio - start) * alpha;
                    _zeroTorqueSamples[i]++;
                }
                if (_zeroTorqueSamples[i] < 3)
                {
                    _envelope[i][_envelopeNext[i]] = ratio;
                    _envelopeNext[i] = (_envelopeNext[i] + 1) % EnvelopeSize;
                    _envelopeCount[i] = Math.Min(_envelopeCount[i] + 1, EnvelopeSize);
                    if (_envelopeCount[i] >= EnvelopePrimeSamples)
                        _envelopeScale[i] = Percentile(_envelope[i].AsSpan(0, _envelopeCount[i]), 0.98f);
                }
            }
        }

        // Track width from the undriven axle, so outer wheels on corner
        // exit are not read as spin. Negative with AMS 2's yaw. A positive one means the inner
        // wheel is faster, as in slides or when a driven front wheel spins, and says nothing.
        if (forward && scalesReady && vf > 12f && MathF.Abs(yaw) > 0.20f && brake < 0.02f)
        {
            int left = Drivetrain == Drivetrain.Front ? 2 : 0;
            float width = (wheelSpeed[left] - wheelSpeed[left + 1]) / yaw;
            if (width is > -2.6f and < -1.0f)
            {
                _track[_trackNext] = width;
                _trackNext = (_trackNext + 1) % TrackSize;
                _trackCount = Math.Min(_trackCount + 1, TrackSize);
                if (_trackCount >= 5)
                    _halfTrack = 0.5f * Percentile(_track.AsSpan(0, _trackCount), 0.5f);
            }
        }

        // Drivetrain from which axle slips under straight acceleration.
        // Always open to correction: the first wheel sizes can be 1% off, enough to
        // make an undriven axle look driven in the first corner, and after a launch with
        // wheelspin they can be off by more, which even mistakes rear for front-wheel drive.
        // In a straight line both wheels of an axle slip alike. When they don't, one
        // wheel's size is off for the moment, which mustn't change anything.
        bool axlesAgree = MathF.Abs(kappa[0] - kappa[1]) < 0.005f && MathF.Abs(kappa[2] - kappa[3]) < 0.005f;
        if ((Drivetrain == Drivetrain.Unknown || axlesAgree) && !misleadingWheels && scalesReady && forward && !blanked &&
            vf > 15f && MathF.Abs(yaw) < 0.10f && gas > 0.50f && brake < 0.02f)
        {
            _frontDrive[_driveCount] = 0.5f * (kappa[0] + kappa[1]);
            _rearDrive[_driveCount] = 0.5f * (kappa[2] + kappa[3]);
            if (++_driveCount == DriveSize)
            {
                float front = Percentile(_frontDrive, 0.5f);
                float rear = Percentile(_rearDrive, 0.5f);
                // Envelope-primed scales read slightly high, which can make
                // undriven wheels look driven; only trust AWD on EMA scales.
                bool emaScales = _zeroTorqueSamples[0] >= 3 && _zeroTorqueSamples[1] >= 3 &&
                    _zeroTorqueSamples[2] >= 3 && _zeroTorqueSamples[3] >= 3;
                if (Drivetrain != Drivetrain.Unknown)
                {
                    if (rear > 0.030f && front < 0.005f) Drivetrain = Drivetrain.Rear;
                    else if (front > 0.030f && rear < 0.005f) Drivetrain = Drivetrain.Front;
                }
                else if (front > 0.008f && rear > 0.008f) Drivetrain = emaScales ? Drivetrain.All : Drivetrain.Unknown;
                else if (rear - front > 0.008f) Drivetrain = Drivetrain.Rear;
                else if (front - rear > 0.008f) Drivetrain = Drivetrain.Front;
                _driveCount = 0;
            }
        }

        int index = _historyNext;
        _historyTime[index] = time;
        for (int i = 0; i < 4; i++) _historyWheel[i][index] = wheelSpeed[i];
        _historyForward[index] = vf;
        _historySlip[index] = slipEffective;
        _historyAngle[index] = slipAngle;
        _historyNext = (index + 1) % HistorySize;
        _historyCount = Math.Min(_historyCount + 1, HistorySize);

        // Once past peak grip, spare torque spins the wheel up faster
        // than the car accelerates. The slip ~31 ms before that spike is this
        // tyre's limit, with or without TC.
        // A free-spinning kerb wheel spikes wheel acceleration without any
        // tyre breakaway; it must not teach the learner a low grip limit.
        if (Drivetrain == Drivetrain.Unknown || !scalesReady || _historyCount < HistorySize ||
            blanked || kerb || time - _lastObservation <= 1.0 ||
            slipEffective <= 0.05f || gas <= 0.35f || brake >= 0.05f || speed <= 65f)
            return;
        int back3 = (index + 1) % HistorySize;
        int back2 = (index + 2) % HistorySize;
        double span = time - _historyTime[back3];
        if (span < 0.020 || span > 0.100) return;
        int first = Drivetrain == Drivetrain.Rear ? 2 : 0;
        int last = Drivetrain == Drivetrain.Front ? 1 : 3;
        float wheelAcceleration = float.MinValue;
        for (int i = first; i <= last; i++)
            wheelAcceleration = MathF.Max(wheelAcceleration,
                (wheelSpeed[i] - _historyWheel[i][back3]) / (float)span);
        float excess = wheelAcceleration - (vf - _historyForward[back3]) / (float)span;
        if (excess <= 15f) return;

        float observed = Combined(_historySlip[back2], _historyAngle[back2], _prior.Kappa, _prior.Alpha);
        float raw = MathF.Sqrt(_historySlip[back2] * _historySlip[back2] + _historyAngle[back2] * _historyAngle[back2]);
        if (raw < 0.03f || raw > 0.35f) return;
        _observations[_observationNext] = observed;
        _observationNext = (_observationNext + 1) % ObservationSize;
        _observationCount = Math.Min(_observationCount + 1, ObservationSize);
        _lastObservation = time;
        if (_observationCount < SlidesToLearn) return;
        float median = Percentile(_observations.AsSpan(0, _observationCount), 0.5f);
        _multiplier = (PriorWeight + _observationCount * median) / (PriorWeight + _observationCount);
    }

    // Rejected samples that keep agreeing with each other mean the learned size is wrong.
    private void Relearn(int wheel, float ratio)
    {
        bool agrees = _rejectedCount[wheel] > 0 && MathF.Abs(ratio / _rejectedRatio[wheel] - 1f) < 0.05f;
        _rejectedCount[wheel] = agrees ? _rejectedCount[wheel] + 1 : 1;
        _rejectedRatio[wheel] = ratio;
        if (_rejectedCount[wheel] < RelearnSamples) return;
        _ema[wheel] = ratio;
        _rejectedCount[wheel] = 0;
    }

    // Zero until primed: three zero-torque frames or a filled envelope.
    private float EffectiveScale(int wheel)
        => _zeroTorqueSamples[wheel] >= 3 ? _ema[wheel] : _envelopeScale[wheel];

    // Airborne inside wheel over a kerb free-spins while the planted one
    // stays near zero: lean on the planted wheel unless the car is sliding.
    private static float AxleSlip(float left, float right, float angle, out bool kerb)
    {
        float high = MathF.Max(0f, MathF.Max(left, right));
        float low = MathF.Max(0f, MathF.Min(left, right));
        kerb = low < 0.020f && high - low > 0.08f && angle < 0.105f;
        return kerb ? 0.35f * high + 0.65f * low : high;
    }

    private static float Combined(float kappa, float alpha, float kappa0, float alpha0)
    {
        float k = kappa / kappa0;
        float a = alpha / alpha0;
        return MathF.Sqrt(k * k + a * a);
    }

    private float Percentile(ReadOnlySpan<float> values, float fraction)
    {
        Span<float> sorted = _scratch.AsSpan(0, values.Length);
        values.CopyTo(sorted);
        sorted.Sort();
        int index = Math.Clamp((int)MathF.Ceiling(fraction * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }

    private void ClearDetection()
    {
        Active = false;
        CombinedSlip = RearSlide = 0f;
        _aboveSeconds = 0f;
        _quietSince = double.NaN;
        _slipHistory.Clear();
        _liftLatched = false;
        _lastForwardGear = 0;
        _blankUntil = double.NegativeInfinity;
        _historyCount = _historyNext = 0;
        Array.Clear(_lastRatio);
        _lastFrame = _brakedAt = double.NegativeInfinity;
    }

    private static float Finite(float value) => float.IsFinite(value) ? value : 0f;

    private static float Clamp01(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}
