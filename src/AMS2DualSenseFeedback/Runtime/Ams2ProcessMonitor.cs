using System.ComponentModel;
using System.Diagnostics;

namespace AMS2DualSenseFeedback.Runtime;

// Project CARS 2 uses the same shared-memory name, and other tools can keep the
// mapping alive after AMS 2 exits, so the mapping alone doesn't mean AMS 2 runs.
internal sealed class Ams2ProcessMonitor : IDisposable
{
    private static readonly string[] ProcessNames = ["AMS2AVX", "AMS2"];
    private Process? _process;
    private long _nextProbe;

    // Zero when the game isn't running.
    public int GetProcessId(long now)
    {
        if (now < _nextProbe)
            return _process?.Id ?? 0;
        _nextProbe = now + Stopwatch.Frequency / 4;

        if (_process is not null && !IsRunning(_process))
        {
            _process.Dispose();
            _process = null;
        }
        if (_process is null)
        {
            foreach (Process candidate in ProcessNames.SelectMany(Process.GetProcessesByName))
            {
                if (_process is null && IsRunning(candidate)) _process = candidate;
                else candidate.Dispose();
            }
        }
        return _process?.Id ?? 0;
    }

    // True for a while after the game starts, when it may not have created its
    // shared memory yet.
    public bool IsLoading
    {
        get
        {
            try { return _process is not null && DateTime.Now - _process.StartTime < TimeSpan.FromSeconds(60); }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { return false; }
        }
    }

    private static bool IsRunning(Process process)
    {
        try { return !process.HasExited; }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { return false; }
    }

    public void Dispose() => _process?.Dispose();
}
