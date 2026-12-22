using AMS2DualSenseFeedback.Hardware.DualSense;

namespace AMS2DualSenseFeedback.Haptics;

internal readonly record struct FeedbackFrame(
    byte LeftActuator,
    byte RightActuator,
    TriggerEffect LeftTrigger,
    TriggerEffect RightTrigger)
{
    public static readonly FeedbackFrame Off = new(0, 0, TriggerEffect.Off, TriggerEffect.Off);
}
