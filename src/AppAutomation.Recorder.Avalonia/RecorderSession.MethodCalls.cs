using AppAutomation.Recorder.Avalonia.SourceScanning;

namespace AppAutomation.Recorder.Avalonia;

internal readonly record struct RecorderMethodCallPosition(int StepNumber, RecordedMethodReference Reference);

internal sealed partial class RecorderSession
{
    private (string Target, IReadOnlyList<RecorderMethodChoice> Choices)? _methodChoicesForJournal;

    internal bool HasAuthoringProject => !string.IsNullOrWhiteSpace(_options.AuthoringProjectDirectory);
    internal string MethodCallTarget => _scenarioTarget.DraftIdentity;
    internal long MethodCallJournalRevision => _journal.ContentRevision;
    internal IReadOnlyList<RecorderMethodChoice> MethodChoicesForJournal =>
        _methodChoicesForJournal is { } catalog && catalog.Target == MethodCallTarget ? catalog.Choices : [];

    internal void RememberMethodChoicesForJournal(IReadOnlyList<RecorderMethodChoice> choices) =>
        _methodChoicesForJournal = (MethodCallTarget, choices);

    internal RecorderMethodCallPosition[] ReadMethodCallPositions() => Steps
        .Select(static (step, index) => (step, number: index + 1))
        .Where(static entry => entry.step is { ActionKind: RecordedActionKind.CallMethod, IsIgnored: false, CanPersist: true, MethodCall: not null })
        .Select(static entry => new RecorderMethodCallPosition(entry.number, entry.step.MethodCall!)).ToArray();

    internal string? MethodCallBlockedReason
    {
        get
        {
            if (_isDisposed) return "Recorder is closed.";
            if (!HasAuthoringProject) return "Configure an authoring project.";
            if (IsScenarioSelectionEnabled && _scenarioTarget.Selected is null)
                return _scenarioTarget.DiscoveryError ?? "Сначала выберите назначение сценария.";
            if (IsBusy) return BusyDescription;
            if (_targetSelectionMode != RecorderTargetSelectionMode.None)
                return "Завершите выбор элемента приложения.";
            return null;
        }
    }

    internal bool IsMethodCall(Guid stepId) =>
        _journal.IndexOf(stepId) is >= 0 and var index && Steps[index].ActionKind == RecordedActionKind.CallMethod;

    internal Task<AuthoringMethodCatalog> ReadMethodChoicesAsync(CancellationToken cancellationToken)
    {
        if (MethodCallBlockedReason is { } blocked)
            return Task.FromResult(new AuthoringMethodCatalog(string.Empty, [], blocked));

        return ReadCurrentMethodCatalogAsync(cancellationToken);
    }

    private Task<AuthoringMethodCatalog> ReadCurrentMethodCatalogAsync(CancellationToken cancellationToken)
    {
        var target = _scenarioTarget.Selected is { } destination
            ? new RecorderScenarioSaveContext(destination, _scenarioTarget.Name, _scenarioTarget.DraftIdentity)
            : null;
        return _codeGenerator.ReadMethodsAsync(_window, _options, target, cancellationToken);
    }

    internal bool TryAppendMethodCall(string target, RecorderMethodChoice choice, out string? error)
    {
        error = MethodCallBlockedReason;
        if (error is not null) return false;
        if (choice.Reference is not { IsWellFormed: true })
        {
            error = "Не удалось подтвердить выбранный метод.";
            return false;
        }

        if (target != MethodCallTarget || !MatchesMethodDestination(choice.Reference))
        {
            error = "Назначение сценария изменилось. Откройте список методов ещё раз.";
            return false;
        }

        _persistence.SuspendAutosave();
        try
        {
            if (!TryCompleteInputBeforeMethod(out error)) return false;
            var step = new RecordedStep(RecordedActionKind.CallMethod, TargetControl: null,
                StepId: Guid.NewGuid(), LastValidationAt: DateTimeOffset.UtcNow)
            {
                MethodCall = choice.Reference
            };
            _journal.Add(step);
            _lastFingerprint = string.Empty;

            var validation = ApplyScenarioGraphValidation();
            UpdateLatestPreviewFromSteps();
            SetStatusAfterGraphValidation(validation, $"Вызов {choice.Name}() добавлен в сценарий.", RecorderValidationStatus.Valid);
            RequestAutosaveIfRecording();
            return true;
        }
        finally
        {
            _persistence.ResumeAutosave();
        }
    }

    private bool MatchesMethodDestination(RecordedMethodReference method)
    {
        if (SelectedScenarioDestination is { } target)
        {
            var type = $"{target.ScenarioNamespace}.{target.ScenarioClassName}";
            return method.ScenarioType == (target.GenericArity == 0 ? type : $"{type}`{target.GenericArity}");
        }
        if (IsScenarioSelectionEnabled) return false;
        // A fixed destination has no arity until the catalog binds the unique partial class.
        return _options.ScenarioNamespace is null || _options.ScenarioClassName is null ||
            method.ScenarioType.Split('`')[0] == $"{_options.ScenarioNamespace}.{_options.ScenarioClassName}";
    }

    private bool TryCompleteInputBeforeMethod(out string? error)
    {
        error = null;
        if (_pointerGestures.IsActive || _pendingGridSelection is not null || _gridSortPress is not null
            || HasUnconfirmedGridSort() || _pendingTimePicker is not null || _pendingContextMenuOwner is not null
            || _pendingSingleSelectStep is not null || _pendingColorPickerStep is not null
            || (_pendingTextBox is { } input && _stepFactory.ShouldRetainPendingTextForCompositeSelection(input))
            || _presenterTimeTransaction is { ConfirmRequested: false })
        {
            error = "Сначала завершите текущее действие в приложении.";
            return false;
        }

        if (_state == RecorderSessionState.Recording)
        {
            FlushConfirmedPresenterTime();
            if (_presenterTimeTransaction is { ConfirmRequested: true })
            {
                error = "Дождитесь подтверждения предыдущего действия.";
                return false;
            }
            FlushPendingText();
            FlushPendingSlider();
            FlushPendingSpinner();
            CommitPendingCatalogGridEdit();
        }
        return true;
    }
}
