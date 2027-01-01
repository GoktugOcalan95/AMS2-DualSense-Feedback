using System.Numerics;
using System.Runtime.InteropServices;

namespace AMS2DualSenseFeedback.Telemetry;

// The fields this app uses from AMS 2's SharedMemory.h, version 14
// (<AMS 2>\Support\SharedMemory\AMS2_SharedMemoryExampleApp). Offsets follow
// the header's native C layout. Wheels are front left, front right, rear left,
// rear right; vectors are x, y, z.
[StructLayout(LayoutKind.Explicit, Size = Size)]
internal unsafe struct Ams2SharedMemoryPage
{
    public const int Size = 20700;
    public const uint SupportedVersion = 14;
    public const int NameLength = 64;
    public const int CompoundLength = 40;
    public const int MaxParticipants = 64;

    [FieldOffset(0)] public uint Version;
    [FieldOffset(4)] public uint BuildVersion;
    [FieldOffset(8)] public uint GameState;
    [FieldOffset(12)] public uint SessionState;
    [FieldOffset(16)] public uint RaceState;
    [FieldOffset(20)] public int ViewedParticipantIndex;
    [FieldOffset(28)] public fixed byte Participants[MaxParticipants * ParticipantInfo.Size];
    [FieldOffset(6428)] public float UnfilteredThrottle;
    [FieldOffset(6432)] public float UnfilteredBrake;
    [FieldOffset(6436)] public float UnfilteredSteering;
    [FieldOffset(6444)] public fixed byte CarName[NameLength];
    [FieldOffset(6508)] public fixed byte CarClassName[NameLength];
    [FieldOffset(6576)] public fixed byte TrackLocation[NameLength];
    [FieldOffset(6640)] public fixed byte TrackVariation[NameLength];
    [FieldOffset(6716)] public float BestLapTime;
    [FieldOffset(6720)] public float LastLapTime;
    [FieldOffset(6724)] public float CurrentTime;
    [FieldOffset(6808)] public uint PitMode;
    [FieldOffset(6816)] public uint CarFlags;
    [FieldOffset(6848)] public float Speed;
    [FieldOffset(6852)] public float Rpm;
    [FieldOffset(6856)] public float MaxRpm;
    [FieldOffset(6860)] public float Brake;
    [FieldOffset(6864)] public float Throttle;
    [FieldOffset(6868)] public float Clutch;
    [FieldOffset(6872)] public float Steering;
    [FieldOffset(6876)] public int Gear;
    [FieldOffset(6880)] public int GearCount;
    [FieldOffset(6888)] public byte AntiLockActive;
    [FieldOffset(6908)] public fixed float Orientation[3];
    [FieldOffset(6920)] public fixed float LocalVelocity[3];
    [FieldOffset(6944)] public fixed float AngularVelocity[3];
    [FieldOffset(6956)] public fixed float LocalAcceleration[3];
    [FieldOffset(6992)] public fixed uint TyreFlags[4];
    [FieldOffset(7008)] public fixed uint Terrain[4];
    [FieldOffset(7024)] public fixed float TyreY[4];
    [FieldOffset(7040)] public fixed float TyreRps[4];
    [FieldOffset(7104)] public fixed float TyreHeightAboveGround[4];
    [FieldOffset(7300)] public float RainDensity;
    [FieldOffset(7320)] public uint SequenceNumber;
    [FieldOffset(7340)] public fixed float SuspensionTravel[4];
    [FieldOffset(7356)] public fixed float SuspensionVelocity[4];
    [FieldOffset(7392)] public float EngineTorque;
    [FieldOffset(19388)] public fixed byte TyreCompound[4 * CompoundLength];
    [FieldOffset(20572)] public float SnowDensity;
    [FieldOffset(20660)] public int AntiLockSetting;
    [FieldOffset(20664)] public int TractionControlSetting;

    [StructLayout(LayoutKind.Explicit, Size = Size)]
    public struct ParticipantInfo
    {
        public const int Size = 100;
        [FieldOffset(68)] public Vector3 WorldPosition;
        [FieldOffset(80)] public float CurrentLapDistance;
        [FieldOffset(88)] public uint LapsCompleted;
        [FieldOffset(92)] public uint CurrentLap;
    }
}

// mGameState
internal enum Ams2GameState : uint
{
    Exited,
    FrontEnd,
    Playing,
    Paused,
    InMenuTimeTicking,
    Restarting,
    Replay,
    FrontEndReplay
}

// mPitMode
internal enum Ams2PitMode : uint
{
    None,
    DrivingIntoPits,
    InPit,
    DrivingOutOfPits,
    InGarage,
    DrivingOutOfGarage
}
