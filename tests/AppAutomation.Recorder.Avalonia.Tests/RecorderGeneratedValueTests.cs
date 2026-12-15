using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia.UI;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using AppAutomation.Recorder.Avalonia.CodeGeneration;
using AppAutomation.Recorder.Avalonia.SourceScanning;
using System.Globalization;
using TUnit.Assertions.Enums;

namespace AppAutomation.Recorder.Avalonia.Tests;

[NotInParallel]
public sealed class RecorderGeneratedValueTests
{
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task GeneratedValue_CanBeReusedAndComparedByCheck(int kindValue)
    {
        var kind = (RecorderGeneratedValueKind)kindValue;
        var format = RecorderGeneratedValueFormats.Get(kind);
        var first = TextBox("PrimaryCode");
        var second = TextBox("ConfirmationCode");
        var root = new StackPanel { Children = { first, second } };
        using var session = CreateSession(root);
        RecorderGeneratedValueTargetSelection? generatedSelection = null;
        RecorderCheckTargetSelection? checkSelection = null;
        session.GeneratedValueTargetSelected += (_, eventArgs) => generatedSelection = eventArgs.Selection;
        session.CheckTargetSelected += (_, eventArgs) => checkSelection = eventArgs.Selection;
        session.Start();

        session.BeginGeneratedValueTargetSelection(kind: kind);
        session.SelectGeneratedValueTargetForTesting(first);
        session.ApplyGeneratedValue(generatedSelection!);
        var generatedValue = session.GeneratedValues.Single();

        using (Assert.Multiple())
        {
            await Assert.That(generatedSelection).IsNotNull();
            await Assert.That(generatedSelection!.DefinesGeneratedValue).IsTrue();
            await Assert.That(first.Text).IsNotEmpty();
            await Assert.That(generatedValue.Kind).IsEqualTo(kind);
            if (kind == RecorderGeneratedValueKind.Text)
                await Assert.That(first.Text).Matches("^Recorded_[0-9]{8}_[A-Za-z0-9]{6}_1$");
            await Assert.That(session.StepCount).IsEqualTo(1);
            await Assert.That(session.PersistableStepCount).IsEqualTo(1);
        }

        generatedSelection = null;
        session.BeginGeneratedValueTargetSelection(generatedValue.GeneratedValueId);
        session.SelectGeneratedValueTargetForTesting(second);
        session.ApplyGeneratedValue(generatedSelection!);

        session.BeginCheckTargetSelection();
        session.SelectCheckTargetForTesting(second);
        session.CaptureGeneratedValueAssertion(
            checkSelection!,
            generatedValue.GeneratedValueId,
            RecorderComparisonKind.Equal);
        session.CaptureGeneratedValueAssertion(
            checkSelection!,
            generatedValue.GeneratedValueId,
            RecorderComparisonKind.NotEqual);

        var preview = session.ExportPreview();
        using (Assert.Multiple())
        {
            await Assert.That(second.Text).IsEqualTo(first.Text);
            await Assert.That(session.GeneratedValues.Count).IsEqualTo(1);
            await Assert.That(CountOccurrences(preview, "RecordedValueGenerator.Start()")).IsEqualTo(1);
            await Assert.That(CountOccurrences(preview, $"recordedValues.{format.FactoryMethod}(1)")).IsEqualTo(1);
            await Assert.That(preview).Contains(
                $"Page.EnterText(static page => page.PrimaryCode, {generatedValue.VariableName});");
            await Assert.That(preview).Contains(
                $"Page.EnterText(static page => page.ConfirmationCode, {generatedValue.VariableName});");
            await Assert.That(preview).Contains(
                $"await Assert.That(Page.ConfirmationCode.Text).IsEqualTo({generatedValue.VariableName});");
            await Assert.That(preview).Contains(
                $"await Assert.That(Page.ConfirmationCode.Text).IsNotEqualTo({generatedValue.VariableName});");
            await Assert.That(session.StepJournal.All(static entry => entry.CanPersist)).IsTrue();
        }
        var replay = RecorderGeneratedSourceCompiler.CompileGeneratedValues(
            preview.Replace($"await Assert.That(Page.ConfirmationCode.Text).IsNotEqualTo({generatedValue.VariableName});", string.Empty, StringComparison.Ordinal));
        var firstReplay = await replay();
        var secondReplay = await replay();
        await Assert.That(firstReplay).IsNotEmpty();
        await Assert.That(secondReplay).IsNotEmpty();
        // Bounded numeric formats can coincide between independent series; that is not a replay failure.
        if (kind is RecorderGeneratedValueKind.Text or RecorderGeneratedValueKind.Email)
        {
            await Assert.That(firstReplay).IsNotEqualTo(secondReplay);
            await Assert.That(firstReplay).IsNotEqualTo(first.Text!);
        }
    }

