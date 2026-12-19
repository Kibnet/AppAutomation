using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed class RecorderStateFields : StackPanel
{
    internal const string Label = "Visible";

    private readonly ComboBox _expected;
    private readonly CheckBox _wait;

    internal RecorderStateFields(string address, bool? expected, bool waitForValue)
    {
        Spacing = 6;
        Children.Add(new TextBlock { Name = "RecorderStateAddress", Text = address, TextWrapping = TextWrapping.Wrap });
        Children.Add(new TextBlock { Text = Label, FontWeight = FontWeight.SemiBold });
        _expected = new ComboBox
        {
            Name = "RecorderStateExpectedValue",
            ItemsSource = new[] { true, false },
            SelectedIndex = expected switch { true => 0, false => 1, null => -1 },
            MinWidth = 120
        };
        _wait = new CheckBox { Name = "RecorderStateWaitUntil", Content = "Wait until", IsChecked = waitForValue };
        Children.Add(_expected);
        Children.Add(_wait);
        _expected.SelectionChanged += (_, _) => Changed?.Invoke();
        _wait.PropertyChanged += (_, change) =>
        {
            if (change.Property == ToggleButton.IsCheckedProperty) Changed?.Invoke();
        };
    }

    internal event Action? Changed;

    internal bool? Expected => _expected.SelectedItem as bool?;

    internal bool WaitForValue => _wait.IsChecked == true;
}
