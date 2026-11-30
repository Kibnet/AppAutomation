using AppAutomation.Abstractions;
using AppAutomation.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderSession
{
    private GridSortPress? _gridSortPress;
    private GridSortTail? _confirmedGridSortTail;
    private DispatcherTimer? _gridSortTimer;
    private readonly List<GridSortCapture> _gridSortCaptures = [];
    private long? _gridSortRevisionToSave;

    private bool CanAutosaveCurrentCapture() => !_isDisposed
        && (_state == RecorderSessionState.Recording || _gridSortRevisionToSave.HasValue)
        && !HasUnconfirmedGridSort();

    private bool HasUnconfirmedGridSort() => _options.GridAutomation.Any(static definition => definition.Sorting is not null)
        && Steps.Any(static step => !step.IsIgnored && step.IsUnconfirmedGridSort);

    private void ResetGridSortCapture()
    {
        _gridSortPress = null;
        _confirmedGridSortTail = null;
        _gridSortCaptures.Clear();
        _gridSortRevisionToSave = null;
        _gridSortTimer?.Stop();
    }

    private bool ObserveGridSortPress(Control? source, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(_gridSortPress?.Event, e)) return true;
        _gridSortPress = null;
        if (_targetSelectionMode != RecorderTargetSelectionMode.None || source is null
            || e.GetCurrentPoint(source).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return false;

        var optedIn = _options.GridAutomation.Where(static definition => definition.Sorting is not null).ToArray();
        if (optedIn.Length == 0) return false;
        var parents = source.GetVisualAncestors().OfType<Control>().Prepend(source).ToArray();
        for (var index = 1; index < parents.Length; index++)
        {
            var grid = parents[index];
            var definition = optedIn.FirstOrDefault(item => TryGetLocator(grid, item.CaptureLocatorKind, out var locator)
                && item.CaptureLocatorValue == locator);
            if (definition is null) continue;
            var headerContext = definition.HeaderContext;
            var header = parents.Take(index).FirstOrDefault(control => GridHeaderMetadataReader.IsHeader(control, headerContext));
            if (header is null || !GridSortVisualScope.OwnsHeader(grid, header)
                || !GridSortVisualScope.OwnsHeaderHit(header, source)) return false;
            if (e.KeyModifiers != KeyModifiers.None || !header.IsEffectivelyEnabled) return true;

            string? field;
            try { field = GridSortVisualScope.ReadHeaderKey(header, headerContext.RuntimeAddressProperty); }
            catch (InvalidOperationException error)
            {
                AddStep(StepCreationResult.Unsupported(error.Message), grid, "GridSort");
                return true;
            }
            var logical = field is null ? null : definition.FindColumnBySourceField(field)?.LogicalName;
            if (logical is null || !definition.Sorting!.ColumnKeys.Contains(logical, StringComparer.Ordinal))
                return true;

            // Finish a previous confirmation before taking the baseline of the next real click.
            ReconcileGridSortCaptures();
            var descriptor = new RecordedControlDescriptor(definition.PagePropertyName, UiControlType.Grid,
                definition.RuntimeLocatorValue, definition.RuntimeLocatorKind, definition.RuntimeFallbackToName,
                grid.GetType().FullName ?? grid.GetType().Name, Warning: null);
            var position = e.GetPosition(grid);
            try
            {
                var scope = new GridSortVisualScope(grid, definition.Sorting);
                _gridSortPress = new(e, grid, header, position, descriptor, logical, scope, scope.Read(), null);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
            {
                _gridSortPress = new(e, grid, header, position, descriptor, logical, null, null, error.Message);
            }
            return true;
        }
        return false;
    }

    private void ObserveGridSortMovement(PointerEventArgs e)
    {
        if (_gridSortPress is not { } press || !ReferenceEquals(press.Event.Pointer, e.Pointer)) return;
        var delta = e.GetPosition(press.Grid) - press.Position;
        if (Math.Abs(delta.X) > 4 || Math.Abs(delta.Y) > 4) _gridSortPress = null;
    }

    private void CompleteGridSortGesture(PointerReleasedEventArgs e)
    {
        if (_gridSortPress is not { } press || !ReferenceEquals(press.Event.Pointer, e.Pointer)) return;
        _gridSortPress = null;
        if (_state != RecorderSessionState.Recording || _targetSelectionMode != RecorderTargetSelectionMode.None
            || e.InitialPressMouseButton != MouseButton.Left || e.KeyModifiers != KeyModifiers.None
            || !GridSortVisualScope.OwnsHeaderHit(press.Header, e.Source as Visual)) return;
        var delta = e.GetPosition(press.Grid) - press.Position;
        if (Math.Abs(delta.X) > 4 || Math.Abs(delta.Y) > 4) return;

        var message = press.Error ?? $"Waiting for the confirmed first page after sorting '{press.ColumnKey}'.";
        var step = new RecordedStep(RecordedActionKind.SortGridByColumn, press.Control, StringValue: press.ColumnKey,
            ValidationStatus: press.Error is null ? RecorderValidationStatus.Warning : RecorderValidationStatus.Invalid,
            ValidationMessage: message, CanPersist: false, StepId: Guid.NewGuid(),
            ReviewState: RecorderStepReviewState.NeedsReview, FailureCode: "grid-sort-unconfirmed")
        { IsUnconfirmedGridSort = true };
        // Reserve the sequence position on Release (tunnel), before the application's async sort.
        _journal.Add(step);
        if (press.Scope is not null && press.Before is not null)
        {
            _gridSortCaptures.Add(new(step.StepId, press.Scope, press.Before, press.ColumnKey,
                UiOperationTimeoutBudget.Start(5000, $"capture grid sort '{press.ColumnKey}'")));
            _gridSortTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Background,
                (_, _) => ReconcileGridSortCaptures());
            _gridSortTimer.Start();
            Dispatcher.UIThread.Post(ReconcileGridSortCaptures, DispatcherPriority.Background);
        }
        UpdateLatestPreviewFromSteps(notify: false);
        SetStatus(message, step.ValidationStatus);
    }

    private void ReconcileGridSortCaptures()
    {
        if (_isDisposed) return;
        for (var captureIndex = 0; captureIndex < _gridSortCaptures.Count;)
        {
            var capture = _gridSortCaptures[captureIndex];
            var index = _journal.IndexOf(capture.StepId);
            if (index < 0 || Steps[index].IsIgnored)
            {
                _gridSortCaptures.RemoveAt(captureIndex);
                continue;
            }

            GridSortStatus? confirmed = null;
            string? error = null;
            try
            {
                _ = capture.Budget.Remaining;
                var current = capture.Scope.Read();
                if (!GridSortOperation.IsConfirmedTransition(capture.Before, current, capture.ColumnKey))
                {
                    captureIndex++;
                    continue;
                }
                confirmed = current;
                if (confirmed.Direction is null)
                    error = $"The header cleared sorting for '{capture.ColumnKey}'; no direction was applied.";
            }
            catch (Exception failure) when (failure is InvalidOperationException or NotSupportedException or TimeoutException)
            {
                error = failure.Message;
            }

            _gridSortCaptures.RemoveAt(captureIndex);
            var step = Steps[index];
            if (error is not null)
            {
                _journal.Replace(index, step with { ValidationStatus = RecorderValidationStatus.Invalid, ValidationMessage = error });
                PublishGridSortJournal(error, RecorderValidationStatus.Invalid);
                continue;
            }

            var finalized = RevalidateStep(step with
            {
                SortDirection = confirmed!.Direction,
                IsUnconfirmedGridSort = false,
                ValidationStatus = RecorderValidationStatus.Valid,
                ValidationMessage = null,
                CanPersist = true,
                FailureCode = null
            }, capture.Scope.Grid, useCapturedSelectorValidation: true);
            if (finalized.CanPersist && index > 0 && _confirmedGridSortTail is { } tail
                && tail.StepId == Steps[index - 1].StepId && !Steps[index - 1].IsIgnored
                && ReferenceEquals(tail.Grid, capture.Scope.Grid) && tail.ColumnKey == capture.ColumnKey
                && tail.SortVersion == capture.Before.SortVersion && tail.CriteriaVersion == capture.Before.CriteriaVersion)
                _journal.RemoveAt(--index);

            _journal.Replace(index, finalized);
            _confirmedGridSortTail = finalized.CanPersist
                ? new(finalized.StepId, capture.Scope.Grid, capture.ColumnKey, confirmed.SortVersion, confirmed.CriteriaVersion)
                : null;
            LogRecordedStepDiagnostics("GridSort", capture.Scope.Grid, finalized);
            PublishGridSortJournal(finalized.ValidationMessage ?? $"Recorded sort '{capture.ColumnKey}' {confirmed.Direction}.",
                finalized.ValidationStatus);
            if (finalized.CanPersist && !HasUnconfirmedGridSort())
            {
                // A click recorded before Stop still belongs to that draft, even if an older
                // autosave is in flight or its page is confirmed just after Stop.
                _gridSortRevisionToSave = _journal.ContentRevision;
                _persistence.RequestAutosave();
            }
        }
        if (_gridSortCaptures.Count == 0) _gridSortTimer?.Stop();
    }

    private void PublishGridSortJournal(string message, RecorderValidationStatus status)
    {
        var graph = ApplyScenarioGraphValidation();
        UpdateLatestPreviewFromSteps(notify: false);
        SetStatusAfterGraphValidation(graph, message, status);
    }

    private sealed record GridSortPress(PointerPressedEventArgs Event, Control Grid, Control Header, Point Position,
        RecordedControlDescriptor Control, string ColumnKey, GridSortVisualScope? Scope, GridSortStatus? Before, string? Error);

    private sealed record GridSortCapture(Guid StepId, GridSortVisualScope Scope, GridSortStatus Before,
        string ColumnKey, UiOperationTimeoutBudget Budget);

    private sealed record GridSortTail(Guid StepId, Control Grid, string ColumnKey, long SortVersion, long CriteriaVersion);
}
