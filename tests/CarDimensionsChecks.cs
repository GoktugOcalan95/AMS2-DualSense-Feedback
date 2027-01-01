using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Telemetry;

internal static class CarDimensionsChecks
{
    private static void Assert(bool ok, string why)
    { if (!ok) throw new InvalidOperationException(why); }

    // All from the position point, in m. The last one is how far the centre of mass is behind it.
    private sealed record Body(float Front, float Rear, float CentreOfMass);

    // Drives straights and corners to both sides over a road with bumps of many lengths.
    private static CarDimensions Drive(Body body, double seconds, bool corners = true)
    {
        var random = new Random(1);
        (double Height, double Length, double Phase)[] waves = Enumerable.Range(0, 60)
            .Select(_ => (Height: 0.002 * random.NextDouble(), Length: 1.5 + 20 * random.NextDouble(), Phase: 7 * random.NextDouble())).ToArray();
        double Road(double at) => 20 + waves.Sum(w => w.Height * Math.Sin(Math.Tau * at / w.Length + w.Phase));

        const double frame = 0.008, speed = 30;
        var car = new CarDimensions();
        double x = 500, z = -800, heading = 1, along = 0;
        for (double time = 1; time < 1 + seconds; time += frame)
        {
            double yaw = corners ? 0.5 * Math.Max(0, Math.Sin(time)) * Math.Sign(Math.Sin(time / 2)) : 0;
            double sideways = -1.5 * yaw;
            // A body that follows the road only in part, and dives a little.
            double front = Road(along + body.Front), rear = Road(along - body.Rear);
            double pitch = 0.5 * (front - rear) / (body.Front + body.Rear) + 0.01 * Math.Sin(3 * time);
            double height = 0.5 * (front + rear) + 0.3;
            float frontGap = (float)(height + body.Front * Math.Sin(pitch) - front), rearGap = (float)(height - body.Rear * Math.Sin(pitch) - rear);
            car.Update(new TelemetrySnapshot
            {
                ObservedTimestamp = 0, Sequence = 2, Session = new("", "", "", "", default),
                LocalVelocity = new((float)sideways, 0, (float)-speed), AngularVelocity = new(0, (float)yaw, 0),
                Orientation = new((float)pitch, (float)heading, 0), WorldPosition = new((float)x, (float)height, (float)z),
                TyreY = new(0, 0, 0, 0), TyreHeightAboveGround = new(frontGap, frontGap, rearGap, rearGap)
            }, time);

            // A point further forward moves further aside in a turn.
            double aside = sideways + body.CentreOfMass * yaw, middle = heading - yaw * frame / 2;
            x += frame * (aside * Math.Cos(middle) - speed * Math.Sin(middle));
            z += frame * (-aside * Math.Sin(middle) - speed * Math.Cos(middle));
            // AMS 2's heading falls while the yaw rate is positive.
            heading -= yaw * frame;
            along += frame * speed;
        }
        return car;
    }

    public static void Run(Action<string, Action> check)
    {
        check("Car dimensions: learned from the road and the corners, typical ones until then", () =>
        {
            // A kart, a rear-engined car and a truck.
            foreach (Body body in new[] { new Body(0.52f, 0.54f, 0.09f), new Body(1.23f, 1.22f, 0.23f), new Body(1.54f, 1.75f, -0.24f) })
            {
                CarDimensions car = Drive(body, 40);
                float wheelbase = body.Front + body.Rear, rearAxle = body.Rear - body.CentreOfMass;
                Assert(MathF.Abs(car.Wheelbase - wheelbase) < 0.05f && MathF.Abs(car.RearAxle - rearAxle) < 0.05f,
                    $"{body}: {car.Wheelbase:0.00} and {car.RearAxle:0.00}, not {wheelbase:0.00} and {rearAxle:0.00}");
            }
            // Straights say nothing about the centre of mass.
            CarDimensions straight = Drive(new(0.52f, 0.54f, 0.09f), 40, corners: false);
            Assert(straight is { Wheelbase: 2.6f, RearAxle: 1.3f }, $"guessed {straight.Wheelbase:0.00} and {straight.RearAxle:0.00}");
        });
    }
}
