using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed class FeedbackEngine(EffectPreview preview)
{
    private const float VibrationTestLevel = 0.5f;
    // Just above where the highest quiet threshold is fully open (1.5 x 15%).
    private const float QuietTestPeak = 0.25f;
    // Pedal travel where the feedback tests start: 60% of R2, 50% of L2. The wall
    // pushes the finger back, so it needs a clear lift to end (45% and 35%), or it
    // would switch on and off by itself.
    private const byte ThrottleTestStart = 153, ThrottleTestEnd = 115;
    private const byte BrakeTestStart = 128, BrakeTestEnd = 89;

    private readonly GameVibration _vibration = new();
    private readonly SlipFeedback _slip = new();
    private readonly ShiftLight _shift = new();
    private readonly Lightbar _lightbar = new();
    private readonly PedalWarning _throttleWarning = new();
    private readonly PedalWarning _brakeWarning = new();
    private bool _throttleTestPressed;
    private bool _brakeTestPressed;

    public SlipReading? Slip => _slip.Reading;
    public BrakeReading? BrakeSlip => _slip.Brake;
    public float? ShiftRpm => _shift.ShiftRpm;

    public FeedbackFrame Compute(long now, AppSettings settings, DrivingState driving, TelemetrySnapshot? telemetry,
        byte nativeLarge, byte nativeSmall, byte leftTrigger, byte rightTrigger)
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

        TriggerEffect throttle = live || test is PreviewEffect.ThrottleResistance or PreviewEffect.ThrottleFeedback
            ? PedalResistance.Effect(settings.ThrottleResistanceCurve, settings.ThrottleResistanceStrength, rightTrigger)
            : TriggerEffect.Off;
        TriggerEffect brake = live || test is PreviewEffect.BrakeResistance or PreviewEffect.BrakeFeedback
            ? PedalResistance.Effect(settings.BrakeResistanceCurve, settings.BrakeResistanceStrength, leftTrigger)
            : TriggerEffect.Off;

        _throttleTestPressed = test == PreviewEffect.ThrottleFeedback
            && rightTrigger >= (_throttleTestPressed ? ThrottleTestEnd : ThrottleTestStart);
        _brakeTestPressed = test == PreviewEffect.BrakeFeedback
            && leftTrigger >= (_brakeTestPressed ? BrakeTestEnd : BrakeTestStart);
        (bool throttleSlips, bool brakeSlips) = _slip.Update(now, telemetry, live);
        // The grip pulses come after the multiplier and threshold, so neither changes them.
        Warn(_throttleWarning, throttleSlips || _throttleTestPressed, settings.ThrottleFeedbackType, ref throttle);
        Warn(_brakeWarning, brakeSlips || _brakeTestPressed, settings.BrakeFeedbackType, ref brake);

        void Warn(PedalWarning warning, bool active, FeedbackType type, ref TriggerEffect pedal)
        {
            (TriggerEffect? trigger, float gripLarge, float gripSmall) = warning.Compute(now, active, type);
            pedal = trigger ?? pedal;
            large = Combine(large, gripLarge);
            small = Combine(small, gripSmall);
        }

        TelemetrySnapshot? driven = live ? telemetry : null;
        bool timeToShift = _shift.Update(driven, _slip.Reading?.Drivetrain ?? Drivetrain.Unknown);
        LightColor light = _lightbar.Compute(now, settings, driven, timeToShift);
        if (test == PreviewEffect.Lights && Lightbar.InTest(settings, progress) is { } tested)
            light = Lightbar.Color(tested);

        return new FeedbackFrame(ToByte(large), ToByte(small), brake, throttle, light);
    }

    // Adds two levels without ever passing 1.
    private static float Combine(float a, float b) => 1f - (1f - a) * (1f - b);

    private static byte ToByte(float level) => (byte)MathF.Round(Math.Clamp(level, 0f, 1f) * 255f);
}
