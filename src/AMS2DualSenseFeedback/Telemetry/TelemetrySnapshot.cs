using System.Diagnostics;
using System.Numerics;

namespace AMS2DualSenseFeedback.Telemetry;

internal readonly record struct Wheels<T>(T FrontLeft, T FrontRight, T RearLeft, T RearRight);

// Names that only change with the car, tyres or track.
internal sealed record SessionInfo(string CarName, string CarClass, string Track, string TrackVariation,
    Wheels<string> TyreCompound);

// One consistent shared-memory update. Axis signs are AMS 2's, unconverted.
internal sealed class TelemetrySnapshot
{
    public required long ObservedTimestamp { get; init; }
    public required uint Sequence { get; init; }
    public required SessionInfo Session { get; init; }
    public uint Version { get; init; }
    public uint BuildVersion { get; init; }
    public Ams2GameState GameState { get; init; }
    public uint SessionState { get; init; }
    public uint RaceState { get; init; }
    public Ams2PitMode PitMode { get; init; }
    public float SpeedMetersPerSecond { get; init; }
    public float Rpm { get; init; }
    public float MaxRpm { get; init; }
    public int Gear { get; init; }
    // Not positive when the game doesn't say.
    public int GearCount { get; init; }
    public float Throttle { get; init; }
    public float UnfilteredThrottle { get; init; }
    public float Brake { get; init; }
    public float UnfilteredBrake { get; init; }
    public float Clutch { get; init; }
    public float Steering { get; init; }
    public float UnfilteredSteering { get; init; }
    public float EngineTorque { get; init; }
    public Vector3 LocalVelocity { get; init; }
    public Vector3 AngularVelocity { get; init; }
    public Vector3 LocalAcceleration { get; init; }
    public Wheels<float> TyreRps { get; init; }
    public Wheels<uint> TyreFlags { get; init; }
    public Wheels<uint> Terrain { get; init; }
    public Wheels<float> SuspensionTravel { get; init; }
    public Wheels<float> SuspensionVelocity { get; init; }
    // Pitch, heading and roll in rad.
    public Vector3 Orientation { get; init; }
    // Height in the car, and above the road.
    public Wheels<float> TyreY { get; init; }
    public Wheels<float> TyreHeightAboveGround { get; init; }
    // A fixed point of the car, not its centre of mass, which LocalVelocity is measured at.
    public Vector3 WorldPosition { get; init; }
    public uint CarFlags { get; init; }
    // The game sets this bit only while TC cuts the throttle.
    public bool TractionControlActive => (CarFlags & (1 << 6)) != 0;
    public bool AntiLockActive { get; init; }
    public int AntiLockSetting { get; init; }
    public int TractionControlSetting { get; init; }
    public float RainDensity { get; init; }
    public float SnowDensity { get; init; }
    public uint CurrentLap { get; init; }
    public uint LapsCompleted { get; init; }
    public float LapDistance { get; init; }
    public float CurrentLapTime { get; init; }
    public float LastLapTime { get; init; }
    public float BestLapTime { get; init; }
}

internal enum DrivingState
{
    // No fresh telemetry.
    None,
    // Paused, in menus, in the garage or watching a replay.
    Inactive,
    // Stationary in the pit box: normal feedback, but testing is allowed.
    PitBox,
    Driving
}

internal static class DrivingStates
{
    private static readonly long StaleTicks = (long)(0.120 * Stopwatch.Frequency);

    public static DrivingState Classify(TelemetrySnapshot? snapshot, long now)
    {
        if (snapshot is null || now - snapshot.ObservedTimestamp > StaleTicks)
            return DrivingState.None;
        if (snapshot.GameState != Ams2GameState.Playing || snapshot.PitMode == Ams2PitMode.InGarage)
            return DrivingState.Inactive;
        return snapshot.PitMode == Ams2PitMode.InPit && snapshot.SpeedMetersPerSecond < 0.5f
            ? DrivingState.PitBox
            : DrivingState.Driving;
    }
}
