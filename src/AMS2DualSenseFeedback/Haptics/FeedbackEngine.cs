using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed class FeedbackEngine(EffectPreview preview)
{
    private const float VibrationTestLevel = 0.5f;
    // Just above where the highest quiet threshold is fully open (1.5 x 15%).
    private const float QuietTestPeak = 0.25f;
    // The slip test starts at 60% R2 travel. The wall pushes the finger back, so
    // it needs a clear lift to end, or it would switch on and off by itself.
    private const byte SlipTestStart = 153, SlipTestEnd = 115;

    private readonly GameVibration _vibration = new();
    private readonly SlipFeedback _slip = new();
    private readonly ShiftLight _shift = new();
    private readonly Lightbar _lightbar = new();
    private bool _slipTestPressed;
    private bool _wasSlipping;
    private long _slippingSince;

    public SlipReading? Slip => _slip.Reading;
    public float? ShiftRpm => _shift.ShiftRpm;

    public FeedbackFrame Compute(long now, AppSettings settings, DrivingState driving, TelemetrySnapshot? telemetry,
        byte nativeLarge, byte nativeSmall, byte rightTrigger)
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

        TriggerEffect throttle = live || test is PreviewEffect.ThrottleResistance or PreviewEffect.SlipFeedback
            ? PedalResistance.Throttle(settings.ThrottleResistance) : TriggerEffect.Off;
        _slipTestPressed = test == PreviewEffect.SlipFeedback
            && rightTrigger >= (_slipTestPressed ? SlipTestEnd : SlipTestStart);
        bool slipping = _slip.Update(now, telemetry, live, settings.SlipActivation) || _slipTestPressed;
        slipping &= settings.SlipType != SlipType.Off;
        if (slipping)
        {
            if (!_wasSlipping) _slippingSince = now;
            throttle = SlipFeedback.Trigger(settings.SlipType, settings.SlipStrength);
            // After the multiplier and threshold, so neither changes it.
            (float tickLarge, float tickSmall) =
                SlipFeedback.GripTick(settings.SlipType, settings.SlipStrength, now - _slippingSince);
            large = Combine(large, tickLarge);
            small = Combine(small, tickSmall);
        }
        _wasSlipping = slipping;

        TelemetrySnapshot? driven = live ? telemetry : null;
        bool timeToShift = _shift.Update(driven, _slip.Reading?.Drivetrain ?? Drivetrain.Unknown);
        LightColor light = test switch
        {
            PreviewEffect.ShiftLight => Lightbar.Shift,
            PreviewEffect.TcLight => Lightbar.Tc,
            PreviewEffect.AbsLight => Lightbar.Abs,
            _ => _lightbar.Compute(now, settings, driven, timeToShift)
        };

        return new FeedbackFrame(
            ToByte(large),
            ToByte(small),
            live || test == PreviewEffect.BrakeResistance
                ? PedalResistance.Brake(settings.BrakeResistance) : TriggerEffect.Off,
            throttle,
            light);
    }

    // Adds two levels without ever passing 1.
    private static float Combine(float a, float b) => 1f - (1f - a) * (1f - b);

    private static byte ToByte(float level) => (byte)MathF.Round(Math.Clamp(level, 0f, 1f) * 255f);
}
