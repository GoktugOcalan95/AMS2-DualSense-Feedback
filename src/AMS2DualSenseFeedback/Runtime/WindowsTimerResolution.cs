using System.Runtime.InteropServices;

namespace AMS2DualSenseFeedback.Runtime;

internal sealed partial class WindowsTimerResolution : IDisposable
{
    private const int ProcessPowerThrottling = 4;
    private const uint PowerThrottlingCurrentVersion = 1;
    private const uint PowerThrottlingIgnoreTimerResolution = 0x4;

    private readonly uint _period;
    private bool _active;

    private WindowsTimerResolution(uint period)
    {
        // Windows 11 stops honouring the request while our window is hidden
        // behind the game, which dropped telemetry and output to the 15.6 ms
        // default tick (64 Hz) in most captures. Unsupported on older Windows;
        // the request below still works there.
        var state = new PowerThrottlingState
        {
            Version = PowerThrottlingCurrentVersion,
            ControlMask = PowerThrottlingIgnoreTimerResolution,
            StateMask = 0
        };
        SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state,
            (uint)Marshal.SizeOf<PowerThrottlingState>());

        _period = period;
        _active = TimeBeginPeriod(period) == 0;
    }

    public static WindowsTimerResolution Request1Millisecond() => new(1);

    public void Dispose()
    {
        if (!_active)
            return;

        TimeEndPeriod(_period);
        _active = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static partial uint TimeBeginPeriod(uint period);

    [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static partial uint TimeEndPeriod(uint period);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int informationClass,
        ref PowerThrottlingState information, uint size);
}
