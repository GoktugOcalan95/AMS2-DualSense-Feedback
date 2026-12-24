using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed record SlipReading(bool Active, float CombinedSlip, float SlipScale, Drivetrain Drivetrain,
    float RearSlide);

internal sealed record BrakeReading(bool Active, BrakeSlipMode Mode, float FrontSlip, float RearSlip);

// Feeds the slip detectors of both pedals. The brake uses the wheel sizes the
// throttle's detector learns.
internal sealed class SlipFeedback
{
    // How much of the learned slip limit starts the throttle warning.
    private const float ThrottleLimit = 1.05f;
    // Combined slip where the throttle warning is strongest. In the recorded drives no
    // warning that stayed below this turned into a slide of more than 10 degrees.
    private const float ThrottleFull = 3f;
    private const uint FormationLap = 4, Race = 5;

    private readonly KinematicSlipWall _throttle = new(SlipPrior.Slick);
    private readonly BrakeSlipDetector _brake = new();
    private TelemetrySnapshot? _previous;
    private (SessionInfo, uint)? _learnedIn;
    // Read by the window too.
    private volatile SlipReading? _reading;

    // Null until a car has been driven.
    public SlipReading? Reading => _reading;
    // Null unless the car is live.
    public BrakeReading? Brake { get; private set; }

    // How far past its limit each pedal is, from 0 to 1, or null without a warning. Keeps learning whatever the settings are,
    // so switching a warning on mid-session works at once.
    public (float? Throttle, float? Brake) Update(long now, TelemetrySnapshot? telemetry, bool live)
    {
        if (telemetry is null || telemetry.GameState == Ams2GameState.FrontEnd)
        {
            _learnedIn = null;
            _reading = null;
            Brake = null;
            return default;
        }
        if (!live)
        {
            if (_reading is { } last && (last.CombinedSlip != 0 || last.RearSlide != 0))
                _reading = last with { Active = false, CombinedSlip = 0, RearSlide = 0 };
            Brake = null;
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
            _brake.ActiveAt(time) ? _brake.Severity : null);
    }

    private void Detect(TelemetrySnapshot t)
    {
        // The name is blank for a moment while a session loads or unloads.
        if (t.Session.CarName.Length != 0)
        {
            // The race continues the formation lap's session.
            (SessionInfo, uint) current = (t.Session, t.SessionState == FormationLap ? Race : t.SessionState);
            if (_learnedIn != current)
            {
                _learnedIn = current;
                _throttle.Reset(SlipPrior.For(t.Session, t.RainDensity));
                _brake.Reset();
            }
        }
        double time = Seconds(t.ObservedTimestamp);
        _throttle.Update(new SlipWallInput(
            t.SpeedMetersPerSecond * 3.6f, t.LocalVelocity.X, t.LocalVelocity.Z, t.AngularVelocity.Y,
            t.LocalAcceleration.Z / 9.81f,
            t.TyreRps.FrontLeft, t.TyreRps.FrontRight, t.TyreRps.RearLeft, t.TyreRps.RearRight,
            t.Throttle, t.Brake, t.Gear), time, ThrottleLimit);
        _reading = new SlipReading(_throttle.Active, _throttle.CombinedSlip, _throttle.SlipScale, _throttle.Drivetrain,
            _throttle.RearSlide);
        _brake.Update(t, time, _throttle.Calibration);
        Brake = new BrakeReading(_brake.Active, _brake.Mode, _brake.FrontSlip, _brake.RearSlip);
    }

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
}
