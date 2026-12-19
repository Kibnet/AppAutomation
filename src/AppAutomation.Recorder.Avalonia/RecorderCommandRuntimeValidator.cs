using AppAutomation.Abstractions;

namespace AppAutomation.Recorder.Avalonia;

internal sealed class RecorderCommandRuntimeValidator
{
    private readonly AppAutomationRecorderOptions _recorderOptions;
    private readonly RecorderValidationOptions _options;
    private readonly IReadOnlyList<RecorderDialogHint> _dialogHints;

    public RecorderCommandRuntimeValidator(AppAutomationRecorderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _recorderOptions = options;
        _options = options.Validation;
        _dialogHints = options.DialogHints
            .Select(static hint => hint with { Parts = hint.Parts.NormalizeAndValidate() })
            .ToArray();
    }

    public RecordedStep Validate(RecordedStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.ActionKind == RecordedActionKind.CallMethod) return ValidateMethodShape(step);

        var targets = GetSelectedTargets();
        if (!_options.ValidateRuntimeTargets
            || targets.Count == 0
            || !step.CanPersist
            || step.ValidationStatus == RecorderValidationStatus.Invalid)
        {
            return step with { RuntimeValidationFindings = Array.Empty<RecorderRuntimeValidationFinding>() };
        }

        var findings = targets
            .SelectMany(target => ValidateTarget(step, target))
            .ToArray();

        var blockedTargets = findings
            .Where(static finding => finding.BlocksTarget)
            .Select(static finding => finding.Target)
            .Distinct()
            .ToHashSet();
        var allSelectedTargetsBlocked = targets.All(blockedTargets.Contains);
        var hasRuntimeSurfaceFindings = findings.Any(static finding => finding.ShouldSurface);

        var validationStatus = step.ValidationStatus;
        if (allSelectedTargetsBlocked)
        {
            validationStatus = RecorderValidationStatus.Invalid;
        }
        else if (hasRuntimeSurfaceFindings && validationStatus == RecorderValidationStatus.Valid)
        {
            validationStatus = RecorderValidationStatus.Warning;
        }

        var validationMessage = CombineMessage(
            step.ValidationMessage,
            BuildRuntimeValidationMessage(findings));

