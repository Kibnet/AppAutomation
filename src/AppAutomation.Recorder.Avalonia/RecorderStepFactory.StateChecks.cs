using AppAutomation.Abstractions;
using Avalonia.Controls;
using static AppAutomation.Recorder.Avalonia.RecorderCaptureControlReader;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderStepFactory
{
    internal RecordedStep? CreateExistenceCheckPrototype(Control source)
    {
        if (TryCreateAssertionStep(source, RecorderAssertionMode.Exists) is not
            { Success: true, Step: { ActionKind: RecordedActionKind.WaitUntilExists, CanPersist: true } step })
            return null;

        var control = step.Control;
        if (control.ControlType != UiControlType.Notification && !OwnsStateLocator(source, control))
            return null;

        // Ordinary selectors were validated at capture. Only composite owners need a separate binding check.
        if (control.ControlType is UiControlType.Notification or UiControlType.TimePicker
            && !_selectorResolver.ResolveExisting(step, source).CanPersist)
            return null;
        return step;
    }

    internal RecordedStep? CreateStateCheckPrototype(RecorderCheckTargetSelection selection,
        Control hit, bool singlePath, RecordedControlDescriptor? captured, out string? error)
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
            if (!selection.CanCaptureAssertions && !singlePath) return null;
            if (_options.FindGridDefinition(hint) is not { } definition)
            {
                error = "Register the grid and its logical columns to record a state check.";
                return null;
            }
            if (ReferenceEquals(hit, grid))
                return selection.CanCaptureAssertions ? StatePrototype(CreateGridDescriptor(definition, grid)) : null;

            // Cell state does not depend on the displayed value. In particular, a blank
            // number may not have a value snapshot. The filtered view determines uniqueness.
            if (!NativeGridSelectionAccess.TryReadCurrentDataView(grid, out var items))
            {
                error = "A cell check requires the current data view to verify its row identity.";
                return null;
            }
            if (!GridCellMetadataExtractor.TryExtract(hit, grid, definition, items, ExtractTextValue,
                out var metadata, out _, addressOnly: true))
            {
                error = "Select a cell whose row and column belong to the current view.";
                return null;
            }
            if (definition.FindColumnBySourceField(metadata.SourceFieldName) is not { } target)
            {
                error = "Map the selected cell to its logical data column.";
                return null;
            }
            var result = _gridCapture.CaptureCatalogRow(hit, target.LogicalName, hint, definition,
                metadata.RowIndex, columnIndex: null, excludeTargetColumnFromIdentity: false,
                captureItems: items, capturePosition: false);
            if (result.Capture is null)
            {
                error = result.Error;
                return null;
            }
            var conditions = result.Capture.Conditions;
            if (value?.GridRowConditions is { } known)
            {
                if (known.Count != conditions.Count || value.GridTargetColumnName != target.LogicalName
                    || known.Any(part => !conditions.Any(current => current.ColumnName == part.ColumnName
                        && current.Value == part.Value && current.IsObjectKey == part.IsObjectKey)))
                {
                    error = "The selected cell no longer matches its row and column.";
                    return null;
                }
                conditions = known;
            }
            return StatePrototype(CreateGridDescriptor(definition, grid), target.LogicalName, conditions);
        }

        if (!selection.CanCaptureAssertions || value?.RepeatedItemKey is not null) return null;
        if (value?.GridRowConditions is { Count: > 0 } row && value.GridTargetColumnName is { } column)
            return StatePrototype(value.Control, column, row);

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
        if (descriptor is null && captured?.ControlType == ClassifyControlType(source))
            descriptor = captured;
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
        if (!OwnsStateLocator(source, descriptor))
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

    private bool OwnsStateLocator(Control source, RecordedControlDescriptor descriptor) =>
        HasExactLocator(source, descriptor.LocatorKind, descriptor.LocatorValue)
        || IsRegisteredStateOwner(source, descriptor)
        || _options.LocatorAliases.Any(alias => alias.TargetLocatorKind == descriptor.LocatorKind
            && alias.TargetLocatorValue.Trim() == descriptor.LocatorValue
            && HasExactLocator(source, alias.SourceLocatorKind, alias.SourceLocatorValue));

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
        string? column = null, IReadOnlyList<RecordedGridRowCondition>? row = null) =>
        new(RecordedActionKind.AssertValue, target, StepId: Guid.NewGuid(),
            BoolValue: row is null ? true : null,
            ValueKind: RecorderValueKind.Boolean,
            ValueAccessorKind: row is null ? RecorderValueAccessorKind.IsVisible : RecorderValueAccessorKind.IsReadOnly,
            ComparisonKind: RecorderComparisonKind.Equal, HasExpectedLiteral: true)
        {
            GridTargetColumnName = column,
            GridRowConditions = row
        };
}
