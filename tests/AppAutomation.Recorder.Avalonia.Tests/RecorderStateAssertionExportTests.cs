using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia.CodeGeneration;
using AppAutomation.Recorder.Avalonia.SourceScanning;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Recorder.Avalonia.Tests;

[NotInParallel]
public sealed class RecorderStateAssertionExportTests
{
    [Test]
    public async Task WaitUntilExistsPreservesFalseAndLegacyDefaultsAcrossSaveAndRestore()
    {
        using var project = RecorderScenarioDestinationProject.Create(
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            RecorderScenarioDestinationSources.CompilableScenario);
        var context = project.CreateSaveContext("Wait for element", "exists");
        var options = Options(project);
        var control = Control("SaveButton", UiControlType.Button, "StateSave");
        var legacy = new RecordedStep(RecordedActionKind.WaitUntilExists, control, StepId: Guid.NewGuid());
        var absent = legacy with { StepId = Guid.NewGuid(), BoolValue = false };
        var generator = project.Generator;
        var window = RecorderTestWindow.CreateStub();
        var savedDraft = await generator.AutosaveAsync(window, options, [legacy, absent], null, context);
        await Assert.That(savedDraft.Success).IsTrue().Because(savedDraft.Message);
        var restored = await generator.RestoreAutosaveAsync(window, options, null, context);
        await Assert.That(restored.Success).IsTrue().Because(restored.Message);
        await Assert.That(restored.Steps.Last().StepId).IsEqualTo(absent.StepId);
        await Assert.That(restored.Steps.Last().BoolValue).IsEqualTo(false);
        const string expected = """
            Page.WaitUntilExists(static page => page.SaveButton);
            Page.WaitUntilExists(static page => page.SaveButton, false);
            """;
        await Assert.That(generator.GeneratePreview(restored.Steps)).IsEqualTo(expected.ReplaceLineEndings());
        var saved = await generator.SaveAsync(window, options, restored.Steps, null, context);
        await Assert.That(saved.Success).IsTrue().Because(saved.Message);
        var source = await File.ReadAllTextAsync(saved.ScenarioFilePath!);
        await Assert.That(source).Contains(expected.ReplaceLineEndings(Environment.NewLine + "        "));
        await Assert.That(RecorderGeneratedSourceCompiler.Compile(project.RootPath)).IsEmpty();
    }

    [Test]
    public async Task SaveAndRestoreEmitOnlyTheRequestedObservations()
    {
        using var project = RecorderScenarioDestinationProject.Create(
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            RecorderScenarioDestinationSources.CompilableScenario);
        var context = project.CreateSaveContext("State checks", "state-checks");
        var options = Options(project);
        RecordedStep[] steps =
        [
            Visible(Control("SaveButton", UiControlType.Button, "StateSave"), false, wait: true),
            Visible(Control("Editor", UiControlType.TextBox, "StateInput"), true),
            Visible(Control("Panel", UiControlType.AutomationElement, "StatePanel"), true, wait: true),
            Visible(Table, true, wait: true) with { GridTargetColumnName = "Volume" },
            Visible(Control("OtherTable", UiControlType.Grid, "ComparisonGrid"), false) with { GridTargetColumnName = "Volume" },
            Cell("east", "Unit", true),
            Cell("east", "Volume", false, wait: true),
            Cell("west", "Unit", false),
            Cell("west", "Volume", true, wait: true)
        ];
        const string expected = """
            Page.WaitUntilIsVisible(static page => page.SaveButton, false);
            await Assert.That(Page.ReadIsVisible(static page => page.Editor)).IsEqualTo(true);
            Page.WaitUntilIsVisible(static page => page.Panel, true);
            Page.WaitUntilIsVisible(static page => page.Table, "Volume", true);
            await Assert.That(Page.ReadIsVisible(static page => page.OtherTable, "Volume")).IsEqualTo(false);
            await Assert.That(Page.ReadIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "east").AndCell("Code", "A"), "Unit")).IsEqualTo(true);
            Page.WaitUntilIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "east").AndCell("Code", "A"), "Volume", false);
            await Assert.That(Page.ReadIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "west").AndCell("Code", "A"), "Unit")).IsEqualTo(false);
            Page.WaitUntilIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "west").AndCell("Code", "A"), "Volume", true);
            """;

        var window = RecorderTestWindow.CreateStub();
        var generator = project.Generator;
        var validator = new RecorderCommandRuntimeValidator(options);
        foreach (var step in steps)
        {
            var result = validator.Validate(step);
            await Assert.That(result.CanPersist).IsTrue().Because(result.ValidationMessage ?? string.Empty);
            await Assert.That(result.RuntimeValidationFindings!.Select(static finding => finding.Target))
                .IsEquivalentTo([RecorderRuntimeValidationTarget.Headless, RecorderRuntimeValidationTarget.FlaUI]);
        }
        await Assert.That(generator.GeneratePreview(steps)).IsEqualTo(expected.ReplaceLineEndings());
        var autosave = await generator.AutosaveAsync(window, options, steps, null, context);
        await Assert.That(autosave.Success).IsTrue().Because(autosave.Message);
        var restored = await generator.RestoreAutosaveAsync(window, options, null, context);
        await Assert.That(restored.Success).IsTrue().Because(restored.Message);
        await Assert.That(generator.GeneratePreview(restored.Steps)).IsEqualTo(expected.ReplaceLineEndings());
        var saved = await generator.SaveAsync(window, options, restored.Steps, null, context);
        await Assert.That(saved.Success).IsTrue().Because(saved.Message);
        var source = await File.ReadAllTextAsync(saved.ScenarioFilePath!);
        await Assert.That(source).Contains(expected.ReplaceLineEndings(Environment.NewLine + "        "));
        await Assert.That(RecorderGeneratedSourceCompiler.Compile(project.RootPath)).IsEmpty();
    }