        return step with
        {
            ValidationStatus = validationStatus,
            ValidationMessage = validationMessage,
            CanPersist = step.CanPersist && !allSelectedTargetsBlocked,
            RuntimeValidationFindings = findings
        };
    }

    public RecordedStep ValidatePayload(RecordedStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.ActionKind == RecordedActionKind.CallMethod) return ValidateMethodShape(step);

        var findings = ValidateAction(step, RecorderRuntimeValidationTarget.Headless)
            .Where(static finding => finding.BlocksTarget)
            .ToArray();
        if (findings.Length == 0)
        {
            return step;
        }

        var message = string.Join(
            " ",
            findings
                .Select(static finding => finding.Message)
                .Distinct(StringComparer.Ordinal));
        return step with
        {
            ValidationStatus = RecorderValidationStatus.Invalid,
            ValidationMessage = CombineMessage(step.ValidationMessage, message),
            CanPersist = false,
            RuntimeValidationFindings = findings
        };
    }

    // The catalog binds calls against the test project, not against a UI provider.
    private static RecordedStep ValidateMethodShape(RecordedStep step) =>
        step.TargetControl is null && step.MethodCall is { IsWellFormed: true }
            ? step : RecordedMethodReference.WithValidation(step, "A method call requires a method reference and no UI control.");

    private IReadOnlyList<RecorderRuntimeValidationTarget> GetSelectedTargets()
    {
        var targets = new List<RecorderRuntimeValidationTarget>();
        if ((_options.RuntimeTargets & RecorderRuntimeValidationTargets.Headless) != 0)
        {
            targets.Add(RecorderRuntimeValidationTarget.Headless);
        }

        if ((_options.RuntimeTargets & RecorderRuntimeValidationTargets.FlaUI) != 0)
        {
            targets.Add(RecorderRuntimeValidationTarget.FlaUI);
        }

        return targets;
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateTarget(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        if (!IsSupportedLocatorKind(step.Control.LocatorKind))
        {
            yield return Invalid(
                target,
                "locator-kind-unsupported",
                $"Locator kind '{step.Control.LocatorKind}' is not supported by recorder runtime validation.");
            yield break;
        }

        var actionFindings = ValidateAction(step, target).ToArray();
        if (actionFindings.Length == 0)
        {
            yield return Info(target, "target-supported", $"Recorded action '{step.ActionKind}' is supported by {target} readiness validation.");
            yield break;
        }

        foreach (var finding in actionFindings)
        {
            yield return finding;
        }
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.ActionKind switch
        {
            RecordedActionKind.CaptureCheckpoint
                or RecordedActionKind.CaptureCopiedValue
                or RecordedActionKind.AssertValue =>
                ValidateSemanticValue(step, target),
            RecordedActionKind.EnterText => ValidateTextAction(step, target),
            RecordedActionKind.ClickButton => ValidateControlType(step, target, UiControlType.Button),
            RecordedActionKind.DoubleClickNamedItem => ValidateControlType(step, target, UiControlType.NamedItemSurface)
                .Concat(RequireString(step, target, allowEmpty: false, "named item")),
            RecordedActionKind.SetChecked => ValidateControlType(step, target, [UiControlType.CheckBox, UiControlType.RadioButton])
                .Concat(RequireBool(step, target)),
            RecordedActionKind.SetToggled => ValidateControlType(step, target, UiControlType.ToggleButton)
                .Concat(RequireBool(step, target)),
            RecordedActionKind.SelectComboItem => ValidateControlType(step, target, UiControlType.ComboBox)
                .Concat(RequireString(step, target, allowEmpty: false, "selected item text")),
            RecordedActionKind.SelectListBoxItem => ValidateControlType(step, target, UiControlType.ListBox)
                .Concat(RequireString(step, target, allowEmpty: false, "selected item text")),
            RecordedActionKind.SetSliderValue => ValidateControlType(step, target, UiControlType.Slider)
                .Concat(RequireDouble(step, target)),
            RecordedActionKind.SetSpinnerValue => ValidateSpinnerAction(step, target),
            RecordedActionKind.SetMultiItemSpinnerValue => ValidateMultiItemSpinnerAction(step, target),
            RecordedActionKind.SetTime => ValidateControlType(step, target, UiControlType.TimePicker)
                .Concat(RequireTime(step, target)),
            RecordedActionKind.SetExpanded => ValidateControlType(step, target, UiControlType.Expander)
                .Concat(RequireBool(step, target)),
            RecordedActionKind.SetColor => ValidateControlType(step, target, UiControlType.ColorPicker)
                .Concat(RequireColor(step, target)),
            RecordedActionKind.InvokeMenuItem => ValidateMenuItemInvocation(step, target),
            RecordedActionKind.InvokeContextMenuItem => ValidateContextMenuInvocation(step, target),
            RecordedActionKind.SelectTabItem => ValidateControlType(step, target, UiControlType.TabItem),
            RecordedActionKind.SelectTreeItem => ValidateControlType(step, target, UiControlType.Tree)
                .Concat(RequireString(step, target, allowEmpty: false, "tree item text")),
            RecordedActionKind.SetDate => ValidateControlType(step, target, [UiControlType.DateTimePicker, UiControlType.Calendar])
                .Concat(RequireDate(step, target)),
            RecordedActionKind.WaitUntilTextEquals or RecordedActionKind.WaitUntilTextContains => ValidateTextReadableAssertion(step, target),
            RecordedActionKind.WaitUntilValueEquals => ValidateSpinnerValueAssertion(step, target),
            RecordedActionKind.WaitUntilTimeEquals => ValidateControlType(step, target, UiControlType.TimePicker)
                .Concat(RequireTime(step, target)),
            RecordedActionKind.WaitUntilIsExpanded => ValidateControlType(step, target, UiControlType.Expander)
                .Concat(RequireBool(step, target)),
            RecordedActionKind.WaitUntilColorEquals => ValidateControlType(step, target, UiControlType.ColorPicker)
                .Concat(RequireColor(step, target)),
            RecordedActionKind.WaitUntilIsChecked => ValidateControlType(step, target, UiControlType.CheckBox)
                .Concat(RequireBool(step, target)),
            RecordedActionKind.WaitUntilIsToggled => ValidateControlType(step, target, UiControlType.ToggleButton)
                .Concat(RequireBool(step, target)),
            RecordedActionKind.WaitUntilIsSelected => ValidateControlType(step, target, [UiControlType.RadioButton, UiControlType.TabItem])
                .Concat(RequireBool(step, target)),
            RecordedActionKind.WaitUntilIsEnabled => RequireBool(step, target),
            RecordedActionKind.WaitUntilExists => Enumerable.Empty<RecorderRuntimeValidationFinding>(),
            RecordedActionKind.WaitUntilGridRowsAtLeast => ValidateGridAction(step, target)
                .Concat(RequireNonNegativeInt(step.IntValue, target, "grid row count")),
            RecordedActionKind.WaitUntilGridContainsRow => ValidateGridAction(step, target)
                .Concat(RequireNamedGridRow(step, target)),
            RecordedActionKind.WaitUntilGridCellEquals => ValidateGridAction(step, target)
                .Concat(RequireGridCoordinates(step, target, requireTargetColumn: true))
                .Concat(RequireString(step, target, allowEmpty: true, "grid cell value")),
            RecordedActionKind.WaitUntilProgressAtLeast => ValidateControlType(step, target, UiControlType.ProgressBar)
                .Concat(RequireDouble(step, target)),
            RecordedActionKind.WaitUntilListBoxContains => ValidateControlType(step, target, UiControlType.ListBox)
                .Concat(RequireString(step, target, allowEmpty: false, "list item text")),
            RecordedActionKind.WaitUntilHasItemsAtLeast => ValidateControlType(step, target, UiControlType.ListBox)
                .Concat(RequireNonNegativeInt(step.IntValue, target, "list item count")),
            RecordedActionKind.WaitUntilNotificationContains => ValidateControlType(step, target, UiControlType.Notification)
                .Concat(RequireString(step, target, allowEmpty: false, "notification text")),
            RecordedActionKind.SearchAndSelect => ValidateControlType(step, target, UiControlType.SearchPicker)
                .Concat(RequireString(step, target, allowEmpty: false, "search text"))
                .Concat(RequireItemValue(step, target)),
            RecordedActionKind.EnterSearch => ValidateControlType(step, target, UiControlType.Search)
                .Concat(RequireString(step, target, allowEmpty: false, "search text")),
            RecordedActionKind.ClearSearch => ValidateControlType(step, target, UiControlType.Search),
            RecordedActionKind.ApplySearchFromHistory => ValidateControlType(step, target, UiControlType.Search)
                .Concat(RequireString(step, target, allowEmpty: false, "search history item")),
            RecordedActionKind.SearchAndSelectGridCell => ValidateGridUserAction(step, target)
                .Concat(RequireGridCoordinates(step, target, requireTargetColumn: true))
                .Concat(RequireString(step, target, allowEmpty: false, "search text"))
                .Concat(RequireItemValue(step, target)),
            RecordedActionKind.SetGridCellChecked => ValidateGridUserAction(step, target)
                .Concat(RequireGridCoordinates(step, target, requireTargetColumn: true))
                .Concat(RequireBool(step, target)),
            RecordedActionKind.OpenGridRow => ValidateGridUserAction(step, target)
                .Concat(RequireGridCoordinates(step, target, requireTargetColumn: false)),
            RecordedActionKind.SelectGridRow => ValidateGridUserAction(step, target)
                .Concat(RequireNamedGridRow(step, target))
                .Concat(RequireNoGridTargetColumn(step, target)),
            RecordedActionKind.SelectGridRows => ValidateGridUserAction(step, target)
                .Concat(RequireGridRowSet(step, target)),
            RecordedActionKind.SortGridByColumn when step.SortDirection.HasValue => ValidateExactGridSort(step, target),
            RecordedActionKind.SortGridByColumn => ValidateGridUserAction(step, target)
                .Concat(RequireString(step, target, allowEmpty: false, "grid column name")),
            RecordedActionKind.ScrollGridToEnd => ValidateGridUserAction(step, target),
            RecordedActionKind.CopyGridCell => ValidateGridUserAction(step, target)
                .Concat(RequireGridCoordinates(step, target, requireTargetColumn: true)),
            RecordedActionKind.ExportGrid => ValidateGridUserAction(step, target),
            RecordedActionKind.SetDateRangeFilter => ValidateControlType(step, target, UiControlType.DateRangeFilter)
                .Concat(RequireAtLeastOneDateBound(step, target)),
            RecordedActionKind.SetNumericRangeFilter => ValidateControlType(step, target, UiControlType.NumericRangeFilter)
                .Concat(RequireAtLeastOneNumericBound(step, target)),
            RecordedActionKind.SelectExportFolder => ValidateControlType(step, target, UiControlType.FolderExport)
                .Concat(RequireString(step, target, allowEmpty: false, "folder path")),
            RecordedActionKind.EditGridCellText => ValidateGridUserAction(step, target)
                .Concat(RequireGridCellEditIndexes(step, target))
                .Concat(RequireString(step, target, allowEmpty: true, "grid cell text value")),
            RecordedActionKind.EditGridCellNumber => ValidateGridUserAction(step, target)
                .Concat(RequireGridCellEditIndexes(step, target))
                .Concat(RequireDouble(step, target)),
            RecordedActionKind.EditGridCellDate => ValidateGridUserAction(step, target)
                .Concat(RequireGridCellEditIndexes(step, target))
                .Concat(RequireDate(step, target)),
            RecordedActionKind.EditGridCellTime => ValidateGridUserAction(step, target)
                .Concat(RequireGridCellEditIndexes(step, target))
                .Concat(RequireTime(step, target)),
            RecordedActionKind.EditGridCellColor => ValidateGridUserAction(step, target)
                .Concat(RequireGridCellEditIndexes(step, target))
                .Concat(RequireColor(step, target)),
            RecordedActionKind.SelectGridCellComboItem => ValidateControlType(step, target, UiControlType.Grid)
                .Concat(RequireGridCellEditIndexes(step, target))
                .Concat(RequireString(step, target, allowEmpty: false, "grid combo item text")),
            RecordedActionKind.SelectMultiItems
                or RecordedActionKind.CancelMultiSelection => ValidateMultiSelectAction(step, target),
            RecordedActionKind.ApplyFilterSelection
                or RecordedActionKind.CancelFilterSelection => ValidateComboBoxFilterAction(step, target),
            RecordedActionKind.ConfirmDialog
                or RecordedActionKind.CancelDialog
                or RecordedActionKind.DismissDialog => ValidateControlType(step, target, UiControlType.Dialog),
            RecordedActionKind.InvokeDialogButton => ValidateDialogButtonAction(step, target),
            RecordedActionKind.DismissNotification => ValidateControlType(step, target, UiControlType.Notification),
            RecordedActionKind.OpenOrActivateShellPane
                or RecordedActionKind.ActivateShellPane => ValidateControlType(step, target, UiControlType.ShellNavigation)
                    .Concat(RequireString(step, target, allowEmpty: false, "shell pane name")),
            _ => [Invalid(target, "action-unsupported", $"Recorded action '{step.ActionKind}' is not supported by {target}.")]
        };
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateSemanticValue(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        if (RecorderStateAssertion.IsState(step))
        {
            if (RecorderStateAssertion.ValidateAddress(step, _recorderOptions.GridAutomation) is { } error)
                yield return Invalid(target, "state-assertion-invalid", error);
            yield break;
        }

        if (step.ValueKind is null || step.ValueAccessorKind is null)
        {
            yield return Invalid(
                target,
                "semantic-value-missing",
                $"Recorded action '{step.ActionKind}' does not define a semantic value accessor.");
            yield break;
        }

        if (!SupportsSemanticAccessor(step.Control.ControlType, step.ValueKind.Value, step.ValueAccessorKind.Value))
        {
            yield return Invalid(
                target,
                "semantic-value-incompatible",
                $"UiControlType.{step.Control.ControlType} does not expose {step.ValueAccessorKind} as {step.ValueKind}.");
        }

        if (step.Control.ControlType == UiControlType.MultiItemControlCollection)
        {
            foreach (var finding in ValidateMultiItemSpinnerTarget(step, target))
            {
                yield return finding;
            }
        }

        if (step.ValueAccessorKind is RecorderValueAccessorKind.GridCellText
            or RecorderValueAccessorKind.GridCellValue)
        {
            foreach (var finding in RequireGridCoordinates(step, target, requireTargetColumn: true))
            {
                yield return finding;
            }
        }

        if (step.ActionKind != RecordedActionKind.AssertValue || !step.HasExpectedLiteral)
        {
            yield break;
        }

        foreach (var finding in ValidateLiteralPayload(step, target))
        {
            yield return finding;
        }
    }

    private static bool SupportsSemanticAccessor(
        UiControlType controlType,
        RecorderValueKind valueKind,
        RecorderValueAccessorKind accessorKind)
    {
        return (controlType, valueKind, accessorKind) switch
        {
            (UiControlType.Grid or UiControlType.DataGridView, RecorderValueKind.Text, RecorderValueAccessorKind.GridHeaderText) => true,
            (UiControlType.TextBox or UiControlType.Label or UiControlType.Button or UiControlType.Search,
                RecorderValueKind.Text,
                RecorderValueAccessorKind.Text) => true,
            (UiControlType.TextBox,
                RecorderValueKind.Number,
                RecorderValueAccessorKind.NumericText) => true,
            (UiControlType.SearchPicker or UiControlType.ComboBox or UiControlType.ListBox,
                RecorderValueKind.Text,
                RecorderValueAccessorKind.SelectedItemText) => true,
            (UiControlType.MultiSelect or UiControlType.ComboBoxFilter,
                RecorderValueKind.StringSet,
                RecorderValueAccessorKind.SelectedItems) => true,
            (UiControlType.Spinner or UiControlType.Slider or UiControlType.ProgressBar,
                RecorderValueKind.Number,
                RecorderValueAccessorKind.NumericValue) => true,
            (UiControlType.MultiItemControlCollection,
                RecorderValueKind.Number,
                RecorderValueAccessorKind.NumericValue) => true,
            (UiControlType.DateTimePicker,
                RecorderValueKind.Date,
                RecorderValueAccessorKind.SelectedDate) => true,
            (UiControlType.TimePicker,
                RecorderValueKind.Time,
                RecorderValueAccessorKind.SelectedTime) => true,
            (UiControlType.ColorPicker,
                RecorderValueKind.Color,
                RecorderValueAccessorKind.Color) => true,
            (UiControlType.CheckBox,
                RecorderValueKind.Boolean,
                RecorderValueAccessorKind.IsChecked) => true,
            (UiControlType.RadioButton,
                RecorderValueKind.Boolean,
                RecorderValueAccessorKind.IsSelected) => true,
            (UiControlType.ToggleButton,
                RecorderValueKind.Boolean,
                RecorderValueAccessorKind.IsToggled) => true,
            (UiControlType.TabItem,
                RecorderValueKind.Boolean,
                RecorderValueAccessorKind.IsSelected) => true,
            (UiControlType.Expander,
                RecorderValueKind.Boolean,
                RecorderValueAccessorKind.IsExpanded) => true,
            (_, RecorderValueKind.Boolean, RecorderValueAccessorKind.IsEnabled) => true,
            (UiControlType.TextBox or UiControlType.DateTimePicker,
                RecorderValueKind.Boolean,
                RecorderValueAccessorKind.IsReadOnly) => true,
            (UiControlType.Grid or UiControlType.DataGridView,
                RecorderValueKind.GridCellText,
                RecorderValueAccessorKind.GridCellText) => true,
            (UiControlType.Grid or UiControlType.DataGridView,
                RecorderValueKind.Text or RecorderValueKind.Number or RecorderValueKind.Boolean
                    or RecorderValueKind.Date or RecorderValueKind.DateTime or RecorderValueKind.Time or RecorderValueKind.Color
                    or RecorderValueKind.GridCellText,
                RecorderValueAccessorKind.GridCellValue) => true,
            _ => false
        };
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateLiteralPayload(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.ValueKind switch
        {
            RecorderValueKind.Text or RecorderValueKind.GridCellText =>
                step.StringValue is null
                    ? [Invalid(target, "literal-missing-string", "Text assertion requires an expected string, including an explicit empty string when intended.")]
                    : [],
            RecorderValueKind.Color => ColorValue.TryNormalize(step.StringValue, out _)
                ? []
                : [Invalid(target, "literal-invalid-color", "Color assertion requires #RRGGBB or #AARRGGBB expected text.")],
            RecorderValueKind.Number => step.DoubleValue.HasValue
                ? []
                : [Invalid(target, "literal-missing-number", "Numeric assertion requires an expected number.")],
            RecorderValueKind.Boolean => step.BoolValue.HasValue
                ? []
                : [Invalid(target, "literal-missing-boolean", "Boolean assertion requires an expected value.")],
            RecorderValueKind.Date or RecorderValueKind.DateTime or RecorderValueKind.Time => [],
            RecorderValueKind.StringSet => step.StringValues is null
                ? [Invalid(target, "literal-missing-string-set", "Collection assertion requires an expected string set.")]
                : [],
            _ => [Invalid(target, "literal-kind-unsupported", $"Literal kind '{step.ValueKind}' is not supported.")]
        };
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateTextAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(step, target, UiControlType.TextBox))
        {
            yield return finding;
        }

        if (step.StringValue is null)
        {
            yield return Invalid(target, "payload-missing-string", "Text entry payload is missing.");
        }
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateSpinnerAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        if (step.GeneratedValueKind == RecorderGeneratedValueKind.Number && step.GeneratedValueId is not null)
        {
            foreach (var finding in ValidateControlType(step, target, UiControlType.Spinner)) yield return finding;
            yield break; // The numeric payload comes from the validated scenario variable, not a recorded literal.
        }

        foreach (var finding in ValidateControlType(step, target, [UiControlType.Spinner, UiControlType.TextBox]))
        {
            yield return finding;
        }

        foreach (var finding in RequireDouble(step, target))
        {
            yield return finding;
        }

        if (step.Control.ControlType == UiControlType.TextBox
            && !RecorderSpinnerProxyConfiguration.IsConfigured(
                _recorderOptions,
                step.Control.LocatorValue,
                step.Control.LocatorKind))
        {
            yield return Warning(
                target,
                "spinner-textbox-fallback",
                "Spinner action is generated through a text-box fallback; verify the application exposes a writable spinner text part.");
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateTextReadableAssertion(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(
                     step,
                     target,
                     [
                         UiControlType.AutomationElement,
                         UiControlType.TextBox,
                         UiControlType.Label,
                         UiControlType.Button,
                         UiControlType.ListBox,
                         UiControlType.CheckBox,
                         UiControlType.ComboBox,
                         UiControlType.RadioButton,
                         UiControlType.ToggleButton,
                         UiControlType.Tab,
                         UiControlType.Tree,
                         UiControlType.TreeItem,
                         UiControlType.DataGridView,
                         UiControlType.TabItem,
                         UiControlType.Grid,
                         UiControlType.SearchPicker,
                         UiControlType.Search,
                         UiControlType.Dialog,
                         UiControlType.Notification,
                         UiControlType.FolderExport,
                         UiControlType.ShellNavigation
                     ]))
        {
            yield return finding;
        }

        foreach (var finding in RequireString(step, target, allowEmpty: false, "expected text"))
        {
            yield return finding;
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateGridAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return ValidateControlType(step, target, [UiControlType.Grid, UiControlType.DataGridView]);
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateMultiSelectAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return ValidateSelectionSetAction(
            step,
            target,
            UiControlType.MultiSelect,
            "payload-invalid-multi-select-values",
            "Multi-select action requires distinct non-empty item texts.",
            "multi-select-adapter-required",
            "Multi-select action requires registered composite parts or a consumer IMultiSelectControl adapter.",
            includeAdapterWarning: !IsConfiguredMultiSelect(step));
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateComboBoxFilterAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return ValidateSelectionSetAction(
            step,
            target,
            UiControlType.ComboBoxFilter,
            "payload-invalid-combo-box-filter-values",
            "Combo-box filter action requires distinct non-empty item texts.",
            "combo-box-filter-adapter-required",
            "Combo-box filter action requires registered composite parts or a consumer IComboBoxFilterControl adapter.",
            includeAdapterWarning: !IsConfiguredComboBoxFilter(step));
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateSelectionSetAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target,
        UiControlType controlType,
        string invalidPayloadCode,
        string invalidPayloadMessage,
        string adapterWarningCode,
        string adapterWarningMessage,
        bool includeAdapterWarning = true)
    {
        foreach (var finding in ValidateControlType(step, target, controlType))
        {
            yield return finding;
        }

        var values = step.StringValues?.Select(static value => value?.Trim() ?? string.Empty).ToArray() ?? [];
        if (values.Any(string.IsNullOrWhiteSpace)
            || values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length)
        {
            yield return Invalid(target, invalidPayloadCode, invalidPayloadMessage);
        }

        if (includeAdapterWarning)
        {
            yield return Warning(target, adapterWarningCode, adapterWarningMessage);
        }
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateSpinnerValueAssertion(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(step, target, UiControlType.Spinner))
        {
            yield return finding;
        }

        foreach (var finding in RequireDouble(step, target))
        {
            yield return finding;
        }
    }

    private bool IsConfiguredComboBoxFilter(RecordedStep step)
    {
        return _recorderOptions.ComboBoxFilterHints.Any(hint =>
            hint.LocatorKind == step.Control.LocatorKind
            && string.Equals(
                hint.LocatorValue.Trim(),
                step.Control.LocatorValue.Trim(),
                StringComparison.Ordinal));
    }

    private bool IsConfiguredMultiSelect(RecordedStep step)
    {
        return _recorderOptions.MultiSelectHints.Any(hint =>
            hint.LocatorKind == step.Control.LocatorKind
            && string.Equals(
                hint.LocatorValue.Trim(),
                step.Control.LocatorValue.Trim(),
                StringComparison.Ordinal));
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateGridUserAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(step, target, UiControlType.Grid))
        {
            yield return finding;
        }

        if (!IsConfiguredGridAction(step))
        {
            yield return Warning(
                target,
                "grid-user-action-adapter-required",
                "Grid user action requires a runtime grid action adapter; plain grid row/cell access is not enough.");
        }
    }

    private bool IsConfiguredGridAction(RecordedStep step)
    {
        return _recorderOptions.GridAutomation.Any(definition =>
                MatchesGridTarget(
                    step.Control,
                    definition.RuntimeLocatorValue,
                    definition.RuntimeLocatorKind))
            || _recorderOptions.GridActionHints.Any(hint =>
                MatchesGridTarget(step.Control, hint.TargetGridLocatorValue, hint.TargetGridLocatorKind))
            || _recorderOptions.GridSearchPickerHints.Any(hint =>
                MatchesGridTarget(step.Control, hint.TargetGridLocatorValue, hint.TargetGridLocatorKind))
            || _recorderOptions.GridEditHints.Any(hint =>
                MatchesGridTarget(step.Control, hint.TargetGridLocatorValue, hint.TargetGridLocatorKind));
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateExactGridSort(
        RecordedStep step, RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(step, target, UiControlType.Grid))
            yield return finding;
        if (step.SortDirection is not { } direction || !Enum.IsDefined(direction) || step.StringValue is not { } columnKey
            || !_recorderOptions.GridAutomation.Any(definition =>
                MatchesGridTarget(step.Control, definition.RuntimeLocatorValue, definition.RuntimeLocatorKind)
                && definition.Sorting?.ColumnKeys.Contains(columnKey, StringComparer.Ordinal) == true))
        {
            yield return Invalid(target, "exact-grid-sort-not-configured",
                "Exact grid sorting requires a configured sortable column and a confirmed direction.");
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateMenuItemInvocation(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(
                     step,
                     target,
                     [UiControlType.Menu, UiControlType.MenuItem]))
        {
            yield return finding;
        }

        var path = step.StringValues ?? [];
        if (step.Control.ControlType == UiControlType.Menu &&
            (path.Count == 0 || path.Any(string.IsNullOrWhiteSpace)))
        {
            yield return Invalid(
                target,
                "payload-invalid-menu-path",
                "Menu invocation requires a non-empty exact root-to-leaf caption path.");
        }

        if (step.Control.ControlType == UiControlType.MenuItem && path.Count > 0)
        {
            yield return Invalid(
                target,
                "payload-unexpected-menu-path",
                "A directly addressable menu item must not include a menu path payload.");
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateContextMenuInvocation(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        var path = step.StringValues ?? [];
        if (path.Count == 0 || path.Any(string.IsNullOrWhiteSpace))
        {
            yield return Invalid(
                target,
                "payload-invalid-context-menu-path",
                "Context-menu invocation requires a non-empty exact root-to-leaf caption path.");
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateControlType(
        RecordedStep step,
        RecorderRuntimeValidationTarget target,
        UiControlType expected)
    {
        return ValidateControlType(step, target, [expected]);
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateDialogButtonAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(step, target, UiControlType.Dialog))
        {
            yield return finding;
        }

        foreach (var finding in RequireString(step, target, allowEmpty: false, "dialog button locator"))
        {
            yield return finding;
        }

        if (string.IsNullOrWhiteSpace(step.StringValue))
        {
            yield break;
        }

        var matchingHints = _dialogHints
            .Where(hint =>
                hint.LocatorKind == step.Control.LocatorKind
                && string.Equals(
                    hint.LocatorValue.Trim(),
                    step.Control.LocatorValue.Trim(),
                    StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        if (matchingHints.Length != 1)
        {
            yield return Invalid(
                target,
                "dialog-hint-ambiguous",
                matchingHints.Length == 0
                    ? $"Dialog '{step.Control.LocatorValue}' does not have a matching recorder hint."
                    : $"Dialog '{step.Control.LocatorValue}' has more than one matching recorder hint.");
            yield break;
        }

        var normalizedLocator = step.StringValue.Trim();
        var matches = matchingHints[0].Parts.EnumerateRegisteredButtonLocators()
            .Count(locator => string.Equals(locator, normalizedLocator, StringComparison.Ordinal));
        if (matches != 1)
        {
            yield return Invalid(
                target,
                "dialog-button-locator-invalid",
                matches == 0
                    ? $"Dialog '{step.Control.LocatorValue}' does not register button locator '{normalizedLocator}'."
                    : $"Dialog '{step.Control.LocatorValue}' registers button locator '{normalizedLocator}' more than once.");
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> ValidateControlType(
        RecordedStep step,
        RecorderRuntimeValidationTarget target,
        IReadOnlyList<UiControlType> expected)
    {
        if (expected.Contains(step.Control.ControlType))
        {
            return [];
        }

        var expectedText = string.Join(", ", expected.Select(static value => $"UiControlType.{value}"));
        return
        [
            Invalid(
                target,
                "control-type-mismatch",
                $"Recorded action '{step.ActionKind}' requires {expectedText}, but captured UiControlType.{step.Control.ControlType}.")
        ];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireBool(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.BoolValue.HasValue
            ? []
            : [Invalid(target, "payload-missing-bool", $"Recorded action '{step.ActionKind}' requires a boolean payload.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireDouble(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        if (!step.DoubleValue.HasValue)
        {
            return [Invalid(target, "payload-missing-double", $"Recorded action '{step.ActionKind}' requires a numeric payload.")];
        }

        return double.IsFinite(step.DoubleValue.Value)
            ? []
            : [Invalid(target, "payload-invalid-double", $"Recorded action '{step.ActionKind}' requires a finite numeric payload.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireDate(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.DateValue.HasValue
            ? []
            : [Invalid(target, "payload-missing-date", $"Recorded action '{step.ActionKind}' requires a date payload.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireTime(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.TimeValue is { } time && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1)
            ? []
            : [Invalid(target, "payload-missing-time", $"Recorded action '{step.ActionKind}' requires a time-of-day payload.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireColor(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return ColorValue.TryNormalize(step.StringValue, out _)
            ? []
            : [Invalid(
                target,
                "payload-invalid-color",
                $"Recorded action '{step.ActionKind}' requires #RRGGBB or #AARRGGBB color text.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireAtLeastOneDateBound(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.DateValue.HasValue || step.SecondDateValue.HasValue
            ? []
            : [Invalid(target, "payload-missing-date", $"Recorded action '{step.ActionKind}' requires at least one date bound.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireAtLeastOneNumericBound(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return step.DoubleValue.HasValue || step.SecondDoubleValue.HasValue
            ? []
            : [Invalid(target, "payload-missing-double", $"Recorded action '{step.ActionKind}' requires at least one numeric bound.")];
    }

    private IEnumerable<RecorderRuntimeValidationFinding> RequireGridCellEditIndexes(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return RequireGridCoordinates(step, target, requireTargetColumn: true);
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireNoGridTargetColumn(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return string.IsNullOrWhiteSpace(step.GridTargetColumnName)
            ? []
            :
            [
                Invalid(
                    target,
                    "payload-unexpected-grid-target-column",
                    "Grid row selection must not contain a target column.")
            ];
    }

    private IEnumerable<RecorderRuntimeValidationFinding> RequireGridCoordinates(
        RecordedStep step,
        RecorderRuntimeValidationTarget target,
        bool requireTargetColumn)
    {
        if (step.GridRowConditions is null)
        {
            return requireTargetColumn
                ? RequireNonNegativeInt(step.RowIndex, target, "grid row index")
                    .Concat(RequireNonNegativeInt(step.ColumnIndex, target, "grid column index"))
                : RequireNonNegativeInt(step.RowIndex, target, "grid row index");
        }

        var findings = new List<RecorderRuntimeValidationFinding>();
        if (step.GridRowConditions.Count == 0
            || step.GridRowConditions.Any(static condition => string.IsNullOrWhiteSpace(condition.ColumnName)))
        {
            findings.Add(Invalid(target, "payload-missing-grid-row-selector", "Named grid action requires at least one row condition with a column name."));
        }

        if (step.GridRowConditions
            .Select(static condition => condition.ColumnName)
            .Distinct(StringComparer.Ordinal)
            .Count() != step.GridRowConditions.Count)
        {
            findings.Add(Invalid(target, "payload-duplicate-grid-row-column", "Named grid row selector contains duplicate column names."));
        }

        if (requireTargetColumn && string.IsNullOrWhiteSpace(step.GridTargetColumnName))
        {
            findings.Add(Invalid(target, "payload-missing-grid-target-column", "Named grid cell action requires a target column name."));
        }

        if (!IsConfiguredGridMetadata(step))
        {
            findings.Add(Warning(
                target,
                "grid-column-metadata-adapter-required",
                "Named grid action requires stable runtime column metadata registered with WithGridColumns or supplied by the grid control."));
        }

        return findings;
    }

    private IEnumerable<RecorderRuntimeValidationFinding> RequireGridRowSet(RecordedStep step, RecorderRuntimeValidationTarget target)
    {
        if (step.GridSelectedRows is not { } rows)
            return [Invalid(target, "payload-missing-grid-row-set", "Grid selection requires a complete set of stable row selectors.")];
        if (rows.Any(row => row?.Conditions is not { Count: > 0 } conditions
            || conditions.Any(part => part is null || string.IsNullOrWhiteSpace(part.ColumnName) || part.Value is null)
            || conditions.Select(static part => part.ColumnName).Distinct(StringComparer.Ordinal).Count() != conditions.Count))
            return [Invalid(target, "payload-invalid-grid-row-set", "Every selected row requires valid conditions on distinct stable columns.")];
        if (rows.Select(row => GridRowSelectionSet.Key(row.Conditions.Select(part =>
                new GridRowCondition(part.ColumnName, part.Value)))).Distinct(StringComparer.Ordinal).Count() != rows.Count)
            return [Invalid(target, "payload-duplicate-grid-row-set", "The same stable row cannot be selected twice.")];
        return RequireNoGridTargetColumn(step, target);
    }

    private IEnumerable<RecorderRuntimeValidationFinding> RequireNamedGridRow(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        if (step.GridRowConditions is null)
        {
            return
            [
                Invalid(
                    target,
                    "payload-missing-grid-row-selector",
                    "Named grid row assertion requires at least one row condition.")
            ];
        }

        return RequireGridCoordinates(step, target, requireTargetColumn: false);
    }

    private bool IsConfiguredGridMetadata(RecordedStep step)
    {
        return _recorderOptions.EnumerateGridHints().Any(hint =>
            hint.ColumnPropertyNames.Count > 0
            && MatchesGridTarget(step.Control, hint.TargetLocatorValue, hint.TargetLocatorKind));
    }

    private static bool MatchesGridTarget(
        RecordedControlDescriptor descriptor,
        string locatorValue,
        UiLocatorKind locatorKind)
    {
        return descriptor.LocatorKind == locatorKind
            && string.Equals(
                descriptor.LocatorValue.Trim(),
                locatorValue.Trim(),
                StringComparison.Ordinal);
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireString(
        RecordedStep step,
        RecorderRuntimeValidationTarget target,
        bool allowEmpty,
        string payloadName)
    {
        if (step.StringValue is not null && (allowEmpty || !string.IsNullOrWhiteSpace(step.StringValue)))
        {
            return [];
        }

        return
        [
            Invalid(
                target,
                "payload-missing-string",
                $"Recorded action '{step.ActionKind}' requires {payloadName}.")
        ];
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateMultiItemSpinnerAction(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateMultiItemSpinnerTarget(step, target))
        {
            yield return finding;
        }

        foreach (var finding in RequireDouble(step, target))
        {
            yield return finding;
        }
    }

    private IEnumerable<RecorderRuntimeValidationFinding> ValidateMultiItemSpinnerTarget(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        foreach (var finding in ValidateControlType(
                     step,
                     target,
                     UiControlType.MultiItemControlCollection))
        {
            yield return finding;
        }

        var matches = _recorderOptions.MultiItemControls
            .Where(definition =>
                string.Equals(definition.PagePropertyName, step.Control.ProposedPropertyName, StringComparison.Ordinal)
                && definition.CaptureLocatorKind == step.Control.LocatorKind
                && string.Equals(definition.CaptureLocatorValue, step.Control.LocatorValue, StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        if (matches.Length != 1)
        {
            yield return Invalid(
                target,
                "multi-item-definition-missing",
                $"Recorded action '{step.ActionKind}' requires exactly one matching MultiItemControlCatalog definition; found {matches.Length}.");
        }

        if (string.IsNullOrWhiteSpace(step.RepeatedItemKey))
        {
            yield return Invalid(
                target,
                "payload-missing-item-key",
                $"Recorded action '{step.ActionKind}' requires a stable item key.");
        }
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireItemValue(
        RecordedStep step,
        RecorderRuntimeValidationTarget target)
    {
        return !string.IsNullOrWhiteSpace(step.ItemValue)
            ? []
            : [Invalid(target, "payload-missing-item", $"Recorded action '{step.ActionKind}' requires selected item text.")];
    }

    private static IEnumerable<RecorderRuntimeValidationFinding> RequireNonNegativeInt(
        int? value,
        RecorderRuntimeValidationTarget target,
        string payloadName)
    {
        return value is >= 0
            ? []
            : [Invalid(target, "payload-missing-index", $"Recorded action requires non-negative {payloadName}.")];
    }

    private static RecorderRuntimeValidationFinding Invalid(
        RecorderRuntimeValidationTarget target,
        string code,
        string message)
    {
        return new RecorderRuntimeValidationFinding(
            target,
            RecorderRuntimeValidationSeverity.Invalid,
            $"{FormatTargetPrefix(target)}-{code}",
            message,
            BlocksTarget: true);
    }

    private static RecorderRuntimeValidationFinding Warning(
        RecorderRuntimeValidationTarget target,
        string code,
        string message)
    {
        return new RecorderRuntimeValidationFinding(
            target,
            RecorderRuntimeValidationSeverity.Warning,
            $"{FormatTargetPrefix(target)}-{code}",
            message,
            BlocksTarget: false);
    }

    private static RecorderRuntimeValidationFinding Info(
        RecorderRuntimeValidationTarget target,
        string code,
        string message)
    {
        return new RecorderRuntimeValidationFinding(
            target,
            RecorderRuntimeValidationSeverity.Info,
            $"{FormatTargetPrefix(target)}-{code}",
            message,
            BlocksTarget: false);
    }

    private static bool IsSupportedLocatorKind(UiLocatorKind locatorKind)
    {
        return locatorKind is UiLocatorKind.AutomationId or UiLocatorKind.Name;
    }

    internal static string BuildRuntimeValidationMessage(IReadOnlyList<RecorderRuntimeValidationFinding> findings)
    {
        var surfaced = findings
            .Where(static finding => finding.ShouldSurface)
            .Select(static finding =>
            {
                var result = finding.BlocksTarget ? "failed" : "warning";
                return $"{finding.Target} validation {result}: {finding.Code}.";
            })
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return string.Join(" ", surfaced);
    }

    private static string FormatTargetPrefix(RecorderRuntimeValidationTarget target)
    {
        return target switch
        {
            RecorderRuntimeValidationTarget.Headless => "headless",
            RecorderRuntimeValidationTarget.FlaUI => "flaui",
            _ => target.ToString().ToLowerInvariant()
        };
    }

    private static string? CombineMessage(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left))
        {
            return string.IsNullOrWhiteSpace(right) ? null : right;
        }

        if (string.IsNullOrWhiteSpace(right) || string.Equals(left, right, StringComparison.Ordinal))
        {
            return left;
        }

        return $"{left} {right}";
    }
}
