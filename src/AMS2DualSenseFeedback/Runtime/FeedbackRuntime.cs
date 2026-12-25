using System.Diagnostics;
using AMS2DualSenseFeedback.Diagnostics;
using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Runtime;

internal enum ControllerState { Searching, Connected, NotFound, ConflictingApp, VirtualControllerFailed }

internal sealed record RuntimeStatus(
    ControllerState Controller,
    string? ConflictingApp,
    bool GameRunning,
    bool GameLoading,
    bool SharedMemoryFound,
    uint? UnsupportedVersion,
    DrivingState Driving,
    TelemetrySnapshot? Telemetry,
    Exception? Failure);

// Owns the telemetry and output threads. Both keep running and reconnect on
// their own when the controller or the game comes and goes.
internal sealed class FeedbackRuntime : IDisposable
{
    // Both take over the DualSense and create a virtual controller of their own.
    private static readonly string[] ConflictingApps = ["DS4Windows", "ACCDualSenseFeedback"];

    private readonly Func<AppSettings> _settings;
    private readonly Func<TelemetryCapture?> _capture;
    private readonly FeedbackEngine _engine;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _telemetryThread;
    private readonly Thread _outputThread;
    private volatile bool _running = true;
    private volatile bool _gameRunning;
    private volatile bool _gameLoading;
    private volatile bool _sharedMemoryFound;
    private volatile ControllerState _controller;
    private volatile string? _conflictingApp;
    private volatile TelemetrySnapshot? _latest;
    private volatile Exception? _failure;
    // A supported version, or no answer yet, is -1.
    private volatile int _unsupportedVersion = -1;

    public FeedbackRuntime(Func<AppSettings> settings, EffectPreview preview, Func<TelemetryCapture?> capture)
    {
        _settings = settings;
        _capture = capture;
        _engine = new FeedbackEngine(preview);
        _telemetryThread = new Thread(() => Guard(TelemetryLoop))
        {
            IsBackground = true, Name = "AMS2 telemetry", Priority = ThreadPriority.AboveNormal
        };
        _outputThread = new Thread(() => Guard(OutputLoop))
        {
            IsBackground = true, Name = "DualSense output", Priority = ThreadPriority.AboveNormal
        };
        _telemetryThread.Start();
        _outputThread.Start();
    }

    public RuntimeStatus GetStatus()
    {
        TelemetrySnapshot? latest = _latest;
        return new RuntimeStatus(_controller, _conflictingApp, _gameRunning, _gameLoading, _sharedMemoryFound,
            _unsupportedVersion is >= 0 and int version ? (uint)version : null,
            DrivingStates.Classify(latest, Stopwatch.GetTimestamp()), latest, _failure);
    }

    private void Guard(Action loop)
    {
        try { loop(); }
        catch (Exception exception)
        {
            // Stops both threads; the output thread clears the controller on its way out.
            _failure = exception;
            _running = false;
            _wake.Set();
        }
    }

    private void TelemetryLoop()
    {
        using var monitor = new Ams2ProcessMonitor();
        using var reader = new Ams2SharedMemoryReader();
        int processId = 0;
        while (_running)
        {
            int current = monitor.GetProcessId(Stopwatch.GetTimestamp());
            if (current != processId)
            {
                processId = current;
                reader.Disconnect();
                _latest = null;
                _unsupportedVersion = -1;
                _wake.Set();
            }
            _gameRunning = processId != 0;
            _sharedMemoryFound = _gameRunning && reader.TryConnect();
            if (!_sharedMemoryFound)
            {
                _gameLoading = monitor.IsLoading;
                Thread.Sleep(250);
                continue;
            }

            if (reader.TryReadNext() is { } snapshot)
            {
                _latest = snapshot;
                _wake.Set();
            }
            else
            {
                Thread.Sleep(1);
            }
            _unsupportedVersion = (int?)reader.UnsupportedVersion ?? -1;
        }
    }

