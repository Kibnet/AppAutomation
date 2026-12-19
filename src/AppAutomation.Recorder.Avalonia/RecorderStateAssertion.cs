using AppAutomation.Abstractions;

namespace AppAutomation.Recorder.Avalonia;

internal static class RecorderStateAssertion
{
    internal static bool IsState(RecordedStep step) =>
        step.ValueAccessorKind == RecorderValueAccessorKind.IsVisible;

    internal static string? ValidateShape(RecordedStep step)
    {
        if (step.ActionKind != RecordedActionKind.AssertValue || step.ValueKind != RecorderValueKind.Boolean
            || step.ComparisonKind != RecorderComparisonKind.Equal || !step.HasExpectedLiteral || step.BoolValue is null
            || step.ExpectedCheckpointId is not null || step.ExpectedGeneratedValueId is not null
            || step.NumericExpectedExpression is not null || step.CheckpointId is not null
            || step.CopiedValueId is not null || step.InputCopiedValueId is not null
            || step.GeneratedValueId is not null || step.DefinesGeneratedValue || step.TextTransform is not null
            || step.StringValue is not null || step.CapturedDisplayText is not null
            || step.DoubleValue is not null || step.IntValue is not null || step.StringValues is not null
            || step.DateValue is not null || step.TimeValue is not null)
            return "A state check requires one explicit True or False expectation.";

        if (step.TargetControl is not { } control || !Enum.IsDefined(control.ControlType)
            || control.ControlType is UiControlType.GridCell or UiControlType.DataGridViewCell
                or UiControlType.GridRow or UiControlType.DataGridViewRow
            || string.IsNullOrWhiteSpace(control.ProposedPropertyName)
            || string.IsNullOrWhiteSpace(control.LocatorValue) || !Enum.IsDefined(control.LocatorKind)
            || control.LocatorKind == UiLocatorKind.Name && !control.IsStableNameLocator)
            return "A state check requires a stable AutomationId or configured Name for the control or grid.";

        if (step.RowIndex is not null || step.ColumnIndex is not null || step.GridHeader is not null
            || step.GridSelectedRows is not null || step.GridGroupPosition is not null || step.RepeatedItemKey is not null
            || step.GridCapturedRowPosition is not null || step.CanCaptureGridRowKey
            || step.GridRowSourceMode != RecorderGridRowSourceMode.RecordedStableKey)
            return "A state check cannot use an index, a group or a new runtime row capture.";

        if (step.GridTargetColumnName is { } column
            && (control.ControlType is not (UiControlType.Grid or UiControlType.DataGridView)
                || string.IsNullOrWhiteSpace(column) || column != column.Trim()))
            return "A column state requires a grid and a logical column key.";

        return step.GridRowConditions is null && step.GridRowAnchorCheckpointId is null
            ? null : "Visibility checks address a control or column, not a row.";
    }

    internal static RecordedStep BindGridProperty(RecordedStep step, GridAutomationCatalog grids) =>
        step.TargetControl?.ControlType is UiControlType.Grid or UiControlType.DataGridView
            && FindGrid(step, grids) is { } grid
            ? step with { Control = step.Control with { ProposedPropertyName = grid.PagePropertyName } }
            : step;

    private static GridAutomationDefinition? FindGrid(RecordedStep step, GridAutomationCatalog grids) =>
        grids.FirstOrDefault(definition => definition.RuntimeLocatorKind == step.Control.LocatorKind
            && definition.RuntimeLocatorValue == step.Control.LocatorValue);

    internal static string? ValidateAddress(RecordedStep step, GridAutomationCatalog grids) =>
        ValidateShape(step) ?? ValidateSchema(step, grids, requireProperty: true);

    internal static string? ValidateSchema(RecordedStep step, GridAutomationCatalog grids, bool requireProperty = false)
    {
        if (step.GridTargetColumnName is not { } column)
            return null;

        var grid = FindGrid(step, grids);
        if (string.IsNullOrWhiteSpace(column) || grid?.FindColumn(column) is not { IsObjectKey: false })
            return $"Grid '{step.Control.ProposedPropertyName}' must declare '{column}' as a logical data column.";
        if (requireProperty && step.Control.ProposedPropertyName != grid.PagePropertyName)
            return $"The column state requires the registered grid property '{grid.PagePropertyName}'.";

        return null;
    }
}
