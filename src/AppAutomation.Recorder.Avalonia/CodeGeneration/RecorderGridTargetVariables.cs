using AppAutomation.Abstractions;

namespace AppAutomation.Recorder.Avalonia.CodeGeneration;

/// <summary>One scenario-local bootstrap per independent target; no captured business keys in emitted C#.</summary>
internal sealed class RecorderGridTargetVariables
{
    private readonly Dictionary<RecordedStep, Target> _targets = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<RecordedStep, Dictionary<object, Target>> _references = new(ReferenceEqualityComparer.Instance);
    internal sealed record Target(string Name, RecordedStep Definition, bool IsHeader,
        IReadOnlyList<string>? ExcludedTargets = null, int? RowPosition = null,
        RecorderGridGroupPosition? GroupPosition = null, bool IsCaptureAnchor = false);
    public IEnumerable<string> Names => _targets.Values.Select(static target => target.Name).Distinct(StringComparer.Ordinal);
    public Target? Find(RecordedStep step) => _targets.GetValueOrDefault(step);
    public Target? Find(RecordedStep? step, object reference) => step is not null
        && _references.TryGetValue(step, out var references) ? references.GetValueOrDefault(reference) : null;

    private void MapReference(RecordedStep step, object reference, Target target)
    {
        if (!_references.TryGetValue(step, out var references))
            _references.Add(step, references = new Dictionary<object, Target>(ReferenceEqualityComparer.Instance));
        references[reference] = target;
    }

