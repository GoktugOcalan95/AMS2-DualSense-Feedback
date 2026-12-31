using System.Diagnostics;
using System.Numerics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Sizes run from 0, where an effect starts, to 1, or are null without the effect. Kerb and
// off-track last as long as they are reported, the others are single hits.
internal readonly record struct ImmersiveSignals(float? Kerb, float? OffTrack, float? Bump, float? Landing,
    float? Collision, bool Shift);

internal sealed class ImmersiveDetector
{
    private enum Surface { Road, Kerb, OffTrack }

    // A longer gap in the telemetry is a pause.
    private const double MaxGap = 0.05;

    // Suspension speeds are compared with the car's normal level on tarmac, because some cars
    // move more all the time. The normal level is the running median.
    private const float NormalAtStart = 0.019f, NormalMin = 0.012f, NormalMax = 0.06f;
    private const float NormalChangePerSecond = 0.002f;
    private const float NormalMinSpeed = 20 / 3.6f;
    // A parked car still settles on its suspension.
    private const float ParkedSpeed = 1 / 3.6f;
    private const float RoughStart = 4f, RoughFull = 25f;
    private const float BumpStart = 5f, BumpFull = 20f;
    // How much harder a hit has to be to play right after another one. A bump often starts with a
    // smaller peak.
    private const float HarderBump = 1.2f;
    private const float LandingStart = 35f, LandingFull = 80f;

    // Hits on a kerb come about 13 ms apart, too fast for the motors, so the rumble holds
    // between them.
    private const double RoughFade = 0.06, RoughLinger = 0.1;
    private const double LandingWindow = 0.03;
    private const double BumpPause = 0.15, LandingPause = 0.5, CollisionPause = 0.5;

    // Change of the car's velocity over the window. The game's own acceleration misses most crashes.
    private const double CollisionWindow = 0.05;
    private const float CollisionStartG = 6f, CollisionFullG = 20f;

    // While shifting, the gear briefly shows neutral and several wrong gears.
    private const double GearSettled = 0.1, NeutralSettled = 0.5;

    // Digging in shakes far less up to the low speed, where this size plays at 20%.
    private const float DiggingLow = 0.08f, DiggingLowSpeed = 20 / 3.6f, DiggingFullSpeed = 60 / 3.6f;

    private readonly float[] _movement = new float[4];
    private readonly Surface[] _surface = new Surface[4];
    private readonly double[] _roughUntil = new double[4];
    private readonly double[] _compressedAt = new double[4];
    private readonly Queue<(double Time, Vector3 Velocity)> _recent = new();
    private double? _last;
    private string? _car;
    private float _normal;
    private float _bumpPeak, _lastBump;
    private double _bumpUntil, _landingUntil, _collisionSince;
    private float _collisionSize;
    private int _gear, _settledGear;
    private double _gearSince;
    private bool _shifting;

    // Wheelspin is the size of the throttle warning, or null without one.
    public ImmersiveSignals Update(TelemetrySnapshot t, float? wheelspin)
    {
        double now = t.ObservedTimestamp / (double)Stopwatch.Frequency;
        double dt = now - (_last ?? now);
        if (_last is null || dt is < 0 or > MaxGap || t.Session.CarName != _car)
        {
            Restart(t, now);
            dt = 0;
        }
        _last = now;

        float? collision = Collision(t, now);
        (float? kerb, float? offTrack, float? bump, float? landing) = Suspension(t, now, dt);
        // Wheels digging into grass or gravel shake the car, but hardly move the suspension.
        if (wheelspin is { } spin && OnLooseGround(t.Terrain))
        {
            float speed = Math.Clamp((t.SpeedMetersPerSecond - DiggingLowSpeed) / (DiggingFullSpeed - DiggingLowSpeed), 0f, 1f);
            offTrack = MathF.Max(offTrack ?? 0f, spin * (DiggingLow + (1f - DiggingLow) * speed));
        }
        return new ImmersiveSignals(kerb, offTrack, bump, landing, collision, Shift(t.Gear, now));
    }

    private void Restart(TelemetrySnapshot t, double now)
    {
        if (t.Session.CarName != _car) (_car, _normal) = (t.Session.CarName, NormalAtStart);
        Array.Clear(_movement);
        Array.Fill(_roughUntil, double.MinValue);
        Array.Fill(_compressedAt, double.MinValue);
        _recent.Clear();
        _bumpPeak = 0f;
        _bumpUntil = _landingUntil = _collisionSince = double.MinValue;
        _gear = _settledGear = t.Gear;
        _gearSince = now;
        _shifting = false;
    }

