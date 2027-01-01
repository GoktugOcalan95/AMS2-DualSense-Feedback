using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Learns where the axles and the centre of mass are, which AMS 2 doesn't give. It does give the
// position of one fixed point of the car, and how high the road is under each tyre:
// - The rear wheels cross the same bumps as the front ones, a wheelbase later. The road heights
//   at both axles only match with the right distances from that point to each axle.
// - In a turn that point moves sideways at another speed than the centre of mass, by the
//   distance between them times the yaw rate.
// Both take a few corners and straights. Until then it uses a typical car.
internal sealed class CarDimensions
{
    private const float TypicalWheelbase = 2.6f, TypicalRearAxle = 1.30f;

    private const double MinSpeed = 8; // m/s
    private const double MaxGapSeconds = 0.1;

    // The road is compared in blocks of 10 m, each with the 5 m before it for the front wheels.
    private const double Step = 0.1; // m
    private const int BlockSteps = 100, MinWheelbaseSteps = 7, MaxWheelbaseSteps = 50;
    private const int Wheelbases = MaxWheelbaseSteps - MinWheelbaseSteps + 1;
    // In tighter turns the rear wheels take another line than the front ones.
    private const double MaxCurvature = 0.02; // 1/m
    // How closely the heights can match at best.
    private const double HeightError = 0.0002; // m

    private const double TurnSeconds = 0.024;
    // The sideways speed can't differ more than this, unless the car was moved.
    private const double MaxDifference = 3; // m/s

    // Enough to trust what both halves of the drive agree on.
    private const int MinBlocks = 20;
    private const double MinTurning = 0.5; // rad²/s
    private const double MaxDisagreement = 0.1; // m
    // How much of the height difference the right distances may leave, against wrong ones.
    private const double MaxLeft = 0.25;

    // Heights of the road at each axle, as if the axle were at the position point, and the
    // sine of the car's pitch.
    private readonly record struct Road(double Front, double Rear, double Pitch);

    private readonly Road[] _road = new Road[MaxWheelbaseSteps + BlockSteps];
    private readonly Match[] _block = new Match[Wheelbases];
    private readonly double[] _height = new double[BlockSteps], _tilt = new double[BlockSteps];
    private readonly Evidence _all = new();
    private readonly Evidence[] _halves = [new(), new()];
    private int _filled;
    private double _sinceStep;

    private bool _started;
    private double _lastTime, _lastMove;
    private (double X, double Z) _lastPosition;
    private Road _lastRoad;
    private Motion _lastMotion;
    private double _turnStart;
    private (double X, double Z) _turnPosition;
    private Motion _turn;

    public float Wheelbase { get; private set; } = TypicalWheelbase;
    // How far the rear axle is behind the centre of mass.
    public float RearAxle { get; private set; } = TypicalRearAxle;

    public void Reset()
    {
        _started = false;
        _all.Clear();
        foreach (Evidence half in _halves) half.Clear();
        (Wheelbase, RearAxle) = (TypicalWheelbase, TypicalRearAxle);
    }

