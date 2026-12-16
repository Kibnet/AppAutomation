using System.Globalization;
using AppAutomation.Abstractions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed class RecorderNumberOptionsEditor : StackPanel
{
    private readonly ComboBox _mode;
    private readonly ComboBox _type;
    private readonly ComboBox _sign;
    private readonly TextBox _integerDigits;
    private readonly TextBox _fractionDigits;
    private readonly TextBox _minimum;
    private readonly TextBox _maximum;
    private readonly TextBox _step;
    private readonly CheckBox _zeroOnly;
    private readonly CheckBox _allowDigitZero;
    private readonly CheckBox _allowRangeZero;
    private readonly CheckBox _requireFraction;
    private readonly StackPanel _modeField;
    private readonly StackPanel _digitFields;
    private readonly StackPanel _rangeFields;
    private readonly StackPanel _fractionFields;
    private readonly TextBlock _zeroHint = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Func<RecordedNumberOptions, decimal>? _preview;

    internal RecorderNumberOptionsEditor(RecordedNumberOptions initial, Func<RecordedNumberOptions, decimal>? preview = null)
    {
        _preview = preview;
        Spacing = 6;
        var zeroOnly = initial is
            { Minimum: 0m, Maximum: 0m, Step: null, AllowZero: true, RequireFraction: false };
        _zeroOnly = Check("ZeroOnly", "Generate only zero", zeroOnly);
        _mode = Select("Mode", ["By digit count", "By range"], initial.IntegerDigits.HasValue || zeroOnly ? 0 : 1);
        _type = Select("Type", ["Integer", "Decimal"], initial.FractionDigits == 0 ? 0 : 1);
        _sign = Select("Sign", ["Positive", "Negative", "Either"], (int)initial.Sign);
        _integerDigits = Input("IntegerDigits", (initial.IntegerDigits ?? 3).ToString(CultureInfo.InvariantCulture));
        _fractionDigits = Input("FractionDigits", (initial.FractionDigits == 0 ? 2 : initial.FractionDigits).ToString(CultureInfo.InvariantCulture));
        _minimum = Input("Minimum", (zeroOnly ? 200m : initial.Minimum ?? 200m).ToString(CultureInfo.InvariantCulture));
        _maximum = Input("Maximum", (zeroOnly ? 350m : initial.Maximum ?? 350m).ToString(CultureInfo.InvariantCulture));
        _step = Input("Step", initial.Step?.ToString(CultureInfo.InvariantCulture));
        _allowDigitZero = Check("AllowDigitZero", "Allow zero", initial.IntegerDigits.HasValue && initial.AllowZero);
        _allowRangeZero = Check("AllowRangeZero", "Allow zero", initial.IntegerDigits.HasValue || initial.AllowZero);
        _requireFraction = Check("RequireFraction", "Require a nonzero fractional part", initial.RequireFraction);

        _digitFields = Fields(Field("Digits before the decimal point", _integerDigits), Field("Sign", _sign), _allowDigitZero);
        _rangeFields = Fields(Field("From (inclusive)", _minimum), Field("To (inclusive)", _maximum), Field("Step (optional)", _step), _allowRangeZero);
        _fractionFields = Fields(Field("Decimal places", _fractionDigits), _requireFraction);
        _modeField = Field("Generate", _mode);
        Children.Add(_zeroOnly);
        Children.Add(_modeField);
        Children.Add(Field("Number type", _type));
        Children.Add(_digitFields);
        Children.Add(_rangeFields);
        Children.Add(_fractionFields);
        Children.Add(_zeroHint);
        if (preview is not null) Children.Add(_feedback);
        AutomationProperties.SetAutomationId(_feedback, "RecorderNumberPreview");

        foreach (var input in new[] { _integerDigits, _fractionDigits, _minimum, _maximum, _step })
            input.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) Refresh(); };
        foreach (var choice in new[] { _mode, _type, _sign })
            choice.SelectionChanged += (_, _) => Refresh();
        foreach (var check in new[] { _zeroOnly, _allowDigitZero, _allowRangeZero, _requireFraction })
            check.PropertyChanged += (_, change) => { if (change.Property == ToggleButton.IsCheckedProperty) Refresh(); };
        Refresh();
    }

    internal event Action? Changed;
    internal RecordedNumberOptions? Options { get; private set; }
    internal string Error { get; private set; } = string.Empty;

    private void Refresh()
    {
        var zeroOnly = _zeroOnly.IsChecked == true;
        _modeField.IsVisible = !zeroOnly;
        _rangeFields.IsVisible = !zeroOnly && _mode.SelectedIndex == 1;
        _digitFields.IsVisible = !zeroOnly && !_rangeFields.IsVisible;
        _fractionFields.IsVisible = _type.SelectedIndex == 1;
        _requireFraction.IsVisible = !zeroOnly;
        Options = null;
        _zeroHint.IsVisible = false;
        try
        {
            var options = ReadOptions();
            if (_preview is not null)
            {
                var sample = _preview(options);
                _feedback.Text = $"Example: {sample.ToString($"F{options.FractionDigits}", CultureInfo.CurrentCulture)}";
            }
            else
            {
                options.Validate();
            }

            if (!zeroOnly)
            {
                var zeroAvailable = !options.RequireFraction && (options.IntegerDigits is { } digits
                    ? digits == 1
                    : options.Minimum <= 0m && options.Maximum >= 0m && (options.Step is null || options.Minimum % options.Step == 0m));
                (_rangeFields.IsVisible ? _allowRangeZero : _allowDigitZero).IsEnabled = zeroAvailable;
                _zeroHint.IsVisible = !zeroAvailable;
                _zeroHint.Text = "Zero does not fit these settings.";
            }
            Options = options;
            Error = string.Empty;
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            Error = exception is ArgumentException argument ? argument.Message : "The settings are outside the supported numeric range.";
            _feedback.Text = Error;
        }
        Changed?.Invoke();
    }

    private RecordedNumberOptions ReadOptions()
    {
        var decimals = _fractionFields.IsVisible ? ReadCount(_fractionDigits, "decimal places") : 0;
        if (_zeroOnly.IsChecked == true)
            return RecordedNumberOptions.InRange(0m, 0m, decimals);

        var requireFraction = _fractionFields.IsVisible && _requireFraction.IsChecked == true;
        if (_digitFields.IsVisible)
            return RecordedNumberOptions.ByDigits(ReadCount(_integerDigits, "digits before the decimal point"), decimals,
                (RecordedNumberSign)_sign.SelectedIndex, _allowDigitZero.IsChecked == true, requireFraction);

        return RecordedNumberOptions.InRange(ReadDecimal(_minimum, "minimum"), ReadDecimal(_maximum, "maximum"), decimals,
            string.IsNullOrWhiteSpace(_step.Text) ? null : ReadDecimal(_step, "step"),
            _allowRangeZero.IsChecked == true, requireFraction);
    }

    private static int ReadCount(TextBox input, string name) =>
        int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new ArgumentException($"Enter a positive whole number for {name}.");

    private static decimal ReadDecimal(TextBox input, string name)
    {
        var text = (input.Text ?? string.Empty).Trim().Replace(',', '.');
        var parts = text.TrimStart('-', '+').Split('.');
        // Check the digits before parsing so decimal.TryParse cannot silently round an oversized entry.
        var wholeDigits = Math.Max(1, parts[0].TrimStart('0').Length);
        if (parts.Length <= 2 && wholeDigits + (parts.Length == 2 ? parts[1].TrimEnd('0').Length : 0) <= 28
            && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value))
            return value;
        throw new ArgumentException($"Enter a valid {name} with at most 28 digits and no thousands separator.");
    }

    private static StackPanel Fields(params Control[] children)
    {
        var fields = new StackPanel { Spacing = 5 };
        fields.Children.AddRange(children);
        return fields;
    }

    private static StackPanel Field(string label, Control input) => Fields(new TextBlock { Text = label }, input);

    private static TextBox Input(string id, string? value) => Identify(new TextBox { Text = value, MaxLength = 64 }, id);

    private static ComboBox Select(string id, string[] items, int selected) =>
        Identify(new ComboBox { ItemsSource = items, SelectedIndex = selected }, id);

    private static CheckBox Check(string id, string label, bool selected) =>
        Identify(new CheckBox { Content = label, IsChecked = selected }, id);

    private static T Identify<T>(T control, string id) where T : Control
    {
        AutomationProperties.SetAutomationId(control, $"RecorderNumber{id}");
        return control;
    }
}
