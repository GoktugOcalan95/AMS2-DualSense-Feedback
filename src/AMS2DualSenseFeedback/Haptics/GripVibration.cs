using System.Diagnostics;

namespace AMS2DualSenseFeedback.Haptics;

// The Focused mode's two effects in the grips. Pulses mean "ease off", a smooth
// rumble means "the rear is sliding". Both grow, and were chosen by hand in the
// effect tester. Large is the motor in the left grip, small the one in the right.
internal sealed class GripVibration
{
    // In step with the pedal's taps, which start at the same moment.
    private const double CycleSeconds = 0.100, PulseSeconds = 0.050;
    private const float PulseMin = 0.10f, PulseMax = 0.60f;
    private const float SlideMin = 0.20f, SlideMax = 1.00f;
    // Rear slip angle, where 1 is the car's learned limit. In 12 recorded laps a
    // lower start also played on nearly every pass of a corner taken cleanly.
    private const float SlideStart = 1.38f, SlideFull = 2f;
    // Below the start, so a slide that hovers around it doesn't flicker.
    private const float SlideEnd = 1.2f;

    // Both only while a test runs: the slide grows, the warning takes over and
    // eases, then the slide fades.
    public const double TestSeconds = 5.4;
    private const double TestSlideSeconds = 1.5;

    private long? _pulsingSince;
    private bool _sliding;

    // The warning is how far past the limit it is, from 0 to 1, or null without
    // one. It silences the slide, also between two pulses.
    public (float Large, float Small) Compute(long now, float? warning, float rearSlide)
    {
        _sliding = rearSlide >= (_sliding ? SlideEnd : SlideStart);
        float slide = Math.Clamp((rearSlide - SlideStart) / (SlideFull - SlideStart), 0f, 1f);
        return Play(now, warning, _sliding ? slide : null);
    }

    public (float Large, float Small) Test(long now, float progress)
    {
        double seconds = progress * TestSeconds;
        double fromEnd = Math.Min(seconds, TestSeconds - seconds);
        return fromEnd < TestSlideSeconds
            ? Play(now, null, (float)(fromEnd / TestSlideSeconds))
            : Play(now, (float)((fromEnd - TestSlideSeconds) / (TestSeconds / 2 - TestSlideSeconds)), null);
    }

    private (float Large, float Small) Play(long now, float? warning, float? slide)
    {
        if (warning is not { } amount)
        {
            _pulsingSince = null;
            return (0f, slide is { } size ? SlideMin + (SlideMax - SlideMin) * size : 0f);
        }
        _pulsingSince ??= now;
        double phase = (now - _pulsingSince.Value) / (double)Stopwatch.Frequency % CycleSeconds;
        float level = phase < PulseSeconds ? PulseMin + (PulseMax - PulseMin) * amount : 0f;
        return (level, level);
    }
}
