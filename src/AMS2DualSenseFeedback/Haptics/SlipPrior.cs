using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Haptics;

// Where a tyre's grip limit is assumed to be until the detector has learned it:
// slip ratio and slip angle (rad).
internal readonly record struct SlipPrior(float Kappa, float Alpha)
{
    public static readonly SlipPrior Slick = new(0.08f, 0.08f);
    public static readonly SlipPrior Road = new(0.11f, 0.12f);
    public static readonly SlipPrior Vintage = new(0.15f, 0.18f);
    public static readonly SlipPrior Wet = new(0.07f, 0.07f);
    public static readonly SlipPrior Dirt = new(0.22f, 0.22f);

    // Class names as AMS 2 spells them (GUI\HUD_1_6\HUD_ColoursDefs.xml), matched
    // from the start. Anything not listed counts as a slick.
    private static readonly string[] DirtClasses = ["RX", "Kartcross", "F-Dirt"];
    private static readonly string[] VintageClasses =
        ["F-Vintage", "F-Retro", "TC60S", "TC70S", "OldStock", "Opala79"];
    private static readonly string[] RoadClasses =
        ["Street", "Hypercars", "Supercars", "Hot Cars", "Cat", "CopaClassic", "CopaFusca", "CopaUno", "F-Vee",
         "Opala86", "KartRental"];

    public static SlipPrior For(SessionInfo session, float rainDensity)
    {
        string compound = session.TyreCompound.RearLeft;
        if (ClassIs(DirtClasses) || CompoundHas("dirt", "gravel", "terrain", "snow"))
            return Dirt;
        if (rainDensity > 0.1f || CompoundHas("wet", "rain", "intermediate"))
            return Wet;
        if (ClassIs(VintageClasses) || CompoundHas("vintage", "bias"))
            return Vintage;
        return ClassIs(RoadClasses) || CompoundHas("semi", "street", "road") ? Road : Slick;

        bool ClassIs(string[] names)
            => names.Any(name => session.CarClass.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        bool CompoundHas(params string[] words)
            => words.Any(word => compound.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}