    [Test]
    public async Task GridPropertyCannotBeSilentlyRenamedAndWaitOnlyScenarioStaysSynchronous()
    {
        using var project = RecorderScenarioDestinationProject.Create(
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            RecorderScenarioDestinationSources.CompilableScenario,
            new RecorderSourceFile("Existing.cs", """
                using AppAutomation.Abstractions;
                namespace Sample.Authoring.Pages;
                [UiControl("AnotherTable", UiControlType.Grid, "PresentationGrid")]
                [UiControl("SaveButton", UiControlType.Button, "StateSave")]
                public sealed partial class MainWindowPage { }
                """));
        var options = Options(project);
        var context = project.CreateSaveContext("Wait for state", "wait-only");
        var window = RecorderTestWindow.CreateStub();
        var captured = Visible(Table with { ProposedPropertyName = "PresentationGrid" }, false, wait: true)
            with { GridTargetColumnName = "Volume" };
        var column = RecorderStateAssertion.BindGridProperty(captured, options.GridAutomation);
        await Assert.That(column.Control.ProposedPropertyName).IsEqualTo("Table");
        var conflict = await project.Generator.SaveAsync(window, options, [column], null, context);
        await Assert.That(conflict.Success).IsFalse();
        await Assert.That(conflict.Message).Contains("AnotherTable");

        var wait = Visible(Control("StateSave", UiControlType.AutomationElement, "StateSave"), false, wait: true);
        var saved = await project.Generator.SaveAsync(window, options, [wait], null, context);
        await Assert.That(saved.Success).IsTrue().Because(saved.Message);
        var source = await File.ReadAllTextAsync(saved.ScenarioFilePath!);
        await Assert.That(source).Contains("public void WaitForState_");
        await Assert.That(source).Contains("Page.WaitUntilIsVisible(static page => page.SaveButton, false);");
        await Assert.That(source).DoesNotContain("Assert.That(");
    }

