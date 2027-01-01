using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Where the tyres' grip limit is assumed to be: the same number as slip ratio and as slip
// angle (rad). In the recordings every tarmac car's limit is close to one value, wet or dry.
// Cars built for dirt take more slip, on tarmac too, so this goes by the car and not the surface.
internal static class SlipLimit
{
    public const float Tarmac = 0.08f, Dirt = 0.14f;

    // Class names as AMS 2 spells them (GUI\HUD_1_6\HUD_ColoursDefs.xml). Not the tyre: the
    // game calls theirs just "Dry".
    private static readonly string[] DirtClasses = ["RX", "Kartcross", "F-Dirt"];

    public static float For(SessionInfo session)
        => DirtClasses.Contains(session.CarClass, StringComparer.OrdinalIgnoreCase) ? Dirt : Tarmac;
}
