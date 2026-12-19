using AppAutomation.Abstractions;

namespace AppAutomation.Recorder.Avalonia;

internal sealed record RecorderScenarioGraphValidationResult(
    bool Success,
    IReadOnlyDictionary<Guid, string> CheckpointVariables,
    IReadOnlyDictionary<Guid, string> GeneratedValueVariables,
    IReadOnlyDictionary<Guid, string> CopiedValueVariables,
    string? GeneratedValueSeriesVariable,
    IReadOnlyDictionary<Guid, string> StepErrors,
    string? Error)
{
    public IReadOnlyDictionary<RecorderGridRowValueReference, RecordedStep> RowValueSources { get; init; } =
        new Dictionary<RecorderGridRowValueReference, RecordedStep>();

    public IReadOnlyDictionary<Guid, RecordedNumberOptions> GeneratedNumbers { get; init; } =
        new Dictionary<Guid, RecordedNumberOptions>();

    public static RecorderScenarioGraphValidationResult Failed(
        string error,
        IReadOnlyDictionary<Guid, string> checkpointVariables,
        IReadOnlyDictionary<Guid, string> generatedValueVariables,
        IReadOnlyDictionary<Guid, string> copiedValueVariables,
        string? generatedValueSeriesVariable,
        IReadOnlyDictionary<Guid, string> stepErrors) =>
        new(
            false,
            checkpointVariables,
            generatedValueVariables,
            copiedValueVariables,
            generatedValueSeriesVariable,
            stepErrors,
            error);

    public static RecorderScenarioGraphValidationResult Valid(
        IReadOnlyDictionary<Guid, string> checkpointVariables,
        IReadOnlyDictionary<Guid, string> generatedValueVariables,
        IReadOnlyDictionary<Guid, string> copiedValueVariables,
        string? generatedValueSeriesVariable) =>
        new(
            true,
            checkpointVariables,
            generatedValueVariables,
            copiedValueVariables,
            generatedValueSeriesVariable,
            new Dictionary<Guid, string>(),
            null);
}

internal static class RecorderScenarioGraphValidator
{
    public static RecorderScenarioGraphValidationResult Validate(IReadOnlyList<RecordedStep> steps) =>
        Validate(steps, requireCaptureAddresses: true);

    // Older drafts may need new capture addresses. Check their structure before opening them,
    // then let the journal show the repairable address errors without generating executable steps.
    public static RecorderScenarioGraphValidationResult ValidateForRecovery(IReadOnlyList<RecordedStep> steps) =>
        Validate(steps, requireCaptureAddresses: false);

    private static RecorderScenarioGraphValidationResult Validate(IReadOnlyList<RecordedStep> steps, bool requireCaptureAddresses)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var checkpointVariables = new Dictionary<Guid, string>();
        var checkpointValueKinds = new Dictionary<Guid, RecorderValueKind>();
        var checkpointNumericTypes = new Dictionary<Guid, RecorderNumericType>();
        var generatedValueVariables = new Dictionary<Guid, string>();
        var generatedValueDefinitions = new Dictionary<Guid, RecordedStep>();
        var copiedValueVariables = new Dictionary<Guid, string>();
        var generatedValueOrdinals = new HashSet<int>();
        var reservedNames = new HashSet<string>(StringComparer.Ordinal);
        var stepErrors = new Dictionary<Guid, string>();
        var rowValueSources = new Dictionary<RecorderGridRowValueReference, RecordedStep>();
        var tableRowAnchors = new Dictionary<Guid, RecordedStep>();
        var valueCaptureRows = new List<RecordedStep>();
        var groupAnchors = new HashSet<(UiLocatorKind Kind, string Locator, GridHeaderSelector Header)>();

        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (RecorderStateAssertion.IsState(step) && RecorderStateAssertion.ValidateShape(step) is { } stateError)
            {
                stepErrors[step.StepId] = stateError;
                continue;
            }
            if (step.ActionKind == RecordedActionKind.CallMethod)
            {
                if (step.TargetControl is not null || step.MethodCall is not { IsWellFormed: true }
                    || step.CheckpointId is not null || step.GeneratedValueId is not null || step.DefinesGeneratedValue
                    || step.CopiedValueId is not null || step.InputCopiedValueId is not null)
                    stepErrors[step.StepId] = "A method call requires a verified method reference without a UI control or a value declaration.";
                continue;
            }
            if (step.TargetControl is null || step.MethodCall is not null)
            {
                stepErrors[step.StepId] = "A UI step requires a control and cannot contain a method reference.";
                continue;
            }
            if (!RecorderGeneratedValueFormats.TryGet(step.GeneratedValueKind, out _)
                || step.GeneratedValueKind != RecorderGeneratedValueKind.Text && step.GeneratedValueId is null
                || (step.GeneratedNumberOptions is not null || step.GeneratedNumberPreview is not null)
                    && (!step.DefinesGeneratedValue || step.GeneratedValueKind != RecorderGeneratedValueKind.Number))
            {
                stepErrors[step.StepId] = "A generated value format requires a supported generated input.";
                continue;
            }
            if (step.WaitForValue && step.ActionKind != RecordedActionKind.AssertValue)
            {
                stepErrors[step.StepId] = "A semantic value wait requires a readable value comparison.";
                continue;
            }
            var tableRowValidation = ValidateTableRowAnchor(step, index, tableRowAnchors);
            if ((step.GridHeader is not null || step.ValueAccessorKind == RecorderValueAccessorKind.GridHeaderText)
                && (step.GridHeader is null
                || step.Control.ControlType is not (AppAutomation.Abstractions.UiControlType.Grid or AppAutomation.Abstractions.UiControlType.DataGridView)
                || step.ValueAccessorKind != RecorderValueAccessorKind.GridHeaderText
                || step.GridRowConditions is not null || step.GridRowAnchorCheckpointId is not null
                || step.RowIndex is not null || step.ColumnIndex is not null))
            {
                stepErrors[step.StepId] = "A header value requires its own grid header address, not a data-row address.";
                continue;
            }
            if (step.TextTransform is { } transform && (!Enum.IsDefined(transform.Kind) || string.IsNullOrEmpty(transform.Separator)
                || step.ActionKind is not (RecordedActionKind.CaptureCheckpoint or RecordedActionKind.CaptureCopiedValue or RecordedActionKind.AssertValue)
                || step.ValueKind is not (RecorderValueKind.Text or RecorderValueKind.GridCellText)
                    && step.ValueAccessorKind != RecorderValueAccessorKind.NumericText))
            {
                stepErrors[step.StepId] = "A text transformation requires a text source and a nonempty separator.";
                continue;
            }
            if (!tableRowValidation.IsValid)
            {
                stepErrors[step.StepId] = tableRowValidation.Error;
                continue;
            }

