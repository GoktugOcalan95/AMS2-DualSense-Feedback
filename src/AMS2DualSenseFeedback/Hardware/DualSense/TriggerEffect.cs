namespace AMS2DualSenseFeedback.Hardware.DualSense;

internal readonly record struct TriggerEffect(
    byte Mode,
    byte P0 = 0, byte P1 = 0, byte P2 = 0, byte P3 = 0, byte P4 = 0,
    byte P5 = 0, byte P6 = 0, byte P7 = 0, byte P8 = 0, byte P9 = 0)
{
    public static TriggerEffect Off => new(0x05);

    // One force (0-255) over the whole travel.
    public static TriggerEffect Resistance(byte force) => new(0x01, 0, force);

    // Not an official mode. In hand it is a stiff wall with a buzz in it.
    public static TriggerEffect SimpleVibration(byte frequency, byte amplitude) => new(0x06, frequency, amplitude);

    public void WriteTo(Span<byte> destination)
    {
        destination[0] = Mode;
        destination[1] = P0;
        destination[2] = P1;
        destination[3] = P2;
        destination[4] = P3;
        destination[5] = P4;
        destination[6] = P5;
        destination[7] = P6;
        destination[8] = P7;
        destination[9] = P8;
        destination[10] = P9;
    }
}
