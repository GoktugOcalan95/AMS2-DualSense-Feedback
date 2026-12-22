using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AMS2DualSenseFeedback.Diagnostics;
using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Runtime;
using AMS2DualSenseFeedback.Settings;

namespace AMS2DualSenseFeedback.Ui;

internal sealed partial class MainWindow : Window
{
    private static readonly string CapturesDirectory = Path.Combine(AppContext.BaseDirectory, "captures");

    private readonly string _settingsPath;
    private readonly EffectPreview _preview;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Func<RuntimeStatus>? _getStatus;
    private SetupProblem[] _problems = [];
    // When the settings last changed, until they are saved.
    private long? _changedAt;
    private bool _saveFailed;
    private string? _captureError;
    // Both are read by the output thread.
    private volatile AppSettings _settings;
    private volatile TelemetryCapture? _capture;

    public AppSettings Settings => _settings;
    public TelemetryCapture? Capture => _capture;

    public MainWindow(AppSettings settings, string settingsPath, EffectPreview preview)
    {
        _settings = settings;
        _settingsPath = settingsPath;
        _preview = preview;
        InitializeComponent();

        BrakeRow.ConfigureSlider((int)PedalPreset.Hardest, step: 1, largeStep: 1, showStops: true);
        ThrottleRow.ConfigureSlider((int)PedalPreset.Hardest, step: 1, largeStep: 1, showStops: true);
        SlipTypeRow.ConfigureChoices(Enum.GetNames<SlipType>());
        SlipStrengthRow.ConfigureChoices(Enum.GetNames<SlipStrength>());
        SlipActivationRow.ConfigureSlider((int)SlipActivation.Latest, step: 1, largeStep: 1, showStops: true);
        VibrationRow.ConfigureSlider(AppSettings.MaxGameVibrationPercent, step: 5, largeStep: 10);
        VibrationRow.SetKeyboardStep(1);
        QuietRow.ConfigureSlider(AppSettings.MaxQuietThresholdPercent, step: 0.5, largeStep: 1);
        ShiftLightRow.ConfigureSwitch();
        TcLightRow.ConfigureSwitch();
        AbsLightRow.ConfigureSwitch();
        BrakeRow.Value = (int)settings.BrakeResistance;
        ThrottleRow.Value = (int)settings.ThrottleResistance;
        SlipTypeRow.Value = (int)settings.SlipType;
        SlipStrengthRow.Value = (int)settings.SlipStrength;
        SlipActivationRow.Value = (int)settings.SlipActivation;
        VibrationRow.Value = settings.GameVibrationPercent;
        QuietRow.Value = settings.QuietThresholdPercent;
        ShiftLightRow.IsOn = settings.ShiftLight;
        TcLightRow.IsOn = settings.TcLight;
        AbsLightRow.IsOn = settings.AbsLight;
        ShowSettings();

        foreach (SettingRow row in new[]
                 {
                     BrakeRow, ThrottleRow, SlipTypeRow, SlipStrengthRow, SlipActivationRow, VibrationRow, QuietRow,
                     ShiftLightRow, TcLightRow, AbsLightRow
                 })
            row.ValueChanged += ReadRows;
        BrakeRow.TestClicked += () => ToggleTest(PreviewEffect.BrakeResistance);
        ThrottleRow.TestClicked += () => ToggleTest(PreviewEffect.ThrottleResistance);
        SlipTypeRow.TestClicked += () => ToggleTest(PreviewEffect.SlipFeedback);
        VibrationRow.TestClicked += () => ToggleTest(PreviewEffect.GameVibration);
        QuietRow.TestClicked += () => ToggleTest(PreviewEffect.QuietThreshold);
        ShiftLightRow.TestClicked += () => ToggleTest(PreviewEffect.ShiftLight);
        TcLightRow.TestClicked += () => ToggleTest(PreviewEffect.TcLight);
        AbsLightRow.TestClicked += () => ToggleTest(PreviewEffect.AbsLight);
        _timer.Tick += (_, _) => Refresh();
    }