            var establishesRow = RecorderValueCaptureAddress.DefinesRowAnchor(step);
            var validateCaptureAddress = requireCaptureAddresses && RecorderValueCaptureAddress.RequiresReplayAddress(step);
            if (validateCaptureAddress)
            {
                if (step.Control.LocatorKind == AppAutomation.Abstractions.UiLocatorKind.Name && !step.Control.IsStableNameLocator)
                {
                    stepErrors[step.StepId] = "The value source uses an unconfigured display name. Choose a control with an AutomationId or configure its stable Name locator.";
                    continue;
                }
                if (step.GridHeader is { Kind: GridHeaderKind.Group } group
                    && step.GridGroupPosition is not { IsProven: true }
                    && !groupAnchors.Contains(GroupKey(step, group)))
                {
                    stepErrors[step.StepId] = "The selected group's position is not proven from the start of the grid. Scroll to the top or narrow the grid, then choose the header again.";
                    continue;
                }
            }

            var objectRows = new[] { (step.Control, step.GridRowConditions) }
                .Concat((step.GridSelectedRows ?? []).Select(row => (step.Control, (IReadOnlyList<RecordedGridRowCondition>?)row.Conditions)))
                .Concat((step.NumericExpectedExpression?.Operands() ?? [])
                    .Where(static operand => operand.Control is not null && operand.GridValueReference is not null)
                    .Select(operand => (operand.Control!, (IReadOnlyList<RecordedGridRowCondition>?)operand.GridValueReference!.RowConditions)));
            if (objectRows.Any(target => target.Item2?.Any(static condition => condition.IsObjectKey) == true
                && !(establishesRow
                    && ReferenceEquals(target.Item2, step.GridRowConditions))
                && !valueCaptureRows.Any(anchor =>
                    anchor.Control.LocatorKind == target.Item1.LocatorKind
                    && string.Equals(anchor.Control.LocatorValue, target.Item1.LocatorValue, StringComparison.Ordinal)
                    && RecorderValueCaptureAddress.SameRow(anchor.GridRowConditions!, target.Item2))
                && !tableRowAnchors.Values.Any(anchor =>
                    anchor.Control.LocatorKind == target.Item1.LocatorKind
                    && string.Equals(anchor.Control.LocatorValue, target.Item1.LocatorValue, StringComparison.Ordinal)
                    && anchor.GridRowConditions!.SequenceEqual(target.Item2))))
            {
                stepErrors[step.StepId] = "An object-key row has no proven replay-time source. Use Remember on the intended row in 'Current table row' mode before recording actions or calculated checks for it; recorded object keys cannot be replayed as literals or replaced with the first row.";
                continue;
            }

            var rowReferenceValidation = ValidateGridRowReferences(
                step,
                index,
                checkpointValueKinds,
                generatedValueDefinitions,
                copiedValueVariables,
                rowValueSources);
            if (!rowReferenceValidation.IsValid)
            {
                stepErrors[step.StepId] = rowReferenceValidation.Error;
                continue;
            }

            if (validateCaptureAddress
                && step.GridRowConditions is { Count: > 0 } conditions
                && !conditions.Any(static condition => condition.IsObjectKey)
                && step.GridRowAnchorCheckpointId is null && !establishesRow
                && !conditions.All(RecorderValueCaptureAddress.HasBoundKey)
                && (conditions.Any(RecorderValueCaptureAddress.HasBoundKey)
                    || !valueCaptureRows.Any(anchor => RecorderValueCaptureAddress.MatchesRow(step, anchor))))
            {
                stepErrors[step.StepId] = "The value has no replay-time row address. Choose a proven current table row, explicitly allow any available row, reuse a captured row, or bind every key column to a variable or an intentional fixed value.";
                continue;
            }

