using System.Diagnostics;

namespace AMS2DualSenseFeedback.Haptics;

internal enum GripEffect { Throttle, Brake, Slide }

// The Focused mode: which motor runs says what is wrong, its strength how much.
// Too much throttle is the small motor, in the right grip next to R2. Too much
// brake is the large one, in the left grip next to L2, and a slide is both. All
// sizes run from 0, where an effect starts, to 1. Chosen by hand in the effect
// tester, where a small motor on its own couldn't be felt pulsing faster than twice
// a second, and changes in it couldn't be felt at all while the large one ran.
internal sealed class GripVibration
{
    // The brake pulses, to stand out from a slide.
    private const double BrakeCycleSeconds = 1 / 3d;
    private const float LargeMin = 0.20f, LargeMax = 1.00f;
    // The small motor feels weaker.
    private const float SmallMin = 0.40f, SmallMax = 1.00f;
    // Rear slip angle, where 1 is the car's learned limit. In 12 recorded laps a
    // lower start also played on nearly every pass of a corner taken cleanly.
    private const float SlideStart = 1.38f, SlideFull = 2f;
    // Below the start, so a slide that hovers around it doesn't flicker.
    private const float SlideEnd = 1.2f;

    // The test plays each effect in turn, growing from its weakest to its strongest.
    private const double TestEffectSeconds = 2, TestPauseSeconds = 0.4;
    public const double TestSeconds = 3 * TestEffectSeconds + 2 * TestPauseSeconds;

    private long? _brakingSince;
    private bool _sliding;

    // Throttle and brake are how far past the limit each one is, or null without a
    // warning. Each motor plays the stronger of its effects, so none hides another.
    public (float Large, float Small) Compute(long now, float? throttle, float? brake, float rearSlide)
    {
        _sliding = rearSlide >= (_sliding ? SlideEnd : SlideStart);
        float slide = Math.Clamp((rearSlide - SlideStart) / (SlideFull - SlideStart), 0f, 1f);
        return Play(now, throttle, brake, _sliding ? slide : null);
    }

    public (float Large, float Small) Test(long now, float progress)
    {
        (GripEffect Effect, float Size)? tested = InTest(progress);
        return Play(now, SizeOf(GripEffect.Throttle), SizeOf(GripEffect.Brake), SizeOf(GripEffect.Slide));

        float? SizeOf(GripEffect effect) => tested is { } t && t.Effect == effect ? t.Size : null;
    }

    // Null during a pause.
    public static (GripEffect Effect, float Size)? InTest(float progress)
    {
        double seconds = progress * TestSeconds;
        int index = Math.Min((int)(seconds / (TestEffectSeconds + TestPauseSeconds)), (int)GripEffect.Slide);
        double size = (seconds - index * (TestEffectSeconds + TestPauseSeconds)) / TestEffectSeconds;
        return size > 1 ? null : ((GripEffect)index, (float)size);
    }

    private (float Large, float Small) Play(long now, float? throttle, float? brake, float? slide)
    {
        if (brake is null) _brakingSince = null;
        else _brakingSince ??= now;
        bool pulse = _brakingSince is { } since
            && (now - since) / (double)Stopwatch.Frequency % BrakeCycleSeconds < BrakeCycleSeconds / 2;
        return (MathF.Max(Level(pulse ? brake : null, LargeMin, LargeMax), Level(slide, LargeMin, LargeMax)),
            MathF.Max(Level(throttle, SmallMin, SmallMax), Level(slide, SmallMin, SmallMax)));
    }

    private static float Level(float? size, float min, float max) => size is { } s ? min + (max - min) * s : 0f;
}
