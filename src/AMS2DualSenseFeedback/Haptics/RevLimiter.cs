using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Decides when the engine is held on its limiter and a higher gear would help.
internal sealed class RevLimiter
{
    // Share of the car's maximum RPM. On the limiter the RPM bounces, in the recorded
    // cars down to 98.1%, so a higher end would switch the warning on and off.
    private const float Start = 0.995f, End = 0.98f;
    // Below this a launch with spinning wheels holds the limiter, and shifting up is wrong.
    private const float MinSpeed = 50 / 3.6f;
    private const float MinThrottle = 0.5f;

    private bool _on;

    // Telemetry is null unless the car is live. Shifting up or lifting needs no check of
    // its own to end the warning, as the RPM falls below the end within 0.1 s.
    public bool Update(TelemetrySnapshot? telemetry)
    {
        if (telemetry is not { MaxRpm: > 0 } t)
            return _on = false;
        float rpm = t.Rpm / t.MaxRpm;
        if (_on)
            return _on = rpm >= End;

        bool topGear = t.GearCount > 0 && t.Gear >= t.GearCount;
        return _on = rpm >= Start && t.Gear > 0 && !topGear
            && t.UnfilteredThrottle >= MinThrottle && t.SpeedMetersPerSecond >= MinSpeed;
    }
}
