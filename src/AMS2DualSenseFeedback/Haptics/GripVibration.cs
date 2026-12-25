using System.Diagnostics;

namespace AMS2DualSenseFeedback.Haptics;

internal enum GripEffect { Throttle, Brake, Understeer, Slide, Limiter }

// The Focused mode, and the warnings of the Immersive one: which motor runs says what is wrong, its strength how much.
// Too much throttle is the small motor, in the right grip next to R2. Too much
// brake is the large one, in the left grip next to L2, understeer pulses it, and a rear
// slide is both. Staying on the rev limiter is the large one too, which is clear without a
// feel of its own because it only plays on the throttle. All sizes run from 0, where an
// effect starts, to 1. Chosen by hand in the effect tester, where a small motor on its own
// couldn't be felt pulsing faster than twice a second, and changes in it couldn't be felt
// at all while the large one ran.
internal sealed class GripVibration
{
    // Understeer pulses rather than the brake, because its warnings last long enough for a
    // second pulse more often.
    private const double UndersteerCycleSeconds = 1 / 3d;
    private const float LargeMin = 0.20f, LargeMax = 1.00f;
    // The small motor feels weaker.
    private const float SmallMin = 0.40f, SmallMax = 1.00f;
    public const float LimiterLevel = 0.60f;
    // Rear slip angle, where 1 is the tyre type's assumed limit. In the recorded drives
    // of 8 cars a lower start also played in corners taken cleanly, and this one still
    // caught every slide of 10 degrees or more.
    private const float SlideStart = 1.47f, SlideFull = 2.13f;
    // Below the start, so a slide that hovers around it doesn't flicker.
    private const float SlideEnd = 1.28f;

    // The test plays each effect in turn, growing from its weakest to its strongest
    // if it has a range.
    private const double TestEffectSeconds = 2, TestPauseSeconds = 0.4;
    public const double TestSeconds = 5 * TestEffectSeconds + 4 * TestPauseSeconds;

    private long? _understeerSince;
    private bool _sliding;

    // On for as long as a warning lasts, also between two pulses. The limiter doesn't count.
    public bool Warning { get; private set; }

    // Throttle, brake and understeer are how far past the limit each one is, or null without a
    // warning. Each motor plays the stronger of its effects, so none hides another. The
    // limiter only plays alone: with the throttle warning it would feel like a slide.
    public (float Large, float Small) Compute(long now, float? throttle, float? brake, float rearSlide, float? understeer,
        bool limiter)
    {
        _sliding = rearSlide >= (_sliding ? SlideEnd : SlideStart);
        float? slide = _sliding ? Math.Clamp((rearSlide - SlideStart) / (SlideFull - SlideStart), 0f, 1f) : null;
        return Play(now, throttle, brake, understeer, slide, limiter);
    }

    // So a slide cut off by a pause has to pass the start again.
    public void EndSlide() => _sliding = false;

    public (float Large, float Small) Test(long now, float progress)
    {
        (GripEffect Effect, float Size)? tested = InTest(progress);
        return Play(now, SizeOf(GripEffect.Throttle), SizeOf(GripEffect.Brake), SizeOf(GripEffect.Understeer),
            SizeOf(GripEffect.Slide), SizeOf(GripEffect.Limiter) is not null);

        float? SizeOf(GripEffect effect) => tested is { } t && t.Effect == effect ? t.Size : null;
    }

    // Null during a pause.
    public static (GripEffect Effect, float Size)? InTest(float progress)
    {
        double seconds = progress * TestSeconds;
        int index = Math.Min((int)(seconds / (TestEffectSeconds + TestPauseSeconds)), (int)GripEffect.Limiter);
        double size = (seconds - index * (TestEffectSeconds + TestPauseSeconds)) / TestEffectSeconds;
        return size > 1 ? null : ((GripEffect)index, (float)size);
    }

    private (float Large, float Small) Play(long now, float? throttle, float? brake, float? understeer, float? slide,
        bool limiter)
    {
        if (understeer is null) _understeerSince = null;
        else _understeerSince ??= now;
        bool pulse = _understeerSince is { } since
            && (now - since) / (double)Stopwatch.Frequency % UndersteerCycleSeconds < UndersteerCycleSeconds / 2;
        Warning = throttle is not null || brake is not null || understeer is not null || slide is not null;
        if (limiter && !Warning)
            return (LimiterLevel, 0f);
        return (Strongest(LargeMin, LargeMax, brake, pulse ? understeer : null, slide),
            Strongest(SmallMin, SmallMax, throttle, slide));
    }

    private static float Strongest(float min, float max, params float?[] sizes)
        => sizes.Max() is { } size ? min + (max - min) * size : 0f;
}