    [Test]
    public async Task CellUsesAllBoundKeyPartsAndDoesNotSubstituteMissingOrChangedSources()
    {
        var area = new RecordedStep(RecordedActionKind.CaptureCheckpoint, Control("Area", UiControlType.TextBox, "Area"),
            StepId: Guid.NewGuid(), CheckpointId: Guid.NewGuid(), CheckpointVariableName: "area",
            StringValue: "recorded-area", ValueKind: RecorderValueKind.Text, ValueAccessorKind: RecorderValueAccessorKind.Text);
        var code = new RecordedStep(RecordedActionKind.EnterText, Control("Code", UiControlType.TextBox, "Code"),
            StepId: Guid.NewGuid(), GeneratedValueId: Guid.NewGuid(), GeneratedValueVariableName: "code",
            StringValue: "recorded-code", GeneratedValueOrdinal: 1, DefinesGeneratedValue: true);
        var first = new RecordedGridRowCondition("Area", area.StringValue!)
            { ValueReference = new(RecorderGridRowValueSourceKind.Checkpoint, area.CheckpointId!.Value) };
        var second = new RecordedGridRowCondition("Code", code.StringValue!)
            { ValueReference = new(RecorderGridRowValueSourceKind.GeneratedValue, code.GeneratedValueId!.Value) };
        var check = Cell("unused", "Unit", true) with { GridRowConditions = [first, second] };
        var generator = new AuthoringCodeGenerator(new AuthoringProjectScanner(), logger: null);
        var preview = generator.GeneratePreviewForStep(check, [area, code, check]);
        await Assert.That(preview).IsEqualTo(
            """await Assert.That(Page.ReadIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", area).AndCell("Code", code), "Unit")).IsEqualTo(true);""");
        var copied = new RecordedStep(RecordedActionKind.CaptureCopiedValue, code.Control, StepId: Guid.NewGuid(),
            CopiedValueId: Guid.NewGuid(), CopiedValueVariableName: "copiedCode", StringValue: code.StringValue,
            ValueKind: RecorderValueKind.Text, ValueAccessorKind: RecorderValueAccessorKind.Text);
        var mixed = check with
        {
            GridRowConditions =
            [
                new("Area", "east") { IsFixedValue = true },
                second with { ValueReference = new(RecorderGridRowValueSourceKind.CopiedValue, copied.CopiedValueId!.Value) }
            ]
        };
        await Assert.That(generator.GeneratePreviewForStep(mixed, [copied, mixed])).Contains(
            """GridRowSelector.ByCell("Area", "east").AndCell("Code", copiedCode)""");

        RecordedStep[][] broken =
        [
            [area, check],
            [area, check, code],
            [area, code with { IsIgnored = true }, check],
            [area with { StringValue = "different" }, code, check],
            [area, code, check with { GridRowConditions = [first, second with { ValueReference = null }] }],
            [area, code, check with { GridRowConditions = [first, second with { IsFixedValue = true }] }]
        ];
        foreach (var scenario in broken)
        {
            var validation = RecorderScenarioGraphValidator.Validate(scenario);
            await Assert.That(validation.StepErrors.ContainsKey(check.StepId)).IsTrue();
            await Assert.That(generator.GeneratePreview(scenario)).DoesNotContain("Page.ReadIsReadOnly");
        }
    }

    [Test]
    public async Task ObjectKeyRequiresItsOwnExplicitPriorRowAndNeverEmitsAnotherCapture()
    {
        var key = new RecordedGridRowCondition("RowKey", "recording-session-key") { IsObjectKey = true };
        var anchor = new RecordedStep(RecordedActionKind.CaptureCheckpoint, Table, StepId: Guid.NewGuid(),
            CheckpointId: Guid.NewGuid(), CheckpointVariableName: "unit", ValueKind: RecorderValueKind.GridCellText,
            ValueAccessorKind: RecorderValueAccessorKind.GridCellText)
        {
            GridRowConditions = [key], GridTargetColumnName = "Unit", GridCapturedRowPosition = 3,
            GridRowSourceMode = RecorderGridRowSourceMode.CurrentTableRow, CanCaptureGridRowKey = true
        };
        var check = Cell("unused", "Volume", false, wait: true) with
        {
            GridRowAnchorCheckpointId = anchor.CheckpointId, GridRowConditions = [key]
        };
        var generator = new AuthoringCodeGenerator(new AuthoringProjectScanner(), logger: null);
        var preview = generator.GeneratePreview([anchor, check]);
        await Assert.That(preview).DoesNotContain(key.Value);
        await Assert.That(preview).DoesNotContain("CaptureFirst");
        await Assert.That(generator.GeneratePreviewForStep(check, [anchor, check])).IsEqualTo(
            """Page.WaitUntilIsReadOnly(static page => page.Table, gridRow, "Volume", false);""");
        var ignored = generator.CreateStepPreviewRenderer([])(check with { IsIgnored = true });
        await Assert.That(ignored).Contains("table-row checkpoint");
        await Assert.That(ignored).DoesNotContain(key.Value);

        var other = anchor with { StepId = Guid.NewGuid(), CheckpointId = Guid.NewGuid() };
        RecordedStep[][] invalid =
        [
            [check],
            [check, anchor],
            [other, check],
            [other, anchor with { IsIgnored = true }, check],
            [anchor, check with { GridRowAnchorCheckpointId = null }],
            [anchor, check with { GridRowConditions = [key with { Value = "other" }] }],
            [anchor, check with { Control = Table with { LocatorValue = "OtherGrid" } }]
        ];
        foreach (var steps in invalid)
            await Assert.That(RecorderScenarioGraphValidator.Validate(steps).StepErrors.ContainsKey(check.StepId)).IsTrue();
    }

