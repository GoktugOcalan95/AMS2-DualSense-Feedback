using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Threading.Channels;
using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Diagnostics;

// The left stick and triggers as the controller sends them, before AMS 2's controller settings.
// The game's own "unfiltered" values can already include those.
internal readonly record struct ControllerInput(short StickX, short StickY, byte LeftTrigger, byte RightTrigger);

// Streams one row per telemetry update to a .csv.gz on its own thread. A full
// queue drops rows rather than delay feedback. capture_dropped counts those and the
// updates the app was too late to read.
internal sealed class TelemetryCapture
{
    private const int RowsPerFlush = 500;

    // Column names match the ACC captures where the meaning is the same.
    private static readonly (string Name, Func<Row, string> Value)[] Columns =
    [
        ("time_s", r => Number(r.Seconds, "F6")),
        ("sample_dt_ms", r => Number(r.DeltaMilliseconds, "F3")),
        ("packet", r => Text(r.T.Sequence)),
        ("shared_memory_version", r => Text(r.T.Version)),
        ("game_build", r => Text(r.T.BuildVersion)),
        ("game_state", r => Text((uint)r.T.GameState)),
        ("session_state", r => Text(r.T.SessionState)),
        ("race_state", r => Text(r.T.RaceState)),
        ("pit_mode", r => Text((uint)r.T.PitMode)),
        ("driving_state", r => r.Driving.ToString()),
        ("speed_kmh", r => Number(r.T.SpeedMetersPerSecond * 3.6f, "F4")),
        ("rpm", r => Number(r.T.Rpm, "F1")),
        ("max_rpm", r => Number(r.T.MaxRpm, "F1")),
        ("gear", r => Text(r.T.Gear)),
        ("num_gears", r => Text(r.T.GearCount)),
        ("gas", r => Number(r.T.Throttle)),
        ("gas_unfiltered", r => Number(r.T.UnfilteredThrottle)),
        ("brake", r => Number(r.T.Brake)),
        ("brake_unfiltered", r => Number(r.T.UnfilteredBrake)),
        ("clutch", r => Number(r.T.Clutch)),
        ("steering", r => Number(r.T.Steering)),
        ("steering_unfiltered", r => Number(r.T.UnfilteredSteering)),
        ("engine_torque", r => Number(r.T.EngineTorque, "F2")),
        .. Axes("local_v", t => t.LocalVelocity),
        .. Axes("local_av", t => t.AngularVelocity),
        .. Axes("local_acc", t => t.LocalAcceleration),
        .. PerWheel("tyre_rps", t => t.TyreRps, v => Number(v)),
        .. PerWheel("tyre_flags", t => t.TyreFlags, v => Text(v)),
        .. PerWheel("terrain", t => t.Terrain, v => Text(v)),
        .. PerWheel("susp_travel", t => t.SuspensionTravel, v => Number(v)),
        .. PerWheel("susp_velocity", t => t.SuspensionVelocity, v => Number(v)),
        .. Axes("orientation", t => t.Orientation),
        .. PerWheel("tyre_y", t => t.TyreY, v => Number(v)),
        .. PerWheel("tyre_height", t => t.TyreHeightAboveGround, v => Number(v)),
        .. Axes("world_pos", t => t.WorldPosition),
        ("car_flags", r => Text(r.T.CarFlags)),
        ("abs_active", r => r.T.AntiLockActive ? "1" : "0"),
        ("abs_setting", r => Text(r.T.AntiLockSetting)),
        ("tc_setting", r => Text(r.T.TractionControlSetting)),
        ("rain_density", r => Number(r.T.RainDensity)),
        ("snow_density", r => Number(r.T.SnowDensity)),
        ("current_lap", r => Text(r.T.CurrentLap)),
        ("completed_laps", r => Text(r.T.LapsCompleted)),
        ("lap_distance_m", r => Number(r.T.LapDistance, "F2")),
        ("current_lap_s", r => Number(r.T.CurrentLapTime, "F3")),
        ("last_lap_s", r => Number(r.T.LastLapTime, "F3")),
        ("best_lap_s", r => Number(r.T.BestLapTime, "F3")),
        ("car_name", r => Quoted(r.T.Session.CarName)),
        ("car_class", r => Quoted(r.T.Session.CarClass)),
        ("track", r => Quoted(r.T.Session.Track)),
        ("track_variation", r => Quoted(r.T.Session.TrackVariation)),
        .. PerWheel("tyre_compound", t => t.Session.TyreCompound, Quoted),
        ("controller_stick_x", r => Number(r.Input.StickX / 32767f)),
        ("controller_stick_y", r => Number(r.Input.StickY / 32767f)),
        ("controller_l2", r => Number(r.Input.LeftTrigger / 255f)),
        ("controller_r2", r => Number(r.Input.RightTrigger / 255f)),
        ("native_large", r => Text(r.NativeLarge)),
        ("native_small", r => Text(r.NativeSmall)),
        ("output_left", r => Text(r.Output.LeftActuator)),
        ("output_right", r => Text(r.Output.RightActuator)),
        .. Trigger("left_trigger", f => f.LeftTrigger),
        .. Trigger("right_trigger", f => f.RightTrigger),
        ("slip_active", r => r.Slip is { Active: true } ? "1" : "0"),
        ("combined_slip", r => Number(r.Slip?.CombinedSlip ?? 0)),
        ("rear_slide", r => Number(r.Slip?.RearSlide ?? 0)),
        ("drivetrain", r => (r.Slip?.Drivetrain ?? Drivetrain.Unknown).ToString()),
        ("throttle_feedback_type", r => r.Settings.ThrottleFeedbackType.ToString()),
        ("brake_slip_active", r => r.BrakeSlip is { Active: true } ? "1" : "0"),
        ("brake_slip_mode", r => r.BrakeSlip?.Mode.ToString() ?? ""),
        ("brake_slip_front", r => Number(r.BrakeSlip?.FrontSlip ?? 0)),
        ("brake_slip_rear", r => Number(r.BrakeSlip?.RearSlip ?? 0)),
        ("brake_feedback_type", r => r.Settings.BrakeFeedbackType.ToString()),
        ("understeer_active", r => r.Understeer is { Active: true } ? "1" : "0"),
        ("understeer_excess", r => Number(r.Understeer?.Excess ?? 0)),
        ("steering_c1", r => Number(r.Understeer?.C1 ?? 0)),
        ("steering_c2", r => Number(r.Understeer?.C2 ?? 0, "F7")),
        ("wheelbase", r => Number(r.Understeer?.Wheelbase ?? 0)),
        ("rear_axle", r => Number(r.Understeer?.RearAxle ?? 0)),
        ("vibration_mode", r => r.Settings.VibrationMode.ToString()),
        ("vibration_percent", r => Text(r.Settings.VibrationPercent)),
        ("shift_rpm", r => Number(r.ShiftRpm ?? 0, "F0")),
        ("light_rgb", r => $"{r.Output.Light.Red:X2}{r.Output.Light.Green:X2}{r.Output.Light.Blue:X2}"),
        ("capture_dropped", r => Text(r.Dropped))
    ];