            if (step.GeneratedValueId is not null && step.InputCopiedValueId is not null)
            {
                stepErrors[step.StepId] =
                    $"Text input step {index + 1} cannot use a generated value and a copied value at the same time.";
                continue;
            }

            if (step.GeneratedValueId is not null)
            {
                var generatedValueValidation = ValidateGeneratedValue(
                    step,
                    index,
                    generatedValueVariables,
                    generatedValueDefinitions,
                    generatedValueOrdinals,
                    reservedNames);
                if (!generatedValueValidation.IsValid)
                {
                    stepErrors[step.StepId] = generatedValueValidation.Error;
                }
                else if (step.DefinesGeneratedValue && step.GeneratedValueKind != RecorderGeneratedValueKind.Number)
                {
                    rowValueSources.Add(
                        new RecorderGridRowValueReference(
                            RecorderGridRowValueSourceKind.GeneratedValue,
                            step.GeneratedValueId!.Value),
                        step);
                }
            }

            if (step.ActionKind == RecordedActionKind.CaptureCopiedValue)
            {
                var copiedValueValidation = ValidateCopiedValueDefinition(
                    step,
                    index,
                    copiedValueVariables,
                    reservedNames);
                if (!copiedValueValidation.IsValid)
                {
                    stepErrors[step.StepId] = copiedValueValidation.Error;
                }
                else
                {
                    RememberGroupAnchor(step);
                    if (establishesRow) valueCaptureRows.Add(step);
                    rowValueSources.Add(
                        new RecorderGridRowValueReference(
                            RecorderGridRowValueSourceKind.CopiedValue,
                            step.CopiedValueId!.Value),
                        step);
                }

                continue;
            }

            if (step.InputCopiedValueId is not null)
            {
                var copiedValueValidation = ValidateCopiedValueUse(
                    step,
                    index,
                    copiedValueVariables);
                if (!copiedValueValidation.IsValid)
                {
                    stepErrors[step.StepId] = copiedValueValidation.Error;
                }
            }

            if (step.ActionKind == RecordedActionKind.CaptureCheckpoint)
            {
                var checkpointValidation = ValidateCheckpoint(
                    step,
                    index,
                    checkpointVariables,
                    checkpointValueKinds,
                    reservedNames);
                if (!checkpointValidation.IsValid)
                {
                    stepErrors[step.StepId] = checkpointValidation.Error;
                }
                else
                {
                    RememberGroupAnchor(step);
                    if (establishesRow) valueCaptureRows.Add(step);
                    if (step.NumericType is { } numericType)
                    {
                        checkpointNumericTypes.Add(step.CheckpointId!.Value, numericType);
                    }
                    rowValueSources.Add(
                        new RecorderGridRowValueReference(
                            RecorderGridRowValueSourceKind.Checkpoint,
                            step.CheckpointId!.Value),
                        step);
                    if (step.GridRowSourceMode == RecorderGridRowSourceMode.CurrentTableRow)
                    {
                        tableRowAnchors.Add(step.CheckpointId.Value, step);
                    }
                }

                continue;
            }

            if (establishesRow) valueCaptureRows.Add(step);

            if (step.ActionKind != RecordedActionKind.AssertValue)
            {
                continue;
            }

            var decimalLiteralValidation = ValidateDecimalLiteralOperands(
                step, index, checkpointNumericTypes);
            if (!decimalLiteralValidation.IsValid)
            {
                stepErrors[step.StepId] = decimalLiteralValidation.Error;
                continue;
            }

