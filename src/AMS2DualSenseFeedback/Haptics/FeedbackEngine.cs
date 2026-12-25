using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

internal sealed class FeedbackEngine(EffectPreview preview)
{
    private const float VanillaTestLevel = 0.5f;
    // Pedal travel where the feedback tests start: 60% of R2, 50% of L2. The wall
    // pushes the finger back, so it needs a clear lift to end (45% and 35%), or it
    // would switch on and off by itself.
    private const byte ThrottleTestStart = 153, ThrottleTestEnd = 115;
    private const byte BrakeTestStart = 128, BrakeTestEnd = 89;

    private readonly GripVibration _grips = new();
    private readonly ImmersiveVibration _immersive = new();
    private readonly SlipFeedback _slip = new();
    private readonly RevLimiter _limiter = new();
    private readonly ShiftLight _shift = new();
    private readonly Lightbar _lightbar = new();
    private readonly PedalWarning _throttleWarning = new();
    private readonly PedalWarning _brakeWarning = new();
    private bool _throttleTestPressed;
    private bool _brakeTestPressed;

    public SlipReading? Slip => _slip.Reading;
    public BrakeReading? BrakeSlip => _slip.Brake;
    public UndersteerReading? Understeer => _slip.Understeer;
    public float? ShiftRpm => _shift.ShiftRpm;

    public FeedbackFrame Compute(long now, AppSettings settings, DrivingState driving, TelemetrySnapshot? telemetry,
        byte nativeLarge, byte nativeSmall, byte leftTrigger, byte rightTrigger)
    {
        (PreviewEffect test, float progress) = preview.Update(now, driving);
        bool live = driving is DrivingState.Driving or DrivingState.PitBox;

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
        (float? throttleSlip, float? brakeSlip, float? understeer) = _slip.Update(now, telemetry, live);
        throttle = _throttleWarning.Compute(now, throttleSlip is not null || _throttleTestPressed, settings.ThrottleFeedbackType)
            ?? throttle;
        brake = _brakeWarning.Compute(now, brakeSlip is not null || _brakeTestPressed, settings.BrakeFeedbackType) ?? brake;

        TelemetrySnapshot? driven = live ? telemetry : null;
        bool limiter = _limiter.Update(driven);
        if (!live || settings.VibrationMode == VibrationMode.Vanilla) _grips.EndSlide();
        if (!live || settings.VibrationMode != VibrationMode.Immersive) _immersive.Stop();
        // The grips warn whatever the pedals are set to.
        (float large, float small) = test switch
        {
            PreviewEffect.VanillaVibration => (VanillaTestLevel, VanillaTestLevel),
            PreviewEffect.FocusedVibration => _grips.Test(now, progress),
            PreviewEffect.ImmersiveVibration => ImmersiveVibration.Test(_grips, now, progress),
            _ when !live => default,
            _ when settings.VibrationMode == VibrationMode.Vanilla => (nativeLarge / 255f, nativeSmall / 255f),
            _ when settings.VibrationMode == VibrationMode.Focused => Warnings(limiter),
            _ => Immersive()
        };
        float strength = settings.VibrationPercent / 100f;

        bool timeToShift = _shift.Update(driven, _slip.Reading?.Drivetrain ?? Drivetrain.Unknown);
        LightColor light = _lightbar.Compute(now, settings, driven, timeToShift);
        if (test == PreviewEffect.Lights && Lightbar.InTest(settings, progress) is { } tested)
            light = Lightbar.Color(tested);

        return new FeedbackFrame(ToByte(large * strength), ToByte(small * strength), brake, throttle, light);

        (float Large, float Small) Warnings(bool withLimiter)
            => _grips.Compute(now, throttleSlip, brakeSlip, _slip.Reading?.RearSlide ?? 0f, understeer, withLimiter);

        (float Large, float Small) Immersive()
        {
            (float Large, float Small) warnings = Warnings(withLimiter: false);
            return _immersive.Compute(now, telemetry, _grips.Warning ? warnings : null, limiter);
        }
    }

    private static byte ToByte(float level) => (byte)MathF.Round(Math.Clamp(level, 0f, 1f) * 255f);
}