    public static RecorderGridTargetVariables Create(IReadOnlyList<RecordedStep> steps,
        RecorderScenarioGraphValidationResult graph, IReadOnlyDictionary<Guid, string> rowAnchorNames)
    {
        var result = new RecorderGridTargetVariables();
        var names = graph.CheckpointVariables.Values.Concat(graph.GeneratedValueVariables.Values)
            .Concat(graph.CopiedValueVariables.Values).Concat(rowAnchorNames.Values).ToHashSet(StringComparer.Ordinal);
        if (graph.GeneratedValueSeriesVariable is { } series) names.Add(series);
        var headers = new List<Target>();
        var rows = new List<Target>();
        foreach (var step in steps.Where(step => !step.IsIgnored && !graph.StepErrors.ContainsKey(step.StepId)))
        {
            // A cell state is bound explicitly. Never infer a different row or bootstrap one here.
            if (RecorderStateAssertion.IsState(step)) continue;
            var capturesValue = RecorderValueCaptureAddress.RequiresReplayAddress(step);
            if (step.GridRowSourceMode == RecorderGridRowSourceMode.CurrentTableRow
                && step.CheckpointId is { } checkpointId && rowAnchorNames.TryGetValue(checkpointId, out var anchorName))
            {
                var previous = rows.LastOrDefault(target => target.IsCaptureAnchor
                    && RecorderValueCaptureAddress.MatchesRow(step, target.Definition)
                    && RecorderValueCaptureAddress.MatchesCaptureMode(step, target.Definition));
                var anchor = new Target(anchorName, step, IsHeader: false, DistinctRows(step, positionalCapture: true),
                    step.GridCapturedRowPosition, IsCaptureAnchor: true);
                result._targets.Add(step, previous?.Definition.ActionKind is RecordedActionKind.CaptureCopiedValue or RecordedActionKind.CopyGridCell
                    ? previous : anchor);
                rows.Add(anchor);
            }
            var readsValue = step.ActionKind is (RecordedActionKind.AssertValue
                or RecordedActionKind.CaptureCheckpoint or RecordedActionKind.CaptureCopiedValue);
            if (step.GridHeader is { Kind: GridHeaderKind.Group } header)
            {
                var position = step.GridGroupPosition is { IsProven: true } recorded ? recorded : null;
                var target = headers.LastOrDefault(target => RecorderValueCaptureAddress.SameGrid(step, target.Definition)
                    && header.Equals(target.Definition.GridHeader)
                    && (!(capturesValue || position is not null) || target.GroupPosition is not null));
                if (target is null && readsValue)
                {
                    var fields = header.Path.Select(static part => part.Name).ToArray();
                    var distinctFrom = position is null ? [] : headers.Where(previous => previous.GroupPosition is not null
                        && RecorderValueCaptureAddress.SameGrid(step, previous.Definition)
                        && previous.Definition.GridHeader!.Path.Select(static part => part.Name).SequenceEqual(fields, StringComparer.Ordinal))
                        .Select(static previous => previous.Name).ToArray();
                    target = new(RecorderNaming.EnsureUniqueName("gridHeader", names), step, IsHeader: true,
                        ExcludedTargets: distinctFrom, GroupPosition: position);
                    headers.Add(target);
                }
                if (target is not null) result._targets.Add(step, target);
            }
            else if (step.GridRowConditions is { Count: > 0 } conditions
                && (step.NumericExpectedExpression is null || conditions.Any(static condition => condition.IsObjectKey))
                && step.GridRowAnchorCheckpointId is null
                && !(step.GridRowSourceMode == RecorderGridRowSourceMode.CurrentTableRow && step.CheckpointId is not null)
                && !conditions.Any(RecorderValueCaptureAddress.HasBoundKey))
            {
                var target = rows.LastOrDefault(target => (!capturesValue || target.IsCaptureAnchor)
                    && RecorderValueCaptureAddress.MatchesRow(step, target.Definition)
                    && (!capturesValue || RecorderValueCaptureAddress.MatchesCaptureMode(step, target.Definition)));
                // All registered row-addressed commands share the same plan, including later row selections.
                // Distinct recorded rows must not collapse to the same runtime row.
                var needsRuntimeRow = step.CanCaptureGridRowKey;
                var isFirstGroupedRowAction = step.ActionKind is (RecordedActionKind.SelectGridRow or RecordedActionKind.OpenGridRow)
                    && headers.Any(target => RecorderValueCaptureAddress.SameGrid(step, target.Definition))
                    && !rows.Any(target => RecorderValueCaptureAddress.SameGrid(step, target.Definition));
                var establishesRow = RecorderValueCaptureAddress.DefinesRowAnchor(step);
                if (target is null && (establishesRow || !capturesValue
                    && !conditions.Any(static condition => condition.IsObjectKey) && (needsRuntimeRow || isFirstGroupedRowAction)))
                {
                    var position = establishesRow && step.GridRowSourceMode == RecorderGridRowSourceMode.CurrentTableRow
                        ? step.GridCapturedRowPosition : null;
                    target = new(RecorderNaming.EnsureUniqueName("gridRow", names), step, IsHeader: false,
                        DistinctRows(step, positionalCapture: position.HasValue), position,
                        IsCaptureAnchor: establishesRow);
                    rows.Add(target);
                }
                if (target is not null) result._targets.Add(step, target);
            }
            foreach (var operand in step.NumericExpectedExpression?.Operands() ?? [])
            {
                if (operand.Control is not { } control || operand.GridValueReference is not { } reference
                    || !reference.RowConditions.Any(static condition => condition.IsObjectKey)) continue;
                var target = rows.LastOrDefault(target => control.LocatorKind == target.Definition.Control.LocatorKind
                    && string.Equals(control.LocatorValue, target.Definition.Control.LocatorValue, StringComparison.Ordinal)
                    && RecorderValueCaptureAddress.SameRow(reference.RowConditions, target.Definition.GridRowConditions!));
                if (target is not null) result.MapReference(step, reference, target);
            }
            foreach (var row in step.GridSelectedRows ?? [])
            {
                if (!row.Conditions.Any(static condition => condition.IsObjectKey)) continue;
                var target = rows.LastOrDefault(target => RecorderValueCaptureAddress.SameGrid(step, target.Definition)
                    && RecorderValueCaptureAddress.SameRow(row.Conditions, target.Definition.GridRowConditions!));
                if (target is not null) result.MapReference(step, row, target);
            }
        }
        return result;

        string[] DistinctRows(RecordedStep step, bool positionalCapture) =>
            rows.Where(target => RecorderValueCaptureAddress.SameGrid(step, target.Definition)
                    && (!positionalCapture || target.IsCaptureAnchor)
                    && !RecorderValueCaptureAddress.MatchesRow(step, target.Definition))
                .Select(static target => target.Name).ToArray();
    }
}
