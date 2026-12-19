using AppAutomation.Abstractions;
using Avalonia.Controls;
using static AppAutomation.Recorder.Avalonia.RecorderCaptureControlReader;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderStepFactory
{
    internal RecordedStep? CreateStateCheckPrototype(RecorderCheckTargetSelection selection,
        Control hit, out string? error)
    {
        error = null;
        var value = selection.ValueSnapshot?.Prototype;
        if (value?.GridHeader is { } header)
        {
            if (header.Kind != GridHeaderKind.Column) return null;
            if (selection.ValueSnapshot!.UnmappedGridColumn)
            {
                error = "Map the selected column to its source field before checking visibility.";
                return null;
            }
            return StatePrototype(value.Control, header.Path[0].Name);
        }

        if (_gridCapture.TryResolveGridHint(hit, out var hint, out var grid))
        {
            if (_options.FindGridDefinition(hint) is not { } definition)
            {
                error = "Register the grid and its logical columns to record a state check.";
                return null;
            }
            return ReferenceEquals(hit, grid) && selection.CanCaptureAssertions
                ? StatePrototype(CreateGridDescriptor(definition, grid)) : null;
        }

        if (!selection.CanCaptureAssertions || value?.RepeatedItemKey is not null) return null;

        var source = selection.Target;
        var descriptor = value?.Control;
        if (descriptor is null)
        {
            // An uncommitted filter may expose no current value, but its registered
            // root, not the inner search box, is still the target of a visibility check.
            var filters = _options.ComboBoxFilterHints.Where(hint =>
                IsMultiSelectPart(source, hint.LocatorValue, hint.LocatorKind, ToMultiSelectParts(hint.Parts))).ToArray();
            if (filters is [var filter])
                descriptor = CreateCompositeDescriptor(filter.LocatorValue, UiControlType.ComboBoxFilter,
                    filter.LocatorKind, filter.FallbackToName, source, null);
            else if (filters.Length > 1)
            {
                error = "The selected part belongs to multiple filter controls.";
                return null;
            }
        }
        if (descriptor is null)
        {
            var locator = _selectorResolver.Resolve(source, ClassifyControlType(source));
            if (locator.Control is null)
            {
                error = locator.ValidationMessage ?? locator.Message;
                return null;
            }
            descriptor = locator.Control;
        }

        // A primitive value reader may inherit an ancestor's locator.
        // Its visibility would describe a different target.
        if (!HasExactLocator(source, descriptor.LocatorKind, descriptor.LocatorValue)
            && !IsRegisteredStateOwner(source, descriptor)
            && !_options.LocatorAliases.Any(alias => alias.TargetLocatorKind == descriptor.LocatorKind
                && alias.TargetLocatorValue.Trim() == descriptor.LocatorValue
                && HasExactLocator(source, alias.SourceLocatorKind, alias.SourceLocatorValue)))
        {
            error = "Select the control itself with a stable AutomationId or configured Name.";
            return null;
        }
        if (descriptor.LocatorKind == UiLocatorKind.Name && !descriptor.IsStableNameLocator)
        {
            error = "Visibility requires an AutomationId or configured stable Name.";
            return null;
        }
        return StatePrototype(descriptor);
    }

    private bool IsRegisteredStateOwner(Control source, RecordedControlDescriptor descriptor)
    {
        if (descriptor.AvaloniaTypeName != source.GetType().FullName) return false;
        if (descriptor.ControlType != ClassifyControlType(source)) return true;
        return source switch
        {
            TimePicker => _options.TimePickerHints.Any(hint => IsTimePickerPart(source, hint)),
            DatePicker => _options.DatePickerHints.Any(hint => IsDatePickerPart(source, hint)),
            ComboBox => _options.SingleSelectHints.Any(hint => IsSingleSelectPart(source, hint)),
            _ => false
        };
    }

    private static RecordedStep StatePrototype(RecordedControlDescriptor target,
        string? column = null) =>
        new(RecordedActionKind.AssertValue, target, StepId: Guid.NewGuid(),
            BoolValue: true,
            ValueKind: RecorderValueKind.Boolean,
            ValueAccessorKind: RecorderValueAccessorKind.IsVisible,
            ComparisonKind: RecorderComparisonKind.Equal, HasExpectedLiteral: true)
        {
            GridTargetColumnName = column
        };
}
