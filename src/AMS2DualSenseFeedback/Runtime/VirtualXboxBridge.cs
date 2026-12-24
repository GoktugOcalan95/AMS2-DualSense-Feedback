using System.Diagnostics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace AMS2DualSenseFeedback.Runtime;

// Forwards the USB DualSense to a virtual Xbox 360 controller and receives the
// rumble AMS 2 sends to it.
internal sealed class VirtualXboxBridge : IDisposable
{
    private readonly Action _rumbleChanged;
    private readonly DualSenseInputDevice _physical;
    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _virtualController;
    private readonly Thread _inputThread;
    private readonly Timer _watchdog;
    private readonly object _reportLock = new();
    private volatile bool _running = true;
    private volatile bool _hasFailed;
    private long _lastValidInputAt;
    private int _largeMotor;
    private int _smallMotor;
    private int _leftTrigger;
    private int _rightTrigger;
    private int _stickX;
    private int _stickY;

    public byte LargeMotor => (byte)Volatile.Read(ref _largeMotor);
    public byte SmallMotor => (byte)Volatile.Read(ref _smallMotor);
    public byte LeftTrigger => (byte)Volatile.Read(ref _leftTrigger);
    public byte RightTrigger => (byte)Volatile.Read(ref _rightTrigger);
    // The left stick, for captures.
    public short StickX => (short)Volatile.Read(ref _stickX);
    public short StickY => (short)Volatile.Read(ref _stickY);
    public DualSenseDeviceInfo DeviceInfo => _physical.Info;

    // The controller stopped sending input. The bridge can't recover; replace it.
    public bool HasFailed => _hasFailed;

    // Takes ownership of the physical device, also when construction fails.
    public VirtualXboxBridge(DualSenseInputDevice physical, Action rumbleChanged)
    {
        _physical = physical;
        _rumbleChanged = rumbleChanged;
        ViGEmClient? client = null;
        try
        {
            client = new ViGEmClient();
            _client = client;
            _virtualController = _client.CreateXbox360Controller();
            ((IVirtualGamepad)_virtualController).AutoSubmitReport = false;
            _virtualController.FeedbackReceived += OnFeedbackReceived;
            ((IVirtualGamepad)_virtualController).Connect();
        }
        catch
        {
            client?.Dispose();
            physical.Dispose();
            throw;
        }

        _inputThread = new Thread(InputLoop)
        {
            IsBackground = true,
            Name = "DualSense input bridge",
            Priority = ThreadPriority.Highest
        };
        _lastValidInputAt = Stopwatch.GetTimestamp();
        // Independent of the read itself: a blocked read must not leave the
        // virtual throttle or steering latched.
        _watchdog = new Timer(CheckInputDeadline, null, 25, 25);
        _inputThread.Start();
    }

    private void InputLoop()
    {
        try
        {
            while (_running && _physical.TryRead(out DualSenseInputState input))
            {
                Interlocked.Exchange(ref _lastValidInputAt, Stopwatch.GetTimestamp());
                Volatile.Write(ref _leftTrigger, input.LeftTrigger);
                Volatile.Write(ref _rightTrigger, input.RightTrigger);
                Volatile.Write(ref _stickX, input.LeftX);
                Volatile.Write(ref _stickY, input.LeftY);
                lock (_reportLock)
                {
                    if (!_running) break;
                    Submit(input);
                }
            }
        }
        catch (Exception exception)
        {
            // ViGEm throws when the bus goes away; the runtime reconnects.
            Debug.WriteLine($"Input bridge stopped: {exception}");
        }
        StopInput();
    }

    private void CheckInputDeadline(object? _)
    {
        if (_running && Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastValidInputAt) >
            Stopwatch.Frequency * DualSenseInputDevice.ReadDeadlineMilliseconds / 1000)
            StopInput();
    }

    private void StopInput()
    {
        lock (_reportLock)
        {
            if (!_running) return;
            _running = false;
            ClearVirtualControls();
        }
        _physical.CancelRead();
        Volatile.Write(ref _largeMotor, 0);
        Volatile.Write(ref _smallMotor, 0);
        _hasFailed = true;
    }

    private void Submit(in DualSenseInputState input)
    {
        _virtualController.SetButtonsFull(input.Buttons);
        _virtualController.SetAxisValue(Xbox360Axis.LeftThumbX, input.LeftX);
        _virtualController.SetAxisValue(Xbox360Axis.LeftThumbY, input.LeftY);
        _virtualController.SetAxisValue(Xbox360Axis.RightThumbX, input.RightX);
        _virtualController.SetAxisValue(Xbox360Axis.RightThumbY, input.RightY);
        _virtualController.SetSliderValue(Xbox360Slider.LeftTrigger, input.LeftTrigger);
        _virtualController.SetSliderValue(Xbox360Slider.RightTrigger, input.RightTrigger);
        ((IVirtualGamepad)_virtualController).SubmitReport();
    }

    private void ClearVirtualControls()
    {
        try { Submit(default); }
        catch { /* A disconnected bus is already neutral to the game. */ }
    }

    private void OnFeedbackReceived(object sender, Xbox360FeedbackReceivedEventArgs e)
    {
        Volatile.Write(ref _largeMotor, e.LargeMotor);
        Volatile.Write(ref _smallMotor, e.SmallMotor);
        _rumbleChanged();
    }

    public void Dispose()
    {
        _watchdog.Dispose();
        lock (_reportLock)
        {
            if (_running)
            {
                _running = false;
                ClearVirtualControls();
            }
        }
        _physical.Dispose();
        _inputThread.Join(1000);
        _virtualController.FeedbackReceived -= OnFeedbackReceived;
        try { ((IVirtualGamepad)_virtualController).Disconnect(); }
        catch { /* Already gone with the bus. */ }
        _client.Dispose();
    }
}
