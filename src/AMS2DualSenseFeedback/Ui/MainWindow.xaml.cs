using System.ComponentModel;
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

    // In the order of the enums, whose own names are kept in the settings file.
    private static readonly string[] CurveNames = ["Off", "Constant", "Progressive", "Plateau", "Peaky"];
    private static readonly string[] FeedbackNames = ["Off", "Pulse", "Constant"];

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
        // The settings scroll on a screen that is too low for all of them.
        MaxHeight = SystemParameters.WorkArea.Height;
        VersionText.Text = $"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        Title = $"{Title} {VersionText.Text}";

        foreach (SettingRow row in new[] { ThrottleCurveRow, BrakeCurveRow })
            row.ConfigureChoices(CurveNames, fitText: true);
        foreach (SettingRow row in new[] { ThrottleStrengthRow, BrakeStrengthRow })
            row.ConfigureSlider((int)ResistanceStrength.Heaviest, step: 1, largeStep: 1, showStops: true);
        foreach (SettingRow row in new[] { ThrottleFeedbackRow, BrakeFeedbackRow })
            row.ConfigureChoices(FeedbackNames);
        VibrationModeRow.ConfigureChoices(Enum.GetNames<VibrationMode>());
        VibrationStrengthRow.ConfigureSlider(AppSettings.MaxVibrationPercent, step: 5, largeStep: 10);
        VibrationStrengthRow.SetKeyboardStep(1);
        LightsRow.ConfigureToggles(
        [
            (LightName(LightKind.ShiftUp), ToColor(Lightbar.Shift), settings.ShiftLight),
            (LightName(LightKind.Tc), ToColor(Lightbar.Tc), settings.TcLight),
            (LightName(LightKind.Abs), ToColor(Lightbar.Abs), settings.AbsLight)
        ]);
        ThrottleCurveRow.Value = (int)settings.ThrottleResistanceCurve;
        ThrottleStrengthRow.Value = (int)settings.ThrottleResistanceStrength;
        ThrottleFeedbackRow.Value = (int)settings.ThrottleFeedbackType;
        BrakeCurveRow.Value = (int)settings.BrakeResistanceCurve;
        BrakeStrengthRow.Value = (int)settings.BrakeResistanceStrength;
        BrakeFeedbackRow.Value = (int)settings.BrakeFeedbackType;
        VibrationModeRow.Value = (int)settings.VibrationMode;
        VibrationStrengthRow.Value = settings.VibrationPercent;
        ShowSettings();

        foreach (SettingRow row in new[]
                 {
                     ThrottleCurveRow, ThrottleStrengthRow, ThrottleFeedbackRow,
                     BrakeCurveRow, BrakeStrengthRow, BrakeFeedbackRow, VibrationModeRow, VibrationStrengthRow, LightsRow
                 })
            row.ValueChanged += ReadRows;
        ThrottleCurveRow.TestClicked += () => ToggleTest(PreviewEffect.ThrottleResistance);
        ThrottleFeedbackRow.TestClicked += () => ToggleTest(PreviewEffect.ThrottleFeedback);
        BrakeCurveRow.TestClicked += () => ToggleTest(PreviewEffect.BrakeResistance);
        BrakeFeedbackRow.TestClicked += () => ToggleTest(PreviewEffect.BrakeFeedback);
        VibrationModeRow.TestClicked += () => ToggleTest(VibrationTest(_settings));
        LightsRow.TestClicked += () => ToggleTest(PreviewEffect.Lights);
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

        StatusView view = StatusView.From(_getStatus());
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
        (PreviewEffect active, double secondsLeft, float progress) = _preview.GetActive(Stopwatch.GetTimestamp());

        ThrottleCurveRow.ShowTest(canTest && _settings.ThrottleResistanceCurve != ResistanceCurve.Off,
            Countdown(PreviewEffect.ThrottleResistance, "Squeeze R2"));
        ThrottleFeedbackRow.ShowTest(canTest && _settings.ThrottleFeedbackType != FeedbackType.Off,
            Countdown(PreviewEffect.ThrottleFeedback, "Squeeze R2 past 60%"));
        BrakeCurveRow.ShowTest(canTest && _settings.BrakeResistanceCurve != ResistanceCurve.Off,
            Countdown(PreviewEffect.BrakeResistance, "Squeeze L2"));
        BrakeFeedbackRow.ShowTest(canTest && _settings.BrakeFeedbackType != FeedbackType.Off,
            Countdown(PreviewEffect.BrakeFeedback, "Squeeze L2 past 60%"));
        VibrationModeRow.ShowTest(canTest && _settings.VibrationPercent != 0,
            Countdown(PreviewEffect.VanillaVibration, "Feel the grips")
            ?? Countdown(PreviewEffect.FocusedVibration, EffectName(GripVibration.InTest(progress)?.Effect))
            ?? Countdown(PreviewEffect.ImmersiveVibration, ImmersiveVibration.InTest(progress) is { } effect
                ? EffectName(effect.Effect) : EffectName(ImmersiveVibration.InWarningTest(progress)?.Effect)));
        LightsRow.ShowTest(canTest && Lightbar.Chosen(_settings).Length != 0,
            Lightbar.InTest(_settings, progress) is { } light ? Countdown(PreviewEffect.Lights, LightName(light)) : null);

        string? Countdown(PreviewEffect effect, string instruction)
            => active == effect ? $"{instruction} · {Math.Ceiling(secondsLeft)} s left" : null;
    }

    private void ToggleTest(PreviewEffect effect)
    {
        long now = Stopwatch.GetTimestamp();
        if (_preview.GetActive(now).Effect == effect) _preview.Stop();
        else _preview.Start(effect, now, Lightbar.Chosen(_settings).Length);
        Refresh();
    }

    private void ReadRows()
    {
        AppSettings settings = _settings with
        {
            ThrottleResistanceCurve = (ResistanceCurve)(int)ThrottleCurveRow.Value,
            ThrottleResistanceStrength = (ResistanceStrength)(int)Math.Round(ThrottleStrengthRow.Value),
            ThrottleFeedbackType = (FeedbackType)(int)ThrottleFeedbackRow.Value,
            BrakeResistanceCurve = (ResistanceCurve)(int)BrakeCurveRow.Value,
            BrakeResistanceStrength = (ResistanceStrength)(int)Math.Round(BrakeStrengthRow.Value),
            BrakeFeedbackType = (FeedbackType)(int)BrakeFeedbackRow.Value,
            VibrationMode = (VibrationMode)(int)VibrationModeRow.Value,
            VibrationPercent = (int)Math.Round(VibrationStrengthRow.Value),
            ShiftLight = LightsRow.IsOn(0),
            TcLight = LightsRow.IsOn(1),
            AbsLight = LightsRow.IsOn(2)
        };
        if (settings == _settings) return;
        // The running test was timed for the lights or the mode chosen when it started, and
        // has nothing to play once its effect is off.
        bool testEnds = _preview.GetActive(Stopwatch.GetTimestamp()).Effect switch
        {
            PreviewEffect.None => false,
            PreviewEffect.ThrottleResistance => settings.ThrottleResistanceCurve == ResistanceCurve.Off,
            PreviewEffect.ThrottleFeedback => settings.ThrottleFeedbackType == FeedbackType.Off,
            PreviewEffect.BrakeResistance => settings.BrakeResistanceCurve == ResistanceCurve.Off,
            PreviewEffect.BrakeFeedback => settings.BrakeFeedbackType == FeedbackType.Off,
            PreviewEffect.Lights => !Lightbar.Chosen(settings).SequenceEqual(Lightbar.Chosen(_settings)),
            _ => settings.VibrationMode != _settings.VibrationMode || settings.VibrationPercent == 0
        };
        if (testEnds) _preview.Stop();
        _settings = settings;
        _changedAt = Stopwatch.GetTimestamp();
        ShowSettings();
        Refresh();
    }

    private void ShowSettings()
    {
        AppSettings settings = _settings;
        ShowResistance(ThrottleCurveRow, ThrottleStrengthRow, "R2", settings.ThrottleResistanceCurve, settings.ThrottleResistanceStrength);
        ShowResistance(BrakeCurveRow, BrakeStrengthRow, "L2", settings.BrakeResistanceCurve, settings.BrakeResistanceStrength);
        ThrottleFeedbackRow.ShowHelp(
            "How R2 warns you when the driven tyres slide past their grip limit. The app learns that limit for each car while " +
            "you drive. A rough value is calculated in a few corners, a more precise value is calculated after a lap or two.\n\n" +
            "**Pulse:** R2 resistance pulses between normal and hard, warning you to ease off.\n" +
            "**Constant:** R2 pushes back firmly with a stiff buzz, warning you to ease off.");
        BrakeFeedbackRow.ShowHelp(
            "How L2 warns you that easing off the brake would help with grip.\n\n" +
            "**With ABS:** only when ABS is active during cornering. Braking in a straight line stays silent.\n" +
            "**Without ABS:** when a wheel starts to lock.\n\n" +
            "**Pulse:** L2 resistance pulses between normal and hard, warning you to ease off.\n" +
            "**Constant:** L2 pushes back firmly with a stiff buzz, warning you to ease off.");
        VibrationModeRow.ShowHelp(
            "**Vanilla:** Only AMS 2’s own primitive rumble.\n\n" +
            "**Immersive:** An immersive rumble replacement for the Vanilla game rumble, with a lot more detail.\n\n" +
            "**Focused:** A focused rumble replacement for the Vanilla game rumble, that is a stripped down version of the " +
            "Immersive preset. Gives feedback for too much throttle, too much braking, oversteer, understeer and when hitting " +
            "the rev limiter.");
        VibrationStrengthRow.ShowValue(settings.VibrationPercent == 0 ? "Off" : $"{settings.VibrationPercent}%",
            "How strong the vibrations are for the chosen mode.");

        LightsRow.ShowHelp(
            "The DualSense lightbar shows a colour when the chosen event happens.\n\n" +
            "**Shift Up (Blue):** The optimal moment to shift up. The app learns it dynamically for each car by measuring " +
            "torque levels at different gears and RPM.\n" +
            "**TC Active (Yellow):** Whenever traction control cuts power.\n" +
            "**ABS Active (Red):** Whenever ABS activates.\n\n" +
            "If multiple are enabled, the priority is Shift Up, ABS Active and then TC Active.");
    }

    private static void ShowResistance(SettingRow curveRow, SettingRow strengthRow, string pedal, ResistanceCurve curve,
        ResistanceStrength strength)
    {
        PedalForces? forces = curve == ResistanceCurve.Off ? null : new(Force(0), Force(0.5f), Force(1));
        // The strength does nothing without a curve.
        string selected = "Currently selected: " + CurveNames[(int)curve] + (curve == ResistanceCurve.Off ? "" : $" - {strength}");
        curveRow.ShowHelp(
            $"How {pedal}’s resistance changes as you press.\n\n{selected}\n\n" +
            "**Constant:** the same force all the way.\n" +
            "**Progressive:** rises evenly to full travel.\n" +
            "**Plateau:** rises to half travel, then holds.\n" +
            "**Peaky:** rises to half travel, then falls back.", forces);
        strengthRow.ShowValue(strength.ToString(), $"How much force {pedal} needs with the chosen curve.\n\n{selected}", forces);
        strengthRow.SetAvailable(curve != ResistanceCurve.Off);

        byte Force(float travel) => PedalResistance.Force(curve, strength, travel);
    }

    private static PreviewEffect VibrationTest(AppSettings settings) => settings.VibrationMode switch
    {
        VibrationMode.Vanilla => PreviewEffect.VanillaVibration,
        VibrationMode.Immersive => PreviewEffect.ImmersiveVibration,
        _ => PreviewEffect.FocusedVibration
    };

    private static string EffectName(GripEffect? effect) => effect switch
    {
        GripEffect.Throttle => "Too much throttle",
        GripEffect.Brake => "Too much brake",
        GripEffect.Understeer => "Understeer",
        GripEffect.Slide => "Oversteer",
        GripEffect.Limiter => "On the rev limiter",
        _ => "…"
    };

    private static string EffectName(ImmersiveEffect effect) => effect switch
    {
        ImmersiveEffect.Kerb => "Kerb",
        ImmersiveEffect.OffTrack => "Off track",
        ImmersiveEffect.Bump => "Bump",
        ImmersiveEffect.Landing => "Hard landing",
        ImmersiveEffect.Collision => "Collision",
        ImmersiveEffect.Shift => "Gear shift",
        _ => "Engine"
    };

    private static string LightName(LightKind light) => light switch
    {
        LightKind.ShiftUp => "Shift Up",
        LightKind.Tc => "TC Active",
        _ => "ABS Active"
    };

    private static Color ToColor(LightColor light) => Color.FromRgb(light.Red, light.Green, light.Blue);

    private void SaveSettings()
    {
        _saveFailed = !_settings.TrySave(_settingsPath);
        // Another program can lock the file for a moment, so a failed save is tried again.
        _changedAt = _saveFailed ? Stopwatch.GetTimestamp() : null;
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            _captureError = $"Couldn't open the captures folder: {exception.Message}";
        }
    }

    private Brush DotBrush(StatusDot dot) => (Brush)FindResource($"Brush.Status{dot}");

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // DragMove throws if the button is already up again, as after a tap on a touchscreen.
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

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
