namespace AMS2DualSenseFeedback.Hardware.DualSense;

internal readonly record struct TriggerEffect(
    byte Mode,
    byte P0 = 0, byte P1 = 0, byte P2 = 0, byte P3 = 0, byte P4 = 0,
    byte P5 = 0, byte P6 = 0, byte P7 = 0, byte P8 = 0, byte P9 = 0)
{
    public static TriggerEffect Off => new(0x05);

    // Resistance per travel zone (ten zones, released to fully pulled), 0-8 each.
    public static TriggerEffect FeedbackZones(ReadOnlySpan<byte> strengths)
    {
        if (strengths.Length != 10)
            throw new ArgumentException("Ten trigger zones are required.", nameof(strengths));

        ushort active = 0;
        uint packed = 0;
        for (int index = 0; index < 10; index++)
        {
            int strength = Math.Min((int)strengths[index], 8);
            if (strength == 0)
                continue;

            active |= (ushort)(1 << index);
            packed |= (uint)(strength - 1) << (index * 3);
        }

        return active == 0 ? Off : new TriggerEffect(
            0x21,
            (byte)active,
            (byte)(active >> 8),
            (byte)packed,
            (byte)(packed >> 8),
            (byte)(packed >> 16),
            (byte)(packed >> 24));
    }

    // A pulse of one amplitude (1-8) from a travel zone (0-9) to the end, light
    // in between.
    public static TriggerEffect Vibration(byte position, byte amplitude, byte frequency)
    {
        ushort active = 0;
        uint packed = 0;
        for (int index = position; index < 10; index++)
        {
            active |= (ushort)(1 << index);
            packed |= (uint)(amplitude - 1) << (index * 3);
        }
        return new TriggerEffect(
            0x26,
            (byte)active,
            (byte)(active >> 8),
            (byte)packed,
            (byte)(packed >> 8),
            (byte)(packed >> 16),
            (byte)(packed >> 24),
            P8: frequency);
    }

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
