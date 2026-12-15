namespace AppAutomation.Recorder.Avalonia;

internal static class RecorderValueCaptureAddress
{
    internal static bool RequiresReplayAddress(RecordedStep step) => step.ActionKind is
        RecordedActionKind.CaptureCheckpoint or RecordedActionKind.CaptureCopiedValue or RecordedActionKind.CopyGridCell;

    internal static bool HasBoundKey(RecordedGridRowCondition condition) =>
        condition.ValueReference is not null || condition.IsFixedValue && !condition.IsObjectKey;

    internal static bool DefinesRowAnchor(RecordedStep step) => RequiresReplayAddress(step)
        && step.GridRowConditions is { Count: > 0 } conditions
        && !conditions.Any(HasBoundKey) && step.GridRowAnchorCheckpointId is null
        && (step.GridRowSourceMode == RecorderGridRowSourceMode.CurrentTableRow && step.GridCapturedRowPosition is >= 0
            || step.CanCaptureGridRowKey && step.GridRowSourceMode == RecorderGridRowSourceMode.AnyAvailableRow
                && !conditions.Any(static condition => condition.IsObjectKey));

    internal static bool SameGrid(RecordedStep left, RecordedStep right) =>
        left.Control.LocatorKind == right.Control.LocatorKind
        && string.Equals(left.Control.LocatorValue, right.Control.LocatorValue, StringComparison.Ordinal);

    internal static bool SameRow(IReadOnlyList<RecordedGridRowCondition> left, IReadOnlyList<RecordedGridRowCondition> right) =>
        left.Count == right.Count && left.All(condition => right.Contains(condition));

    internal static bool MatchesRow(RecordedStep step, RecordedStep anchor) => SameGrid(step, anchor)
        && step.GridRowConditions is { Count: > 0 } conditions && anchor.GridRowConditions is { Count: > 0 } identity
        && SameRow(conditions, identity);

    internal static bool MatchesCaptureMode(RecordedStep step, RecordedStep anchor) => step.GridRowSourceMode switch
    {
        RecorderGridRowSourceMode.CurrentTableRow => anchor.GridRowSourceMode == RecorderGridRowSourceMode.CurrentTableRow,
        RecorderGridRowSourceMode.AnyAvailableRow => anchor.GridRowSourceMode == RecorderGridRowSourceMode.AnyAvailableRow,
        _ => true
    };
}
