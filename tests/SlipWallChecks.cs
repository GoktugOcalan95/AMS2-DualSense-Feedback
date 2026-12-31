using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Telemetry;

internal static class SlipWallChecks
{
    private const float Speed = 40f; // m/s
    private const double Frame = 0.016;

    private static void Assert(bool ok, string why)
    { if (!ok) throw new InvalidOperationException(why); }

    // Kinematic frame: rear wheel speed = ground speed * (1 + slip ratio);
    // a rear slip angle comes from lateral velocity.
    private static SlipWallInput Car(float rearLeft, float rearRight, float angle = 0f,
        float gas = 0.8f, int gear = 4, float front = 0f, float v = Speed) => new(
        v * 3.6f, v * MathF.Tan(angle), v, 0f, 0.3f,
        v * (1 + front) / 0.343f, v * (1 + front) / 0.343f,
        v * (1 + rearLeft) / 0.354f, v * (1 + rearRight) / 0.354f,
        gas, gas, 0f, gear);

    private sealed class Drive
    {
        public readonly KinematicSlipWall Wall = new(SlipPrior.Slick);
        public double Time = 1;

        // Learns wheel scales on lift-off, then RWD from straight acceleration.
        public Drive()
        {
            Run(2.0, Car(0, 0, gas: 0.1f));
            Run(1.0, Car(0.021f, 0.021f, front: -0.008f));
            Assert(Wall.Drivetrain == Drivetrain.Rear, "setup did not detect RWD");
            Assert(!Wall.Active, "setup engaged the wall");
        }

        public bool Step(in SlipWallInput input, double dt = Frame)
        {
            Time += dt;
            return Wall.Update(input, Time);
        }

        // True if the wall was active on any frame.
        public bool Run(double seconds, SlipWallInput input)
        {
            bool any = false;
            for (double end = Time + seconds - 1e-6; Time < end;) any |= Step(input);
            return any;
        }
    }

