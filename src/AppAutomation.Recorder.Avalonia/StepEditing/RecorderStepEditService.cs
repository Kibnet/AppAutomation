using AppAutomation.Abstractions;

namespace AppAutomation.Recorder.Avalonia;

internal static class RecorderStepEditService
{
    public static bool CanEdit(RecordedStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return TryResolveEditKind(step, out _);
    }

    public static bool TryCreateDraft(
        RecordedStep step,
        long revision,
        string currentValuePreview,
        string generatedPreview,
        string? resolvedVariableName,
        IReadOnlyList<RecorderCheckpointOption> checkpoints,
        IReadOnlyList<RecorderGeneratedValueOption> generatedValues,
        IReadOnlyList<RecorderCopiedValueOption> copiedValues,
        IReadOnlyDictionary<RecorderGridRowValueReference, RecordedStep> rowValueSources,
        out RecorderStepEditDraft? draft)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(checkpoints);
        ArgumentNullException.ThrowIfNull(generatedValues);
        ArgumentNullException.ThrowIfNull(copiedValues);
        ArgumentNullException.ThrowIfNull(rowValueSources);

        if (!TryResolveEditKind(step, out var editKind))
        {
            draft = null;
            return false;
        }

        var expectedSource = step.ComparisonKind is RecorderComparisonKind.HasValue or RecorderComparisonKind.IsEmpty
            ? RecorderExpectedValueSourceKind.None
            : step.ExpectedCheckpointId.HasValue
                ? RecorderExpectedValueSourceKind.Checkpoint
                : step.ExpectedGeneratedValueId.HasValue
                    ? RecorderExpectedValueSourceKind.GeneratedValue
                    : step.NumericExpectedExpression is not null
                        ? RecorderExpectedValueSourceKind.Calculated
                        : step.HasExpectedLiteral
                            ? RecorderExpectedValueSourceKind.Literal
                            : RecorderExpectedValueSourceKind.None;
        var compatibleCheckpoints = step.ValueKind is { } valueKind
            ? checkpoints.Where(option => option.ValueKind == valueKind).ToArray()
            : Array.Empty<RecorderCheckpointOption>();
        var compatibleGeneratedValues = generatedValues.Where(option => option.CanCompareTo(step.ValueKind)).ToArray();
        IReadOnlyList<IReadOnlyList<RecorderGridRowVariableOption>> rowVariablesByCondition = RecorderStateAssertion.IsCell(step)
            ? [] : GetGridRowVariables(step, checkpoints, generatedValues, copiedValues, rowValueSources);
        var supportsCalculatedExpectedValue = step.ActionKind == RecordedActionKind.AssertValue
            && step.ValueKind is { } numericValueKind
            && step.ValueAccessorKind is { } numericAccessorKind
            && RecorderNumericValueContract.TryCreateGridReference(
                step.Control,
                numericValueKind,
                numericAccessorKind,
                step.GridRowConditions,
                step.GridTargetColumnName,
                out _,
                out _,
                step.RepeatedItemKey);

