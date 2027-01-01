using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Text;

namespace AMS2DualSenseFeedback.Telemetry;

internal sealed unsafe class Ams2SharedMemoryReader(string mapName = "$pcars2$") : IDisposable
{
    private const int NamesLength = 4 * Ams2SharedMemoryPage.NameLength;
    private const int CompoundsLength = 4 * Ams2SharedMemoryPage.CompoundLength;

    private readonly byte[] _names = new byte[NamesLength + CompoundsLength];
    private readonly byte[] _sessionNames = new byte[NamesLength + CompoundsLength];
    private SessionInfo? _session;
    private MemoryMappedFile? _mapping;
    private MemoryMappedViewAccessor? _view;
    private Ams2SharedMemoryPage* _page;
    private uint _lastSequence;

    // The version last seen, when it is too old to have every field we read.
    public uint? UnsupportedVersion { get; private set; }

    public bool TryConnect()
    {
        if (_page != null)
            return true;
        try
        {
            _mapping = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
            _view = _mapping.CreateViewAccessor(0, Ams2SharedMemoryPage.Size, MemoryMappedFileAccess.Read);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Not created yet, or smaller than the layout we know.
            Disconnect();
            return false;
        }

        byte* pointer = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _page = (Ams2SharedMemoryPage*)(pointer + _view.PointerOffset);
        // Another tool can keep a dead session's mapping alive. Only an update
        // after this point proves that the game is publishing.
        _lastSequence = Volatile.Read(ref _page->SequenceNumber);
        return true;
    }

    // Null when there is nothing new or the update is broken.
    public TelemetrySnapshot? TryReadNext()
    {
        if (_page == null)
            return null;

        // Odd while the game is writing.
        uint sequence = Volatile.Read(ref _page->SequenceNumber);
        if (sequence == _lastSequence || (sequence & 1) != 0)
            return null;

        Ams2SharedMemoryPage* page = _page;
        // The game has only ever appended fields, so a newer version still
        // reads correctly; the capture records which one it was.
        uint version = page->Version;
        if (version < Ams2SharedMemoryPage.SupportedVersion)
        {
            // Zero is a mapping the game hasn't filled in yet.
            UnsupportedVersion = version == 0 ? null : version;
            return null;
        }
        UnsupportedVersion = null;

        new ReadOnlySpan<byte>(page->CarName, 2 * Ams2SharedMemoryPage.NameLength).CopyTo(_names);
        new ReadOnlySpan<byte>(page->TrackLocation, 2 * Ams2SharedMemoryPage.NameLength)
            .CopyTo(_names.AsSpan(2 * Ams2SharedMemoryPage.NameLength));
        new ReadOnlySpan<byte>(page->TyreCompound, CompoundsLength).CopyTo(_names.AsSpan(NamesLength));

        int viewed = page->ViewedParticipantIndex;
        Ams2SharedMemoryPage.ParticipantInfo participant = viewed is >= 0 and < Ams2SharedMemoryPage.MaxParticipants
            ? ((Ams2SharedMemoryPage.ParticipantInfo*)page->Participants)[viewed]
            : default;

        var snapshot = new TelemetrySnapshot
        {
            ObservedTimestamp = Stopwatch.GetTimestamp(),
            Sequence = sequence,
            Session = ReadSession(),
            Version = version,
            BuildVersion = page->BuildVersion,
            GameState = (Ams2GameState)page->GameState,
            SessionState = page->SessionState,
            RaceState = page->RaceState,
            PitMode = (Ams2PitMode)page->PitMode,
            SpeedMetersPerSecond = page->Speed,
            Rpm = page->Rpm,
            MaxRpm = page->MaxRpm,
            Gear = page->Gear,
            GearCount = page->GearCount,
            Throttle = page->Throttle,
            UnfilteredThrottle = page->UnfilteredThrottle,
            Brake = page->Brake,
            UnfilteredBrake = page->UnfilteredBrake,
            Clutch = page->Clutch,
            Steering = page->Steering,
            UnfilteredSteering = page->UnfilteredSteering,
            EngineTorque = page->EngineTorque,
            LocalVelocity = Vector(page->LocalVelocity),
            AngularVelocity = Vector(page->AngularVelocity),
            LocalAcceleration = Vector(page->LocalAcceleration),
            TyreRps = PerWheel(page->TyreRps),
            TyreFlags = PerWheel(page->TyreFlags),
            Terrain = PerWheel(page->Terrain),
            SuspensionTravel = PerWheel(page->SuspensionTravel),
            SuspensionVelocity = PerWheel(page->SuspensionVelocity),
            Orientation = Vector(page->Orientation),
            TyreY = PerWheel(page->TyreY),
            TyreHeightAboveGround = PerWheel(page->TyreHeightAboveGround),
            WorldPosition = participant.WorldPosition,
            CarFlags = page->CarFlags,
            AntiLockActive = page->AntiLockActive != 0,
            AntiLockSetting = page->AntiLockSetting,
            TractionControlSetting = page->TractionControlSetting,
            RainDensity = page->RainDensity,
            SnowDensity = page->SnowDensity,
            CurrentLap = participant.CurrentLap,
            LapsCompleted = participant.LapsCompleted,
            LapDistance = participant.CurrentLapDistance,
            CurrentLapTime = page->CurrentTime,
            LastLapTime = page->LastLapTime,
            BestLapTime = page->BestLapTime
        };

        Thread.MemoryBarrier();
        if (Volatile.Read(ref page->SequenceNumber) != sequence)
            return null;
        _lastSequence = sequence;
        return IsFinite(snapshot) ? snapshot : null;
    }

