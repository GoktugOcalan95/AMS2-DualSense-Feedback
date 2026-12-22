using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AMS2DualSenseFeedback.Ui;

// One setting: name with its explanation, slider, value and Test button.
internal sealed partial class SliderRow : UserControl
{
    private const double SliderWidth = 208;
    private const double ThumbWidth = 16;

    private string _hint = "";

    public event Action? ValueChanged;
    public event Action? TestClicked;

    public SliderRow()
    {
        InitializeComponent();
        Slider.ValueChanged += (_, _) => ValueChanged?.Invoke();
    }

    public string Title
    {
        get => TitleText.Text;
        set
        {
            TitleText.Text = value;
            AutomationProperties.SetName(Slider, value);
            AutomationProperties.SetName(Help, $"About {value}");
        }
    }

    public string Hint
    {
        get => _hint;
        set => HintText.Text = _hint = value;
    }

    public double Value
    {
        get => Slider.Value;
        set => Slider.Value = value;
    }

    // Set these before the value, which is limited to the maximum.
    public void Configure(double maximum, double step, double largeStep, bool showStops = false)
    {
        Slider.Maximum = maximum;
        Slider.TickFrequency = Slider.SmallChange = step;
        Slider.LargeChange = largeStep;
        for (double stop = 0; showStops && stop <= maximum; stop += step)
        {
            var tick = new Rectangle { Width = 2, Height = 4, Fill = (Brush)FindResource("Brush.StatusIdle") };
            Canvas.SetLeft(tick, ThumbWidth / 2 + stop / maximum * (SliderWidth - ThumbWidth) - 1);
            Ticks.Children.Add(tick);
        }
    }

    // Arrow keys move in smaller steps than the mouse, which snaps.
    public void SetKeyboardStep(double step)
    {
        Slider.SmallChange = step;
        Slider.PreviewKeyDown += (_, _) => Slider.IsSnapToTickEnabled = false;
        Slider.PreviewKeyUp += (_, _) => Slider.IsSnapToTickEnabled = true;
        Slider.LostKeyboardFocus += (_, _) => Slider.IsSnapToTickEnabled = true;
    }

    public void ShowValue(string value, string help, byte[]? curve = null)
    {
        ValueText.Text = value;
        HelpBody.Text = help;
        CurvePanel.Visibility = curve is null ? Visibility.Collapsed : Visibility.Visible;
        CurveBars.ItemsSource = curve?.Select(level => new { Level = level, Height = level * 6.0 }).ToArray();
    }

    // A running test shows its countdown and can always be stopped.
    public void ShowTest(bool available, string? countdown)
    {
        bool running = countdown is not null;
        HintText.Text = countdown ?? _hint;
        HintText.Foreground = (Brush)FindResource(running ? "Brush.Countdown" : "Brush.TextSecondary");
        TestButton.Content = running ? "Stop" : "Test";
        TestButton.Style = (Style)FindResource(running ? "Button.TestRunning" : "Button.Test");
        TestButton.IsEnabled = running || available;
        AutomationProperties.SetName(TestButton, $"{TestButton.Content} {Title}");
    }

    private void TestButton_Click(object sender, RoutedEventArgs e) => TestClicked?.Invoke();
}