    // The surface tells kerbs and off-track from a bump, and the size a bump from a landing, so
    // one hit plays one effect.
    private (float? Kerb, float? OffTrack, float? Bump, float? Landing) Suspension(TelemetrySnapshot t, double now, double dt)
    {
        ReadOnlySpan<float> speeds = [t.SuspensionVelocity.FrontLeft, t.SuspensionVelocity.FrontRight,
            t.SuspensionVelocity.RearLeft, t.SuspensionVelocity.RearRight];
        ReadOnlySpan<uint> terrain = [t.Terrain.FrontLeft, t.Terrain.FrontRight, t.Terrain.RearLeft, t.Terrain.RearRight];
        float kerb = 0f, offTrack = 0f, road = 0f, hardest = 0f;
        int compressed = 0;
        bool onRough = false;
        for (int i = 0; i < 4; i++)
        {
            float speed = MathF.Abs(speeds[i]);
            _movement[i] = MathF.Max(speed, _movement[i] * (float)Math.Exp(-dt / RoughFade));
            if (SurfaceOf(terrain[i]) is not Surface.Road and Surface rough) (_surface[i], _roughUntil[i]) = (rough, now + RoughLinger);
            // Positive is compression.
            if (speeds[i] >= LandingStart * _normal) _compressedAt[i] = now;
            if (now - _compressedAt[i] <= LandingWindow) compressed++;
            hardest = MathF.Max(hardest, speeds[i]);

            if (now < _roughUntil[i])
            {
                onRough = true;
                if (_surface[i] == Surface.Kerb) kerb = MathF.Max(kerb, _movement[i]);
                else offTrack = MathF.Max(offTrack, _movement[i]);
            }
            else
            {
                road = MathF.Max(road, speed);
                if (t.SpeedMetersPerSecond >= NormalMinSpeed)
                    _normal = Math.Clamp(_normal + MathF.Sign(speed - _normal) * NormalChangePerSecond * (float)dt, NormalMin, NormalMax);
            }
        }
        if (t.SpeedMetersPerSecond < ParkedSpeed) return default;

        float? landing = null;
        if (now >= _landingUntil && compressed >= 2)
        {
            landing = Size(hardest / _normal, LandingStart, LandingFull);
            _landingUntil = now + LandingPause;
            (_lastBump, _bumpUntil) = (hardest, now + BumpPause);
        }

        float? bump = null;
        // Waits for the peak, one update later, to know the size.
        if (!onRough && road < _bumpPeak && (now >= _bumpUntil || _bumpPeak >= HarderBump * _lastBump))
        {
            bump = Size(_bumpPeak / _normal, BumpStart, BumpFull);
            (_lastBump, _bumpUntil) = (_bumpPeak, now + BumpPause);
        }
        _bumpPeak = !onRough && road >= BumpStart * _normal ? road : 0f;
        // Still the same bump.
        if (_bumpPeak > 0f && now < _bumpUntil) _bumpUntil = now + BumpPause;

        return (Rough(kerb), Rough(offTrack), bump, landing);

        float? Rough(float movement) => movement >= RoughStart * _normal ? Size(movement / _normal, RoughStart, RoughFull) : null;
    }

    private float? Collision(TelemetrySnapshot t, double now)
    {
        _recent.Enqueue((now, t.LocalVelocity));
        while (now - _recent.Peek().Time > CollisionWindow) _recent.Dequeue();
        (double time, Vector3 before) = _recent.Peek();
        double seconds = now - time;
        double since = now - _collisionSince;
        if (seconds < CollisionWindow / 2 || since is > CollisionWindow and < CollisionPause) return null;
        // The game stops the car at once in its pit box.
        if (t.PitMode != Ams2PitMode.None) return null;

        // The velocity is relative to the car, so it changes when the car turns without its path
        // turning, as in a spin. In a corner the path turns too, by over 6 G in fast formula cars,
        // and the velocity stays the same. Only a hit changes it either way, so take the smallest
        // change. The sign of the turn doesn't matter for a hit this size.
        float turn = t.AngularVelocity.Y * (float)seconds;
        float g = MathF.Min(Change(0f), MathF.Min(Change(turn), Change(-turn))) / (float)seconds / 9.81f;
        if (g < CollisionStartG) return null;
        // A hit is still growing when it is noticed, so it is reported again while it does.
        float size = Size(g, CollisionStartG, CollisionFullG);
        if (since >= CollisionPause) _collisionSince = now;
        else if (size <= _collisionSize) return null;
        return _collisionSize = size;

        float Change(float angle)
        {
            (float sin, float cos) = MathF.SinCos(angle);
            float x = before.X * cos - before.Z * sin, z = before.X * sin + before.Z * cos;
            return new Vector2(t.LocalVelocity.X - x, t.LocalVelocity.Z - z).Length();
        }
    }

    // True once per shift, as soon as the old gear is left.
    private bool Shift(int gear, double now)
    {
        if (gear != _gear) (_gear, _gearSince) = (gear, now);
        if (!_shifting && gear != _settledGear) return _shifting = true;
        if (now - _gearSince >= (gear == 0 ? NeutralSettled : GearSettled)) (_settledGear, _shifting) = (gear, false);
        return false;
    }

    // mTerrain: rumble strips and kerbs, then grass, gravel, sand and dirt.
    private static Surface SurfaceOf(uint terrain) => terrain switch
    {
        10 or 11 or 25 or 40 or 41 => Surface.Kerb,
        (>= 6 and <= 9) or (>= 15 and <= 18) or 22 or 24 or 27 or 28 or 42 or 43 => Surface.OffTrack,
        _ => IsFirm(terrain) ? Surface.OffTrack : Surface.Road
    };

    // Off the track but firm: grasscrete and astroturf. Run-off road (46) and painted concrete (48,
    // 49) are as smooth as the track, so they count as road.
    private static bool IsFirm(uint terrain) => terrain is 26 or 32;

    private static bool OnLooseGround(Wheels<uint> terrain)
    {
        ReadOnlySpan<uint> wheels = [terrain.FrontLeft, terrain.FrontRight, terrain.RearLeft, terrain.RearRight];
        int loose = 0;
        foreach (uint wheel in wheels)
            if (!IsFirm(wheel) && SurfaceOf(wheel) == Surface.OffTrack) loose++;
        return loose >= 2;
    }

    private static float Size(float value, float start, float full) => Math.Clamp((value - start) / (full - start), 0f, 1f);
}
