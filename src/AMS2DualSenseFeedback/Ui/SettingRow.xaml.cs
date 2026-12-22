using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AMS2DualSenseFeedback.Ui;

// One setting: name with its explanation, a slider with its value or a set of
// choices, and usually a Test button.
internal sealed partial class SettingRow : UserControl
{
    private const double SliderWidth = 208;
    private const double ThumbWidth = 16;
    private const double ChoicesWidth = 278;

    private string _hint = "";

    public event Action? ValueChanged;
    public event Action? TestClicked;

    public SettingRow()
    {
        InitializeComponent();
        Slider.ValueChanged += (_, _) => ValueChanged?.Invoke();
        Choices.SelectionChanged += (_, e) =>
        {
            // Ctrl+click would leave nothing selected.
            if (Choices.SelectedIndex < 0 && e.RemovedItems.Count != 0) Choices.SelectedItem = e.RemovedItems[0];
            else ValueChanged?.Invoke();
        };
    }

    public string Title
    {
        get => TitleText.Text;
        set
        {
            TitleText.Text = value;
            AutomationProperties.SetName(Slider, value);
            AutomationProperties.SetName(Choices, value);
            AutomationProperties.SetName(Help, $"About {value}");
        }
    }

    public string Hint
    {
        get => _hint;
        set => HintText.Text = _hint = value;
    }

    public bool HasTest
    {
        get => TestButton.Visibility == Visibility.Visible;
        set => TestButton.Visibility = value ? Visibility.Visible : Visibility.Hidden;
    }

    private bool HasChoices => Choices.Items.Count != 0;

    // The slider's value, or the index of the choice.
    public double Value
    {
        get => HasChoices ? Choices.SelectedIndex : Slider.Value;
        set
        {
            if (HasChoices) Choices.SelectedIndex = (int)value;
            else Slider.Value = value;
        }
    }

    // Set these before the value. Relative widths; equal by default.
    public void ConfigureChoices(string[] labels, double[]? widths = null)
    {
        Slider.Visibility = ValueText.Visibility = Visibility.Collapsed;
        Choices.Visibility = Visibility.Visible;
        double total = widths?.Sum() ?? labels.Length;
        for (int index = 0; index < labels.Length; index++)
            Choices.Items.Add(new ListBoxItem
            {
                Content = labels[index],
                Width = ChoicesWidth * (widths?[index] ?? 1) / total
            });
    }

    // Set these before the value, which is limited to the maximum.
    public void ConfigureSlider(double maximum, double step, double largeStep, bool showStops = false)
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
        ShowHelp(help, curve);
    }

    public void ShowHelp(string help, byte[]? curve = null)
    {
        HelpBody.Text = help;
        CurvePanel.Visibility = curve is null ? Visibility.Collapsed : Visibility.Visible;
        CurveBars.ItemsSource = curve?.Select(level => new { Level = level, Height = level * 6.0 }).ToArray();
    }

    // For a setting without an explanation: only its name, centred.
    public void HideHelp()
    {
        Help.Visibility = HintText.Visibility = Visibility.Collapsed;
        NamePanel.VerticalAlignment = VerticalAlignment.Center;
    }

    // Dimmed while another setting makes this one irrelevant. The explanation
    // stays readable.
    public void SetAvailable(bool available)
    {
        Slider.IsEnabled = Choices.IsEnabled = available;
        foreach (UIElement part in new UIElement[] { TitleText, HintText, Slider, Ticks, Choices, ValueText })
            part.Opacity = available ? 1 : 0.45;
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