            var assertionValidation = ValidateAssertion(
                step,
                index,
                checkpointValueKinds,
                generatedValueDefinitions);
            if (!assertionValidation.IsValid)
            {
                stepErrors[step.StepId] = assertionValidation.Error;
            }
            else RememberGroupAnchor(step);
        }

        var generatedValueSeriesVariable = generatedValueVariables.Count == 0
            ? null
            : RecorderNaming.EnsureUniqueName("recordedValues", reservedNames);
        var result = stepErrors.Count == 0
            ? RecorderScenarioGraphValidationResult.Valid(
                checkpointVariables,
                generatedValueVariables,
                copiedValueVariables,
                generatedValueSeriesVariable)
            : RecorderScenarioGraphValidationResult.Failed(
                stepErrors.Values.First(),
                checkpointVariables,
                generatedValueVariables,
                copiedValueVariables,
                generatedValueSeriesVariable,
                stepErrors);
        return result with
        {
            RowValueSources = rowValueSources,
            GeneratedNumbers = generatedValueDefinitions
                .Where(static entry => entry.Value.GeneratedNumberOptions is not null)
                .ToDictionary(static entry => entry.Key, static entry => entry.Value.GeneratedNumberOptions!)
        };

        void RememberGroupAnchor(RecordedStep step)
        {
            if (step.GridGroupPosition is { IsProven: true } && step.GridHeader is { Kind: GridHeaderKind.Group } header)
                groupAnchors.Add(GroupKey(step, header));
        }

        static (UiLocatorKind, string, GridHeaderSelector) GroupKey(RecordedStep step, GridHeaderSelector header) =>
            (step.Control.LocatorKind, step.Control.LocatorValue, header);
    }

    private static RecorderGraphStepValidationResult ValidateGridRowReferences(
        RecordedStep step,
        int index,
        IReadOnlyDictionary<Guid, RecorderValueKind> checkpointValueKinds,
        IReadOnlyDictionary<Guid, RecordedStep> generatedValueDefinitions,
        IReadOnlyDictionary<Guid, string> copiedValueVariables,
        IReadOnlyDictionary<RecorderGridRowValueReference, RecordedStep> rowValueSources)
    {
        var rowConditions = new[] { step.GridRowConditions }.Concat(
            step.NumericExpectedExpression?.Operands()
                .Select(static operand => operand.GridValueReference?.RowConditions)
            ?? []).Concat(step.GridSelectedRows?.Select(static row => row?.Conditions) ?? []);
        foreach (var conditions in rowConditions)
        {
            if (conditions is null)
            {
                continue;
            }

            foreach (var condition in conditions)
            {
                if (condition.ValueReference is not { } reference)
                {
                    continue;
                }

                if (reference.ValueId == Guid.Empty)
                {
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Grid step {index + 1} has an invalid variable reference for row column '{condition.ColumnName}'.");
                }

                var isAvailable = reference.Kind switch
                {
                    RecorderGridRowValueSourceKind.Checkpoint =>
                        checkpointValueKinds.TryGetValue(reference.ValueId, out var valueKind)
                        && valueKind is RecorderValueKind.Text or RecorderValueKind.GridCellText,
                    RecorderGridRowValueSourceKind.GeneratedValue =>
                        generatedValueDefinitions.TryGetValue(reference.ValueId, out var generated)
                        && generated.GeneratedValueKind != RecorderGeneratedValueKind.Number,
                    RecorderGridRowValueSourceKind.CopiedValue =>
                        copiedValueVariables.ContainsKey(reference.ValueId),
                    _ => false
                };
                if (!isAvailable)
                {
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Grid step {index + 1} references a missing, later or non-text variable "
                        + $"for row column '{condition.ColumnName}'.");
                }

                if (RecorderStateAssertion.IsCell(step)
                    && (!rowValueSources.TryGetValue(reference, out var source)
                        || !RecorderStateAssertion.MatchesValue(source, condition)))
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Cell check {index + 1} requires an active earlier value matching row key '{condition.ColumnName}'.");
            }
        }

        return ValidateDynamicGridKeyCheckpoint(step, index, rowValueSources);
    }

    private static RecorderGraphStepValidationResult ValidateTableRowAnchor(
        RecordedStep step,
        int index,
        IReadOnlyDictionary<Guid, RecordedStep> anchors)
    {
        if (step.GridRowSourceMode is RecorderGridRowSourceMode.CurrentTableRow or RecorderGridRowSourceMode.AnyAvailableRow)
        {
            if (!RecorderValueCaptureAddress.DefinesRowAnchor(step)
                || step.Control.ControlType != AppAutomation.Abstractions.UiControlType.Grid
                || string.IsNullOrWhiteSpace(step.GridTargetColumnName))
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Grid step {index + 1} needs a supported runtime row source and a configured stable key. "
                    + "Current table row requires a captured logical row position.");
            }
        }

        foreach (var row in step.GridSelectedRows ?? [])
        {
            if (row?.AnchorCheckpointId is { } rowAnchor)
            {
                var result = ValidateRowAnchor(rowAnchor, row.Conditions);
                if (!result.IsValid) return result;
            }
        }

        return step.GridRowAnchorCheckpointId is { } anchorId
            ? ValidateRowAnchor(anchorId, step.GridRowConditions)
            : RecorderGraphStepValidationResult.Valid;

        RecorderGraphStepValidationResult ValidateRowAnchor(Guid anchor, IReadOnlyList<RecordedGridRowCondition>? conditions)
        {
            if (!anchors.TryGetValue(anchor, out var source)
                || RecorderStateAssertion.IsCell(step) && (source.IsIgnored || !source.CanPersist
                    || !RecorderValueCaptureAddress.MatchesRow(step, source))
                || conditions is not { Count: > 0 }
                || source.GridRowConditions is not { Count: > 0 } sourceConditions
                || !string.Equals(step.Control.LocatorValue, source.Control.LocatorValue, StringComparison.Ordinal)
                || step.Control.LocatorKind != source.Control.LocatorKind
                || conditions.Count != sourceConditions.Count
                || conditions.Where((condition, conditionIndex) =>
                    !string.Equals(condition.ColumnName, sourceConditions[conditionIndex].ColumnName, StringComparison.Ordinal)
                    || !string.Equals(condition.Value, sourceConditions[conditionIndex].Value, StringComparison.Ordinal)
                    || RecorderValueCaptureAddress.HasBoundKey(condition)).Any())
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Grid step {index + 1} references a missing, later or different table-row checkpoint.");
            }

            return RecorderGraphStepValidationResult.Valid;
        }
    }

    private static RecorderGraphStepValidationResult ValidateDynamicGridKeyCheckpoint(
        RecordedStep step,
        int index,
        IReadOnlyDictionary<RecorderGridRowValueReference, RecordedStep> rowValueSources)
    {
        if (step.ActionKind != RecordedActionKind.CaptureCheckpoint
            || step.GridRowConditions is not { Count: > 0 } conditions
            || string.IsNullOrWhiteSpace(step.GridTargetColumnName)
            || !conditions.Any(condition => string.Equals(
                condition.ColumnName,
                step.GridTargetColumnName,
                StringComparison.Ordinal))
            || !conditions.Any(static condition => condition.ValueReference is not null))
        {
            return RecorderGraphStepValidationResult.Valid;
        }

        if (step.ValueKind is not (RecorderValueKind.Text or RecorderValueKind.GridCellText)
            || step.ValueAccessorKind is not (
                RecorderValueAccessorKind.GridCellText or RecorderValueAccessorKind.GridCellValue))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Grid key checkpoint step {index + 1} must read text from its selected key cell.");
        }

        foreach (var condition in conditions)
        {
            if (condition.ValueReference is not { } reference)
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Grid key checkpoint step {index + 1} requires an earlier UI value for every stable row identity column; "
                    + $"'{condition.ColumnName}' still uses a recorded literal.");
            }

            var sourceStatus = rowValueSources.TryGetValue(reference, out var source)
                ? RecorderGridRowValuePolicy.Validate(source, condition)
                : RecorderGridRowValueSourceStatus.GridDerived;
            if (sourceStatus == RecorderGridRowValueSourceStatus.GridDerived)
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Grid key checkpoint step {index + 1} needs an independent earlier UI value "
                    + $"for row column '{condition.ColumnName}'; another grid cell is not an independent source.");
            }

            if (sourceStatus == RecorderGridRowValueSourceStatus.Empty)
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Grid key checkpoint step {index + 1} source for row column '{condition.ColumnName}' "
                    + "has no readable current text. Record its value before this step.");
            }

            if (sourceStatus == RecorderGridRowValueSourceStatus.Mismatch)
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Grid key checkpoint step {index + 1} source for row column '{condition.ColumnName}' "
                    + "does not match the selected row key.");
            }
        }

        var selectedKey = conditions.First(condition => string.Equals(
            condition.ColumnName,
            step.GridTargetColumnName,
            StringComparison.Ordinal));
        if (!string.Equals(step.StringValue, selectedKey.Value, StringComparison.Ordinal))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Grid key checkpoint step {index + 1} displayed key does not match the selected row identity.");
        }

        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateCopiedValueDefinition(
        RecordedStep step,
        int index,
        Dictionary<Guid, string> variables,
        HashSet<string> reservedNames)
    {
        if (step.CopiedValueId is not { } copiedValueId || copiedValueId == Guid.Empty)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Copied value step {index + 1} does not have a stable copied value id.");
        }

        if (variables.ContainsKey(copiedValueId))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Copied value id '{copiedValueId}' is defined more than once.");
        }

        if (step.ValueKind is not (RecorderValueKind.Text or RecorderValueKind.GridCellText)
            || step.ValueAccessorKind is null)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Copied value step {index + 1} does not define a readable text value.");
        }

        variables.Add(
            copiedValueId,
            RecorderNaming.CreateCopiedValueVariableName(
                step.CopiedValueVariableName,
                reservedNames,
                step.PreserveVariableName));
        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateCopiedValueUse(
        RecordedStep step,
        int index,
        IReadOnlyDictionary<Guid, string> variables)
    {
        if (step.ActionKind is not (RecordedActionKind.EnterText or RecordedActionKind.EnterSearch))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Copied value use {index + 1} must be an EnterText or EnterSearch action.");
        }

        var copiedValueId = step.InputCopiedValueId!.Value;
        return copiedValueId != Guid.Empty && variables.ContainsKey(copiedValueId)
            ? RecorderGraphStepValidationResult.Valid
            : RecorderGraphStepValidationResult.Invalid(
                $"Copied value use {index + 1} references a missing or later copied value '{copiedValueId}'.");
    }

    private static RecorderGraphStepValidationResult ValidateGeneratedValue(
        RecordedStep step,
        int index,
        Dictionary<Guid, string> variables,
        Dictionary<Guid, RecordedStep> definitions,
        HashSet<int> ordinals,
        HashSet<string> reservedNames)
    {
        var isNumber = step.GeneratedValueKind == RecorderGeneratedValueKind.Number;
        var spinnerTarget = step.ActionKind == RecordedActionKind.SetSpinnerValue && step.Control.ControlType == UiControlType.Spinner;
        if (step.ActionKind != RecordedActionKind.EnterText && !(isNumber && spinnerTarget))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Generated value step {index + 1} does not have a supported input action.");
        }

        var generatedValueId = step.GeneratedValueId!.Value;
        if (generatedValueId == Guid.Empty)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Generated value step {index + 1} does not have a stable generated value id.");
        }

        if (step.DefinesGeneratedValue)
        {
            if (isNumber)
            {
                if (step.GeneratedNumberOptions is not { } options || step.GeneratedNumberPreview is null)
                    return RecorderGraphStepValidationResult.Invalid($"Generated number step {index + 1} is missing settings or preview.");
                try { options.Validate(); }
                catch (ArgumentException error) { return RecorderGraphStepValidationResult.Invalid(error.Message); }
                if (spinnerTarget && RecorderGeneratedValueFormats.GetSpinnerCompatibilityError(options, step.GeneratedNumberSpinnerRange) is { } spinnerError)
                    return RecorderGraphStepValidationResult.Invalid(spinnerError);
            }
            if (variables.ContainsKey(generatedValueId))
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Generated value id '{generatedValueId}' is defined more than once.");
            }

            if (step.GeneratedValueOrdinal is not > 0
                || step.GeneratedValueOrdinal > RecorderGeneratedValueFormats.Get(step.GeneratedValueKind).MaximumOrdinal)
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Generated value step {index + 1} does not define a supported positive ordinal for its format.");
            }

            if (!ordinals.Add(step.GeneratedValueOrdinal.Value))
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Generated value ordinal '{step.GeneratedValueOrdinal.Value}' is defined more than once.");
            }

            definitions.Add(generatedValueId, step);
            variables.Add(
                generatedValueId,
                RecorderNaming.CreateGeneratedValueVariableName(
                    step.GeneratedValueVariableName,
                    reservedNames,
                    step.PreserveVariableName));
            return RecorderGraphStepValidationResult.Valid;
        }

        if (!definitions.TryGetValue(generatedValueId, out var definition))
            return RecorderGraphStepValidationResult.Invalid(
                $"Generated value step {index + 1} references a missing or later generated value '{generatedValueId}'.");
        if (step.GeneratedValueKind != definition.GeneratedValueKind
            || step.GeneratedValueOrdinal is { } ordinal && ordinal != definition.GeneratedValueOrdinal)
            return RecorderGraphStepValidationResult.Invalid($"Generated value step {index + 1} does not match its definition's format or ordinal.");
        if (isNumber && spinnerTarget
            && RecorderGeneratedValueFormats.GetSpinnerCompatibilityError(definition.GeneratedNumberOptions!, step.GeneratedNumberSpinnerRange) is { } reuseError)
            return RecorderGraphStepValidationResult.Invalid(reuseError);
        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateCheckpoint(
        RecordedStep step,
        int index,
        Dictionary<Guid, string> variables,
        Dictionary<Guid, RecorderValueKind> valueKinds,
        HashSet<string> reservedNames)
    {
        if (step.CheckpointId is not { } checkpointId || checkpointId == Guid.Empty)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Checkpoint step {index + 1} does not have a stable checkpoint id.");
        }

        if (variables.ContainsKey(checkpointId))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Checkpoint id '{checkpointId}' is defined more than once.");
        }

        if (step.ValueKind is not { } valueKind || step.ValueAccessorKind is null)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Checkpoint step {index + 1} does not define a readable semantic value.");
        }

        if (step.NumericType is { } numericType
            && (!Enum.IsDefined(numericType)
                || valueKind != RecorderValueKind.Number
                || step.ValueAccessorKind != RecorderValueAccessorKind.NumericText
                || step.Control.ControlType != AppAutomation.Abstractions.UiControlType.TextBox))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Checkpoint step {index + 1} has an unsupported numeric text type.");
        }

        var variableName = RecorderNaming.CreateCheckpointVariableName(
            step.CheckpointVariableName,
            reservedNames,
            step.PreserveVariableName);
        variables.Add(checkpointId, variableName);
        valueKinds.Add(checkpointId, valueKind);
        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateDecimalLiteralOperands(
        RecordedStep step,
        int index,
        IReadOnlyDictionary<Guid, RecorderNumericType> checkpointNumericTypes)
    {
        if (step.NumericExpectedExpression is not { } expression)
        {
            return RecorderGraphStepValidationResult.Valid;
        }

        if (!expression.RequiresDecimal(checkpointNumericTypes))
        {
            return RecorderGraphStepValidationResult.Valid;
        }

        foreach (var operand in expression.Operands())
        {
            if (operand.Kind != RecorderNumericOperandKind.Literal
                || operand.LiteralValue is not { } value)
            {
                continue;
            }

            try
            {
                var decimalValue = Convert.ToDecimal(value);
                if (value != 0d && decimalValue == 0m)
                {
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Assertion step {index + 1} has a decimal literal that would round to zero.");
                }
            }
            catch (OverflowException)
            {
                return RecorderGraphStepValidationResult.Invalid(
                    $"Assertion step {index + 1} has a literal outside the decimal range.");
            }
        }

        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateAssertion(
        RecordedStep step,
        int index,
        IReadOnlyDictionary<Guid, RecorderValueKind> checkpointValueKinds,
        IReadOnlyDictionary<Guid, RecordedStep> generatedValueDefinitions)
    {
        if (step.ValueKind is not { } valueKind || step.ValueAccessorKind is null)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} does not define a readable semantic value.");
        }

        if (step.ComparisonKind is not { } comparisonKind)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} does not define a comparison.");
        }

        if (!SupportsComparison(valueKind, comparisonKind))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} cannot use {comparisonKind} with {valueKind}.");
        }

        if (comparisonKind is RecorderComparisonKind.HasValue or RecorderComparisonKind.IsEmpty)
        {
            return step.ExpectedCheckpointId.HasValue
                || step.ExpectedGeneratedValueId.HasValue
                || step.HasExpectedLiteral
                || step.NumericExpectedExpression is not null
                ? RecorderGraphStepValidationResult.Invalid(
                    $"Assertion step {index + 1} cannot define an expected value for {comparisonKind}.")
                : RecorderGraphStepValidationResult.Valid;
        }

        var expectationSourceCount = (step.ExpectedCheckpointId.HasValue ? 1 : 0)
            + (step.ExpectedGeneratedValueId.HasValue ? 1 : 0)
            + (step.HasExpectedLiteral ? 1 : 0)
            + (step.NumericExpectedExpression is not null ? 1 : 0);
        if (expectationSourceCount != 1)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} must define exactly one expected value source: checkpoint, generated value, literal or calculated expression.");
        }

        if (step.NumericExpectedExpression is { } numericExpression)
        {
            return ValidateNumericExpression(
                step,
                index,
                valueKind,
                comparisonKind,
                numericExpression,
                checkpointValueKinds);
        }

        if (step.ExpectedCheckpointId is { } expectedCheckpointId)
        {
            return ValidateCheckpointExpectation(
                index,
                valueKind,
                comparisonKind,
                expectedCheckpointId,
                checkpointValueKinds);
        }

        return step.ExpectedGeneratedValueId is { } expectedGeneratedValueId
            ? ValidateGeneratedValueExpectation(
                index,
                valueKind,
                comparisonKind,
                expectedGeneratedValueId,
                generatedValueDefinitions)
            : RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateNumericExpression(
        RecordedStep step,
        int index,
        RecorderValueKind actualKind,
        RecorderComparisonKind comparisonKind,
        RecorderNumericExpectedExpression expression,
        IReadOnlyDictionary<Guid, RecorderValueKind> checkpointValueKinds)
    {
        if (!Enum.IsDefined(expression.Operation))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} has an unsupported arithmetic operation '{expression.Operation}'.");
        }

        if (comparisonKind != RecorderComparisonKind.Equal
            || !RecorderNumericValueContract.TryCreateGridReference(
                step.Control,
                actualKind,
                step.ValueAccessorKind!.Value,
                step.GridRowConditions,
                step.GridTargetColumnName,
                out _,
                out _,
                step.RepeatedItemKey))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} can use a calculated expected value only with an equal numeric assertion.");
        }

        var leftValidation = ValidateNumericOperand(
            expression.Left,
            "left",
            index,
            checkpointValueKinds);
        if (!leftValidation.IsValid)
        {
            return leftValidation;
        }

        var rightValidation = ValidateNumericOperand(
            expression.Right,
            "right",
            index,
            checkpointValueKinds);
        if (!rightValidation.IsValid)
        {
            return rightValidation;
        }

        if (expression.Operation == RecorderArithmeticOperation.Divide
            && expression.Right.Kind == RecorderNumericOperandKind.Literal
            && expression.Right.LiteralValue == 0)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} cannot divide by a literal zero.");
        }

        if (expression.AdditionalOperations is not null)
        {
            for (var termIndex = 0; termIndex < expression.AdditionalOperations.Count; termIndex++)
            {
                var term = expression.AdditionalOperations[termIndex];
                if (term?.Operand is not { } operand)
                {
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Assertion step {index + 1} has an empty additional operand {termIndex + 1}.");
                }

                if (!Enum.IsDefined(term.Operation))
                {
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Assertion step {index + 1} has an unsupported arithmetic operation '{term.Operation}' at additional operand {termIndex + 1}.");
                }

                if (operand.Kind != RecorderNumericOperandKind.Checkpoint)
                {
                    return RecorderGraphStepValidationResult.Invalid(
                        $"Assertion step {index + 1} additional operand {termIndex + 1} must use a numeric checkpoint.");
                }

                var termValidation = ValidateNumericOperand(
                    operand, $"additional operand {termIndex + 1}", index, checkpointValueKinds);
                if (!termValidation.IsValid)
                {
                    return termValidation;
                }
            }
        }

        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateNumericOperand(
        RecorderNumericOperand? operand,
        string operandName,
        int index,
        IReadOnlyDictionary<Guid, RecorderValueKind> checkpointValueKinds)
    {
        if (operand is null)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} does not define its {operandName} numeric operand.");
        }

        return operand.Kind switch
        {
            RecorderNumericOperandKind.Literal => ValidateNumericLiteralOperand(operand, operandName, index),
            RecorderNumericOperandKind.Checkpoint => ValidateNumericCheckpointOperand(
                operand,
                operandName,
                index,
                checkpointValueKinds),
            RecorderNumericOperandKind.Control => ValidateNumericControlOperand(operand, operandName, index),
            _ => RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} has an unsupported {operandName} numeric operand kind '{operand.Kind}'.")
        };
    }

    private static RecorderGraphStepValidationResult ValidateNumericLiteralOperand(
        RecorderNumericOperand operand,
        string operandName,
        int index)
    {
        var sourceCount = (operand.LiteralValue.HasValue ? 1 : 0)
            + (operand.CheckpointId.HasValue ? 1 : 0)
            + (operand.Control is not null ? 1 : 0)
            + (operand.ValueAccessorKind.HasValue ? 1 : 0)
            + (operand.GridValueReference is not null ? 1 : 0)
            + (operand.RepeatedItemKey is not null ? 1 : 0);
        return sourceCount == 1
               && operand.LiteralValue is { } value
               && double.IsFinite(value)
            ? RecorderGraphStepValidationResult.Valid
            : RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} has an invalid {operandName} numeric literal.");
    }

    private static RecorderGraphStepValidationResult ValidateNumericCheckpointOperand(
        RecorderNumericOperand operand,
        string operandName,
        int index,
        IReadOnlyDictionary<Guid, RecorderValueKind> checkpointValueKinds)
    {
        var sourceCount = (operand.LiteralValue.HasValue ? 1 : 0)
            + (operand.CheckpointId.HasValue ? 1 : 0)
            + (operand.Control is not null ? 1 : 0)
            + (operand.ValueAccessorKind.HasValue ? 1 : 0)
            + (operand.GridValueReference is not null ? 1 : 0)
            + (operand.RepeatedItemKey is not null ? 1 : 0);
        if (sourceCount != 1 || operand.CheckpointId is not { } checkpointId || checkpointId == Guid.Empty)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} has an invalid {operandName} numeric checkpoint operand.");
        }

        if (!checkpointValueKinds.TryGetValue(checkpointId, out var checkpointKind))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} references a missing or later checkpoint '{checkpointId}' in its {operandName} numeric operand.");
        }

        return checkpointKind == RecorderValueKind.Number
            ? RecorderGraphStepValidationResult.Valid
            : RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} references non-numeric checkpoint kind {checkpointKind} in its {operandName} operand.");
    }

    private static RecorderGraphStepValidationResult ValidateNumericControlOperand(
        RecorderNumericOperand operand,
        string operandName,
        int index)
    {
        var sourceCount = (operand.LiteralValue.HasValue ? 1 : 0)
            + (operand.CheckpointId.HasValue ? 1 : 0)
            + (operand.Control is not null ? 1 : 0);
        if (sourceCount != 1
            || operand.Control is not { } control
            || operand.ValueAccessorKind is not { } accessorKind
            || !RecorderNumericValueContract.TryCreateGridReference(
                control,
                RecorderValueKind.Number,
                accessorKind,
                operand.GridValueReference?.RowConditions,
                operand.GridValueReference?.TargetColumnName,
                out _,
                out _,
                operand.RepeatedItemKey))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} {operandName} control does not expose a numeric value.");
        }

        return RecorderGraphStepValidationResult.Valid;
    }

    private static RecorderGraphStepValidationResult ValidateGeneratedValueExpectation(
        int index,
        RecorderValueKind actualKind,
        RecorderComparisonKind comparisonKind,
        Guid generatedValueId,
        IReadOnlyDictionary<Guid, RecordedStep> generatedValueDefinitions)
    {
        if (!generatedValueDefinitions.TryGetValue(generatedValueId, out var definition))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} references a missing or later generated value '{generatedValueId}'.");
        }

        if (!RecorderGeneratedValueFormats.CanCompare(definition.GeneratedValueKind, definition.GeneratedNumberOptions, actualKind))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} compares {actualKind} with an incompatible generated value.");
        }

        return comparisonKind is RecorderComparisonKind.Equal or RecorderComparisonKind.NotEqual
            ? RecorderGraphStepValidationResult.Valid
            : RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} cannot use {comparisonKind} with a generated value.");
    }

    private static RecorderGraphStepValidationResult ValidateCheckpointExpectation(
        int index,
        RecorderValueKind actualKind,
        RecorderComparisonKind comparisonKind,
        Guid checkpointId,
        IReadOnlyDictionary<Guid, RecorderValueKind> valueKinds)
    {
        if (!valueKinds.TryGetValue(checkpointId, out var expectedKind))
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} references a missing or later checkpoint '{checkpointId}'.");
        }

        if (expectedKind != actualKind)
        {
            return RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} compares {actualKind} with incompatible checkpoint kind {expectedKind}.");
        }

        return comparisonKind == RecorderComparisonKind.Contains
            ? RecorderGraphStepValidationResult.Invalid(
                $"Assertion step {index + 1} cannot use Contains with a checkpoint expectation.")
            : RecorderGraphStepValidationResult.Valid;
    }

    internal static bool SupportsComparison(RecorderValueKind valueKind, RecorderComparisonKind comparisonKind)
    {
        return comparisonKind switch
        {
            RecorderComparisonKind.Equal => valueKind != RecorderValueKind.StringSet,
            RecorderComparisonKind.NotEqual => valueKind != RecorderValueKind.StringSet,
            RecorderComparisonKind.Contains => valueKind is RecorderValueKind.Text or RecorderValueKind.GridCellText,
            RecorderComparisonKind.Equivalent => valueKind == RecorderValueKind.StringSet,
            RecorderComparisonKind.HasValue =>
                RecorderValueAssertions.TryGetHasValueAssertionKind(valueKind, out _),
            RecorderComparisonKind.IsEmpty =>
                RecorderValueAssertions.TryGetPresenceAssertionKind(valueKind, expectEmpty: true, out _),
            _ => false
        };
    }

    private readonly record struct RecorderGraphStepValidationResult(bool IsValid, string Error)
    {
        public static RecorderGraphStepValidationResult Valid { get; } = new(true, string.Empty);

        public static RecorderGraphStepValidationResult Invalid(string error) => new(false, error);
    }
}
