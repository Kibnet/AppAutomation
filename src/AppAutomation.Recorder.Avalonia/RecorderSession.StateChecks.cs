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
        Control hit, Panel? panel)
    {
        // Check preserves a named panel even when the ordinary interaction belongs to its list or tab.
        var stateTarget = selection;
        if (panel is not null && hit is TabControl or TabItem or ListBox
            && (TryGetLocator(panel, UiLocatorKind.AutomationId, out _)
                || _options.AllowNameLocators && !string.IsNullOrWhiteSpace(panel.Name)))
        {
            hit = panel;
            stateTarget = new(panel, null, null, panel.IsEffectivelyEnabled);
        }
        var step = _stepFactory.CreateStateCheckPrototype(stateTarget, hit, out var error);
        if (step is null) return selection with { StateCheckError = error };

        error = RecorderStateAssertion.ValidateSchema(step, _options.GridAutomation);
        if (error is not null) return selection with { StateCheckError = error };
        step = RecorderStateAssertion.BindGridProperty(step, _options.GridAutomation);
        var owner = _selectorResolver.ResolveExisting(step);
        if (!owner.CanPersist) return selection with { StateCheckError = owner.ValidationMessage };

        return selection with
        {
            StateCheck = new(step, DescribeStateAddress(step), _journal.EditRevision)
        };
    }

    string? IRecorderCheckpointSessionDetails.CaptureStateAssertion(RecorderCheckTargetSelection selection,
        bool expected, bool waitForValue)
    {
        if (selection.StateCheck is not { } check || check.Revision != _journal.EditRevision
            || _state != RecorderSessionState.Recording || IsBusy)
            return "The recording changed. Select the target again.";

        var step = check.Prototype with { BoolValue = expected, WaitForValue = waitForValue };
        var error = RecorderStateAssertion.ValidateAddress(step, _options.GridAutomation);
        if (error is not null) return error;
        return AddStep(StepCreationResult.Created(step, $"Added {step.ValueAccessorKind} check."), selection.Target,
            $"Assertion:{step.ValueAccessorKind}", suppressRecentDuplicate: false) ? null : LatestStatus;
    }

    private static string DescribeStateAddress(RecordedStep step)
    {
        var name = step.Control.ProposedPropertyName;
        return step.GridTargetColumnName is { } column ? $"{name} · {column}" : name;
    }
}