    private readonly Channel<Row> _pending = Channel.CreateBounded<Row>(
        new BoundedChannelOptions(4096) { SingleReader = true });
    private readonly string _path;
    private readonly StreamWriter _writer;
    private readonly Thread _writerThread;
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    private long _previousAt;
    private uint _previousSequence;
    private long _recordedTicks;
    private long _rows;
    private long _dropped;
    private Exception? _failure;

    // Leaves out the gaps where the game sent nothing.
    public TimeSpan Recorded => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _recordedTicks));
    public long Rows => Interlocked.Read(ref _rows);
    public Exception? Failure => Volatile.Read(ref _failure);

    public TelemetryCapture(string path)
    {
        _path = path;
        _writer = new StreamWriter(
            new GZipStream(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                CompressionLevel.Fastest),
            new UTF8Encoding(false), 64 * 1024);
        // A foreground thread: closing the app still finishes the file, even
        // when nothing waits for it.
        _writerThread = new Thread(WriteLoop) { IsBackground = false, Name = "Telemetry capture" };
        _writerThread.Start();
    }

    // Called by the output thread only.
    public void TryWrite(TelemetrySnapshot telemetry, DrivingState driving, in ControllerInput input, byte nativeLarge, byte nativeSmall,
        in FeedbackFrame output, SlipReading? slip, BrakeReading? brakeSlip, UndersteerReading? understeer,
        float? shiftRpm, AppSettings settings)
    {
        long at = telemetry.ObservedTimestamp;
        if (at < _startedAt || _pending.Reader.Completion.IsCompleted)
            return;
        double delta = _previousAt == 0 ? 0 : (at - _previousAt) * 1000d / Stopwatch.Frequency;
        // The game adds 2 for every update. It starts again after a restart, which takes longer.
        if (_previousAt != 0 && delta < 1000 && telemetry.Sequence > _previousSequence)
            _dropped += (telemetry.Sequence - _previousSequence) / 2 - 1;
        _previousSequence = telemetry.Sequence;
        if (delta < 1000)
            Interlocked.Add(ref _recordedTicks, _previousAt == 0 ? 0 : at - _previousAt);
        _previousAt = at;
        var row = new Row(telemetry, driving, (at - _startedAt) / (double)Stopwatch.Frequency, delta,
            input, nativeLarge, nativeSmall, output, slip, brakeSlip, understeer, shiftRpm, settings, _dropped);
        if (!_pending.Writer.TryWrite(row))
            _dropped++;
    }

    // Returns at once; queued rows are still written.
    public void Stop() => _pending.Writer.TryComplete();

    public void Finish()
    {
        Stop();
        _writerThread.Join();
    }

    private void WriteLoop()
    {
        try
        {
            using (_writer)
            {
                _writer.WriteLine(string.Join(',', Columns.Select(c => c.Name)));
                while (_pending.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                {
                    while (_pending.Reader.TryRead(out Row? row))
                    {
                        for (int column = 0; column < Columns.Length; column++)
                        {
                            if (column != 0) _writer.Write(',');
                            _writer.Write(Columns[column].Value(row));
                        }
                        _writer.WriteLine();
                        // Keeps the file readable if the app is killed.
                        if (Interlocked.Increment(ref _rows) % RowsPerFlush == 0)
                            _writer.Flush();
                    }
                }
            }
            if (Rows == 0) File.Delete(_path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Typically a full disk. The owner reports it and ends the capture.
            Volatile.Write(ref _failure, exception);
            Stop();
        }
    }

    private static string Text(IFormattable value) => value.ToString(null, CultureInfo.InvariantCulture);
    private static string Number(double value, string format = "F5") => value.ToString(format, CultureInfo.InvariantCulture);
    private static string Quoted(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private static (string, Func<Row, string>)[] Axes(string name, Func<TelemetrySnapshot, Vector3> vector) =>
    [
        ($"{name}_x", r => Number(vector(r.T).X)),
        ($"{name}_y", r => Number(vector(r.T).Y)),
        ($"{name}_z", r => Number(vector(r.T).Z))
    ];

    private static (string, Func<Row, string>)[] PerWheel<T>(string name, Func<TelemetrySnapshot, Wheels<T>> wheels,
        Func<T, string> format) =>
    [
        ($"{name}_fl", r => format(wheels(r.T).FrontLeft)),
        ($"{name}_fr", r => format(wheels(r.T).FrontRight)),
        ($"{name}_rl", r => format(wheels(r.T).RearLeft)),
        ($"{name}_rr", r => format(wheels(r.T).RearRight))
    ];

    private static (string, Func<Row, string>)[] Trigger(string name, Func<FeedbackFrame, TriggerEffect> trigger) =>
    [
        ($"{name}_mode", r => Text(trigger(r.Output).Mode)),
        ($"{name}_p0", r => Text(trigger(r.Output).P0)),
        ($"{name}_p1", r => Text(trigger(r.Output).P1)),
        ($"{name}_p2", r => Text(trigger(r.Output).P2)),
        ($"{name}_p3", r => Text(trigger(r.Output).P3)),
        ($"{name}_p4", r => Text(trigger(r.Output).P4)),
        ($"{name}_p5", r => Text(trigger(r.Output).P5)),
        ($"{name}_p6", r => Text(trigger(r.Output).P6)),
        ($"{name}_p7", r => Text(trigger(r.Output).P7)),
        ($"{name}_p8", r => Text(trigger(r.Output).P8)),
        ($"{name}_p9", r => Text(trigger(r.Output).P9))
    ];

    private sealed record Row(TelemetrySnapshot T, DrivingState Driving, double Seconds, double DeltaMilliseconds,
        ControllerInput Input, byte NativeLarge, byte NativeSmall, FeedbackFrame Output, SlipReading? Slip, BrakeReading? BrakeSlip,
        UndersteerReading? Understeer, float? ShiftRpm, AppSettings Settings, long Dropped);
}
