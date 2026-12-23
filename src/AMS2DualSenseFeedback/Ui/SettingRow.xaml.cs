using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AMS2DualSenseFeedback.Ui;

// The resistance of a pedal at three points of its travel, straight in between.
internal readonly record struct PedalForces(byte Released, byte Halfway, byte Pressed);

// One setting: name with its explanation, a slider with its value, a set of choices
// or a few on/off buttons, and usually a Test button.
internal sealed partial class SettingRow : UserControl
{
    private const double SliderWidth = 232;
    private const double ThumbWidth = 16;
    private const double ChoicesWidth = 302;
    private const double CurveWidth = 338;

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
        set
        {
            _hint = value;
            ShowHint(value);
        }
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

    // On/off buttons, each with a dot in its colour while it is on.
    public void ConfigureToggles((string Label, Color Color, bool On)[] toggles)
    {
        Slider.Visibility = ValueText.Visibility = Visibility.Collapsed;
        Toggles.Visibility = Visibility.Visible;
        foreach ((string label, Color color, bool on) in toggles)
        {
            var toggle = new ToggleButton
            {
                Content = label, Tag = new SolidColorBrush(color), IsChecked = on, Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)FindResource("LightToggle")
            };
            toggle.Click += (_, _) => ValueChanged?.Invoke();
            Toggles.Children.Add(toggle);
        }
    }

    public bool IsOn(int toggle) => ((ToggleButton)Toggles.Children[toggle]).IsChecked == true;

    // Set these before the value. Choices are equally wide, or as wide as their
    // text with the space left over shared out.
    public void ConfigureChoices(string[] labels, bool fitText = false)
    {
        Slider.Visibility = ValueText.Visibility = Visibility.Collapsed;
        Choices.Visibility = Visibility.Visible;
        double[] text = [.. labels.Select(label => fitText ? TextWidth(label) : 0)];
        for (int index = 0; index < labels.Length; index++)
            Choices.Items.Add(new ListBoxItem
            {
                Content = labels[index], Width = text[index] + (ChoicesWidth - text.Sum()) / labels.Length
            });

        // As the Segment style shows it.
        static double TextWidth(string label)
        {
            var block = new TextBlock
            {
                Text = label, FontFamily = new FontFamily("Segoe UI"), FontSize = 13, FontWeight = FontWeights.SemiBold
            };
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return block.DesiredSize.Width;
        }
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

    public void ShowValue(string value, string help, PedalForces? curve = null)
    {
        ValueText.Text = value;
        ShowHelp(help, curve);
    }

    // Text between ** is bold.
    public void ShowHelp(string help, PedalForces? curve = null)
    {
        HelpBody.Inlines.Clear();
        string[] parts = help.Split("**");
        for (int index = 0; index < parts.Length; index++)
            HelpBody.Inlines.Add(new Run(parts[index])
            {
                FontWeight = index % 2 == 1 ? FontWeights.SemiBold : FontWeights.Normal
            });
        CurvePanel.Visibility = curve is null ? Visibility.Collapsed : Visibility.Visible;
        if (curve is { } forces) ShowCurve(forces);
    }

    private void ShowCurve(PedalForces forces)
    {
        Point[] line = [At(0, forces.Released), At(0.5, forces.Halfway), At(1, forces.Pressed)];
        CurveLine.Points = new PointCollection(line);
        CurveArea.Points = new PointCollection([new(0, Curve.Height), .. line, new(CurveWidth, Curve.Height)]);
        Label(CurveStart, forces.Released, 0);
        Label(CurveMiddle, forces.Halfway, (CurveWidth - CurveMiddle.Width) / 2);
        Label(CurveEnd, forces.Pressed, CurveWidth - CurveEnd.Width);

        // The scale stays the same, so strengths can be compared.
        Point At(double travel, byte force) => new(travel * CurveWidth, Curve.Height - force * 0.85);
        void Label(TextBlock label, byte force, double left)
        {
            label.Text = force.ToString();
            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, At(0, force).Y - 20);
        }
    }

    // Dimmed while another setting makes this one irrelevant. The explanation
    // stays readable.
    public void SetAvailable(bool available)
    {
        Slider.IsEnabled = Choices.IsEnabled = available;
        foreach (UIElement part in new UIElement[] { TitleText, HintText, Slider, Ticks, Choices, ValueText })
            part.Opacity = available ? 1 : 0.45;
    }

    private void ShowHint(string hint)
    {
        HintText.Text = hint;
        HintText.Visibility = hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // A running test shows its countdown and can always be stopped.
    public void ShowTest(bool available, string? countdown)
    {
        bool running = countdown is not null;
        ShowHint(countdown ?? _hint);
        HintText.Foreground = (Brush)FindResource(running ? "Brush.Countdown" : "Brush.TextSecondary");
        TestButton.Content = running ? "Stop" : "Test";
        TestButton.Style = (Style)FindResource(running ? "Button.TestRunning" : "Button.Test");
        TestButton.IsEnabled = running || available;
        AutomationProperties.SetName(TestButton, $"{TestButton.Content} {Title}");
    }

    private void TestButton_Click(object sender, RoutedEventArgs e) => TestClicked?.Invoke();
}
