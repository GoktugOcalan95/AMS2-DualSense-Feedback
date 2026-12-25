using System.Diagnostics;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal enum ImmersiveEffect { Kerb, OffTrack, Bump, Landing, Collision, Shift, Engine }

// The Immersive mode: the warnings of the Focused mode, plus what the car is doing. The feel
// of each effect was chosen by hand in the effect tester.
internal sealed class ImmersiveVibration
{
    // Below this the engine is off.
    private const float MinRpm = 300f;
    private const float EngineLevel = 0.04f;

    // The test plays the Focused effects first. An effect with a range grows, and a hit plays
    // twice, at its weakest and its strongest.
    private const double TestEffectSeconds = 2, TestPauseSeconds = 0.4;
    public const double TestSeconds = GripVibration.TestSeconds + 7 * (TestPauseSeconds + TestEffectSeconds);

    private sealed record Hit(ImmersiveEffect Effect, float Size, long Since);

    private readonly ImmersiveDetector _detector = new();
    private TelemetrySnapshot? _telemetry;
    private ImmersiveSignals _signals;
    private Hit? _crash, _shift, _bump;

    // Warning is what the Focused mode plays, without the limiter, and null without a warning.
    public (float Large, float Small) Compute(long now, TelemetrySnapshot? telemetry, (float Large, float Small)? warning, bool limiter)
    {
        if (telemetry is null)
        {
            Stop();
            return warning ?? default;
        }
        if (telemetry != _telemetry)
        {
            _telemetry = telemetry;
            _signals = _detector.Update(telemetry);
            StartHits(now);
        }

        // The first of these that plays silences the rest.
        if (Level(_crash, now) is { } crash) return crash;
        if (warning is { } warned) return warned;
        if (Level(_shift, now) is { } shift) return shift;
        if (limiter) return (GripVibration.LimiterLevel, 0f);

        // These may overlap.
        (float Large, float Small) level = Engine(telemetry.MaxRpm > 0 ? telemetry.Rpm / telemetry.MaxRpm : 0f,
            telemetry.Rpm, telemetry.SpeedMetersPerSecond);
        if (_signals.Kerb is { } kerb) Add(Level(ImmersiveEffect.Kerb, kerb, 0));
        if (_signals.OffTrack is { } offTrack) Add(Level(ImmersiveEffect.OffTrack, offTrack, 0));
        Add(Level(_bump, now));
        return level;

        void Add((float Large, float Small)? other)
        {
            if (other is { } o) level = (MathF.Max(level.Large, o.Large), MathF.Max(level.Small, o.Small));
        }
    }

    // So nothing from before a pause plays after it.
    public void Stop()
    {
        _telemetry = null;
        _signals = default;
        _crash = _shift = _bump = null;
    }

    private void StartHits(long now)
    {
        if (_signals.Collision is { } collision)
        {
            // The detector reports a hit again while it grows.
            bool growing = _crash is { Effect: ImmersiveEffect.Collision } hit && Seconds(hit.Since, now) < 0.1;
            _crash = new(ImmersiveEffect.Collision, collision, growing ? _crash!.Since : now);
        }
        // A landing during a crash is part of it.
        else if (_signals.Landing is { } landing && Level(_crash, now) is null)
            _crash = new(ImmersiveEffect.Landing, landing, now);
        if (_signals.Shift) _shift = new(ImmersiveEffect.Shift, 1f, now);
        if (_signals.Bump is { } bump) _bump = new(ImmersiveEffect.Bump, bump, now);
    }

    private static (float Large, float Small)? Level(Hit? hit, long now)
        => hit is null ? null : Level(hit.Effect, hit.Size, Seconds(hit.Since, now));

    // Null once a hit is over.
    private static (float Large, float Small)? Level(ImmersiveEffect effect, float size, double age) => effect switch
    {
        ImmersiveEffect.Kerb => (0f, 0.15f + 0.65f * size),
        ImmersiveEffect.OffTrack => (0.15f + 0.65f * size, 0f),
        ImmersiveEffect.Bump => age < 0.06 ? (0.25f + 0.25f * size, 0f) : null,
        ImmersiveEffect.Landing => age < 0.35 ? ((0.7f + 0.3f * size) * (float)(1 - age / 0.35), 0f) : null,
        ImmersiveEffect.Collision => age < 0.3 ? (0.7f + 0.3f * size, 0.7f + 0.3f * size) : null,
        ImmersiveEffect.Shift => age < 0.06 ? (0.4f, 0.5f) : null,
        _ => null
    };

    // Most noticeable when standing still.
    private static (float Large, float Small) Engine(float revs, float rpm, float speed) => rpm < MinRpm ? default
        : (0f, EngineLevel * (0.7f + 0.3f * Math.Clamp(revs, 0f, 1f)) * (1f - 0.6f * Math.Clamp(speed * 3.6f / 120f, 0f, 1f)));

    public static (float Large, float Small) Test(GripVibration grips, long now, float progress)
    {
        if (WarningProgress(progress) is var warnings and < 1f) return grips.Test(now, warnings);
        if (InTest(progress) is not { } tested) return default;
        (ImmersiveEffect effect, float size) = tested;
        return effect switch
        {
            ImmersiveEffect.Engine => Engine(size, MinRpm, 0f),
            ImmersiveEffect.Kerb or ImmersiveEffect.OffTrack => Level(effect, size, 0)!.Value,
            _ => Level(effect, size < 0.5f ? 0f : 1f, size % 0.5f * TestEffectSeconds) ?? default
        };
    }

    // Null during a pause and after the Focused effects.
    public static (GripEffect Effect, float Size)? InWarningTest(float progress)
        => WarningProgress(progress) is var warnings and < 1f ? GripVibration.InTest(warnings) : null;

    private static float WarningProgress(float progress) => (float)(progress * TestSeconds / GripVibration.TestSeconds);

    // Null during a pause and while the Focused effects play.
    public static (ImmersiveEffect Effect, float Size)? InTest(float progress)
    {
        double seconds = progress * TestSeconds - GripVibration.TestSeconds - TestPauseSeconds;
        if (seconds < 0) return null;
        int index = Math.Min((int)(seconds / (TestEffectSeconds + TestPauseSeconds)), (int)ImmersiveEffect.Engine);
        double size = (seconds - index * (TestEffectSeconds + TestPauseSeconds)) / TestEffectSeconds;
        return size > 1 ? null : ((ImmersiveEffect)index, (float)size);
    }

    private static double Seconds(long since, long now) => (now - since) / (double)Stopwatch.Frequency;
}