    [Test]
    public async Task MissingBooleanMixedAndIncompleteAddressesAreRejectedOnBothTargets()
    {
        var validator = new RecorderCommandRuntimeValidator(new() { GridAutomation = Grids() });
        var cell = Cell("east", "Unit", false);
        var column = Visible(Table, false) with { GridTargetColumnName = "Volume" };
        RecordedStep[] malformed =
        [
            column with { BoolValue = null },
            column with { HasExpectedLiteral = false },
            column with { ComparisonKind = RecorderComparisonKind.NotEqual },
            column with { GridRowConditions = cell.GridRowConditions },
            column with { GridHeader = GridHeaderSelector.Column("Volume") },
            column with { GridTargetColumnName = "Unknown" },
            column with { Control = Control("Save", UiControlType.Button, "Save") },
            cell with { GridTargetColumnName = null },
            cell with { GridRowConditions = [cell.GridRowConditions![0]] },
            cell with { GridRowConditions = [cell.GridRowConditions![0], cell.GridRowConditions[0]] },
            cell with { RowIndex = 0 },
            cell with { CanCaptureGridRowKey = true, GridRowSourceMode = RecorderGridRowSourceMode.AnyAvailableRow }
        ];
        foreach (var step in malformed)
        {
            var validation = validator.Validate(step);
            await Assert.That(validation.CanPersist).IsFalse();
            await Assert.That(validation.RuntimeValidationFindings!.Where(static finding => finding.BlocksTarget)
                .Select(static finding => finding.Target))
                .IsEquivalentTo([RecorderRuntimeValidationTarget.Headless, RecorderRuntimeValidationTarget.FlaUI]);
        }
    }

    private static RecordedControlDescriptor Table => Control("Table", UiControlType.Grid, "PresentationGrid");

    private static AppAutomationRecorderOptions Options(RecorderScenarioDestinationProject project) => new()
    {
        AuthoringProjectDirectory = project.RootPath,
        PageNamespace = project.Options.PageNamespace,
        PageClassName = project.Options.PageClassName,
        ScenarioSelection = project.Options.ScenarioSelection,
        GridAutomation = Grids()
    };

    private static GridAutomationCatalog Grids() => new GridAutomationCatalog()
        .Add(GridAutomationDefinition.ByAutomationIds("Table", "PresentationGrid", "PresentationGrid")
            .WithColumns(GridColumnDefinition.Auto("Area"), GridColumnDefinition.Auto("Code"),
                GridColumnDefinition.Auto("Unit"), GridColumnDefinition.Auto("Volume"))
            .IdentifyRowsBy("Area", "Code"))
        .Add(GridAutomationDefinition.ByAutomationIds("OtherTable", "ComparisonGrid", "ComparisonGrid")
            .WithColumns(GridColumnDefinition.Auto("Unit"), GridColumnDefinition.Auto("Volume")));

    private static RecordedControlDescriptor Control(string name, UiControlType type, string locator) =>
        new(name, type, locator, UiLocatorKind.AutomationId, false, type.ToString(), null);

    private static RecordedStep Visible(RecordedControlDescriptor target, bool value, bool wait = false) =>
        new(RecordedActionKind.AssertValue, target, BoolValue: value, StepId: Guid.NewGuid(),
            ValueKind: RecorderValueKind.Boolean, ValueAccessorKind: RecorderValueAccessorKind.IsVisible,
            ComparisonKind: RecorderComparisonKind.Equal, HasExpectedLiteral: true) { WaitForValue = wait };

    private static RecordedStep Cell(string area, string column, bool value, bool wait = false) =>
        Visible(Table, value, wait) with
        {
            ValueAccessorKind = RecorderValueAccessorKind.IsReadOnly,
            GridTargetColumnName = column,
            GridRowConditions = [new("Area", area) { IsFixedValue = true }, new("Code", "A") { IsFixedValue = true }]
        };
}
