using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed record SlipReading(bool Active, float CombinedSlip, Drivetrain Drivetrain, float RearSlide);

internal sealed record BrakeReading(bool Active, BrakeSlipMode Mode, float FrontSlip, float RearSlip);

internal sealed record UndersteerReading(bool Active, float Excess, float C1, float C2, float Wheelbase, float RearAxle);

// The brake and the steering use the wheel sizes the throttle's detector learns.
internal sealed class SlipFeedback
{
    // How much of the assumed slip limit starts the throttle warning.
    private const float ThrottleLimit = 1.05f;
    // Combined slip where the throttle warning is strongest. Only big slides go past it.
    private const float ThrottleFull = 3f;
    // TC's flag can end up to 12 ms before the game gives the throttle back.
    private const double TcRecoverySeconds = 0.020;
    private const uint FormationLap = 4, Race = 5;

    private readonly KinematicSlipWall _throttle = new(SlipLimit.Tarmac);
    private readonly BrakeSlipDetector _brake = new();
    private readonly UndersteerDetector _understeer = new(SlipLimit.Tarmac);
    private readonly CarDimensions _car = new();
    private string _carName = "";
    private TelemetrySnapshot? _previous;
    private (SessionInfo, uint)? _learnedIn;
    private double _tcUntil = double.NegativeInfinity;
    private bool _dirtTyres;
    private SlipReading? _reading;

    // Null until a car has been driven.
    public SlipReading? Reading => _reading;
    // Null unless the car is live.
    public BrakeReading? Brake { get; private set; }
    public UndersteerReading? Understeer { get; private set; }

    // How far past its limit each pedal and the steering is, from 0 to 1, or null without a warning. Keeps learning
    // whatever the settings are, so switching a warning on mid-session works at once.
    public (float? Throttle, float? Brake, float? Understeer) Update(long now, TelemetrySnapshot? telemetry, bool live)
    {
        if (telemetry is null || telemetry.GameState == Ams2GameState.FrontEnd)
        {
            _learnedIn = null;
            _reading = null;
            Brake = null;
            Understeer = null;
            return default;
        }
        if (!live)
        {
            if (_reading is { } last && (last.CombinedSlip != 0 || last.RearSlide != 0))
                _reading = last with { Active = false, CombinedSlip = 0, RearSlide = 0 };
            Brake = null;
            Understeer = null;
            return default;
        }
        if (telemetry != _previous)
        {
            _previous = telemetry;
            Detect(telemetry);
        }
        double time = Seconds(now);
        const float start = KinematicSlipWall.EngageSlip * ThrottleLimit;
        return (_throttle.ActiveAt(time) ? Math.Clamp((_throttle.CombinedSlip - start) / (ThrottleFull - start), 0f, 1f) : null,
            _brake.ActiveAt(time) ? _brake.Severity : null,
            _understeer.ActiveAt(time) ? _understeer.Severity : null);
    }

    private void Detect(TelemetrySnapshot t)
    {
        // The name is blank for a moment while a session loads or unloads.
        if (t.Session.CarName.Length != 0)
        {
            // Tyres and sessions don't change where the axles are.
            if (_carName != t.Session.CarName)
            {
                _carName = t.Session.CarName;
                _car.Reset();
            }
            // The race continues the formation lap's session.
            (SessionInfo, uint) current = (t.Session, t.SessionState == FormationLap ? Race : t.SessionState);
            if (_learnedIn != current)
            {
                _learnedIn = current;
                float limit = SlipLimit.For(t.Session);
                _dirtTyres = limit == SlipLimit.Dirt;
                _throttle.Reset(limit);
                _brake.Reset();
                _understeer.Reset(limit);
            }
        }
        double time = Seconds(t.ObservedTimestamp);
        _car.Update(t, time);
        if (t.TractionControlActive) _tcUntil = time + TcRecoverySeconds;
        _throttle.Update(new SlipWallInput(
            t.SpeedMetersPerSecond * 3.6f, t.LocalVelocity.X, t.LocalVelocity.Z, t.AngularVelocity.Y,
            t.LocalAcceleration.Z / 9.81f,
            t.TyreRps.FrontLeft, t.TyreRps.FrontRight, t.TyreRps.RearLeft, t.TyreRps.RearRight,
            // Not the pedal during a shift, when the power is really off.
            t.Throttle, time <= _tcUntil ? t.UnfilteredThrottle : t.Throttle, t.Brake, t.Gear, _car.RearAxle,
            // Cars on dirt tyres have little else to learn on.
            MisleadingWheels: t.PitMode != Ams2PitMode.None || (!_dirtTyres && OnLooseGround(t.Terrain))), time, ThrottleLimit);
        _reading = new SlipReading(_throttle.Active, _throttle.CombinedSlip, _throttle.Drivetrain, _throttle.RearSlide);
        WheelCalibration wheels = _throttle.Calibration;
        _brake.Update(t, time, wheels);
        Brake = new BrakeReading(_brake.Active, _brake.Mode, _brake.FrontSlip, _brake.RearSlip);
        _understeer.Update(t, time, _brake.Active, wheels, _car);
        Understeer = new UndersteerReading(_understeer.Active, _understeer.Excess, _understeer.C1, _understeer.C2,
            _car.Wheelbase, _car.RearAxle);
    }

    private static bool OnLooseGround(Wheels<uint> terrain)
        => UndersteerDetector.Loose(terrain.FrontLeft) || UndersteerDetector.Loose(terrain.FrontRight)
            || UndersteerDetector.Loose(terrain.RearLeft) || UndersteerDetector.Loose(terrain.RearRight);

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
}
