using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Windows;
using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Runtime;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Ui;

namespace AMS2DualSenseFeedback;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using Mutex? singleInstance = ClaimSingleInstance();
        if (singleInstance is null)
        {
            MessageBox.Show("AMS2 DualSense is already running.", "AMS2 DualSense");
            return 1;
        }

        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        try
        {
            using var process = Process.GetCurrentProcess();
            process.PriorityClass = ProcessPriorityClass.AboveNormal;
        }
        catch (Win32Exception)
        {
            // Only helps latency; the app works without it.
        }

        var app = new Application { Resources = LoadTheme() };
        string settingsPath = Path.Combine(AppContext.BaseDirectory, "AMS2DualSenseFeedback.settings.json");
        var preview = new EffectPreview();
        var window = new MainWindow(AppSettings.Load(settingsPath), settingsPath, preview);

        // Disposing the runtime releases the controller after the window has closed.
        using (WindowsTimerResolution.Request1Millisecond())
        using (var runtime = new FeedbackRuntime(() => window.Settings, preview, () => window.Capture))
        {
            window.Watch(runtime.GetStatus);
            app.Run(window);
        }
        return 0;
    }

    // Null when the app already runs.
    private static Mutex? ClaimSingleInstance()
    {
        try
        {
            var mutex = new Mutex(true, @"Local\AMS2DualSenseFeedback.SingleInstance", out bool isFirst);
            if (isFirst) return mutex;
            mutex.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // It runs as administrator, and this copy doesn't.
        }
        return null;
    }

    internal static ResourceDictionary LoadTheme()
        => new() { Source = new Uri("/AMS2DualSenseFeedback;component/Ui/Theme.xaml", UriKind.Relative) };
}