    [Test]
    public async Task GeneratedValue_OrdinalIsCommittedOnAddAndNotReusedAfterRemoval()
    {
        var first = TextBox("FirstValue");
        var second = TextBox("SecondValue");
        var third = TextBox("ThirdValue");
        var root = new StackPanel { Children = { first, second, third } };
        using var session = CreateSession(root);
        RecorderGeneratedValueTargetSelection? selection = null;
        session.GeneratedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();

        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(first);
        var cancelledOrdinal = selection!.GeneratedValue.Ordinal;

        selection = null;
        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(first);
        session.ApplyGeneratedValue(selection!);
        var firstStepId = session.StepJournal.Single().StepId;

        selection = null;
        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(second);
        session.ApplyGeneratedValue(selection!);
        var removedOrdinal = selection!.GeneratedValue.Ordinal;
        var secondStepId = session.StepJournal[^1].StepId;
        session.RemoveStep(secondStepId);

        selection = null;
        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(third);
        session.ApplyGeneratedValue(selection!);

        using (Assert.Multiple())
        {
            await Assert.That(cancelledOrdinal).IsEqualTo(1);
            await Assert.That(first.Text).EndsWith("_1");
            await Assert.That(removedOrdinal).IsEqualTo(2);
            await Assert.That(third.Text).EndsWith("_3");
            await Assert.That(session.StepJournal.Any(entry => entry.StepId == firstStepId)).IsTrue();
            await Assert.That(session.GeneratedValues.Select(value => value.Ordinal)).IsEquivalentTo([1, 3]);
        }
    }