        draft = new RecorderStepEditDraft(
            step.StepId,
            revision,
            editKind,
            step.ActionKind,
            step.Control.ProposedPropertyName,
            step.ValueKind,
            step.ValueAccessorKind,
            resolvedVariableName,
            step.StringValue,
            step.ItemValue,
            step.ActionKind == RecordedActionKind.WaitUntilExists ? step.BoolValue ?? true : step.BoolValue,
            step.IntValue,
            step.DoubleValue,
            step.NumericInputText,
            step.NumericInputCultureName,
            step.SecondDoubleValue,
            step.DateValue,
            step.SecondDateValue,
            step.TimeValue,
            step.StringValues,
            step.ComparisonKind,
            expectedSource,
            step.ExpectedCheckpointId,
            step.ExpectedGeneratedValueId,
            step.NumericExpectedExpression,
            step.DateExpression,
            step.SecondDateExpression,
            currentValuePreview,
            generatedPreview,
            compatibleCheckpoints,
            compatibleGeneratedValues,
            step.GridRowConditions,
            step.GridTargetColumnName,
            rowVariablesByCondition,
            supportsCalculatedExpectedValue)
        {
            GridRowSourceMode = step.GridRowSourceMode,
            CanCaptureGridRowKey = step.CanCaptureGridRowKey,
            GridCapturedRowPosition = step.GridCapturedRowPosition,
            CanConvertTextCheckpointToNumber = step.ActionKind == RecordedActionKind.CaptureCheckpoint
                && CanConvertTextCheckpointToNumber(step),
            NumericType = step.NumericType,
            WaitForValue = step.WaitForValue,
            GridHeader = step.GridHeader,
            TextTransform = step.TextTransform,
            GeneratedNumberOptions = step.GeneratedNumberOptions,
            SourceTextPreview = step.CapturedDisplayText ?? currentValuePreview
        };
        return true;
    }

    internal static IReadOnlyList<IReadOnlyList<RecorderGridRowVariableOption>> GetGridRowVariables(
        RecordedStep step,
        IReadOnlyList<RecorderCheckpointOption> checkpoints,
        IReadOnlyList<RecorderGeneratedValueOption> generatedValues,
        IReadOnlyList<RecorderCopiedValueOption> copiedValues,
        IReadOnlyDictionary<RecorderGridRowValueReference, RecordedStep> rowValueSources)
    {
        if (step.GridRowConditions is not { Count: > 0 } conditions) return [];
        var isCell = RecorderStateAssertion.IsCell(step);
        var isKeyCheckpoint = step.ActionKind == RecordedActionKind.CaptureCheckpoint
            && conditions.Any(condition => string.Equals(
                condition.ColumnName,
                step.GridTargetColumnName,
                StringComparison.Ordinal));
        bool CanOfferAsRowValue(
            RecorderGridRowValueReference reference,
            RecordedGridRowCondition condition)
        {
            if (!isKeyCheckpoint && !isCell)
            {
                return true;
            }

            return rowValueSources.TryGetValue(reference, out var source)
                && (isCell ? RecorderStateAssertion.MatchesValue(source, condition)
                    : RecorderGridRowValuePolicy.Validate(source, condition) == RecorderGridRowValueSourceStatus.Valid);
        }

        var rowVariableCandidates = checkpoints
            .Where(static option => option.ValueKind is RecorderValueKind.Text or RecorderValueKind.GridCellText)
            .Select(static option => new RecorderGridRowVariableOption(
                $"{option.VariableName} (checkpoint · {option.ControlName})",
                new RecorderGridRowValueReference(RecorderGridRowValueSourceKind.Checkpoint, option.CheckpointId)))
            .Concat(generatedValues.Where(static option => option.Kind != RecorderGeneratedValueKind.Number)
                .Select(static option => new RecorderGridRowVariableOption(
                $"{option.VariableName} (generated)",
                new RecorderGridRowValueReference(RecorderGridRowValueSourceKind.GeneratedValue, option.GeneratedValueId))))
            .Concat(copiedValues
                .Where(static option => option.ValueKind is RecorderValueKind.Text or RecorderValueKind.GridCellText)
                .Select(static option => new RecorderGridRowVariableOption(
                    $"{option.VariableName} (copied · {option.ControlName})",
                    new RecorderGridRowValueReference(RecorderGridRowValueSourceKind.CopiedValue, option.CopiedValueId))))
            .ToArray();
        return conditions.Select(condition =>
                (IReadOnlyList<RecorderGridRowVariableOption>)rowVariableCandidates
                    .Where(option => CanOfferAsRowValue(option.Reference, condition))
                    .ToArray()).ToArray();
    }

    public static IReadOnlyList<RecorderExpectedValueSourceKind> GetExpectedSources(
        RecorderStepEditDraft draft,
        RecorderComparisonKind comparison)
    {
        ArgumentNullException.ThrowIfNull(draft);

        if (comparison is RecorderComparisonKind.HasValue or RecorderComparisonKind.IsEmpty)
        {
            return [RecorderExpectedValueSourceKind.None];
        }

        var sources = new List<RecorderExpectedValueSourceKind>
        {
            RecorderExpectedValueSourceKind.Literal
        };
        if (draft.CompatibleCheckpoints.Count > 0
            && comparison != RecorderComparisonKind.Contains)
        {
            sources.Add(RecorderExpectedValueSourceKind.Checkpoint);
        }

        if (draft.CompatibleGeneratedValues.Count > 0
            && comparison is RecorderComparisonKind.Equal or RecorderComparisonKind.NotEqual)
        {
            sources.Add(RecorderExpectedValueSourceKind.GeneratedValue);
        }

        if (draft.SupportsCalculatedExpectedValue
            && comparison == RecorderComparisonKind.Equal)
        {
            sources.Add(RecorderExpectedValueSourceKind.Calculated);
        }

        return sources;
    }

    public static bool TryCreateCandidate(
        RecordedStep source,
        RecorderStepEditDraft draft,
        out RecordedStep? candidate,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(draft);

        if (source.StepId != draft.StepId || source.ActionKind != draft.ActionKind)
        {
            candidate = null;
            error = "The recorded step changed after the editor was opened.";
            return false;
        }

        if (RecorderStateAssertion.IsState(source))
        {
            if (draft.RetargetPrototype is not null || source.GridTargetColumnName != draft.GridTargetColumnName
                || !(source.GridRowConditions ?? []).SequenceEqual(draft.GridRowConditions ?? []))
            {
                candidate = null;
                error = "A state check keeps its original target. Record a new check to change it.";
                return false;
            }
            candidate = source with { BoolValue = draft.BoolValue, WaitForValue = draft.WaitForValue };
            error = RecorderStateAssertion.ValidateShape(candidate) ?? string.Empty;
            return error.Length == 0;
        }

        var target = ApplyRetarget(source, draft.RetargetPrototype);
        var previewDraft = draft.TextTransform is null && target.TextTransform is not null
            ? draft with { CurrentPreview = draft.SourceTextPreview ?? draft.CurrentPreview } : draft;
        if (!TryTransformPreview(previewDraft, out var transformedPreview, out error))
        {
            candidate = null;
            return false;
        }
        double? numericPreview = null;
        if (source.ActionKind == RecordedActionKind.CaptureCheckpoint
            && (draft.ValueKind != target.ValueKind || draft.NumericType != target.NumericType
                || draft.ValueKind == RecorderValueKind.Number && draft.TextTransform != target.TextTransform))
        {
            if (!CanConvertTextCheckpointToNumber(target)
                || draft.ValueKind is not (RecorderValueKind.Text or RecorderValueKind.Number)
                || draft.ValueAccessorKind != (draft.ValueKind == RecorderValueKind.Number
                    ? RecorderValueAccessorKind.NumericText
                    : RecorderValueAccessorKind.Text))
            {
                candidate = null;
                error = "This checkpoint source cannot be converted between text and number.";
                return false;
            }

            var parsed = default(double);
            if (draft.ValueKind == RecorderValueKind.Number
                && !TryParseNumericPreview(transformedPreview, draft.NumericType, out parsed, out var diagnostic))
            {
                candidate = null;
                error = diagnostic ?? "The checkpoint does not display a readable number.";
                return false;
            }

            if (draft.ValueKind == RecorderValueKind.Number)
            {
                numericPreview = parsed;
            }
        }

        candidate = target with
        {
            ValueKind = source.ActionKind == RecordedActionKind.CaptureCheckpoint
                ? draft.ValueKind
                : target.ValueKind,
            ValueAccessorKind = source.ActionKind == RecordedActionKind.CaptureCheckpoint
                ? draft.ValueAccessorKind
                : target.ValueAccessorKind,
            NumericType = source.ActionKind == RecordedActionKind.CaptureCheckpoint
                ? draft.NumericType
                : target.NumericType,
            WaitForValue = source.WaitForValue,
            GridHeader = draft.GridHeader,
            TextTransform = draft.TextTransform,
            CapturedDisplayText = target.CapturedDisplayText ?? draft.SourceTextPreview,
            CheckpointVariableName = source.ActionKind == RecordedActionKind.CaptureCheckpoint
                ? draft.VariableName?.Trim()
                : target.CheckpointVariableName,
            GeneratedValueVariableName = source.DefinesGeneratedValue
                ? draft.VariableName?.Trim()
                : target.GeneratedValueVariableName,
            GeneratedNumberOptions = source.DefinesGeneratedValue && source.GeneratedValueKind == RecorderGeneratedValueKind.Number
                ? draft.GeneratedNumberOptions
                : target.GeneratedNumberOptions,
            CopiedValueVariableName = source.ActionKind == RecordedActionKind.CaptureCopiedValue
                ? draft.VariableName?.Trim()
                : target.CopiedValueVariableName,
            StringValue = source.ActionKind is RecordedActionKind.CaptureCheckpoint or RecordedActionKind.CaptureCopiedValue
                && draft.ValueKind is RecorderValueKind.Text or RecorderValueKind.GridCellText
                && (draft.TextTransform is not null || target.TextTransform is not null) ? transformedPreview : draft.StringValue,
            ItemValue = draft.ItemValue,
            BoolValue = draft.BoolValue,
            IntValue = draft.IntValue,
            DoubleValue = numericPreview ?? draft.DoubleValue,
            NumericInputText = draft.NumericInputText,
            NumericInputCultureName = draft.NumericInputCultureName,
            SecondDoubleValue = draft.SecondDoubleValue,
            DateValue = draft.DateValue,
            SecondDateValue = draft.SecondDateValue,
            TimeValue = draft.TimeValue,
            StringValues = draft.StringValues?.ToArray(),
            GridRowConditions = ResolveEditedRowConditions(source, draft),
            GridRowSourceMode = draft.GridRowSourceMode,
            GridRowAnchorCheckpointId = draft.GridRowSourceMode != RecorderGridRowSourceMode.RecordedStableKey
                || draft.GridRowConditions?.Any(RecorderValueCaptureAddress.HasBoundKey) == true
                    ? null : target.GridRowAnchorCheckpointId,
            GridCapturedRowPosition = draft.GridCapturedRowPosition,
            DateExpression = RecorderValueCodec.NormalizeDateExpression(draft.DateExpression),
            SecondDateExpression = RecorderValueCodec.NormalizeDateExpression(draft.SecondDateExpression)
        };

        if (source.ActionKind != RecordedActionKind.AssertValue)
        {
            error = string.Empty;
            return true;
        }

        if (draft.ComparisonKind is not { } comparisonKind)
        {
            candidate = null;
            error = "Choose an assertion comparison.";
            return false;
        }

        var expectedSource = comparisonKind is RecorderComparisonKind.HasValue or RecorderComparisonKind.IsEmpty
            ? RecorderExpectedValueSourceKind.None
            : draft.ExpectedSource;
        candidate = candidate with
        {
            ComparisonKind = comparisonKind,
            ExpectedCheckpointId = expectedSource == RecorderExpectedValueSourceKind.Checkpoint
                ? draft.ExpectedCheckpointId
                : null,
            ExpectedGeneratedValueId = expectedSource == RecorderExpectedValueSourceKind.GeneratedValue
                ? draft.ExpectedGeneratedValueId
                : null,
            NumericExpectedExpression = expectedSource == RecorderExpectedValueSourceKind.Calculated
                ? draft.NumericExpectedExpression
                : null,
            HasExpectedLiteral = expectedSource == RecorderExpectedValueSourceKind.Literal
        };

        if (expectedSource != RecorderExpectedValueSourceKind.Literal)
        {
            candidate = candidate with
            {
                StringValue = null,
                BoolValue = null,
                DoubleValue = null,
                DateValue = null,
                TimeValue = null,
                StringValues = null,
                DateExpression = null
            };
        }

        if (expectedSource == RecorderExpectedValueSourceKind.Checkpoint
            && candidate.ExpectedCheckpointId is null)
        {
            candidate = null;
            error = "Choose a checkpoint for the expected value.";
            return false;
        }

        if (expectedSource == RecorderExpectedValueSourceKind.GeneratedValue
            && candidate.ExpectedGeneratedValueId is null)
        {
            candidate = null;
            error = "Choose a generated value for the expected value.";
            return false;
        }

        if (expectedSource == RecorderExpectedValueSourceKind.Calculated
            && candidate.NumericExpectedExpression is null)
        {
            candidate = null;
            error = "Configure the calculated expected value.";
            return false;
        }

        if (expectedSource == RecorderExpectedValueSourceKind.None
            && comparisonKind is not (RecorderComparisonKind.HasValue or RecorderComparisonKind.IsEmpty))
        {
            candidate = null;
            error = "Choose an expected value source.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static RecordedGridRowCondition[]? ResolveEditedRowConditions(RecordedStep source, RecorderStepEditDraft draft)
    {
        var conditions = draft.GridRowConditions;
        // Explicitly changing the row source back to its recorded key is not the automatic fallback.
        return draft.RetargetPrototype is null && RecorderValueCaptureAddress.RequiresReplayAddress(source)
            && source.GridRowSourceMode != RecorderGridRowSourceMode.RecordedStableKey
            && draft.GridRowSourceMode == RecorderGridRowSourceMode.RecordedStableKey
            && conditions is { Count: > 0 } && conditions.All(static part => part.ValueReference is null && !part.IsObjectKey)
                ? conditions.Select(static part => part with { IsFixedValue = true }).ToArray()
                : conditions?.ToArray();
    }

    public static RecorderStepEditDraft RetargetDraft(
        RecorderStepEditDraft draft,
        RecorderSemanticValueSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(snapshot);

        var prototype = snapshot.Prototype;
        var rowPosition = prototype.Control.ControlType == AppAutomation.Abstractions.UiControlType.Grid
            ? prototype.GridCapturedRowPosition
            : null;
        return draft with
        {
            ControlName = prototype.Control.ProposedPropertyName,
            ValueKind = prototype.ValueKind,
            ValueAccessorKind = prototype.ValueAccessorKind,
            NumericType = prototype.NumericType,
            CurrentPreview = snapshot.Description.CurrentValueText,
            SourceTextPreview = prototype.CapturedDisplayText ?? snapshot.Description.CurrentValueText,
            TextTransform = CanTransformText(prototype.ValueKind, prototype.ValueAccessorKind) ? draft.TextTransform : null,
            GridHeader = prototype.GridHeader,
            GridRowConditions = prototype.GridRowConditions,
            GridTargetColumnName = prototype.GridTargetColumnName,
            GridCapturedRowPosition = rowPosition,
            CanCaptureGridRowKey = prototype.CanCaptureGridRowKey,
            GridRowSourceMode = rowPosition is >= 0
                && RecorderValueCaptureAddress.RequiresReplayAddress(prototype with { ActionKind = draft.ActionKind })
                    ? RecorderGridRowSourceMode.CurrentTableRow
                    : prototype.GridRowSourceMode,
            RetargetPrototype = prototype,
            CanConvertTextCheckpointToNumber = draft.EditKind == RecorderStepEditKind.Checkpoint
                && CanConvertTextCheckpointToNumber(prototype)
        };
    }

    private static bool CanConvertTextCheckpointToNumber(RecordedStep step) =>
        step.Control.ControlType == UiControlType.TextBox
        && (step.ValueKind, step.ValueAccessorKind) is
            (RecorderValueKind.Text, RecorderValueAccessorKind.Text)
            or (RecorderValueKind.Number, RecorderValueAccessorKind.NumericText);

    private static bool CanTransformText(RecorderValueKind? valueKind, RecorderValueAccessorKind? accessorKind) =>
        valueKind is RecorderValueKind.Text or RecorderValueKind.GridCellText
        || accessorKind == RecorderValueAccessorKind.NumericText;

    internal static bool TryTransformPreview(RecorderStepEditDraft draft, out string value, out string error)
    {
        value = draft.CurrentPreview;
        error = string.Empty;
        if (draft.TextTransform is not { } transform) return true;
        if (!CanTransformText(draft.ValueKind, draft.ValueAccessorKind))
        {
            error = "A text transformation requires a readable text source.";
            return false;
        }
        try { value = transform.Apply(draft.SourceTextPreview); return true; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        { error = $"Value source '{draft.ControlName}': {ex.Message}"; return false; }
    }

    internal static bool TryParseNumericPreview(
        string? text,
        RecorderNumericType? numericType,
        out double value,
        out string? diagnostic)
    {
        try
        {
            if (numericType is { } specifiedType && !Enum.IsDefined(specifiedType))
            {
                throw new InvalidOperationException($"Unsupported numeric checkpoint type '{specifiedType}'.");
            }

            value = numericType switch
            {
                RecorderNumericType.Decimal => (double)NumericText.ParseDecimal(text),
                RecorderNumericType.Integer => NumericText.ParseInteger(text),
                _ => NumericText.ParseDouble(text)
            };
            diagnostic = null;
            return true;
        }
        catch (InvalidOperationException exception)
        {
            value = default;
            diagnostic = exception.Message;
            return false;
        }
    }

    private static RecordedStep ApplyRetarget(RecordedStep source, RecordedStep? prototype)
    {
        if (prototype is null)
        {
            return source;
        }

        return source with
        {
            Control = prototype.Control,
            ValueKind = prototype.ValueKind,
            ValueAccessorKind = prototype.ValueAccessorKind,
            NumericType = prototype.NumericType,
            TextTransform = CanTransformText(prototype.ValueKind, prototype.ValueAccessorKind) ? source.TextTransform : null,
            RowIndex = prototype.RowIndex,
            ColumnIndex = prototype.ColumnIndex,
            GridRowConditions = prototype.GridRowConditions,
            GridTargetColumnName = prototype.GridTargetColumnName,
            GridHeader = prototype.GridHeader,
            CapturedDisplayText = prototype.CapturedDisplayText,
            GridGroupPosition = prototype.GridGroupPosition,
            GridCapturedRowPosition = prototype.GridCapturedRowPosition,
            CanCaptureGridRowKey = prototype.CanCaptureGridRowKey,
            GridRowSourceMode = prototype.GridRowSourceMode,
            GridRowAnchorCheckpointId = null,
            StringValue = prototype.StringValue,
            BoolValue = prototype.BoolValue,
            DoubleValue = prototype.DoubleValue,
            DateValue = prototype.DateValue,
            DateExpression = prototype.ValueKind == RecorderValueKind.DateTime ? null : source.DateExpression,
            TimeValue = prototype.TimeValue,
            StringValues = prototype.StringValues,
            Warning = prototype.Warning,
            ValidationStatus = prototype.ValidationStatus,
            ValidationMessage = prototype.ValidationMessage,
            CanPersist = prototype.CanPersist,
            LastValidationAt = prototype.LastValidationAt,
            ReviewState = prototype.ReviewState,
            FailureCode = prototype.FailureCode,
            RuntimeValidationFindings = prototype.RuntimeValidationFindings,
            ValidationBeforeGraphError = prototype.ValidationBeforeGraphError
        };
    }

    private static bool TryResolveEditKind(RecordedStep step, out RecorderStepEditKind editKind)
    {
        if (step.ActionKind == RecordedActionKind.CallMethod)
        {
            editKind = default;
            return false;
        }

        if (step.ActionKind == RecordedActionKind.CaptureCheckpoint)
        {
            editKind = RecorderStepEditKind.Checkpoint;
            return true;
        }

        if (step.ActionKind == RecordedActionKind.AssertValue)
        {
            editKind = RecorderStepEditKind.Assertion;
            return true;
        }

        if (step.ActionKind == RecordedActionKind.CaptureCopiedValue)
        {
            editKind = RecorderStepEditKind.CopiedValue;
            return true;
        }

        if (step.DefinesGeneratedValue)
        {
            editKind = RecorderStepEditKind.GeneratedValue;
            return true;
        }

        var populatedKinds = 0;
        editKind = RecorderStepEditKind.Composite;
        if ((step.StringValue is not null || step.ItemValue is not null)
            && step.GeneratedValueId is null
            && step.InputCopiedValueId is null)
        {
            editKind = RecorderStepEditKind.Text;
            populatedKinds++;
        }

        if (step.DoubleValue.HasValue || step.SecondDoubleValue.HasValue)
        {
            editKind = RecorderStepEditKind.Number;
            populatedKinds++;
        }

        if (step.IntValue.HasValue)
        {
            editKind = RecorderStepEditKind.Integer;
            populatedKinds++;
        }

        if (step.BoolValue.HasValue || step.ActionKind == RecordedActionKind.WaitUntilExists)
        {
            editKind = RecorderStepEditKind.Boolean;
            populatedKinds++;
        }

        if (step.DateValue.HasValue || step.SecondDateValue.HasValue)
        {
            editKind = RecorderStepEditKind.Date;
            populatedKinds++;
        }

        if (step.TimeValue.HasValue)
        {
            editKind = RecorderStepEditKind.Time;
            populatedKinds++;
        }

        if (step.StringValues is not null)
        {
            editKind = RecorderStepEditKind.StringSet;
            populatedKinds++;
        }

        if (populatedKinds == 0)
        {
            if (step.GridRowConditions is { Count: > 0 })
            {
                editKind = RecorderStepEditKind.Composite;
                return true;
            }

            editKind = default;
            return false;
        }

        if (populatedKinds > 1)
        {
            editKind = RecorderStepEditKind.Composite;
        }

        return true;
    }
}