    public void Update(TelemetrySnapshot t, double time)
    {
        (double X, double Z) position = (t.WorldPosition.X, t.WorldPosition.Z);
        var motion = new Motion(-t.LocalVelocity.Z, t.LocalVelocity.X, t.AngularVelocity.Y, t.Orientation.Y);
        var road = new Road(Height(t.TyreY.FrontLeft, t.TyreY.FrontRight, t.TyreHeightAboveGround.FrontLeft, t.TyreHeightAboveGround.FrontRight),
            Height(t.TyreY.RearLeft, t.TyreY.RearRight, t.TyreHeightAboveGround.RearLeft, t.TyreHeightAboveGround.RearRight),
            Math.Sin(t.Orientation.X));
        double dt = time - _lastTime, moved = Distance(position, _lastPosition);
        bool usable = t.PitMode == Ams2PitMode.None && motion.Forward > MinSpeed;
        // The game can also put the car somewhere else.
        if (!_started || !usable || dt is <= 0 or > MaxGapSeconds || moved > 2 * motion.Forward * (time - _lastMove) + 0.5)
        {
            _started = usable;
            RestartRoad();
            RestartTurn();
            Remember();
            return;
        }

        motion = motion with { Heading = _lastMotion.Heading + Math.IEEERemainder(motion.Heading - _lastMotion.Heading, Math.Tau) };
        _turn += 0.5 * dt * (motion + _lastMotion);
        if (time - _turnStart >= TurnSeconds)
        {
            AddTurn();
            RestartTurn();
        }
        // The position can stay the same for an update.
        if (moved < 1e-4)
        {
            (_lastTime, _lastMotion) = (time, motion);
            return;
        }
        if (Math.Abs(motion.Yaw) > MaxCurvature * motion.Forward) RestartRoad();
        else AddRoad(moved, road);
        Remember();

        double Height(float leftTyre, float rightTyre, float leftGap, float rightGap)
            => t.WorldPosition.Y + 0.5 * ((double)leftTyre - leftGap + rightTyre - rightGap);

        void RestartRoad()
        {
            _filled = 0;
            _sinceStep = 0;
        }

        void RestartTurn() => (_turnStart, _turnPosition, _turn) = (time, position, default);

        void Remember()
        {
            (_lastTime, _lastMotion) = (time, motion);
            (_lastMove, _lastPosition, _lastRoad) = (time, position, road);
        }

        void AddTurn()
        {
            double seconds = time - _turnStart;
            Motion average = 1 / seconds * _turn;
            (double sin, double cos) = Math.SinCos(average.Heading);
            double difference = (cos * (position.X - _turnPosition.X) - sin * (position.Z - _turnPosition.Z)) / seconds - average.Sideways;
            if (Math.Abs(difference) > MaxDifference) return;
            _all.AddTurn(average, difference, seconds);
            _halves[(int)(time / 2) % 2].AddTurn(average, difference, seconds);
        }
    }

    private void AddRoad(double moved, Road road)
    {
        double at = Step - _sinceStep;
        for (; at <= moved; at += Step)
        {
            double share = at / moved;
            _road[_filled++] = new(_lastRoad.Front + share * (road.Front - _lastRoad.Front),
                _lastRoad.Rear + share * (road.Rear - _lastRoad.Rear), _lastRoad.Pitch + share * (road.Pitch - _lastRoad.Pitch));
            if (_filled < _road.Length) continue;
            AddBlock();
            Learn();
            Array.Copy(_road, BlockSteps, _road, 0, MaxWheelbaseSteps);
            _filled = MaxWheelbaseSteps;
        }
        _sinceStep = moved - (at - Step);
    }

    // For each wheelbase: how the heights differ, and how moving both axles along the car
    // would change that.
    private void AddBlock()
    {
        double best = double.MaxValue;
        for (int i = 0; i < Wheelbases; i++)
        {
            int steps = i + MinWheelbaseSteps;
            for (int j = 0; j < BlockSteps; j++)
            {
                Road rear = _road[MaxWheelbaseSteps + j], front = _road[MaxWheelbaseSteps + j - steps];
                _height[j] = rear.Rear - front.Front - steps * Step * front.Pitch;
                _tilt[j] = rear.Pitch - front.Pitch;
            }
            Flatten(_height);
            Flatten(_tilt);
            _block[i] = default;
            for (int j = 0; j < BlockSteps; j++)
                _block[i] += new Match(_height[j] * _height[j], _height[j] * _tilt[j], _tilt[j] * _tilt[j]);
            best = Math.Min(best, _block[i].Left);
        }
        // Where nothing matches well, such as over kerbs, a block says less.
        double weight = 1 / (best / BlockSteps + HeightError * HeightError);
        _halves[_all.Blocks % 2].AddBlock(_block, weight);
        _all.AddBlock(_block, weight);
    }

    // Takes out the average and the slope: only bumps show where the axles are.
    private static void Flatten(double[] values)
    {
        double average = values.Average(), middle = (values.Length - 1) / 2.0, slope = 0, spread = 0;
        for (int i = 0; i < values.Length; i++)
        {
            slope += (i - middle) * values[i];
            spread += (i - middle) * (i - middle);
        }
        slope /= spread;
        for (int i = 0; i < values.Length; i++) values[i] -= average + slope * (i - middle);
    }

