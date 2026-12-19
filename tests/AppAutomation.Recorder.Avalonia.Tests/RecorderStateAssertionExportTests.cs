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
        ];
        const string expected = """
            Page.WaitUntilIsVisible(static page => page.SaveButton, false);
            await Assert.That(Page.ReadIsVisible(static page => page.Editor)).IsEqualTo(true);
            Page.WaitUntilIsVisible(static page => page.Panel, true);
            Page.WaitUntilIsVisible(static page => page.Table, "Volume", true);
            await Assert.That(Page.ReadIsVisible(static page => page.OtherTable, "Volume")).IsEqualTo(false);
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
    public async Task MissingBooleanMixedAndIncompleteAddressesAreRejectedOnBothTargets()
    {
        var validator = new RecorderCommandRuntimeValidator(new() { GridAutomation = Grids() });
        var column = Visible(Table, false) with { GridTargetColumnName = "Volume" };
        RecordedStep[] malformed =
        [
            column with { BoolValue = null },
            column with { HasExpectedLiteral = false },
            column with { ComparisonKind = RecorderComparisonKind.NotEqual },
            column with { GridRowConditions = [new("Area", "east")] },
            column with { GridHeader = GridHeaderSelector.Column("Volume") },
            column with { GridTargetColumnName = "Unknown" },
            column with { Control = Control("Save", UiControlType.Button, "Save") },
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
}
