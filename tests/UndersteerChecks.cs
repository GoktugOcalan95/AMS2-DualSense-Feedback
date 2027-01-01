using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Telemetry;

// AMS 2's signs: turning left is positive yaw and negative steering, driving forward is -Z.
internal static class UndersteerChecks
{
    private const double Frame = 0.004;
    private const uint OnGround = 7, Airborne = 3; // as recorded in AMS 2
    private const uint Grass = 7, Kerb = 10;
    private const float Limit = 0.08f; // rad, on tarmac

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
        uint FrontLeftFlags = OnGround, uint Terrain = 0, bool BrakeWarning = false, bool PitLane = false,
        float FrontSpin = 0f);

    private sealed class Drive(float slipLimit)
    {
        private const float HalfTrack = 0.8f;
        // Wheel speeds below are in m/s already.
        private static readonly WheelCalibration Wheels = new(true, new(1f, 1f, 1f, 1f), HalfTrack);
        // Drives no road to learn another car from.
        private static readonly CarDimensions Typical = new();
        private readonly UndersteerDetector _detector = new(slipLimit);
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
                float left = m.Speed + HalfTrack * side * m.Yaw, right = m.Speed - HalfTrack * side * m.Yaw;
                _detector.Update(new TelemetrySnapshot
                {
                    ObservedTimestamp = 0, Sequence = 2, Session = new("", "", "", "", default), SpeedMetersPerSecond = m.Speed,
                    PitMode = m.PitLane ? Ams2PitMode.DrivingOutOfPits : Ams2PitMode.None,
                    Steering = -side * m.Steering, AngularVelocity = new(0, side * m.Yaw, 0),
                    LocalVelocity = new(side * (1.30f * m.Yaw - m.Speed * MathF.Tan(m.RearSlip)), 0, -m.Speed),
                    TyreRps = new(left * (1 + m.FrontSpin), right * (1 + m.FrontSpin), left, right),
                    TyreFlags = new(m.FrontLeftFlags, OnGround, OnGround, OnGround), Terrain = new(m.Terrain, 0, 0, 0)
                }, _time, m.BrakeWarning, Wheels, Typical);
                if (_detector.ActiveAt(_time) == active) return t + Frame;
            }
            return double.NaN;
        }

        public bool Warns(double seconds, Moment moment) => !double.IsNaN(Until(true, seconds, _ => moment));

        // Calm corners at 0.4 g, left and right, from 50 to 180 km/h, where the car needs a
        // moment to follow the steering. In every eighth one the driver can steer 40% too much,
        // or in every fourth one straighten up with the car still 0.2 s behind.
        public Drive Learn(Model car, int corners, bool tooMuch = false, bool straightening = false)
        {
            for (int corner = 0; corner < corners; corner++)
            {
                float speed = (50 + corner * 47 % 131) / 3.6f, yaw = 0.4f * 9.81f / speed;
                float steering = car.Steering(speed, yaw) * (tooMuch && corner % 8 == 3 ? 1.4f : 1f);
                bool left = corner % 2 == 0;
                if (straightening && corner % 4 == 3)
                    Until(true, 0.6, t => new Moment(speed, yaw * Easing(t - 0.2), steering * Easing(t), Left: left));
                else
                    Until(true, 0.6, t => new Moment(speed, yaw * (1 - (float)Math.Exp(-t / 0.06)), steering, Left: left));
                Warns(0.2, new Moment(speed, 0f, 0f));
            }
            return this;

            static float Easing(double t) => 1.3f - 0.8f * (float)(Math.Max(t, 0) / 0.6);
        }
    }

    // 90 km/h at 0.75 g. The rear slips 0.07 rad, so the front angle is past its limit whenever the excess is.
    private const float Speed = 25f, Yaw = 0.3f;

    // The steering that makes the car turn less than asked by this much of the limit,
    // as an angle at the front wheels of a car with a 2.6 m wheelbase.
    private static Moment Cornering(float excess)
        => new(Speed, Yaw, Neutral.Steering(Speed, Yaw) + excess * Limit * Neutral.C1 / 2.6f, RearSlip: 0.07f);

    public static void Run(Action<string, Action> check)
    {
        check("Understeer: learns how much steering a car needs, also from corners with too much or with a late car", () =>
        {
            // Least certain at high speed, where little steering is needed.
            foreach (Model car in new[] { Neutral, FrontHeavy })
                foreach (bool tooMuch in new[] { true, false })
                {
                    Drive drive = new Drive(SlipLimit.Tarmac).Learn(car, 40, tooMuch, straightening: !tooMuch);
                    foreach ((float kmh, float tolerance) in new[] { (80f, 0.04f), (130f, 0.04f), (180f, 0.06f) })
                    {
                        float speed = kmh / 3.6f, wanted = car.C1 + car.C2 * speed * speed;
                        Assert(Math.Abs(drive.Ratio(speed) / wanted - 1) < tolerance,
                            $"{car}, too much {tooMuch}, at {kmh} km/h: {drive.Ratio(speed)}, not {wanted}");
                    }
                }

            // The driver straightens up at the end of every corner, so only its first part is steady.
            // That gives a rough ratio, which whole steady corners then replace.
            var quick = new Drive(SlipLimit.Tarmac);
            for (int corner = 0; corner < 8; corner++)
            {
                float speed = (60 + corner * 10) / 3.6f, yaw = 0.4f * 9.81f / speed, steering = Neutral.Steering(speed, yaw);
                quick.Until(true, 0.9, t => new Moment(speed, yaw * Straightening(t - 0.2), steering * Straightening(t)));
                quick.Warns(0.2, new Moment(speed, 0f, 0f));
            }
            Assert(Math.Abs(quick.Ratio(130 / 3.6f) / 5.9f - 1) < 0.10f, $"quick start: {quick.Ratio(130 / 3.6f)}, not 5.9");
            quick.Learn(Neutral, 40);
            Assert(Math.Abs(quick.Ratio(130 / 3.6f) / 5.9f - 1) < 0.02f, $"after the quick start: {quick.Ratio(130 / 3.6f)}, not 5.9");

            // Leaving the pits at 32 km/h, with far less steering than the car needs elsewhere.
            // The corners after it are fast ones, which say little against that much steering.
            var pits = new Drive(SlipLimit.Tarmac);
            pits.Warns(0.6, new Moment(9f, 0.42f, 0.196f, PitLane: true));
            for (int corner = 0; corner < 20; corner++)
            {
                float speed = (170 + corner * 4) / 3.6f, yaw = 0.45f * 9.81f / speed;
                pits.Warns(0.6, new Moment(speed, yaw, Neutral.Steering(speed, yaw)));
                pits.Warns(0.2, new Moment(speed, 0f, 0f));
            }
            Assert(Math.Abs(pits.Ratio(130 / 3.6f) / 5.9f - 1) < 0.05f, $"after leaving the pits: {pits.Ratio(130 / 3.6f)}, not 5.9");

            // Front-wheel drive in the rain: out of most corners the front tyres spin and the car runs wide.
            var spinning = new Drive(SlipLimit.Tarmac);
            for (int corner = 0; corner < 40; corner++)
            {
                float speed = (60 + corner * 2) / 3.6f, yaw = 0.4f * 9.81f / speed, steering = Neutral.Steering(speed, yaw);
                bool spins = corner % 4 != 0;
                spinning.Until(true, 0.6, _ => new Moment(speed, yaw, steering * (spins ? 1.8f : 1f), Left: corner % 2 == 0,
                    FrontSpin: spins ? 0.06f : 0.01f));
                spinning.Warns(0.2, new Moment(speed, 0f, 0f));
            }
            Assert(Math.Abs(spinning.Ratio(130 / 3.6f) / 5.9f - 1) < 0.05f, $"with spinning front tyres: {spinning.Ratio(130 / 3.6f)}, not 5.9");

            static float Straightening(double t) => 1f - 0.8f * (float)Math.Clamp((t - 0.5) / 0.3, 0, 1);
        });

        check("Understeer: silent unless the front tyres are at their limit on tarmac", () =>
        {
            Moment understeer = Cornering(0.6f);
            Assert(Learned().Warns(0.5, understeer), "missed understeer");
            Assert(Learned().Warns(0.5, understeer with { Left = false }), "missed understeer to the right");
            // Nothing learned yet, in cars that need less and more steering than the default.
            Assert(new Drive(SlipLimit.Tarmac).Warns(0.5, Cornering(0.8f)), "missed clear understeer before the ratio was learned");
            foreach (Model car in new[] { Neutral, FrontHeavy })
                Assert(!new Drive(SlipLimit.Tarmac).Warns(0.5, new Moment(Speed, Yaw, car.Steering(Speed, Yaw), RearSlip: 0.07f)),
                    $"{car}: warned in clean cornering before the ratio was learned");
            Assert(!Learned().Warns(0.5, Cornering(0f)), "warned in clean cornering");
            Assert(!Learned().Warns(0.5, understeer with { RearSlip = 0f }), "warned with the front below its limit");
            Assert(!Learned().Warns(0.5, understeer with { BrakeWarning = true }), "warned during a brake warning");
            Assert(!Learned().Warns(0.5, understeer with { FrontLeftFlags = Airborne }), "warned with a front tyre in the air");
            Assert(!Learned().Warns(0.5, understeer with { Speed = 7.9f }), "warned at walking pace");
            Assert(!Learned().Warns(0.5, understeer with { Terrain = Grass }), "warned on grass");
            // On a kerb, and until 0.2 s after it. The usual 0.1 s wait follows.
            Drive kerb = Learned();
            Assert(!kerb.Warns(0.5, understeer with { Terrain = Kerb }), "warned on a kerb");
            double onset = kerb.Until(true, 0.5, _ => understeer);
            Assert(onset is > 0.290 and < 0.310, $"warned {onset} s after a kerb");
            Assert(new Drive(SlipLimit.Dirt).Learn(Neutral, 40).Warns(0.5, understeer with { Terrain = Grass, RearSlip = 0.2f, Steering = 0.4f }),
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
            Assert(!drive.Warns(0.5, Cornering(0.35f)), "warned below the start");
            double onset = drive.Until(true, 1, _ => Cornering(0.8f));
            // The steering is averaged over 60 ms, which passes 0.40 after 7 ms.
            Assert(onset is > 0.100 and < 0.125, $"started after {onset} s");
            Assert(double.IsNaN(drive.Until(false, 1, _ => Cornering(0.525f))), "ended while it was held");
            // Halfway from 0.40 to 0.65.
            Assert(Math.Abs(drive.Severity - 0.5f) < 0.05f, $"severity {drive.Severity}");
            Assert(drive.Until(false, 1, _ => Cornering(0f)) < 0.060, "easing the steering didn't end it");
        });

        static Drive Learned() => new Drive(SlipLimit.Tarmac).Learn(Neutral, 40);
    }
}
