using System.Globalization;
using AppAutomation.Abstractions;
using Avalonia.Controls;

namespace AppAutomation.Recorder.Avalonia;

/// <summary>Reads the numeric editor value while retaining the user's formatted input text.</summary>
internal static class RecorderNumericValueReader
{
    internal static bool HasNumericValueOwner(TextBox input) =>
        RecorderControlTree.EnumerateRelatedControls(input).Skip(1)
            .Any(static owner => owner is NumericUpDown || TryReadNumericControlValue(owner, out _));

    internal static string ReadTextForReplay(TextBox input, string? capturedText)
    {
        var displayedText = input.Text ?? string.Empty;
        var culture = CultureInfo.CurrentCulture;
        const NumberStyles styles = NumberStyles.Number | NumberStyles.AllowExponent;
        if (capturedText is null || string.Equals(capturedText, displayedText, StringComparison.Ordinal)
            || !decimal.TryParse(capturedText, styles, culture, out var entered)
            || !decimal.TryParse(displayedText, styles, culture, out var displayed)
            || entered == displayed)
        {
            return displayedText;
        }

        // Only the editor can distinguish display rounding from input it rejected or normalized.
        foreach (var owner in RecorderControlTree.EnumerateRelatedControls(input).Skip(1))
        {
            if (GridPropertyValueReader.TryReadProperty(owner, "Value", out var value)
                && GridNumericText.TryConvertFiniteDecimal(value, out var committed))
            {
                return committed == entered ? capturedText : displayedText;
            }
        }

        return displayedText;
    }

    internal static bool TryReadNumericValue(Control control, out double value)
    {
        return TryReadNumericValue(control, out value, out _);
    }

    internal static bool TryReadNumericValue(
        Control control,
        out double value,
        out string? numericInputText)
    {
        return TryReadNumericValue(
            control,
            control,
            cultureName: null,
            out value,
            out numericInputText);
    }

    internal static bool TryReadNumericValue(
        Control valueSource,
        Control physicalTextSource,
        string? cultureName,
        out double value,
        out string? numericInputText)
    {
        var visibleText = TryReadPhysicalNumericText(physicalTextSource, valueSource);
        foreach (var candidate in RecorderControlTree.EnumerateRelatedControls(valueSource, includePopupPlacementTarget: true))
        {
            if (!TryReadNumericControlValue(candidate, out value))
            {
                continue;
            }

            numericInputText = GridNumericText.PreserveNonCanonicalInput(
                visibleText,
                value,
                cultureName);
            return true;
        }

        if (GridNumericText.TryParse(visibleText, cultureName, out value, out _))
        {
            numericInputText = GridNumericText.PreserveNonCanonicalInput(
                visibleText,
                value,
                cultureName);
            return true;
        }

        value = default;
        numericInputText = null;
        return false;
    }

    private static string? TryReadPhysicalNumericText(Control source, Control valueSource)
    {
        if (source is TextBox sourceTextBox)
        {
            return sourceTextBox.Text;
        }

        if (RecorderControlTree.EnumerateRelatedControls(source, includePopupPlacementTarget: true).OfType<TextBox>().FirstOrDefault() is { } relatedTextBox)
        {
            return relatedTextBox.Text;
        }

        return RecorderControlTree.EnumerateReachableControls(valueSource)
            .OfType<TextBox>()
            .Select(static textBox => textBox.Text)
            .FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text));
    }

    private static bool TryReadNumericControlValue(Control control, out double value)
    {
        for (var type = control.GetType(); type is not null; type = type.BaseType)
        {
            var valueProperty = type
                .GetProperties(
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.DeclaredOnly)
                .FirstOrDefault(static property =>
                    string.Equals(property.Name, "Value", StringComparison.Ordinal)
                    && property.CanRead
                    && property.GetIndexParameters().Length == 0);
            if (valueProperty is null)
            {
                continue;
            }

            try
            {
                if (GridNumericText.TryConvertFiniteDouble(valueProperty.GetValue(control), out value))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                // A broken editor getter must not block the text fallback.
            }
        }

        value = default;
        return false;
    }
}
