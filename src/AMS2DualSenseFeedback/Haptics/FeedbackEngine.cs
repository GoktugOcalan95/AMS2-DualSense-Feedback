using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed class FeedbackEngine(EffectPreview preview)
{
    private const float VibrationTestLevel = 0.5f;
    // Just above where the highest quiet threshold is fully open (1.5 x 15%).
    private const float QuietTestPeak = 0.25f;

    private readonly GameVibration _vibration = new();

    public FeedbackFrame Compute(long now, AppSettings settings, DrivingState driving,
        byte nativeLarge, byte nativeSmall)
    {
        (PreviewEffect test, float progress) = preview.Update(now, driving);
        bool live = driving is DrivingState.Driving or DrivingState.PitBox;

        float large = live ? nativeLarge / 255f : 0f;
        float small = live ? nativeSmall / 255f : 0f;
        if (test == PreviewEffect.GameVibration)
            large = small = VibrationTestLevel;
        else if (test == PreviewEffect.QuietThreshold)
            // Rises evenly after the multiplier, so the point where it becomes
            // noticeable is the threshold itself.
            large = small = settings.GameVibrationPercent == 0 ? 0f
                : QuietTestPeak * progress / (settings.GameVibrationPercent / 100f);
        (large, small) = _vibration.Process(now, large, small, settings);

        return new FeedbackFrame(
            ToByte(large),
            ToByte(small),
            live || test == PreviewEffect.BrakeResistance
                ? PedalResistance.Brake(settings.BrakeResistance) : TriggerEffect.Off,
            live || test == PreviewEffect.ThrottleResistance
                ? PedalResistance.Throttle(settings.ThrottleResistance) : TriggerEffect.Off);
    }

    private static byte ToByte(float level) => (byte)MathF.Round(Math.Clamp(level, 0f, 1f) * 255f);
}
