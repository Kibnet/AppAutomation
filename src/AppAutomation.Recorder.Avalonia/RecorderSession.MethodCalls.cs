using AppAutomation.Recorder.Avalonia.SourceScanning;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderSession
{
    internal bool HasAuthoringProject => !string.IsNullOrWhiteSpace(_options.AuthoringProjectDirectory);
    internal string MethodCallTarget => _scenarioTarget.DraftIdentity;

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

        var target = _scenarioTarget.Selected is { } destination
            ? new RecorderScenarioSaveContext(destination, _scenarioTarget.Name, _scenarioTarget.DraftIdentity)
            : null;
        return _codeGenerator.ReadMethodsAsync(_window, _options, target, cancellationToken);
    }

    internal bool TrySetMethodCall(string target, RecorderMethodChoice choice, Guid? editedStepId, out string? error)
    {
        error = MethodCallBlockedReason;
        if (error is not null) return false;
        if (target != MethodCallTarget)
        {
            error = "Назначение сценария изменилось. Откройте список методов ещё раз.";
            return false;
        }

        if (choice.Reference is not { IsWellFormed: true })
        {
            error = "Не удалось подтвердить выбранный метод.";
            return false;
        }

        if (_pointerGestures.IsActive || _pendingGridSelection is not null || _gridSortPress is not null
            || HasUnconfirmedGridSort() || _pendingTimePicker is not null || _pendingContextMenuOwner is not null
            || _pendingSingleSelectStep is not null || _pendingColorPickerStep is not null
            || (_pendingTextBox is { } input && _stepFactory.ShouldRetainPendingTextForCompositeSelection(input))
            || _presenterTimeTransaction is { ConfirmRequested: false })
        {
            error = "Сначала завершите текущее действие в приложении.";
            return false;
        }

        var editedIndex = editedStepId is { } stepId ? _journal.IndexOf(stepId) : -1;
        if (editedStepId is not null && (editedIndex < 0 || !IsMethodCall(editedStepId.Value) || Steps[editedIndex].IsIgnored))
        {
            error = "Шаг больше недоступен для редактирования.";
            return false;
        }

        _persistence.SuspendAutosave();
        try
        {
            if (_state == RecorderSessionState.Recording)
            {
                // Preserve pending gestures; only flush changes that the normal recorder can already commit.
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

            var step = new RecordedStep(RecordedActionKind.CallMethod, TargetControl: null,
                StepId: editedStepId ?? Guid.NewGuid(), LastValidationAt: DateTimeOffset.UtcNow)
            {
                MethodCall = choice.Reference
            };
            if (editedIndex < 0)
            {
                _journal.Add(step);
                _lastFingerprint = string.Empty;
            }
            else
            {
                editedIndex = _journal.IndexOf(editedStepId!.Value);
                if (editedIndex < 0)
                {
                    error = "Шаг больше недоступен для редактирования.";
                    return false;
                }
                _journal.Replace(editedIndex, step);
            }

            var validation = ApplyScenarioGraphValidation();
            UpdateLatestPreviewFromSteps();
            SetStatusAfterGraphValidation(validation, editedStepId is null
                    ? $"Вызов {choice.Name}() добавлен в сценарий."
                    : $"Шаг обновлён: {choice.Name}().",
                RecorderValidationStatus.Valid);
            RequestAutosaveIfRecording();
            return true;
        }
        finally
        {
            _persistence.ResumeAutosave();
        }
    }
}