    private void Learn()
    {
        if (_all.Blocks < MinBlocks || _all.Turning < MinTurning || _all.Dimensions is not { } all
            || _halves[0].Dimensions is not { } one || _halves[1].Dimensions is not { } other
            || Math.Abs(one.Wheelbase - other.Wheelbase) > MaxDisagreement
            || Math.Abs(one.RearAxle - other.RearAxle) > MaxDisagreement) return;
        (Wheelbase, RearAxle) = ((float)all.Wheelbase, (float)all.RearAxle);
    }

    private static double Distance((double X, double Z) a, (double X, double Z) b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    private readonly record struct Motion(double Forward, double Sideways, double Yaw, double Heading)
    {
        public static Motion operator +(Motion a, Motion b)
            => new(a.Forward + b.Forward, a.Sideways + b.Sideways, a.Yaw + b.Yaw, a.Heading + b.Heading);
        public static Motion operator *(double k, Motion m) => new(k * m.Forward, k * m.Sideways, k * m.Yaw, k * m.Heading);
    }

    // Sums of products for one wheelbase.
    private readonly record struct Match(double HeightHeight, double HeightTilt, double TiltTilt)
    {
        // How far behind the position point the rear axle matches best, and what that leaves.
        public double RearAxle => TiltTilt > 0 ? HeightTilt / TiltTilt : 0;
        public double Left => HeightHeight - RearAxle * HeightTilt;

        public static Match operator +(Match a, Match b)
            => new(a.HeightHeight + b.HeightHeight, a.HeightTilt + b.HeightTilt, a.TiltTilt + b.TiltTilt);
        public static Match operator *(double k, Match m) => new(k * m.HeightHeight, k * m.HeightTilt, k * m.TiltTilt);
    }

    private sealed class Evidence
    {
        private readonly Match[] _matches = new Match[Wheelbases];
        private double _yawYaw, _yawForward, _forwardForward, _yawDifference, _forwardDifference;

        public int Blocks { get; private set; }
        public double Turning => _yawYaw;

        public void Clear()
        {
            Array.Clear(_matches);
            _yawYaw = _yawForward = _forwardForward = _yawDifference = _forwardDifference = 0;
            Blocks = 0;
        }

        public void AddBlock(Match[] block, double weight)
        {
            for (int i = 0; i < Wheelbases; i++) _matches[i] += weight * block[i];
            Blocks++;
        }

        public void AddTurn(in Motion m, double difference, double seconds)
        {
            _yawYaw += seconds * m.Yaw * m.Yaw;
            _yawForward += seconds * m.Yaw * m.Forward;
            _forwardForward += seconds * m.Forward * m.Forward;
            _yawDifference += seconds * m.Yaw * difference;
            _forwardDifference += seconds * m.Forward * difference;
        }

        // Null where the best match doesn't stand out.
        public (double Wheelbase, double RearAxle)? Dimensions
        {
            get
            {
                int best = 0;
                double worst = 0;
                for (int i = 0; i < Wheelbases; i++)
                {
                    if (_matches[i].Left < _matches[best].Left) best = i;
                    worst = Math.Max(worst, _matches[i].Left);
                }
                double determinant = _yawYaw * _forwardForward - _yawForward * _yawForward;
                if (best is 0 or Wheelbases - 1 || _matches[best].Left > MaxLeft * worst || determinant <= 0) return null;

                // Between the steps, at the bottom of a parabola.
                double before = _matches[best - 1].Left, at = _matches[best].Left, after = _matches[best + 1].Left;
                double part = 0.5 * (before - after) / (before - 2 * at + after);
                double rearAxle = _matches[best].RearAxle
                    + Math.Abs(part) * (_matches[best + Math.Sign(part)].RearAxle - _matches[best].RearAxle);
                // A car that points slightly aside of where it goes adds a part that grows with speed.
                double centreOfMass = (_yawDifference * _forwardForward - _forwardDifference * _yawForward) / determinant;
                (double Wheelbase, double RearAxle) found = ((best + MinWheelbaseSteps + part) * Step, rearAxle - centreOfMass);
                return found.RearAxle > 0 && found.RearAxle < found.Wheelbase ? found : null;
            }
        }
    }
}
