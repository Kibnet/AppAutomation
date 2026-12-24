using AppAutomation.Abstractions;
using Avalonia.Threading;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderSession
{
    private readonly IRecorderMethodRunner? _methodRunner;
    private readonly HashSet<Guid> _invokedMethods = [];
    private IReadOnlySet<RecordedMethodReference>? _registeredMethods;
    private CancellationTokenSource? _methodCancellation;
    private bool _awaitingManualInput;
    internal Task MethodRegistration { get; } = Task.CompletedTask;
    internal Guid? MethodRunStep { get; private set; }
    internal bool AwaitingMethodResume { get; private set; }
    internal bool MethodCapturePaused => _methodCancellation is not null || AwaitingMethodResume;
    internal string? MethodRunStatus { get; private set; }
    internal string MethodWindowName => System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? _window.GetType().Name;

    private async Task LoadMethodRegistrationAsync(IRecorderMethodRunner runner)
    {
        try { _registeredMethods = await runner.ReadMethodsAsync(_lifetimeCancellation.Token); }
        catch (Exception) { _registeredMethods = new HashSet<RecordedMethodReference>(); }
        if (!_isDisposed) NotifySessionChanged();
    }

    internal string? RunBlockedReason(Guid id)
    {
        if (_methodRunner is null) return "This method will run only during the test. No method runner is configured.";
        if (_registeredMethods is null) return "Loading allowed methods…";
        if (_registeredMethods.Count == 0) return "Check the method runner build and settings.";
        if (_journal.IndexOf(id) is not (>= 0 and var index)
            || Steps[index] is not { ActionKind: RecordedActionKind.CallMethod, IsIgnored: false, CanPersist: true,
                MethodCall: { IsWellFormed: true } method })
            return "This step can’t run.";
        if (!MatchesMethodDestination(method) || !_registeredMethods.Contains(method))
            return "This method can run only during the test.";
        if (State != RecorderSessionState.Recording) return "Start recording first.";
        return MethodCallBlockedReason;
    }

    internal string? RunWarning(Guid id)
    {
        var warnings = new List<string>();
        if (_invokedMethods.Contains(id)) warnings.Add("This step has already run.");
        if (Steps.Skip(_journal.IndexOf(id) + 1).Any(step => !step.IsIgnored))
            warnings.Add("Only this method will run on the current screen. The steps below won’t run.");
        if (IsMediaVideoRecording) warnings.Add("Video recording will continue and may capture what you type.");
        return warnings.Count == 0 ? null : string.Join(" ", warnings);
    }

    internal void CancelMethodRun() => _methodCancellation?.Cancel();

    private void ResetMethodStatus()
    {
        AwaitingMethodResume = false;
        MethodRunStep = null;
        MethodRunStatus = null;
    }

    internal void ResumeAfterMethod()
    {
        if (!AwaitingMethodResume || _isDisposed || State != RecorderSessionState.Recording) return;
        ResetMethodStatus();
        ResetMethodInput();
        SetStatus("Recording resumed.", RecorderValidationStatus.Valid);
        RequestAutosaveIfRecording();
    }

    private void ResetMethodInput()
    {
        _awaitingManualInput = true;
        _pointerGestures.ForgetRecentInput();
        ResetInputGestureState();
        ResetGridSelectionGesture();
        _confirmedGridSortTail = null;
        _comboBoxFilterClickSnapshot = null;
        _completedGeneratedValueInput = null;
        _completedGeneratedValueText = null;
        _textEditInputSequence++;
        _textEditInputTarget = null;
        _pendingGridComboSelectionContext = null;
        _completedCompositeSelection = null;
        _lastHoveredControl = null;
        _lastFingerprint = string.Empty;
        ClearPendingCopiedValuePaste();
        InvalidatePresenterTimeTransaction();
    }

    internal async Task RunMethodAsync(Guid id, bool confirmed = false)
    {
        if (_methodRunner is null || RunBlockedReason(id) != null || (!confirmed && RunWarning(id) is not null)) return;
        var revision = MethodCallJournalRevision;
        var target = MethodCallTarget;
        var method = Steps[_journal.IndexOf(id)].MethodCall!;
        if (!TryCompleteInputBeforeMethod(out var error) || MethodCallJournalRevision != revision)
        {
            SetStatus(error ?? "The previous action was recorded. Check the step order.", RecorderValidationStatus.Warning);
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        var token = cancellation.Token;
        _methodCancellation = cancellation;
        MethodRunStep = id;
        _persistence.SuspendAutosave();
        var outcome = new MethodRunOutcome(MethodRunResult.NotStarted);
        var dispatched = false;
        try
        {
            ResetMethodInput();
            MethodRunStatus = "Running… Step recording is paused.";
            NotifySessionChanged();
            var handle = GetMediaHandle(_window);
            var prepared = false;
            var catalog = await ReadCurrentMethodCatalogAsync(token);
            if (catalog.Validate(method) is null && CanRun())
            {
                dispatched = true;
                outcome = await _methodRunner.RunAsync(method, Confirm, token);
            }

            (nint, nint) Confirm()
            {
                if (!CanRun() || handle == 0 || handle != GetMediaHandle(_window)) return default;
                if (!_window.IsActive)
                {
                    if (prepared || _mediaOverlay?.IsActive != true) return default;
                    _window.Activate();
                }
                prepared = true;
                return (handle, GetMediaHandle(_mediaOverlay));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception failure)
        {
            outcome = new(dispatched ? MethodRunResult.Unknown : MethodRunResult.NotStarted,
                RecorderRunFailure.Capture(dispatched ? RecorderRunStage.Execution : RecorderRunStage.Preparation, failure));
        }

        finally
        {
            try
            {
                if (!_isDisposed && State == RecorderSessionState.Recording)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_isDisposed) return;
                        RefreshObservedControls();
                        ResetMethodInput();
                    }, DispatcherPriority.Background);
                }
            }
            catch (Exception failure)
            {
                outcome = new(MethodRunResult.Unknown, outcome.Failure ?? RecorderRunFailure.Capture(RecorderRunStage.Detach, failure));
            }
            if (outcome.Status is MethodRunResult.Failed or MethodRunResult.Unknown ||
                outcome.Status == MethodRunResult.NotStarted && !token.IsCancellationRequested)
                _diagnosticWriter.AppendMethodFailure(method, outcome);
            _methodCancellation = null;
            if (!_isDisposed) _persistence.ResumeAutosave();
        }

        if (_isDisposed) return;
        var result = outcome.Status;
        if (result != MethodRunResult.NotStarted) _invokedMethods.Add(id);
        if (State != RecorderSessionState.Recording && result != MethodRunResult.Unknown)
        {
            NotifySessionChanged();
            return;
        }

        AwaitingMethodResume = result is MethodRunResult.Failed or MethodRunResult.Cancelled;
        if (result == MethodRunResult.Unknown)
        {
            if (State == RecorderSessionState.Recording) Stop();
            MethodRunStep = id;
        }
        MethodRunStatus = result switch
        {
            MethodRunResult.Completed => "Completed. Recording resumed.",
            MethodRunResult.Failed => "Method failed. Check the application window.",
            MethodRunResult.Cancelled => "Run canceled. Check the application window.",
            MethodRunResult.Unknown => "The result is unknown. Recording stopped. Check the window and input state.",
            _ => "Couldn’t start the method. Check the window, destination and build."
        };
        SetStatus(MethodRunStatus, result == MethodRunResult.Completed ? RecorderValidationStatus.Valid : RecorderValidationStatus.Warning);

        bool CanRun() => !_isDisposed && !token.IsCancellationRequested && State == RecorderSessionState.Recording
            && MethodCallTarget == target && MethodCallJournalRevision == revision;
    }
}
