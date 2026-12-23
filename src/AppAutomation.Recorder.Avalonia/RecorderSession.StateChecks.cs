using AppAutomation.Abstractions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderSession
{
    private readonly List<(AdornerLayer Layer, GridCheckShield Shield)> _gridCheckShields = [];

    // A grid can process even a handled pointer press and replace the cell with an editor.
    // Keep the grid out of the gesture's event route while Check picks its underlying target.
    private sealed class GridCheckShield(Control grid) : Border
    {
        public Control Grid { get; } = grid;
    }

    private void ProtectCheckGrids()
    {
        if (_observations.InputRoot is null || _options.GridAutomation.Count == 0) return;
        _window.LayoutUpdated += RefreshCheckGrids;
        RefreshCheckGrids(null, EventArgs.Empty);
    }

    private void RefreshCheckGrids(object? sender, EventArgs args)
    {
        var roots = _window.GetVisualDescendants().OfType<Control>()
            .Where(control => control.IsEffectivelyVisible && _stepFactory.IsConfiguredGridRoot(control))
            .ToHashSet();
        for (var i = _gridCheckShields.Count - 1; i >= 0; i--)
        {
            var (layer, shield) = _gridCheckShields[i];
            if (AdornerLayer.GetAdornerLayer(shield.Grid) == layer && roots.Remove(shield.Grid)) continue;
            layer.Children.Remove(shield);
            _gridCheckShields.RemoveAt(i);
        }

        foreach (var grid in roots)
        {
            if (AdornerLayer.GetAdornerLayer(grid) is not { } layer) continue;
            var shield = new GridCheckShield(grid) { Background = Brushes.Transparent };
            AdornerLayer.SetAdornedElement(shield, grid);
            layer.Children.Add(shield);
            _gridCheckShields.Add((layer, shield));
        }
    }

    private void ReleaseCheckGrids()
    {
        if (IsCheckTargetSelectionActive && _observations.InputRoot is not null)
            _window.LayoutUpdated -= RefreshCheckGrids;
        foreach (var (layer, shield) in _gridCheckShields)
            layer.Children.Remove(shield);
        _gridCheckShields.Clear();
    }

    private RecorderCheckTargetSelection PrepareStateCheck(RecorderCheckTargetSelection selection,
        Control hit, IReadOnlyList<Control>? candidates, Panel? panel)
    {
        var singlePath = candidates is null || candidates.All(candidate =>
            IsAncestorOrSelf(candidate, hit) || IsAncestorOrSelf(hit, candidate));
        // Check preserves a named panel even when the ordinary interaction belongs to its list or tab.
        var stateTarget = selection;
        if (panel is not null && hit is TabControl or TabItem or ListBox
            && (TryGetLocator(panel, UiLocatorKind.AutomationId, out _)
                || _options.AllowNameLocators && !string.IsNullOrWhiteSpace(panel.Name)))
        {
            hit = panel;
            stateTarget = new(panel, null, null, panel.IsEffectivelyEnabled);
        }
        // Keep the address picked in the app, even if a transient status disappears while the menu is open.
        var exists = selection.CanCaptureAssertions ? _stepFactory.CreateExistenceCheckPrototype(stateTarget.Target) : null;
        if (exists is not null)
        {
            selection = selection with
            {
                ExistsCheck = new(exists, exists.Control.ProposedPropertyName, [], _journal.EditRevision)
            };
        }

        var step = _stepFactory.CreateStateCheckPrototype(stateTarget, hit, singlePath, exists?.Control, out var error);
        if (step is null) return selection with { StateCheckError = error };

        error = RecorderStateAssertion.ValidateSchema(step, _options.GridAutomation);
        if (error is not null) return selection with { StateCheckError = error };
        step = RecorderStateAssertion.BindGridProperty(step, _options.GridAutomation);
        var owner = _selectorResolver.ResolveExisting(step);
        if (!owner.CanPersist) return selection with { StateCheckError = owner.ValidationMessage };

        var context = _journal.Context;
        IReadOnlyList<IReadOnlyList<RecorderGridRowVariableOption>> sources = [];
        if (step.GridRowConditions is { Count: > 0 })
        {
            step = LinkTableRowCheckpoint(step, Steps.Where(static candidate => candidate.CanPersist));
            if (step.GridRowAnchorCheckpointId is null)
                sources = RecorderStepEditService.GetGridRowVariables(
                    step, context.Checkpoints, context.GeneratedValues, context.CopiedValues, context.GraphValidation.RowValueSources);
        }

        return selection with
        {
            StateCheck = new(step, DescribeStateAddress(step, context), sources, _journal.EditRevision)
        };
    }

    string? IRecorderCheckpointSessionDetails.CaptureStateAssertion(RecorderCheckTargetSelection selection,
        bool expected, bool waitForValue, IReadOnlyList<RecordedGridRowCondition>? row)
    {
        if (selection.StateCheck is not { } check || check.Revision != _journal.EditRevision
            || _state != RecorderSessionState.Recording || IsBusy)
            return "The recording changed. Select the target again.";

        if (check.Prototype.ActionKind == RecordedActionKind.WaitUntilExists)
        {
            var wait = check.Prototype with { BoolValue = expected };
            return AddStep(StepCreationResult.Created(wait, "Added existence wait."), selection.Target,
                "WaitUntil:Exists", suppressRecentDuplicate: false, useCapturedSelectorValidation: true)
                ? null : LatestStatus;
        }

        var original = check.Prototype.GridRowConditions ?? [];
        if (original.Count != (row?.Count ?? 0) || original.Where((part, index) =>
            part.ColumnName != row![index].ColumnName || part.Value != row[index].Value
            || part.IsObjectKey != row[index].IsObjectKey
            || RecorderValueCaptureAddress.HasBoundKey(part) && part != row[index]).Any())
            return "The selected row changed. Select the cell again.";

        var step = check.Prototype with { BoolValue = expected, WaitForValue = waitForValue, GridRowConditions = row };
        var error = RecorderStateAssertion.ValidateAddress(step, _options.GridAutomation)
            ?? (row is null ? null : RecorderStateAssertion.ValidateBinding(step, Steps));
        if (error is not null) return error;
        return AddStep(StepCreationResult.Created(step, $"Added {step.ValueAccessorKind} check."), selection.Target,
            $"Assertion:{step.ValueAccessorKind}", suppressRecentDuplicate: false) ? null : LatestStatus;
    }

    private static string DescribeStateAddress(RecordedStep step, RecorderJournalContext context)
    {
        var name = step.Control.ProposedPropertyName;
        if (step.GridTargetColumnName is not { } column) return name;
        var address = $"{name} · {column}";
        if (step.GridRowConditions is not { Count: > 0 } row) return address;
        if (step.GridRowAnchorCheckpointId is { } anchor)
            return $"{address} · row: {context.CheckpointsById.GetValueOrDefault(anchor)?.VariableName ?? "missing checkpoint"}";

        string DescribePart(RecordedGridRowCondition part)
        {
            var source = part.ValueReference switch
            {
                { Kind: RecorderGridRowValueSourceKind.Checkpoint } key =>
                    context.CheckpointsById.GetValueOrDefault(key.ValueId)?.VariableName,
                { Kind: RecorderGridRowValueSourceKind.GeneratedValue } key =>
                    context.GeneratedValuesById.GetValueOrDefault(key.ValueId)?.VariableName,
                { Kind: RecorderGridRowValueSourceKind.CopiedValue } key =>
                    context.CopiedValuesById.GetValueOrDefault(key.ValueId)?.VariableName,
                _ => part.IsFixedValue && !part.IsObjectKey ? $"fixed “{part.Value}”" : null
            };
            return source is null ? part.ColumnName : $"{part.ColumnName}: {source}";
        }
        return $"{address} · row: {string.Join(", ", row.Select(DescribePart))}";
    }
}