    [Test]
    [Arguments("ru-RU", "-428,70", "0,0005")]
    [Arguments("en-US", "-428.70", "0.0005")]
    public async Task GeneratedNumber_ReusesExactValueAcrossTargetsAndAfterEditing(string cultureName, string initialText, string editedText)
    {
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var spinner = NumericInput("GeneratedAmount", 1m);
            spinner.Minimum = -1000m;
            spinner.Maximum = 1000m;
            var first = TextBox("PrimaryCode");
            var second = TextBox("ConfirmationCode");
            using var session = CreateSession(new StackPanel { Children = { spinner, first, second } });
            RecorderGeneratedValueTargetSelection? selection = null;
            RecorderCheckTargetSelection? check = null;
            session.GeneratedValueTargetSelected += (_, e) => selection = e.Selection;
            session.CheckTargetSelected += (_, e) => check = e.Selection;
            session.Start();

            var options = RecordedNumberOptions.InRange(-428.7m, -428.7m, 2);
            await Assert.That(session.PreviewGeneratedNumber(options)).IsEqualTo(-428.7m);
            session.BeginGeneratedValueTargetSelection(kind: RecorderGeneratedValueKind.Number, numberOptions: options);
            session.SelectGeneratedValueTargetForTesting(spinner);
            await Assert.That(selection!.GeneratedValue.PreviewValue).IsEqualTo(initialText);
            session.ApplyGeneratedValue(selection);
            await Assert.That(spinner.Value).IsEqualTo(-428.7m);
            await Assert.That(session.StepCount).IsEqualTo(1);
            var definition = session.StepJournal.Single().StepId;
            await Assert.That(session.GeneratedValues.Count).IsEqualTo(1);
            var id = session.GeneratedValues.Single().GeneratedValueId;

            foreach (var target in new Control[] { first, second })
            {
                session.BeginGeneratedValueTargetSelection(id);
                session.SelectGeneratedValueTargetForTesting(target);
                session.ApplyGeneratedValue(selection!);
            }
            foreach (var target in new Control[] { spinner, second })
            {
                session.BeginCheckTargetSelection();
                session.SelectCheckTargetForTesting(target);
                session.CaptureGeneratedValueAssertion(check!, id);
            }

            await Assert.That(first.Text).IsEqualTo(initialText);
            await Assert.That(second.Text).IsEqualTo(initialText);
            await Assert.That(session.PersistableStepCount).IsEqualTo(5);
            var preview = session.ExportPreview();
            await Assert.That(CountOccurrences(preview, ".CreateNumber(")).IsEqualTo(1);
            await Assert.That(preview).Contains("Page.SetSpinnerValueExact(static page => page.GeneratedAmount, generatedNumber);");
            await Assert.That(preview).Contains("NumericDisplayValueReader.ReadSpinner(Page.GeneratedAmount)");
            await Assert.That(preview).Contains("IsEqualTo(RecordedValueGenerator.ToExactDouble(generatedNumber))");
            await Assert.That(preview).DoesNotContain($"\"{initialText}\"");

            await Assert.That(session.TryCreateStepEditDraft(definition, out var draft, out var editError))
                .IsTrue().Because(editError ?? "The generated number should be editable.");
            var edited = RecordedNumberOptions.InRange(0.0005m, 0.0005m, 4);
            var apply = session.ApplyStepEdit(draft! with { GeneratedNumberOptions = edited });
            await Assert.That(apply.Success).IsTrue().Because(apply.Message);
            await Assert.That(session.GeneratedValues.Single().GeneratedValueId).IsEqualTo(id);
            await Assert.That(session.GeneratedValues.Single().NumberOptions).IsEqualTo(edited);
            await Assert.That(spinner.Value).IsEqualTo(-428.7m);
            await Assert.That(first.Text).IsEqualTo(initialText);
            var replay = RecorderGeneratedSourceCompiler.CompileGeneratedValues(session.ExportPreview());
            await Assert.That(await replay()).IsEqualTo(editedText);

            var wide = RecordedNumberOptions.ByDigits(28);
            selection = null;
            session.BeginGeneratedValueTargetSelection(kind: RecorderGeneratedValueKind.Number, numberOptions: wide);
            session.SelectGeneratedValueTargetForTesting(spinner);
            await Assert.That(selection).IsNull();
            await Assert.That(session.StepCount).IsEqualTo(5);
            await Assert.That(spinner.Value).IsEqualTo(-428.7m);
            session.BeginGeneratedValueTargetSelection(kind: RecorderGeneratedValueKind.Number, numberOptions: wide);
            session.SelectGeneratedValueTargetForTesting(second);
            session.ApplyGeneratedValue(selection!);
            await Assert.That(second.Text).Matches("^[1-9][0-9]{27}$");
        }
        finally
        {
            CultureInfo.CurrentCulture = oldCulture;
        }
    }

    [Test]
    public async Task GeneratedNumber_EditHonorsTheRangeOfAReusingSpinner()
    {
        var textbox = TextBox("PrimaryCode");
        var spinner = NumericInput("GeneratedAmount", 1m);
        spinner.Minimum = 0m;
        spinner.Maximum = 10m;
        using var session = CreateSession(new StackPanel { Children = { textbox, spinner } });
        RecorderGeneratedValueTargetSelection? selection = null;
        session.GeneratedValueTargetSelected += (_, e) => selection = e.Selection;
        session.Start();
        var initial = RecordedNumberOptions.InRange(2m, 3m);
        session.BeginGeneratedValueTargetSelection(kind: RecorderGeneratedValueKind.Number, numberOptions: initial);
        session.SelectGeneratedValueTargetForTesting(textbox);
        session.ApplyGeneratedValue(selection!);
        var original = session.GeneratedValues.Single();
        var definition = session.StepJournal.Single().StepId;
        session.BeginGeneratedValueTargetSelection(original.GeneratedValueId);
        session.SelectGeneratedValueTargetForTesting(spinner);
        session.ApplyGeneratedValue(selection!);
        await Assert.That(session.PersistableStepCount).IsEqualTo(2);
        await Assert.That(session.TryCreateStepEditDraft(definition, out var draft, out _)).IsTrue();

        var outOfBounds = session.ApplyStepEdit(draft! with { GeneratedNumberOptions = RecordedNumberOptions.InRange(2m, 11m) });
        await Assert.That(outOfBounds.Success).IsFalse();
        await Assert.That(outOfBounds.Message).Contains("outside the numeric field");
        await Assert.That(session.GeneratedValues.Single().NumberOptions).IsEqualTo(initial);
        var inBounds = session.ApplyStepEdit(draft! with { GeneratedNumberOptions = RecordedNumberOptions.InRange(2m, 10m) });
        await Assert.That(inBounds.Success).IsTrue().Because(inBounds.Message);
        await Assert.That(session.PersistableStepCount).IsEqualTo(2);
    }

    [Test]
    public async Task GeneratedNumber_WaitComparesTransformedDecimalAsDecimal()
    {
        const decimal number = 1.25m;
        var valueText = number.ToString("F2", CultureInfo.CurrentCulture);
        var id = Guid.NewGuid();
        var definition = GeneratedEnterText("PrimaryCode", id, defines: true, ordinal: 1) with
        {
            GeneratedValueKind = RecorderGeneratedValueKind.Number,
            GeneratedNumberOptions = RecordedNumberOptions.InRange(number, number, 2),
            GeneratedNumberPreview = number,
            StringValue = valueText
        };
        var control = Descriptor("ConfirmationCode", UiControlType.TextBox);
        var target = new RecordedStep(RecordedActionKind.EnterText, control, StringValue: $"Amount: {valueText}", StepId: Guid.NewGuid());
        var wait = new RecordedStep(RecordedActionKind.AssertValue, control, StepId: Guid.NewGuid(),
            ValueKind: RecorderValueKind.Number, ValueAccessorKind: RecorderValueAccessorKind.NumericText,
            ComparisonKind: RecorderComparisonKind.Equal, ExpectedGeneratedValueId: id)
        {
            NumericType = RecorderNumericType.Decimal,
            WaitForValue = true,
            TextTransform = new TextValueTransform(":")
        };
        var reuse = GeneratedEnterText("ConfirmationCode", id, defines: false, ordinal: 1) with
        { GeneratedValueKind = RecorderGeneratedValueKind.Number, StringValue = valueText };
        var source = new AuthoringCodeGenerator(new AuthoringProjectScanner(), logger: null)
            .GeneratePreview([definition, target, wait, reuse]);

        await Assert.That(source).Contains("UiWait.Until(() => NumericText.ParseDecimal");
        await Assert.That(await RecorderGeneratedSourceCompiler.CompileGeneratedValues(source)()).IsEqualTo(valueText);
    }

    [Test]
    public async Task GeneratedValueGraph_RejectsForwardReferenceAndRemovalInvalidatesUse()
    {
        var generatedValueId = Guid.NewGuid();
        var definition = GeneratedEnterText("SourceValue", generatedValueId, defines: true, ordinal: 1);
        var use = GeneratedEnterText("TargetValue", generatedValueId, defines: false, ordinal: 1);
        var forward = RecorderScenarioGraphValidator.Validate([use, definition]);
        var duplicateOrdinal = RecorderScenarioGraphValidator.Validate(
            [definition, GeneratedEnterText("OtherValue", Guid.NewGuid(), defines: true, ordinal: 1)]);
        var unknownKind = RecorderScenarioGraphValidator.Validate([definition with { GeneratedValueKind = (RecorderGeneratedValueKind)999 }]);
        var removedKind = RecorderScenarioGraphValidator.Validate([definition with { GeneratedValueKind = (RecorderGeneratedValueKind)2 }]);
        var mismatchedKind = RecorderScenarioGraphValidator.Validate([definition, use with { GeneratedValueKind = RecorderGeneratedValueKind.Email }]);
        var invalidOrdinal = RecorderScenarioGraphValidator.Validate([definition with
        { GeneratedValueKind = RecorderGeneratedValueKind.OrganizationInn, GeneratedValueOrdinal = 100_001 }]);
        using var session = CreateSession(new StackPanel());
        session.AddRecordedStepForTesting(definition);
        session.AddRecordedStepForTesting(use);

        session.RemoveStep(session.StepJournal[0].StepId);

        using (Assert.Multiple())
        {
            await Assert.That(forward.Success).IsFalse();
            await Assert.That(forward.Error).Contains("missing or later generated value");
            await Assert.That(duplicateOrdinal.Success).IsFalse();
            await Assert.That(unknownKind.Success).IsFalse();
            await Assert.That(removedKind.Success).IsFalse();
            await Assert.That(mismatchedKind.Success).IsFalse();
            await Assert.That(invalidOrdinal.Success).IsFalse();
            await Assert.That(duplicateOrdinal.Error).Contains("ordinal '1' is defined more than once");
            await Assert.That(session.StepJournal.Single().CanPersist).IsFalse();
            await Assert.That(session.StepJournal.Single().StatusMessage)
                .Contains("missing or later generated value");
        }
    }

    [Test]
    public async Task GenerateValue_UsesConfiguredTextBoxProxyWithoutWarningComment()
    {
        var options = CreateOptions();
        options.ConfigureTextBoxProxy("CustomerEditor", "CustomerEditor_Input");
        var input = TextBox("CustomerEditor_Input");
        var logicalEditor = new Border { Child = input };
        AutomationProperties.SetAutomationId(logicalEditor, "CustomerEditor");
        var root = new StackPanel { Children = { logicalEditor } };
        using var session = CreateSession(root, options);
        RecorderGeneratedValueTargetSelection? selection = null;
        session.GeneratedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();

        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(input);
        session.ApplyGeneratedValue(selection!);

        var journal = session.StepJournal.Single();
        using (Assert.Multiple())
        {
            await Assert.That(selection!.ControlName).IsEqualTo("CustomerEditor");
            await Assert.That(journal.CanPersist).IsTrue();
            await Assert.That(journal.ValidationStatus).IsEqualTo(RecorderValidationStatus.Valid);
            await Assert.That(journal.Preview).Contains(
                "Page.EnterText(static page => page.CustomerEditor, generatedValue1);");
            await Assert.That(journal.Preview).DoesNotContain("CustomerEditor_Input");
            await Assert.That(journal.Preview).DoesNotContain("recorder warning");
        }
    }

    [Test]
    public async Task GenerateValue_InvalidTargetsProduceErrorsWithoutSteps()
    {
        var readOnly = TextBox("ReadOnlyValue");
        readOnly.IsReadOnly = true;
        var disabled = TextBox("DisabledValue");
        disabled.IsEnabled = false;
        var first = TextBox("FirstCandidate");
        var second = TextBox("SecondCandidate");
        var surface = new DockPanel();
        var root = new StackPanel { Children = { readOnly, disabled, first, second, surface } };
        using var session = CreateSession(root);
        session.Start();

        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(readOnly);
        var readOnlyError = session.LatestStatus;

        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(disabled);
        var disabledError = session.LatestStatus;

        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(surface, [surface]);
        var unsupportedError = session.LatestStatus;

        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(surface, [surface, first, second]);
        var ambiguousError = session.LatestStatus;

        using (Assert.Multiple())
        {
            await Assert.That(readOnlyError).Contains("enabled writable text field");
            await Assert.That(disabledError).Contains("enabled writable text field");
            await Assert.That(unsupportedError).Contains("Select a writable text field");
            await Assert.That(ambiguousError).Contains("more than one writable text field");
            await Assert.That(session.StepCount).IsEqualTo(0);
            await Assert.That(session.GeneratedValues).IsEmpty();
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    public async Task Overlay_OffersValueModesAndGeneratedCancelLeavesJournalUntouched(int kindValue)
    {
        var kind = (RecorderGeneratedValueKind)kindValue;
        var input = TextBox("GeneratedValueTarget");
        var root = new StackPanel { Children = { input } };
        using var session = CreateSession(root);
        session.Start();
        RecorderGeneratedValueTargetSelection? selection = null;
        session.GeneratedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        var overlay = new RecorderOverlay();
        overlay.Attach(session, new AppAutomationRecorderOptions());
        overlay.RefreshForTesting();
        var generateButton = overlay.FindControl<Button>("GenerateValueButton");
        var menu = overlay.CreateGeneratedValueMenuForTesting();
        var generate = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Generate value"));
        var copy = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Copy value"));
        await Assert.That(generate.Items.OfType<MenuItem>().Select(item => item.Header!.ToString()))
            .IsEquivalentTo(["Text", "Number", "INN", "Russian phone", "Email"], CollectionOrdering.Matching);
        var create = generate.Items.OfType<MenuItem>().Single(item => Equals(item.Header,
            RecorderGeneratedValueFormats.Get(kind).Label));

        if (kind == RecorderGeneratedValueKind.Number)
        {
            var config = overlay.CreateGeneratedNumberEditorForTesting();
            T Find<T>(Control parent, string id) where T : Control => parent.GetLogicalDescendants().OfType<T>()
                .Single(control => AutomationProperties.GetAutomationId(control) == id);
            var digits = Find<TextBox>(config, "RecorderNumberIntegerDigits");
            var next = Find<Button>(config, "RecorderNumberChooseField");
            digits.Text = "0";
            await Assert.That(next.IsEnabled).IsFalse();
            Find<ComboBox>(config, "RecorderNumberMode").SelectedIndex = 1;
            Find<TextBox>(config, "RecorderNumberMinimum").Text = "0";
            Find<TextBox>(config, "RecorderNumberStep").Text = "0";
            await Assert.That(next.IsEnabled).IsFalse();
            var zeroOnly = Find<CheckBox>(config, "RecorderNumberZeroOnly");
            zeroOnly.IsChecked = true;
            await Assert.That(next.IsEnabled).IsTrue();
            zeroOnly.IsChecked = false;
            await Assert.That(next.IsEnabled).IsFalse(); // Do not lose the old invalid step on toggling.
            Find<Button>(config, "RecorderNumberCancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Assert.That(session.IsGeneratedValueTargetSelectionActive).IsFalse();
            await Assert.That(session.StepCount).IsEqualTo(0);
            config = overlay.CreateGeneratedNumberEditorForTesting();
            Find<CheckBox>(config, "RecorderNumberZeroOnly").IsChecked = true;
            Find<ComboBox>(config, "RecorderNumberType").SelectedIndex = 1;
            Find<Button>(config, "RecorderNumberChooseField").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        else
        {
            create.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        session.SelectGeneratedValueTargetForTesting(input);
        var confirmation = overlay.CreateGeneratedValueConfirmationForTesting(selection!);
        await Assert.That(selection!.GeneratedValue.Kind).IsEqualTo(kind);
        if (kind == RecorderGeneratedValueKind.Number)
        {
            await Assert.That(selection.GeneratedValue.NumberOptions).IsEqualTo(RecordedNumberOptions.InRange(0m, 0m, 2));
            await Assert.That(selection.GeneratedValue.PreviewValue).IsEqualTo(0m.ToString("F2", CultureInfo.CurrentCulture));
        }
        confirmation.GetLogicalDescendants()
            .OfType<Button>()
            .Single(button => Equals(button.Content, "Cancel"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        using (Assert.Multiple())
        {
            await Assert.That(generateButton).IsNotNull();
            await Assert.That(generateButton!.IsEnabled).IsTrue();
            await Assert.That(generateButton.Content).IsEqualTo("Value");
            await Assert.That(copy.IsEnabled).IsTrue();
            await Assert.That(session.IsGeneratedValueTargetSelectionActive).IsFalse();
            await Assert.That(session.StepCount).IsEqualTo(0);
            await Assert.That(string.IsNullOrEmpty(input.Text)).IsTrue();
        }
        // Cancel must not carry the requested format into the next Text operation.
        session.BeginGeneratedValueTargetSelection();
        session.SelectGeneratedValueTargetForTesting(input);
        await Assert.That(selection!.GeneratedValue.Kind).IsEqualTo(RecorderGeneratedValueKind.Text);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    public async Task Autosave_GeneratedValueGraphCarriesRecoveryStateAndFinalSourceCompiles(int kindValue)
    {
        var kind = (RecorderGeneratedValueKind)kindValue;
        using var project = RecorderScenarioDestinationProject.Create(
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            RecorderScenarioDestinationSources.CompilableScenario);
        var context = project.CreateSaveContext("Generated value flow", "generated-value-draft");
        var generatedValueId = Guid.NewGuid();
        var steps = new[]
        {
            new RecordedStep(
                RecordedActionKind.EnterText,
                Descriptor("CustomerName", UiControlType.TextBox),
                StringValue: "Recorded_20260901_141502347_1",
                GeneratedValueId: generatedValueId,
                GeneratedValueVariableName: "generatedValue1",
                GeneratedValueOrdinal: 1,
                DefinesGeneratedValue: true) { GeneratedValueKind = kind },
            new RecordedStep(
                RecordedActionKind.AssertValue,
                Descriptor("CustomerName", UiControlType.TextBox),
                ValueKind: RecorderValueKind.Text,
                ValueAccessorKind: RecorderValueAccessorKind.Text,
                ComparisonKind: RecorderComparisonKind.Equal,
                ExpectedGeneratedValueId: generatedValueId),
            new RecordedStep(
                RecordedActionKind.AssertValue,
                Descriptor("CalculatedAmount", UiControlType.Spinner),
                ValueKind: RecorderValueKind.Number,
                ValueAccessorKind: RecorderValueAccessorKind.NumericValue,
                ComparisonKind: RecorderComparisonKind.Equal,
                NumericExpectedExpression: new RecorderNumericExpectedExpression(
                    RecorderArithmeticOperation.Add,
                    RecorderNumericOperand.FromControl(
                        Descriptor("AdjustmentAmount", UiControlType.Spinner),
                        RecorderValueAccessorKind.NumericValue),
                    RecorderNumericOperand.FromLiteral(1)))
        };

        if (kind == RecorderGeneratedValueKind.Number)
            steps[0] = steps[0] with
            {
                StringValue = "250.50",
                GeneratedNumberOptions = RecordedNumberOptions.InRange(250.50m, 250.50m, 2),
                GeneratedNumberPreview = 250.50m
            };

        if (kind == RecorderGeneratedValueKind.Text)
        {
            var legacyJson = System.Text.Json.JsonSerializer.Serialize(steps[0]);
            await Assert.That(legacyJson).Contains("\"GeneratedValueKind\":0");
            var legacyStep = System.Text.Json.JsonSerializer.Deserialize<RecordedStep>(
                legacyJson.Replace("\"GeneratedValueKind\":0,", string.Empty, StringComparison.Ordinal));
            await Assert.That(legacyStep!.GeneratedValueKind).IsEqualTo(RecorderGeneratedValueKind.Text);
        }
        var autosave = await project.AutosaveAsync(context, steps);
        var autosaveSource = await File.ReadAllTextAsync(autosave.ScenarioFilePath!);
        var customerName = TextBox("CustomerName");
        var additionalName = TextBox("AdditionalName");
        var calculatedAmount = NumericInput("CalculatedAmount", 4);
        var adjustmentAmount = NumericInput("AdjustmentAmount", 3);
        var root = new StackPanel
        {
            Children = { customerName, additionalName, calculatedAmount, adjustmentAmount }
        };
        var options = RecorderScenarioDestinationProject.CreateInteractiveOptions(
            project.RootPath,
            scenarioName: "Generated value flow");
        using var restoredSession = CreateSession(root, options);
        restoredSession.ScenarioDiscoveryTaskForTesting.GetAwaiter().GetResult();
        var scenarioSelection = (IRecorderScenarioSelectionDetails)restoredSession;
        var destination = scenarioSelection.ScenarioDestinations.Single();
        scenarioSelection.TrySelectScenarioDestination(destination);
        await Assert.That(scenarioSelection.TryResetScenarioTarget()).IsTrue();
        scenarioSelection.TrySelectScenarioDestination(destination);
        scenarioSelection.TrySetScenarioName("Generated value flow");

        var restored = await scenarioSelection.RestoreAutosaveAsync();
        RecorderGeneratedValueTargetSelection? generatedSelection = null;
        restoredSession.GeneratedValueTargetSelected += (_, eventArgs) => generatedSelection = eventArgs.Selection;
        restoredSession.Start();
        restoredSession.BeginGeneratedValueTargetSelection();
        restoredSession.SelectGeneratedValueTargetForTesting(additionalName);
        restoredSession.ApplyGeneratedValue(generatedSelection!);
        restoredSession.Stop();

        var save = await restoredSession.SaveAsync();
        var source = await File.ReadAllTextAsync(save.ScenarioFilePath!);
        var compileErrors = RecorderGeneratedSourceCompiler.Compile(project.RootPath);

        using (Assert.Multiple())
        {
            await Assert.That(restored).IsTrue();
            await Assert.That(restoredSession.GeneratedValues[0].Kind).IsEqualTo(kind);
            await Assert.That(restoredSession.StepCount).IsEqualTo(4);
            await Assert.That(restoredSession.GeneratedValues.Select(value => value.Ordinal))
                .IsEquivalentTo([1, 2]);
            await Assert.That(generatedSelection!.GeneratedValue.Ordinal).IsEqualTo(2);
            await Assert.That(save.Success).IsTrue();
            await Assert.That(autosaveSource)
                .Contains("// AppAutomation recorder autosave state: ");
            await Assert.That(source).Contains("var recordedValues = RecordedValueGenerator.Start();");
            if (kind == RecorderGeneratedValueKind.Number)
            {
                await Assert.That(restoredSession.GeneratedValues[0].NumberOptions).IsEqualTo(steps[0].GeneratedNumberOptions);
                await Assert.That(restoredSession.GeneratedValues[0].NumberPreview).IsEqualTo(250.50m);
                await Assert.That(source).Contains("var generatedValue1 = recordedValues.CreateNumber(1, RecordedNumberOptions.InRange(");
                await Assert.That(source).Contains("IsEqualTo(generatedValue1.ToString(\"F2\",");
            }
            else
            {
                await Assert.That(source).Contains($"var generatedValue1 = recordedValues.{RecorderGeneratedValueFormats.Get(kind).FactoryMethod}(1);");
                await Assert.That(source).Contains("IsEqualTo(generatedValue1)");
            }
            await Assert.That(source).Contains("var generatedValue2 = recordedValues.Create(2);");
            await Assert.That(source)
                .Contains("Page.CalculatedAmount.Value).IsEqualTo(Page.AdjustmentAmount.Value + 1)");
            await Assert.That(source).DoesNotContain("Recorded_20260901_141502347_1");
            await Assert.That(compileErrors).IsEmpty();
        }
    }

    private static TextBox TextBox(string automationId)
    {
        var textBox = new TextBox();
        AutomationProperties.SetAutomationId(textBox, automationId);
        return textBox;
    }

    private static NumericUpDown NumericInput(string automationId, decimal value)
    {
        var input = new NumericUpDown { Value = value };
        AutomationProperties.SetAutomationId(input, automationId);
        return input;
    }

    private static RecorderSession CreateSession(Control root, AppAutomationRecorderOptions? options = null)
    {
        return new RecorderSession(
            RecorderTestWindow.CreateStub(),
            options ?? CreateOptions(),
            validationRootProvider: () => root,
            attachWindowHandlers: false);
    }

    private static AppAutomationRecorderOptions CreateOptions() => new()
    {
        Validation = new RecorderValidationOptions
        {
            ValidateSelectors = true,
            ValidateRuntimeTargets = false,
            CaptureInvalidSteps = true
        }
    };

    private static RecordedControlDescriptor Descriptor(string automationId, UiControlType type) =>
        new(
            automationId,
            type,
            automationId,
            UiLocatorKind.AutomationId,
            FallbackToName: false,
            AvaloniaTypeName: type.ToString(),
            Warning: null);

    private static RecordedStep GeneratedEnterText(
        string automationId,
        Guid generatedValueId,
        bool defines,
        int ordinal) =>
        new(
            RecordedActionKind.EnterText,
            Descriptor(automationId, UiControlType.TextBox),
            StringValue: "Recorded_20260901_141502347_1",
            GeneratedValueId: generatedValueId,
            GeneratedValueVariableName: "generatedValue1",
            GeneratedValueOrdinal: ordinal,
            DefinesGeneratedValue: defines,
            StepId: Guid.NewGuid());

    private static int CountOccurrences(string source, string value) =>
        source.Split(value, StringSplitOptions.None).Length - 1;
}
