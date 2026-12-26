using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Decides whether a higher gear is left. The game can report too few gears: the Copa Truck has 6,
// not 5. So a gear above the reported count counts from the first time it is used.
internal sealed class TopGear
{
    private string _car = "";
    private int _highest;

    // Telemetry is null unless the car is live.
    public bool Reached(TelemetrySnapshot? telemetry)
    {
        if (telemetry is not { } t) return false;
        // The name is blank for a moment while a session loads or unloads.
        if (t.Session.CarName.Length != 0 && t.Session.CarName != _car)
            (_car, _highest) = (t.Session.CarName, 0);
        _highest = Math.Max(_highest, t.Gear);
        return t.GearCount > 0 && t.Gear >= Math.Max(t.GearCount, _highest);
    }
}
