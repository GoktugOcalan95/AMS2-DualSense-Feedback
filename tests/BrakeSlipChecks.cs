using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Telemetry;

// The brake detector on its own.
internal static class BrakeSlipChecks
{
    private const double Frame = 0.004;
    private const uint OnGround = 7, Airborne = 3; // as recorded in AMS 2

    private static void Assert(bool ok, string why)
    { if (!ok) throw new InvalidOperationException(why); }

    // One update at 40 m/s. Slip is how much slower than the ground each axle turns.
    private sealed record Car(float Brake = 1f, float Steering = 0f, bool Abs = false, int AbsSetting = -1, float FrontLeft = 0f,
        float FrontRight = 0f, float Rear = 0f, uint FrontLeftFlags = OnGround, int Gear = 4)
    {
        public float Front { init => FrontLeft = FrontRight = value; }

        public TelemetrySnapshot Snapshot()
        {
            const float speed = 40f, radius = 0.34f;
            return new TelemetrySnapshot
            {
                ObservedTimestamp = 0, Sequence = 2, Session = new("", "", "", "", default),
                SpeedMetersPerSecond = speed, LocalVelocity = new(0, 0, -speed), Gear = Gear,
                Brake = Brake, Steering = Steering, AntiLockActive = Abs, AntiLockSetting = AbsSetting,
                TyreRps = new(-speed * (1 - FrontLeft) / radius, -speed * (1 - FrontRight) / radius,
                    -speed * (1 - Rear) / radius, -speed * (1 - Rear) / radius),
                TyreFlags = new(FrontLeftFlags, OnGround, OnGround, OnGround)
            };
        }
    }

    private sealed class Drive
    {
        private readonly BrakeSlipDetector _detector = new();
        private double _time = 1;

        public float Severity => _detector.Severity;

        // Seconds until the warning is in the wanted state, or NaN if it never is.
        public double Until(bool active, double seconds, Func<double, Car> car)
        {
            for (double t = 0; t < seconds - 1e-6; t += Frame)
            {
                _time += Frame;
                _detector.Update(car(t).Snapshot(), _time, new(true, new(0.34f, 0.34f, 0.34f, 0.34f), -0.8f));
                if (_detector.ActiveAt(_time) == active) return t + Frame;
            }
            return double.NaN;
        }

        public double Until(bool active, double seconds, Car car) => Until(active, seconds, _ => car);
        public bool Warns(double seconds, Car car) => !double.IsNaN(Until(true, seconds, car));
        public bool Stops(double seconds, Car car) => !double.IsNaN(Until(false, seconds, car));
    }

    public static void Run(Action<string, Action> check)
    {
        check("Brake feedback with ABS: silent in a straight line, warns while turning until the brake or steering eases", () =>
        {
            // ABS pulses for 12 ms every 40 ms. It holds the tyres at 20% slip, which is no lock.
            static Func<double, Car> Pulsing(Car car) => t => car with { Abs = t % 0.040 < 0.012 };
            var straight = new Car(AbsSetting: 3) { Front = 0.2f };
            Car turning = straight with { Steering = -0.15f };

            Assert(double.IsNaN(new Drive().Until(true, 1, Pulsing(straight))), "warned in a straight line");
            Assert(double.IsNaN(new Drive().Until(true, 1, turning)), "warned while turning without ABS");
            foreach ((string why, Car release) in new[]
                     { ("brake", turning with { Brake = 0.1f }), ("steering", turning with { Steering = -0.05f }) })
            {
                var drive = new Drive();
                double onset = drive.Until(true, 1, Pulsing(turning));
                Assert(onset is > 0.055 and < 0.070, $"started after {onset} s, not 60 ms");
                Assert(double.IsNaN(drive.Until(false, 1, Pulsing(turning))), "dropped out between ABS pulses");
                // Steering 0.15 is a third of the way from 0.10 to 0.25.
                Assert(Math.Abs(drive.Severity - 1 / 3f) < 0.001f, $"severity {drive.Severity} at a light steering angle");
                Assert(drive.Until(false, 1, Pulsing(release)) <= Frame, $"easing the {why} didn't end it at once");
            }

            // ABS from the driving assists isn't in the setting; switched off, ABS that worked earlier doesn't count.
            var assist = new Drive();
            assist.Until(true, 0.020, new Car(Abs: true));
            Assert(!assist.Warns(0.5, new Car { Front = 0.3f }), "forgot about ABS from the assists");
            Assert(assist.Warns(0.1, new Car(AbsSetting: 0) { Front = 0.3f }), "no lock warning with ABS switched off");
        });

        check("Brake feedback without ABS: warns of a lasting lock, not of kerbs or downshifts", () =>
        {
            var locking = new Car { Front = 0.3f };
            Assert(!new Drive().Warns(0.5, new Car { Front = 0.15f }), "warned at peak grip");
            Assert(!new Drive().Warns(0.024, locking), "warned of a 24 ms spike");
            Assert(new Drive().Warns(0.040, locking), "missed a lock");
            // In a turn the light inside wheel locks first, and that counts.
            Assert(new Drive().Warns(0.040, new Car(Steering: 0.2f, FrontLeft: 0.3f)), "missed a locked inside wheel");
            Assert(!new Drive().Warns(0.5, new Car(FrontLeft: 0.4f)), "warned of one light wheel on a kerb");
            Assert(!new Drive().Warns(0.5, new Car(Steering: 0.2f, FrontLeft: 1f, FrontLeftFlags: Airborne)), "warned of a wheel in the air");

            var downshift = new Drive();
            downshift.Until(true, 0.1, new Car());
            Assert(!downshift.Warns(0.150, new Car(Rear: 0.4f, Gear: 3)), "warned of a downshift");
            Assert(downshift.Warns(0.060, new Car(Rear: 0.4f, Gear: 3)), "missed a rear lock after the downshift");
            Assert(!downshift.Stops(0.1, new Car(Rear: 0.4f, Gear: 2)), "a downshift dropped an active warning");
        });

        check("Brake feedback without ABS: easing off ends it at once, unless the lock keeps growing", () =>
        {
            static Drive Locked()
            {
                var drive = new Drive();
                Assert(drive.Warns(0.1, new Car { Front = 0.5f }), "setup didn't warn");
                return drive;
            }
            Drive eased = Locked();
            Assert(eased.Until(false, 0.1, new Car(Brake: 0.7f) { Front = 0.48f }) <= Frame, "a lift with falling slip didn't end it");
            Assert(!eased.Warns(0.2, new Car(Brake: 0.7f) { Front = 0.48f }), "came back during the lift");
            Assert(eased.Warns(0.040, new Car(Brake: 0.7f) { Front = 0.6f }), "stayed off while the lock grew");

            Assert(!Locked().Stops(0.2, new Car(Brake: 0.95f) { Front = 0.48f }), "ended without a real lift");
            Assert(double.IsNaN(Locked().Until(false, 0.2, t => new Car(Brake: 0.7f) { Front = 0.5f + (float)t })),
                "ended although the lift didn't help");

            Drive again = Locked();
            again.Stops(0.1, new Car(Brake: 0.5f) { Front = 0.48f });
            Assert(again.Warns(0.040, new Car(Brake: 0.7f) { Front = 0.48f }), "braking harder again didn't bring it back");
        });
    }
}
