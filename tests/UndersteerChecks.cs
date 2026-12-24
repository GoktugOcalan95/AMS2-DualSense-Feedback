using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Telemetry;

// The understeer detector on its own, in AMS 2's signs: turning left is positive yaw
// and negative steering, driving forward is -Z.
internal static class UndersteerChecks
{
    private const double Frame = 0.004;
    private const uint OnGround = 7, Airborne = 3; // as recorded in AMS 2
    private const uint Grass = 7;
    private const float Limit = 0.08f; // rad, on slicks

    private static void Assert(bool ok, string why)
    { if (!ok) throw new InvalidOperationException(why); }

    // How much steering a car needs in calm cornering.
    private sealed record Model(float C1, float C2)
    {
        public float Steering(float speed, float yaw) => C1 * yaw / speed + C2 * speed * yaw;
    }

    private static readonly Model Neutral = new(5.9f, 0f), FrontHeavy = new(7f, 0.0037f);

    // Steering and yaw as the driver sees them: positive is the direction of the turn.
    // RearSlip is how far the rear slides outward, in rad.
    private sealed record Moment(float Speed, float Yaw, float Steering, float RearSlip = 0f, bool Left = true,
        uint FrontLeftFlags = OnGround, uint Terrain = 0, bool BrakeWarning = false);

    private sealed class Drive(SlipPrior prior)
    {
        private readonly UndersteerDetector _detector = new(prior);
        private double _time = 1;

        public float Severity => _detector.Severity;
        // Steering per curvature.
        public float Ratio(float speed) => _detector.C1 + _detector.C2 * speed * speed;

        // Seconds until the warning is in the wanted state, or NaN if it never is.
        public double Until(bool active, double seconds, Func<double, Moment> moment)
        {
            for (double t = 0; t < seconds - 1e-6; t += Frame)
            {
                _time += Frame;
                Moment m = moment(t);
                float side = m.Left ? 1f : -1f;
                _detector.Update(new TelemetrySnapshot
                {
                    ObservedTimestamp = 0, Sequence = 2, Session = new("", "", "", "", default), SpeedMetersPerSecond = m.Speed,
                    Steering = -side * m.Steering, AngularVelocity = new(0, side * m.Yaw, 0),
                    LocalVelocity = new(side * (1.30f * m.Yaw - m.Speed * MathF.Tan(m.RearSlip)), 0, -m.Speed),
                    TyreFlags = new(m.FrontLeftFlags, OnGround, OnGround, OnGround), Terrain = new(m.Terrain, 0, 0, 0)
                }, _time, m.BrakeWarning);
                if (_detector.ActiveAt(_time) == active) return t + Frame;
            }
            return double.NaN;
        }

        public bool Warns(double seconds, Moment moment) => !double.IsNaN(Until(true, seconds, _ => moment));

        // Calm corners at 0.4 g, left and right, from 50 to 180 km/h. In every fourth one the
        // driver steers 40% too much.
        public Drive Learn(Model car, int corners)
        {
            for (int corner = 0; corner < corners; corner++)
            {
                float speed = (50 + corner * 47 % 131) / 3.6f, yaw = 0.4f * 9.81f / speed;
                float steering = car.Steering(speed, yaw) * (corner % 4 == 3 ? 1.4f : 1f);
                Warns(0.6, new Moment(speed, yaw, steering, Left: corner % 2 == 0));
                Warns(0.2, new Moment(speed, 0f, 0f));
            }
            return this;
        }
    }

    // 90 km/h at 0.75 g. The rear slips 0.05 rad as it does in any fast corner.
    private const float Speed = 25f, Yaw = 0.3f;

    // The steering that makes the car turn less than asked by this much of the limit,
    // as an angle at the front wheels of a car with a 2.6 m wheelbase.
    private static Moment Cornering(float excess)
        => new(Speed, Yaw, Neutral.Steering(Speed, Yaw) + excess * Limit * Neutral.C1 / 2.6f, RearSlip: 0.05f);

    public static void Run(Action<string, Action> check)
    {
        check("Understeer: learns how much steering a car needs, also when some corners have too much", () =>
        {
            // What is assumed before learning holds the front-heavy car back a little at high speed.
            foreach ((Model car, float tolerance) in new[] { (Neutral, 0.02f), (FrontHeavy, 0.10f) })
            {
                Drive drive = new Drive(SlipPrior.Slick).Learn(car, 40);
                foreach (float kmh in new[] { 80f, 130f, 180f })
                {
                    float speed = kmh / 3.6f, wanted = car.C1 + car.C2 * speed * speed;
                    Assert(Math.Abs(drive.Ratio(speed) / wanted - 1) < tolerance, $"{car} at {kmh} km/h: {drive.Ratio(speed)}, not {wanted}");
                }
            }
        });

        check("Understeer: silent unless the front tyres are at their limit on tarmac", () =>
        {
            Moment understeer = Cornering(0.6f);
            Assert(Learned().Warns(0.5, understeer), "missed understeer");
            Assert(Learned().Warns(0.5, understeer with { Left = false }), "missed understeer to the right");
            Assert(!new Drive(SlipPrior.Slick).Learn(Neutral, 7).Warns(0.5, understeer), "warned before the ratio was learned");
            Assert(!Learned().Warns(0.5, Cornering(0f)), "warned in clean cornering");
            Assert(!Learned().Warns(0.5, understeer with { RearSlip = 0f }), "warned with the front below its limit");
            Assert(!Learned().Warns(0.5, understeer with { BrakeWarning = true }), "warned during a brake warning");
            Assert(!Learned().Warns(0.5, understeer with { FrontLeftFlags = Airborne }), "warned with a front tyre in the air");
            Assert(!Learned().Warns(0.5, understeer with { Speed = 7.9f }), "warned at walking pace");
            Assert(!Learned().Warns(0.5, understeer with { Terrain = Grass }), "warned on grass");
            Assert(new Drive(SlipPrior.Dirt).Learn(Neutral, 40).Warns(0.5, understeer with { Terrain = Grass, RearSlip = 0.2f, Steering = 0.4f }),
                "dirt tyres: missed understeer on grass");
            // The car turns left while the driver steers right to catch the rear.
            Assert(!Learned().Warns(0.5, new Moment(Speed, 0.5f, -0.1f, RearSlip: 0.3f)), "warned while countersteering");
            // Yaw still rises by 1 rad/s each second, behind steering that is already there.
            Assert(double.IsNaN(Learned().Until(true, 0.3, t => understeer with { Yaw = (float)t })), "warned while turning in");
        });

        check("Understeer: starts after 0.10 s, and easing the steering ends it", () =>
        {
            Drive drive = Learned();
            // Settled in the corner before the tyres give up, so only the wait is measured.
            Assert(!drive.Warns(0.5, Cornering(0.4f)), "warned below the start");
            double onset = drive.Until(true, 1, _ => Cornering(0.8f));
            // The steering is averaged over 60 ms, which passes 0.45 after 8 ms.
            Assert(onset is > 0.100 and < 0.125, $"started after {onset} s");
            Assert(double.IsNaN(drive.Until(false, 1, _ => Cornering(0.625f))), "ended while it was held");
            // Halfway from 0.45 to 0.80.
            Assert(Math.Abs(drive.Severity - 0.5f) < 0.05f, $"severity {drive.Severity}");
            Assert(drive.Until(false, 1, _ => Cornering(0f)) < 0.060, "easing the steering didn't end it");
        });

        static Drive Learned() => new Drive(SlipPrior.Slick).Learn(Neutral, 40);
    }
}