    public static void Run(Action<string, Action> check)
    {
        check("Slip wall: a straight upshift spike cannot engage it, an upshift mid-slide cannot drop it", () =>
        {
            var control = new Drive();
            Assert(control.Run(0.090, Car(0.15f, 0.15f)), "a 90 ms 15% spike without a shift did not engage");

            var shift = new Drive();
            shift.Step(Car(0.02f, 0.02f, gear: 3));
            Assert(!shift.Run(0.090, Car(0.15f, 0.15f, gear: 4)), "upshift driveline spike engaged the wall");
            Assert(!shift.Run(0.200, Car(0.02f, 0.02f, gear: 4)), "wall engaged after the spike");

            var slide = new Drive();
            Assert(slide.Run(0.100, Car(0.12f, 0.12f, angle: 0.10f, gear: 3)), "slide did not engage");
            for (int i = 0; i < 3; i++)
                Assert(slide.Step(Car(0f, 0f, angle: 0.10f, gear: 0)), "shift-cut neutral dropped the wall mid-slide");
            for (int i = 0; i < 10; i++)
                Assert(slide.Step(Car(0.12f, 0.12f, angle: 0.10f, gear: 4)), "upshift blanking dropped an active wall");
        });

        check("Slip wall: an airborne inside wheel over a kerb does not engage it, two spinning wheels do", () =>
        {
            var kerb = new Drive();
            Assert(!kerb.Run(0.150, Car(0.25f, 0.015f, angle: 0.03f)), "one free-spinning kerb wheel engaged the wall");
            var spin = new Drive();
            Assert(spin.Run(0.150, Car(0.25f, 0.25f, angle: 0.03f)), "both rear wheels spinning did not engage");

            // Kerb hops spike wheel acceleration like a breakaway. Learning from
            // them would drop the grip limit, and 0.09 slip (S = 1.1 on the
            // 0.08 prior) would then fire the wall.
            var learner = new Drive();
            for (int hop = 0; hop < 25; hop++)
            {
                learner.Run(1.0, Car(0.04f, 0.04f));
                learner.Run(0.048, Car(0.25f, 0.015f));
            }
            Assert(!learner.Run(0.100, Car(0.09f, 0.09f)), "kerb hops lowered the learned grip limit");
        });

        check("Slip wall: keeps the tyre type's grip limit until 15 slides", () =>
        {
            // The wheels break away from 0.04 slip, half the slick prior.
            var drive = new Drive();
            for (int slide = 1; slide <= 15; slide++)
            {
                Assert(drive.Wall.SlipScale == 0.08f, $"moved to {drive.Wall.SlipScale} after {slide - 1} slides");
                drive.Run(1.0, Car(0.04f, 0.04f));
                drive.Run(0.048, Car(0.25f, 0.25f));
            }
            // 15 slides at half the prior against its weight of 5: 0.625 of it.
            Assert(MathF.Abs(drive.Wall.SlipScale - 0.05f) < 0.001f, $"{drive.Wall.SlipScale} after 15 slides, not 0.05");
        });

        check("Slip wall: hysteresis holds, a throttle lift releases at once, stale packets clear it", () =>
        {
            // 54 km/h keeps the grip learner (> 65 km/h) on the 0.08 slick prior.
            const float slow = 15f;
            var hold = new Drive();
            Assert(hold.Run(0.064, Car(0.15f, 0.15f, v: slow)), "wall did not engage");
            // S = 1.0, between release 0.95 and engage 1.35.
            for (int i = 0; i < 20; i++)
                Assert(hold.Step(Car(0.08f, 0.08f, v: slow)), "wall dropped inside the hysteresis band");
            Assert(!hold.Step(Car(0.078f, 0.078f, gas: 0.6f, v: slow)), "a 0.2 throttle lift with falling slip did not release");

            // Partial lift (0.8 -> 0.6) with slip falling from S 1.875 to 1.75 releases.
            static Drive Lifted()
            {
                var drive = new Drive();
                Assert(drive.Run(0.064, Car(0.15f, 0.15f, v: slow)), "wall did not engage");
                Assert(!drive.Step(Car(0.14f, 0.14f, gas: 0.6f, v: slow)), "partial lift with falling slip did not release");
                return drive;
            }
            // Lifting further, then re-applying 0.4 throttle into the slide, re-arms it.
            var trough = Lifted();
            Assert(!trough.Run(0.100, Car(0.15f, 0.15f, gas: 0.3f, v: slow)), "wall re-engaged while lifted");
            Assert(trough.Run(0.064, Car(0.15f, 0.15f, gas: 0.7f, v: slow)), "re-applied throttle into the slide did not re-arm");
            // A lift that does not stop the slide: once the slide outgrows the
            // release point, the wall returns without more throttle.
            var regrow = Lifted();
            Assert(!regrow.Run(0.048, Car(0.15f, 0.15f, gas: 0.6f, v: slow)), "wall returned before the slide grew");
            Assert(regrow.Run(0.064, Car(0.17f, 0.17f, gas: 0.6f, v: slow)), "a growing slide after a partial lift did not bring the wall back");
            // At ~400 Hz, a one-packet dip while the slide still grows over
            // 15 ms is not "slip falling".
            var fast = new Drive();
            Assert(fast.Run(0.064, Car(0.15f, 0.15f, v: slow)), "wall did not engage");
            for (int i = 0; i < 40; i++)
            {
                float k = 0.15f + 0.001f * i - (i == 20 ? 0.003f : 0f);
                Assert(fast.Step(Car(k, k, gas: 0.6f, v: slow), 0.0025), "a one-packet dip during a partial lift dropped the wall");
            }

            var brief = new Drive();
            Assert(brief.Run(0.032, Car(0.15f, 0.15f)), "wall did not engage");
            double engaged = brief.Time;
            while (brief.Time < engaged + 0.080)
                Assert(brief.Step(Car(0f, 0f)), "wall released before its 100 ms minimum hold");
            brief.Run(0.064, Car(0f, 0f));
            Assert(!brief.Wall.Active, "wall outlived its hold and gap window");

            var stale = new Drive();
            Assert(stale.Run(0.064, Car(0.15f, 0.15f)), "wall did not engage");
            Assert(stale.Wall.ActiveAt(stale.Time + 0.100), "wall dropped before packets went stale");
            Assert(!stale.Wall.ActiveAt(stale.Time + 0.121), "a frozen packet kept the wall on");
            stale.Time += 0.200;
            Assert(!stale.Step(Car(0.15f, 0.15f)), "a wall or onset survived a 200 ms packet gap");

            var stall = new Drive();
            stall.Time += 0.030;
            Assert(!stall.Step(Car(0.15f, 0.15f)) && !stall.Step(Car(0.02f, 0.02f)),
                "one spike after a 46 ms packet stall engaged the wall");
        });

        check("Slip wall: a launch burnout cannot lock in wrong wheel sizes", () =>
        {
            var wall = new KinematicSlipWall(SlipPrior.Slick);
            double time = 1;
            bool Step(SlipWallInput input) { time += Frame; return wall.Update(input, time); }
            // Cold start: 50% rear wheelspin at 36 km/h seeds the rear scales low.
            for (int i = 0; i < 20; i++) Step(Car(0.5f, 0.5f, gas: 1f, v: 10f));
            for (int i = 0; i < 120; i++) Step(Car(0.02f, 0.02f));
            bool engaged = false;
            for (int i = 0; i < 6; i++) engaged |= Step(Car(0.15f, 0.15f));
            Assert(engaged, "rear wheel scales stayed locked to the burnout");
        });

        check("Slip wall: lifting while the wheels still spin after a launch doesn't leave wrong sizes or a wrong drivetrain", () =>
        {
            KinematicSlipWall After(float front, float rear, double coast)
            {
                var wall = new KinematicSlipWall(SlipPrior.Slick);
                double time = 1;
                void Run(double seconds, SlipWallInput input)
                { for (double end = time + seconds - 1e-6; time < end;) wall.Update(input, time += Frame); }
                Run(0.32, Car(rear, rear, gas: 1f, front: front, v: 10f));
                Run(0.08, Car(rear, rear, gas: 0f, front: front, v: 10f));
                Run(1, Car(0.02f, 0.02f));
                Run(coast, Car(0, 0, gas: 0.1f));
                Run(1, Car(0.05f, 0.05f));
                return wall;
            }
            static bool Right(KinematicSlipWall wall)
                => MathF.Abs(wall.Calibration.Scale.FrontLeft / 0.343f - 1) < 0.01f && MathF.Abs(wall.Calibration.Scale.RearLeft / 0.354f - 1) < 0.01f;

            Assert(Right(After(front: 0, rear: 0.5f, coast: 0.1)), "rear wheels: the spin was learned as their size");
            // Nothing tells that all four spin, so it takes some coasting.
            Assert(Right(After(front: 0.5f, rear: 0.5f, coast: 1)), "all wheels: the wrong size stayed");
            // Too little spin to notice, but enough to make the front wheels look driven.
            Assert(After(front: 0, rear: 0.08f, coast: 0).Drivetrain == Drivetrain.Front, "setup did not mistake it");
            Assert(After(front: 0, rear: 0.08f, coast: 1).Drivetrain == Drivetrain.Rear, "stayed front-wheel drive");
        });

        check("Slip wall: a rear-wheel drive car mistaken for all-wheel drive is corrected, a real one isn't", () =>
        {
            Drivetrain After(float front)
            {
                var wall = new KinematicSlipWall(SlipPrior.Slick);
                double time = 1;
                void Run(double seconds, SlipWallInput input)
                { for (double end = time + seconds; time < end;) wall.Update(input, time += Frame); }
                // Slow pit driving leaves the front wheel sizes 1.2% off.
                Run(1, Car(0, 0, front: -0.012f, gas: 0.1f));
                Run(0.5, Car(0.05f, 0.05f, front: front));
                Assert(wall.Drivetrain == Drivetrain.All, "setup did not mistake it");
                Run(1, Car(0, 0, gas: 0.1f));
                Run(1, Car(0.05f, 0.05f, front: front));
                return wall.Drivetrain;
            }
            Assert(After(front: 0f) == Drivetrain.Rear, "stayed all-wheel drive");
            Assert(After(front: 0.02f) == Drivetrain.All, "a real all-wheel drive car was changed");

            // The rear left wheel size reads 6% off for a moment, as after a slow corner.
            var lancer = new KinematicSlipWall(SlipPrior.Slick);
            double time = 1;
            void Run(double seconds, SlipWallInput input)
            { for (double end = time + seconds; time < end;) lancer.Update(input, time += Frame); }
            Run(1, Car(0, 0, gas: 0.1f));
            Run(0.5, Car(0.02f, 0.02f, front: 0.012f));
            Assert(lancer.Drivetrain == Drivetrain.All, "setup did not find all-wheel drive");
            Run(1, Car(0.08f, 0.02f, front: 0.004f));
            Assert(lancer.Drivetrain == Drivetrain.All, "one wrong wheel size undid all-wheel drive");
        });

        check("Slip wall: wheels dragged by the brake, a slide or gravel don't change what was learned", () =>
        {
            SlipWallInput dragged = Car(-0.1f, -0.1f, front: -0.1f, gas: 0f);
            foreach ((string moment, double braking, SlipWallInput input) in new[]
            {
                ("just after braking", 0.5, dragged), ("sideways", 0, Car(-0.1f, -0.1f, angle: 0.2f, front: -0.1f, gas: 0f)),
                ("on gravel or in the pit lane", 0, dragged with { MisleadingWheels = true })
            })
            {
                var drive = new Drive();
                drive.Run(braking, dragged with { Brake = 0.5f });
                drive.Run(0.25, input);
                Wheels<float> sizes = drive.Wall.Calibration.Scale;
                Assert(MathF.Abs(sizes.FrontLeft / 0.343f - 1) < 0.01f && MathF.Abs(sizes.RearLeft / 0.354f - 1) < 0.01f, $"{moment}: {sizes}");
            }

            // Recorded in the Lancer RS: gravel slows its driven front wheels to the car's speed.
            var lancer = new KinematicSlipWall(SlipPrior.Slick);
            double time = 1;
            void Run(double seconds, SlipWallInput input)
            { for (double end = time + seconds; time < end;) lancer.Update(input, time += Frame); }
            Run(1, Car(0, 0, gas: 0.1f));
            Run(0.5, Car(0.02f, 0.02f, front: 0.012f));
            Run(1, Car(0.065f, 0.065f, front: 0.002f) with { MisleadingWheels = true });
            Assert(lancer.Drivetrain == Drivetrain.All, "gravel undid all-wheel drive");
        });

        check("Slip wall: wheels still spinning in an upshift, or dragged by engine braking, don't change their size", () =>
        {
            foreach ((string moment, float from, float to, int gear) in new[]
                { ("upshift", 0.12f, 0.04f, 0), ("engine braking", 0f, -0.12f, 1) })
            {
                var drive = new Drive();
                for (int i = 0; i <= 10; i++)
                {
                    float slip = from + (to - from) * i / 10;
                    drive.Step(Car(slip, slip, gas: 0f, gear: gear, v: 20f));
                }
                float size = drive.Wall.Calibration.Scale.RearLeft;
                Assert(MathF.Abs(size / 0.354f - 1) < 0.01f, $"{moment}: {size}");
            }
        });

        check("Slip wall: the track width is learned, so a clean corner reads no slip", () =>
        {
            // AMS 2's sign: left wheels at v + halfTrack * yaw, halfTrack -0.8 m. Lateral
            // velocity cancels the yaw at the rear axle (1.3 m lever): zero slip angle.
            const float v = 20f, yaw = 0.5f, left = v - 0.8f * yaw, right = v + 0.8f * yaw;
            var corner = new SlipWallInput(v * 3.6f, 1.3f * yaw, v, yaw, 0.3f,
                left / 0.343f, right / 0.343f, left / 0.354f, right / 0.354f, 0.3f, 0.3f, 0f, 4);
            var drive = new Drive();
            drive.Step(corner);
            // Without the width the outer wheel reads 2% spin: 0.02 / 0.08 = 0.25.
            float before = drive.Wall.CombinedSlip;
            drive.Run(0.5, corner);
            Assert(before > 0.2f && drive.Wall.CombinedSlip < 0.05f, $"track width not learned: {before:0.000} -> {drive.Wall.CombinedSlip:0.000}");

            // In a slide, or when a driven front wheel spins, the inner wheel can be the faster one.
            drive.Run(2.0, corner with { OmegaFl = corner.OmegaFr, OmegaFr = corner.OmegaFl });
            drive.Step(corner);
            Assert(drive.Wall.CombinedSlip < 0.05f, $"a faster inner wheel turned the track width around: {drive.Wall.CombinedSlip:0.000}");
        });
    }
}
