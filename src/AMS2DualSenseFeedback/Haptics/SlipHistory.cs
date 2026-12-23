namespace AMS2DualSenseFeedback.Haptics;

// Recent slip values, to tell whether slip is falling.
internal sealed class SlipHistory
{
    private const int Size = 32;
    // At least one ~64 Hz frame, so a single-packet dip at a high read rate
    // cannot count as falling.
    private const double WindowSeconds = 0.015;

    private readonly double[] _time = new double[Size];
    private readonly float[] _slip = new float[Size];
    private int _count, _next;

    public void Add(double time, float slip)
    {
        _time[_next] = time;
        _slip[_next] = slip;
        _next = (_next + 1) % Size;
        _count = Math.Min(_count + 1, Size);
    }

    // Slip from the newest update at least WindowSeconds old (or the oldest
    // kept); -inf before any history so nothing reads as falling.
    public float Before(double time)
    {
        float found = float.NegativeInfinity;
        for (int k = 1; k <= _count; k++)
        {
            int index = (_next - k + Size) % Size;
            found = _slip[index];
            if (time - _time[index] >= WindowSeconds - 0.0005)
                break;
        }
        return found;
    }

    public void Clear() => _count = _next = 0;
}
