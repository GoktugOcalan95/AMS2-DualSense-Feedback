using AMS2DualSenseFeedback.Haptics;

namespace AMS2DualSenseFeedback.Hardware.DualSense;

internal static class DualSenseReportBuilder
{
    // Protocol content, including the report ID. Windows can require a larger
    // transfer buffer (for example, 64 bytes on the DualSense Edge).
    public const int UsbReportLength = 48;

    // One report owns vibration, adaptive triggers and lights. The flags mirror
    // DS4Windows; without AccurateRumbleMode the motors feel much harsher at
    // the same strength.
    private const byte ValidMergedFeedback = 0x0F;
    private const byte ValidSecondaryFeedback = 0x55;
    private const byte AccurateRumbleMode = 0x06;

    public static void BuildUsb(in FeedbackFrame frame, Span<byte> report, bool initializeLights)
    {
        report.Clear();
        report[0] = 0x02;
        report[1] = ValidMergedFeedback;
        report[2] = ValidSecondaryFeedback;
        report[3] = frame.RightActuator;
        report[4] = frame.LeftActuator;
        frame.RightTrigger.WriteTo(report.Slice(11, 11));
        frame.LeftTrigger.WriteTo(report.Slice(22, 11));
        report[39] = AccurateRumbleMode;
        // Ends the firmware light animation, on the first report only: repeating
        // it would fight the lightbar colour. The player LED bytes (43-44) stay
        // zero: dark.
        report[42] = initializeLights ? (byte)0x02 : (byte)0;
        report[45] = frame.Light.Red;
        report[46] = frame.Light.Green;
        report[47] = frame.Light.Blue;
    }
}