    public void Watch(Func<RuntimeStatus> getStatus)
    {
        _getStatus = getStatus;
        Refresh();
        _timer.Start();
    }

    private void Refresh()
    {
        if (_getStatus is null) return;
        // Waits for a pause, so dragging a slider doesn't write the file at every step.
        if (_changedAt is { } changedAt && Stopwatch.GetElapsedTime(changedAt).TotalSeconds >= 0.5)
            SaveSettings();
        if (_capture is { Failure: not null })
            StopCapture();

        StatusView view = StatusView.From(_getStatus(), _settings.SlipType != SlipType.Off);
        ControllerText.Text = view.Controller;
        ControllerDot.Fill = DotBrush(view.ControllerDot);
        GameText.Text = view.Game;
        GameDot.Fill = DotBrush(view.GameDot);
        SessionText.Text = view.Session;
        PauseToTest.Visibility = view.Driving ? Visibility.Visible : Visibility.Hidden;
        ShowProblems(view.Problems);
        ShowTests(view.CanTest);
        ShowCapture(view.ReceivesTelemetry);
    }

    private void ShowProblems(IEnumerable<SetupProblem> setup)
    {
        SetupProblem[] problems = _saveFailed
            ? [.. setup, new("Settings can't be saved", "Move the app to a folder it can write to, such as Documents.")]
            : [.. setup];
        if (problems.SequenceEqual(_problems)) return;
        _problems = problems;
        ProblemList.ItemsSource = problems;
        ProblemPanel.Visibility = problems.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionText.Visibility = problems.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowTests(bool canTest)
    {
        if (!canTest) _preview.Stop();
        (PreviewEffect active, double secondsLeft) = _preview.GetActive(Stopwatch.GetTimestamp());
        bool vibrates = _settings.GameVibrationPercent != 0;

        BrakeRow.ShowTest(canTest && _settings.BrakeResistance != PedalPreset.Off,
            Countdown(PreviewEffect.BrakeResistance, "Squeeze L2"));
        ThrottleRow.ShowTest(canTest && _settings.ThrottleResistance != PedalPreset.Off,
            Countdown(PreviewEffect.ThrottleResistance, "Squeeze R2"));
        SlipTypeRow.ShowTest(canTest && _settings.SlipType != SlipType.Off,
            Countdown(PreviewEffect.SlipFeedback, "Squeeze R2 past 60%"));
        VibrationRow.ShowTest(canTest && vibrates, Countdown(PreviewEffect.GameVibration, "Feel the grips"));
        // The threshold comes after the multiplier, so without vibration there is nothing to feel.
        QuietRow.ShowTest(canTest && vibrates, Countdown(PreviewEffect.QuietThreshold, "Rises until you feel it"));
        ShiftLightRow.ShowTest(canTest && _settings.ShiftLight, Countdown(PreviewEffect.ShiftLight, "Watch the lightbar"));
        TcLightRow.ShowTest(canTest && _settings.TcLight, Countdown(PreviewEffect.TcLight, "Watch the lightbar"));
        AbsLightRow.ShowTest(canTest && _settings.AbsLight, Countdown(PreviewEffect.AbsLight, "Watch the lightbar"));

        string? Countdown(PreviewEffect effect, string instruction)
            => active == effect ? $"{instruction} · {Math.Ceiling(secondsLeft)} s left" : null;
    }

    private void ToggleTest(PreviewEffect effect)
    {
        long now = Stopwatch.GetTimestamp();
        if (_preview.GetActive(now).Effect == effect) _preview.Stop();
        else _preview.Start(effect, now);
        Refresh();
    }

    private void ReadRows()
    {
        AppSettings settings = _settings with
        {
            BrakeResistance = (PedalPreset)(int)Math.Round(BrakeRow.Value),
            ThrottleResistance = (PedalPreset)(int)Math.Round(ThrottleRow.Value),
            SlipType = (SlipType)(int)SlipTypeRow.Value,
            SlipStrength = (SlipStrength)(int)SlipStrengthRow.Value,
            SlipActivation = (SlipActivation)(int)Math.Round(SlipActivationRow.Value),
            GameVibrationPercent = (int)Math.Round(VibrationRow.Value),
            QuietThresholdPercent = QuietRow.Value,
            ShiftLight = ShiftLightRow.IsOn,
            TcLight = TcLightRow.IsOn,
            AbsLight = AbsLightRow.IsOn
        };
        if (settings == _settings) return;
        _settings = settings;
        _changedAt = Stopwatch.GetTimestamp();
        ShowSettings();
        Refresh();
    }

    private void ShowSettings()
    {
        AppSettings settings = _settings;
        BrakeRow.ShowValue(settings.BrakeResistance.ToString(), "How hard L2 pushes back through its travel.",
            PedalResistance.BrakeZones(settings.BrakeResistance).ToArray());
        ThrottleRow.ShowValue(settings.ThrottleResistance.ToString(), "How hard R2 pushes back through its travel.",
            PedalResistance.ThrottleZones(settings.ThrottleResistance).ToArray());
        ShowSlipSettings(settings);
        VibrationRow.ShowValue(settings.GameVibrationPercent == 0 ? "Off" : $"{settings.GameVibrationPercent}%",
            "How strongly the controller plays AMS 2’s own rumble. 100% leaves it unchanged, 200% doubles it. " +
            "The arrow keys change it by 1%.");
        QuietRow.ShowValue(settings.QuietThresholdPercent == 0 ? "Off" : Percent(settings.QuietThresholdPercent),
            "Mutes faint, constant buzz, for example on straights. Measured after Game vibration. " +
            (settings.QuietThresholdPercent == 0
                ? "Off plays all rumble."
                : $"Rumble below {Percent(settings.QuietThresholdPercent)} is silent, and from " +
                  $"{Percent(settings.QuietThresholdPercent * 1.5, "0.0#")} it plays in full."));

        ShiftLightRow.ShowHelp(
            "Comes on about 0.3 s before the best moment to shift up, which is when the next gear starts pulling harder.\n\n" +
            "The app learns that moment for each gear from the engine’s torque, within seconds of full throttle. " +
            "Until then the light comes on at 96% of max RPM. It wins over the other two lights.");
        TcLightRow.ShowHelp("Lights up whenever traction control cuts power.");
        AbsLightRow.ShowHelp("Lights up whenever ABS works. It wins over the TC light.");

        static string Percent(double value, string format = "0.0")
            => value.ToString(format, CultureInfo.InvariantCulture) + "%";
    }

    private void ShowSlipSettings(AppSettings settings)
    {
        string limit = SlipFeedback.Limit(settings.SlipActivation).ToString("0.00", CultureInfo.InvariantCulture);
        SlipTypeRow.ShowHelp(
            "How R2 warns you when the driven tyres slide past their grip limit. It works with TC on or off.\n\n" +
            "Pulse: R2 goes light and pulses, with a short tick in both grips as it starts.\n" +
            "Wall: R2 pushes back with a stiff buzz.");
        SlipStrengthRow.ShowHelp(
            $"Pulse: force {Each(SlipFeedback.PulseAmplitude)} of 8 at Low, Medium and High. The grip tick grows with it.\n" +
            $"Wall: buzzes at {Each(SlipFeedback.WallFrequency)} Hz. The slower it buzzes, the harder it pushes back.");
        SlipActivationRow.ShowValue(settings.SlipActivation.ToString(), settings.SlipActivation switch
        {
            SlipActivation.Earliest => "Warns well before a slide develops. Also suits driving without TC.",
            SlipActivation.Earlier => "Warns a little sooner than Early.",
            SlipActivation.Early => "Warns a little sooner than Standard.",
            SlipActivation.Standard => "A balanced warning at the grip limit.",
            SlipActivation.Late => "Reacts less to small slips, so the warning is shorter.",
            SlipActivation.Later => "Ignores small slips, and still warns fully on big slides.",
            _ => "Warns only on clear slides, with little time before TC steps in."
        } + $"\n\n{settings.SlipActivation}: {limit}× the normal slip limit. " +
            "The app learns that limit for each car while you drive.");
        SlipStrengthRow.SetAvailable(settings.SlipType != SlipType.Off);
        SlipActivationRow.SetAvailable(settings.SlipType != SlipType.Off);

        static string Each(Func<SlipStrength, byte> value)
            => $"{value(SlipStrength.Low)}, {value(SlipStrength.Medium)} and {value(SlipStrength.High)}";
    }

    private void SaveSettings()
    {
        _changedAt = null;
        _saveFailed = !_settings.TrySave(_settingsPath);
    }

    private void ShowCapture(bool receivesTelemetry)
    {
        TelemetryCapture? capture = _capture;
        bool started = capture is not null;
        CaptureButton.Style = (Style)FindResource(started ? "Button.Recording" : "Button.Base");
        CaptureText.Text = started ? "Stop Telemetry Capture" : "Start Telemetry Capture";
        CaptureMark.CornerRadius = new CornerRadius(started ? 1 : 4);
        CaptureMark.Background = started ? Brushes.White : (Brush)FindResource("Brush.RecordingDot");
        RecordingDot.Visibility = started ? Visibility.Visible : Visibility.Collapsed;
        RecordingDot.Fill = (Brush)FindResource(receivesTelemetry ? "Brush.RecordingDot" : "Brush.StatusProblem");
        CaptureStatus.Text = capture switch
        {
            null => _captureError ?? "Not recording",
            { Rows: 0 } when !receivesTelemetry => "Not recording yet · starts when AMS 2 sends telemetry",
            _ => string.Create(CultureInfo.InvariantCulture,
                $"{(receivesTelemetry ? "Recording" : "Waiting for AMS 2")} · " +
                $"{(int)capture.Recorded.TotalMinutes:00}:{capture.Recorded.Seconds:00} · {capture.Rows:N0} rows")
        };
    }

    private void Capture_Click(object sender, RoutedEventArgs e)
    {
        if (_capture is null) StartCapture();
        else StopCapture();
        Refresh();
    }

    private void StartCapture()
    {
        _captureError = null;
        try
        {
            Directory.CreateDirectory(CapturesDirectory);
            _capture = new TelemetryCapture(
                Path.Combine(CapturesDirectory, $"AMS2-telemetry-{DateTime.Now:yyyyMMdd-HHmmss}.csv.gz"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _captureError = $"Couldn't start recording: {exception.Message}";
        }
    }

    private async void StopCapture()
    {
        if (_capture is not { } capture) return;
        _capture = null;
        // The last rows can still fail to write.
        await Task.Run(capture.Finish);
        if (capture.Failure is { } failure)
            _captureError = $"Recording incomplete: {failure.Message}";
    }

    private void OpenCaptures_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(CapturesDirectory);
            using Process? explorer = Process.Start(new ProcessStartInfo(CapturesDirectory) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _captureError = $"Couldn't open the captures folder: {exception.Message}";
        }
    }

    private Brush DotBrush(StatusDot dot) => (Brush)FindResource($"Brush.Status{dot}");

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Rounded corners on Windows 11; earlier versions ignore it.
        const int cornerPreference = 33;
        int round = 2;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, cornerPreference, ref round, sizeof(int));
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _timer.Stop();
        if (_changedAt is not null) SaveSettings();
        // The capture's own thread finishes the file after the window is gone.
        _capture?.Stop();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int valueSize);
}