    // One broken value would stop the app or spoil what the detectors have learned. A sum
    // with a broken value in it is broken too.
    private static bool IsFinite(TelemetrySnapshot t)
        => float.IsFinite(t.SpeedMetersPerSecond + t.Rpm + t.MaxRpm + t.Throttle + t.UnfilteredThrottle + t.Brake + t.Clutch
            + t.Steering + t.EngineTorque + t.RainDensity + Sum(t.LocalVelocity) + Sum(t.AngularVelocity)
            + Sum(t.LocalAcceleration) + Sum(t.TyreRps) + Sum(t.SuspensionVelocity) + Sum(t.Orientation)
            + Sum(t.TyreY) + Sum(t.TyreHeightAboveGround) + Sum(t.WorldPosition));

    private static float Sum(Vector3 v) => v.X + v.Y + v.Z;
    private static float Sum(Wheels<float> w) => w.FrontLeft + w.FrontRight + w.RearLeft + w.RearRight;

    public void Disconnect()
    {
        if (_page != null)
            _view!.SafeMemoryMappedViewHandle.ReleasePointer();
        _page = null;
        _view?.Dispose();
        _mapping?.Dispose();
        _view = null;
        _mapping = null;
        UnsupportedVersion = null;
    }

    public void Dispose() => Disconnect();

    // Decodes the names only when they change, not on every update.
    private SessionInfo ReadSession()
    {
        if (_session is not null && _names.AsSpan().SequenceEqual(_sessionNames))
            return _session;

        _names.CopyTo(_sessionNames, 0);
        _session = new SessionInfo(Name(0), Name(1), Name(2), Name(3),
            new(Compound(0), Compound(1), Compound(2), Compound(3)));
        return _session;

        string Name(int index)
            => Text(_names.AsSpan(index * Ams2SharedMemoryPage.NameLength, Ams2SharedMemoryPage.NameLength));
        string Compound(int wheel)
            => Text(_names.AsSpan(NamesLength + wheel * Ams2SharedMemoryPage.CompoundLength,
                Ams2SharedMemoryPage.CompoundLength));
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    private static Vector3 Vector(float* values) => new(values[0], values[1], values[2]);

    private static Wheels<T> PerWheel<T>(T* values) where T : unmanaged
        => new(values[0], values[1], values[2], values[3]);
}
