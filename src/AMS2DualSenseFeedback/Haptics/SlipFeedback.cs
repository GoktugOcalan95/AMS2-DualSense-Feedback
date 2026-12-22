using System.Diagnostics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed record SlipReading(bool Active, float CombinedSlip, float SlipScale, Drivetrain Drivetrain);

// Feeds the slip detector, and defines what its warning feels like.
internal sealed class SlipFeedback
{
    private const float TickSeconds = 0.130f;
    private const uint FormationLap = 4, Race = 5;

    private readonly KinematicSlipWall _detector = new(SlipPrior.Slick);
    private TelemetrySnapshot? _previous;
    private (SessionInfo, uint)? _learnedIn;
    // Read by the window too.
    private volatile SlipReading? _reading;

    // Null until a car has been driven.
    public SlipReading? Reading => _reading;

    // Keeps learning whatever the settings are, so switching the warning on
    // mid-session works at once.
    public bool Update(long now, TelemetrySnapshot? telemetry, bool live, SlipActivation activation)
    {
        if (telemetry is null || telemetry.GameState == Ams2GameState.FrontEnd)
        {
            _learnedIn = null;
            _reading = null;
            return false;
        }
        if (!live)
        {
            if (_reading is { } last && last.CombinedSlip != 0)
                _reading = last with { Active = false, CombinedSlip = 0 };
            return false;
        }
        if (telemetry != _previous)
        {
            _previous = telemetry;
            Learn(telemetry, activation);
        }
        return _detector.ActiveAt(Seconds(now));
    }

    private void Learn(TelemetrySnapshot t, SlipActivation activation)
    {
        // The name is blank for a moment while a session loads or unloads.
        if (t.Session.CarName.Length != 0)
        {
            // The race continues the formation lap's session.
            (SessionInfo, uint) current = (t.Session, t.SessionState == FormationLap ? Race : t.SessionState);
            if (_learnedIn != current)
            {
                _learnedIn = current;
                _detector.Reset(SlipPrior.For(t.Session, t.RainDensity));
            }
        }
        _detector.Update(new SlipWallInput(
            t.SpeedMetersPerSecond * 3.6f, t.LocalVelocity.X, t.LocalVelocity.Z, t.AngularVelocity.Y,
            t.LocalAcceleration.Z / 9.81f,
            t.TyreRps.FrontLeft, t.TyreRps.FrontRight, t.TyreRps.RearLeft, t.TyreRps.RearRight,
            t.Throttle, t.Brake, t.Gear), Seconds(t.ObservedTimestamp), Limit(activation));
        _reading = new SlipReading(_detector.Active, _detector.CombinedSlip, _detector.SlipScale, _detector.Drivetrain);
    }

    // Scales how much slip starts the warning.
    public static float Limit(SlipActivation activation) => (90 + 5 * (int)activation) / 100f;

    public static byte PulseAmplitude(SlipStrength strength) => strength switch
    {
        SlipStrength.Low => 3,
        SlipStrength.Medium => 4,
        _ => 6
    };

    // On the wall a lower frequency pushes back harder; its amplitude made no
    // difference in hand.
    public static byte WallFrequency(SlipStrength strength) => strength switch
    {
        SlipStrength.Low => 130,
        SlipStrength.Medium => 90,
        _ => 50
    };

    public static TriggerEffect Trigger(SlipType type, SlipStrength strength) => type == SlipType.Pulse
        ? TriggerEffect.Vibration(position: 2, PulseAmplitude(strength), frequency: 40)
        : TriggerEffect.SimpleVibration(WallFrequency(strength), amplitude: 3);

    // The short bump in both grips as a Pulse starts. A Wall has none: it
    // clashed with the push.
    public static (float Large, float Small) GripTick(SlipType type, SlipStrength strength, long age)
    {
        float left = 1f - (float)Seconds(age) / TickSeconds;
        if (type != SlipType.Pulse || left <= 0f)
            return default;
        float level = MathF.Pow(left, 1.35f);
        return strength switch
        {
            SlipStrength.Low => (0.18f * level, 0.23f * level),
            SlipStrength.Medium => (0.25f * level, 0.32f * level),
            _ => (0.32f * level, 0.40f * level)
        };
    }

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
}
