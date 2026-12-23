using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed class RecorderStateFields : StackPanel
{
    private readonly ComboBox _expected;
    private readonly CheckBox _wait;

    internal RecorderStateFields(string address, RecorderValueAccessorKind? accessor,
        bool? expected, bool waitForValue, bool exists = false)
    {
        Spacing = 6;
        Children.Add(new TextBlock { Name = "RecorderStateAddress", Text = address, TextWrapping = TextWrapping.Wrap });
        var label = new TextBlock { Text = exists ? "Wait until · Exists" : Label(accessor), FontWeight = FontWeight.SemiBold };
        Children.Add(label);
        _expected = new ComboBox
        {
            Name = "RecorderStateExpectedValue",
            ItemsSource = new[] { true, false },
            SelectedIndex = expected switch { true => 0, false => 1, null => -1 },
            MinWidth = 120
        };
        AutomationProperties.SetLabeledBy(_expected, label);
        _wait = new CheckBox { Name = "RecorderStateWaitUntil", Content = "Wait until", IsChecked = waitForValue };
        Children.Add(_expected);
        if (!exists) Children.Add(_wait);
        _expected.SelectionChanged += (_, _) => Changed?.Invoke();
        _wait.PropertyChanged += (_, change) =>
        {
            if (change.Property == ToggleButton.IsCheckedProperty) Changed?.Invoke();
        };
    }

    internal event Action? Changed;

    internal bool? Expected => _expected.SelectedItem as bool?;

    internal bool WaitForValue => _wait.IsChecked == true;

    internal static string Label(RecorderValueAccessorKind? accessor) =>
        accessor == RecorderValueAccessorKind.IsReadOnly ? "Read-only" : "Visible";
}