    private void OutputLoop()
    {
        VirtualXboxBridge? bridge = null;
        DualSenseHidDevice? device = null;
        FeedbackFrame previous = FeedbackFrame.Off;
        TelemetrySnapshot? captured = null;
        long nextConnect = 0;
        long lastWriteAt = 0;
        try
        {
            while (_running)
            {
                // Wakes at once for telemetry and game rumble; otherwise every
                // 4 ms to follow the pedals and advance envelopes and tests.
                _wake.WaitOne(4);

                if (bridge is { HasFailed: true })
                {
                    device?.Dispose();
                    device = null;
                    bridge.Dispose();
                    bridge = null;
                    _controller = ControllerState.NotFound;
                }
                if (device is null && Stopwatch.GetTimestamp() >= nextConnect)
                {
                    bridge ??= TryCreateBridge();
                    // On an output failure alone, the bridge stays: replacing it
                    // would unplug the game's controller mid-drive.
                    device = bridge is null ? null : DualSenseHidDevice.TryOpen(bridge.DeviceInfo);
                    if (device is not null) _controller = ControllerState.Connected;
                    else if (bridge is not null) _controller = ControllerState.NotFound;
                    lastWriteAt = 0;
                    nextConnect = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                }

                long now = Stopwatch.GetTimestamp();
                TelemetrySnapshot? snapshot = _latest;
                DrivingState driving = DrivingStates.Classify(snapshot, now);
                AppSettings settings = _settings();
                byte nativeLarge = bridge?.LargeMotor ?? 0;
                byte nativeSmall = bridge?.SmallMotor ?? 0;
                FeedbackFrame frame = _engine.Compute(now, settings, driving, snapshot, nativeLarge, nativeSmall,
                    bridge?.LeftTrigger ?? 0, bridge?.RightTrigger ?? 0);

                if (snapshot is not null && snapshot != captured)
                {
                    _capture()?.TryWrite(snapshot, driving, new ControllerInput(bridge?.StickX ?? 0, bridge?.StickY ?? 0,
                        bridge?.LeftTrigger ?? 0, bridge?.RightTrigger ?? 0), nativeLarge, nativeSmall, frame, _engine.Slip,
                        _engine.BrakeSlip, _engine.Understeer, _engine.ShiftRpm, settings);
                    captured = snapshot;
                }

                // Unchanged frames are repeated at 50 Hz.
                if (device is null || (frame == previous && now - lastWriteAt < Stopwatch.Frequency / 50))
                    continue;
                if (device.TryWrite(frame))
                {
                    previous = frame;
                    lastWriteAt = now;
                }
                else
                {
                    device.Dispose();
                    device = null;
                    _controller = ControllerState.NotFound;
                }
            }
        }
        finally
        {
            device?.Dispose();
            bridge?.Dispose();
        }
    }

    private VirtualXboxBridge? TryCreateBridge()
    {
        _conflictingApp = ConflictingApps.FirstOrDefault(IsProcessRunning);
        if (_conflictingApp is not null)
        {
            _controller = ControllerState.ConflictingApp;
            return null;
        }
        if (DualSenseInputDevice.TryOpenUsb() is not { } physical)
        {
            _controller = ControllerState.NotFound;
            return null;
        }
        try
        {
            return new VirtualXboxBridge(physical, () => _wake.Set());
        }
        catch (Exception exception)
        {
            // Any ViGEm error means the same to the user: the driver is missing or broken.
            Debug.WriteLine($"Virtual controller unavailable: {exception}");
            _controller = ControllerState.VirtualControllerFailed;
            return null;
        }
    }

    private static bool IsProcessRunning(string name)
    {
        Process[] processes = Process.GetProcessesByName(name);
        foreach (Process process in processes) process.Dispose();
        return processes.Length != 0;
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        _telemetryThread.Join();
        _outputThread.Join();
        _wake.Dispose();
    }
}
