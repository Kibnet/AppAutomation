using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation;
using AppAutomation.Avalonia.Headless.Session;
using AppAutomation.Recorder.Avalonia;
using AppAutomation.Recorder.Avalonia.UI;
using AppAutomation.TUnit;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;
using DotnetDebug.AppAutomation.TestHost;
using DotnetDebug.AppAutomation.Configuration;
using DotnetDebug.Avalonia;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.Avalonia.Headless.Tests.Tests.UIAutomationTests;

[InheritsTests]
public sealed class MainWindowHeadlessRuntimeTests : MainWindowScenariosBase<MainWindowHeadlessRuntimeTests.HeadlessRuntimeSession>
{
    [Test]
    [NotInParallel("DesktopUi")]
    public async Task CaptureScreenshot_AfterNavigation_ShowsCurrentTab()
    {
        Page.SelectTabItem(static page => page.ArmDesktopTabItem);
        var path = Session.Inner.CaptureScreenshot(Path.Combine(
            AppContext.BaseDirectory,
            "artifacts", "headless-screenshots", Guid.NewGuid().ToString("N"), "arm-desktop.png"));
        using var bitmap = new global::Avalonia.Media.Imaging.Bitmap(path);
        await TUnit.Assertions.Assert.That(bitmap.PixelSize.Width > 200).IsTrue();
        Console.WriteLine($"Headless screenshot after navigation: {path}");
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task IntentionalFailure_CapturesScreenshotOnlyInFailureSmoke()
    {
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_SCREENSHOT_FAILURE_SMOKE") != "1")
        {
            return;
        }

        await TUnit.Assertions.Assert.That("actual-state").IsEqualTo("expected-state");
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task WaitUntilExists_RecorderMenuSavesOnlyTheSelectedWait()
    {
        var directory = Directory.CreateTempSubdirectory("appautomation-exists-");
        await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Capture.cs"), """
            using AppAutomation.Abstractions;
            namespace RecordedExistence;
            public partial class MainWindowPage(IUiControlResolver resolver) : UiPage(resolver) { }
            public partial class Scenarios
            {
                private const string DesktopUiConstraint = "DesktopUi";
                private MainWindowPage Page => throw new System.NotImplementedException();
            }
            """);
        RunDelayedStatusScenario_WithWaitUntilExists();
        var capture = await HeadlessRuntime.Session.Dispatch(async () =>
        {
            var window = Session.Inner.MainWindow;
            var label = window.GetVisualDescendants().OfType<Label>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "DelayedStatusLabel");
            var options = new AppAutomationRecorderOptions
            {
                ShowOverlay = false, AuthoringProjectDirectory = directory.FullName,
                ScenarioNamespace = "RecordedExistence", ScenarioClassName = "Scenarios",
                PageNamespace = "RecordedExistence", PageClassName = "MainWindowPage"
            };
            using var recorder = new RecorderSession(window, options);
            var overlay = new RecorderOverlay();
            overlay.Attach(recorder, options);
            var view = new Window { Width = 1024, Height = 700, Content = overlay };
            try
            {
                view.Show();
                recorder.Start();
                recorder.BeginCheckTargetSelection();
                static void Click(Window root, Control target)
                {
                    var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root)
                        ?? throw new InvalidOperationException("The selected control is not attached.");
                    root.MouseMove(point);
                    root.MouseDown(point, MouseButton.Left);
                    root.MouseUp(point, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                }
                Click(window, label);
                void Frame(string name)
                {
                    Dispatcher.UIThread.RunJobs();
                    view.UpdateLayout();
                    using var frame = view.CaptureRenderedFrame();
                    frame?.Save(Path.Combine(directory.FullName, name + ".png"));
                }
                Frame("menu");
                var menu = view.GetVisualDescendants().OfType<MenuItem>().Single(m => Equals(m.Header, "Exists…"));
                Click(view, menu);
                Frame("editor");
                var expected = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "RecorderStateExpectedValue");
                expected.SelectedItem = false;
                Frame("false");
                Click(view, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RecorderStateAdd"));
                recorder.Stop();
                await UiWait.UntilAsync(() => recorder.IsBusy, static busy => !busy);
                Frame("preview");
                var save = await recorder.SaveAsync();
                return (save, step: recorder.StepJournal.Single());
            }
            finally { view.Close(); }
        }, CancellationToken.None);
        await Assert.That(capture.save.Success).IsTrue().Because(capture.save.Message);
        var source = await File.ReadAllTextAsync(capture.save.ScenarioFilePath!);
        const string expected = "Page.WaitUntilExists(static page => page.DelayedStatusLabel, false);";
        await Assert.That(capture.step.Preview.Trim()).IsEqualTo(expected);
        await Assert.That(source.Split("Page.WaitUntilExists(").Length).IsEqualTo(2);
        await Assert.That(source).Contains(expected);
        Console.WriteLine($"Recorder artifacts: {directory.FullName}");
        // Compile the actual saved method against the same page used in both runtime suites.
        // Only the test host (Page + parallelization key) is supplied here.
        var host = """
            namespace RecordedExistence;
            public partial class Scenarios(DotnetDebug.AppAutomation.Authoring.Pages.MainWindowPage Page)
            {
                private const string DesktopUiConstraint = "DesktopUi";
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("RecordedExistenceReplay",
            [CSharpSyntaxTree.ParseText(host), CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        await Assert.That(emitted.Success).IsTrue().Because(string.Join(Environment.NewLine, emitted.Diagnostics));
        var type = System.Reflection.Assembly.Load(image.ToArray()).GetType("RecordedExistence.Scenarios")!;
        var scenario = Activator.CreateInstance(type, Page);
        var method = type.GetMethods().Single(m => m.IsDefined(typeof(TestAttribute), inherit: false));
        Page.ClickButton(p => p.ShowDelayedStatusButton);
        method.Invoke(scenario, null);
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task RecorderMethodFindsInheritedHelperAndReusesOpenPage()
    {
        var directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "DotnetDebug.AppAutomation.Authoring"));
        var initial = Page.HistoryList.Items.Count;
        var preview = HeadlessRuntime.Dispatch(() =>
        {
            var window = Session.Inner.MainWindow;
            using var recorder = new RecorderSession(window, new AppAutomationRecorderOptions
            {
                ShowOverlay = false, AuthoringProjectDirectory = directory,
                ScenarioName = "TryLiveMethod", ScenarioClassName = "MainWindowScenariosBase",
                ScenarioNamespace = "DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests",
                PageNamespace = "DotnetDebug.AppAutomation.Authoring.Pages", PageClassName = "MainWindowPage"
            });
            var catalog = recorder.ReadMethodChoicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            var choice = catalog.Choices.SingleOrDefault(item => item.Name == nameof(CalculateExample))
                ?? throw new InvalidOperationException(catalog.Error ?? catalog.ReferenceWarning ?? "Missing helper.");
            if (!recorder.TryAppendMethodCall(recorder.MethodCallTarget, choice, out var error))
                throw new InvalidOperationException(error);
            return (Code: recorder.ExportPreview(), choice.Reference);
        });
        await Assert.That(preview.Reference.ScenarioType).IsEqualTo(typeof(MainWindowScenariosBase<>).FullName);
        await Assert.That(preview.Reference.DeclaringType).IsEqualTo(
            "global::DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests.MainWindowScenariosBase<TSession>");
        await Assert.That(preview.Code.Trim()).IsEqualTo("CalculateExample();");
        await Assert.That(Page.HistoryList.Items.Count).IsEqualTo(initial);

        var scenario = new MainWindowHeadlessRuntimeTests();
        await scenario.WithBorrowedPageAsync(Session, Page, () =>
        {
            scenario.CalculateExample();
            return Task.CompletedTask;
        });
        await Assert.That(() => scenario.Page).Throws<InvalidOperationException>();
        await Assert.That(Page.HistoryList.Items.Count).IsEqualTo(initial + 1);
        await Assert.That(Page.ResultText.Text).IsEqualTo("GCD = 6");
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task RecorderCheck_RemembersReadOnlyServerSearchGridCell()
    {
        var row = GridRowSelector.ByCell("Key", "ARM-01");
        Page.SelectTabItem(static page => page.DataGridTabItem);
        Page.SelectGridRow(static page => page.ArmComplexDataGridControl, row);
        Page.ClickButton(static page => page.SaveArmGridProductButton);

        var result = HeadlessRuntime.Dispatch(() =>
        {
            var window = Session.Inner.MainWindow;
            var productEditor = window.GetVisualDescendants()
                .OfType<ServerSearchComboBox>()
                .Single(control =>
                    string.Equals(
                        AutomationProperties.GetAutomationId(control),
                        "ArmGridProductEditor",
                        StringComparison.Ordinal)
                    && control.DataContext is ArmDesktopGridRowViewModel { Key: "ARM-01" });
            var center = productEditor.TranslatePoint(
                new Point(productEditor.Bounds.Width / 2d, productEditor.Bounds.Height / 2d),
                window);
            if (center is null)
            {
                throw new InvalidOperationException("The read-only Product cell is not positioned in the sample window.");
            }

            var options = new AppAutomationRecorderOptions
            {
                ScenarioName = "ReadOnlyProductCheck",
                ShowOverlay = false,
                GridAutomation = SampleGridAutomation.CreateRecorderCatalog(),
                Validation = new RecorderValidationOptions
                {
                    ValidateSelectors = true,
                    ValidateRuntimeTargets = false,
                    CaptureInvalidSteps = true
                }
            };
            using var recorder = new RecorderSession(window, options);
            var details = (IRecorderCheckpointSessionDetails)recorder;
            RecorderCheckTargetSelection? selection = null;
            details.CheckTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
            recorder.Start();
            details.BeginCheckTargetSelection();

            recorder.SelectCheckTargetAtForTesting(productEditor, window, center.Value);
            if (selection is null)
            {
                throw new InvalidOperationException("Check mode did not select the read-only Product cell.");
            }

            details.CaptureCheckpoint(selection, "savedProduct");
            return new
            {
                productEditor.IsEffectivelyEnabled,
                selection.CanCaptureAssertions,
                selection.ValueDescriptionError,
                selection.ValueDescription?.CurrentValueText,
                recorder.StepCount,
                recorder.PersistableStepCount,
                Preview = recorder.ExportPreview()
            };
        });

        using (Assert.Multiple())
        {
            await Assert.That(result.IsEffectivelyEnabled).IsFalse();
            await Assert.That(result.CanCaptureAssertions).IsTrue();
            await Assert.That(result.ValueDescriptionError).IsNullOrEmpty();
            await Assert.That(result.CurrentValueText).IsEqualTo("Product 42");
            await Assert.That(result.StepCount).IsEqualTo(1);
            await Assert.That(result.PersistableStepCount).IsEqualTo(1);
            await Assert.That(result.Preview).Contains("var savedProduct =");
            await Assert.That(result.Preview).Contains("GridRowKeyReader.Capture(Page.ArmComplexDataGridControl, 0)");
            await Assert.That(result.Preview).Contains("GridValueReader.ReadCellText(Page.ArmComplexDataGridControl, gridRow, \"Product\")");
            await Assert.That(result.Preview).DoesNotContain("GridRowSelector.ByCell(\"Key\", \"ARM-01\")");
            await Assert.That(result.Preview).Contains("\"Product\"");
            await Assert.That(result.Preview).DoesNotContain("ArmGridProductEditor");
        }
    }

    protected override HeadlessRuntimeSession LaunchSession()
    {
        var inner = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        try
        {
            HeadlessRuntime.Dispatch(inner.MainWindow.Show);
            return new HeadlessRuntimeSession(inner);
        }
        catch
        {
            inner.Dispose();
            throw;
        }
    }

    protected override ValueTask<IReadOnlyList<UiFailureArtifact>> CollectFailureArtifactsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_SCREENSHOT_CAPTURE_ERROR_SMOKE") == "1")
        {
            Session.Inner.CaptureScreenshot(AppContext.BaseDirectory);
        }

        var path = Session.Inner.CaptureScreenshot(Path.Combine(
            AppContext.BaseDirectory,
            "artifacts", "ui-failures", "avalonia-headless",
            Guid.NewGuid().ToString("N"), "test-failure.png"));
        return ValueTask.FromResult<IReadOnlyList<UiFailureArtifact>>(
        [new UiFailureArtifact(
            "screenshot", "test-failure",
            Path.GetRelativePath(AppContext.BaseDirectory, path),
            "image/png", false, path)]);
    }

    protected override MainWindowPage CreatePage(HeadlessRuntimeSession session)
    {
        return new MainWindowPage(
            new HeadlessControlResolver(session.Inner.MainWindow)
                .WithAdapters(new HeadlessMultiSelectControlAdapter(session.Inner.MainWindow))
                .WithAdapters(new HeadlessComboBoxFilterControlAdapter(session.Inner.MainWindow))
                .WithAdapters(new HeadlessSearchControlAdapter(session.Inner.MainWindow))
                .WithSearchPicker(
                    "HistoryOperationPicker",
                    SearchPickerParts.ByAutomationIds(
                        "HistoryFilterInput",
                        "OperationCombo",
                        applyButtonAutomationId: "ApplyFilterButton"))
                .WithSampleSearchPicker("ArmServerSearchPicker", "SamplePickerCommittedValue")
                .WithColorPicker(
                    "ArmAccentColorPicker",
                    ColorPickerParts.ByAutomationIds(
                        "ArmAccentColorPicker",
                        "ArmAccentColorValue",
                        openButtonAutomationId: "ArmAccentColorOpenButton",
                        popupRootAutomationId: "ArmAccentColorPopup",
                        customValueAutomationId: "ArmAccentColorCustomValue",
                        confirmButtonAutomationId: "ArmAccentColorConfirmButton",
                        cancelButtonAutomationId: "ArmAccentColorCancelButton",
                        commitMode: ColorPickerCommitMode.Confirm))
                .WithGridAutomation(SampleGridAutomation.CreateHeadlessCatalog())
                .WithMultiItemControls(SampleMultiItemAutomation.CreateCatalog())
                .WithDateRangeFilter(
                    "ArmDateRangeFilter",
                    DateRangeFilterParts.ByAutomationIds(
                        "ArmDateRangeFrom",
                        "ArmDateRangeTo",
                        "ArmDateRangeApplyButton",
                        "ArmDateRangeCancelButton",
                        openButtonAutomationId: "ArmDateRangeOpenButton"))
                .WithNumericRangeFilter(
                    "ArmNumericRangeFilter",
                    NumericRangeFilterParts.ByAutomationIds(
                        "ArmNumericRangeFrom",
                        "ArmNumericRangeTo",
                        "ArmNumericRangeApplyButton",
                        "ArmNumericRangeCancelButton",
                        openButtonAutomationId: "ArmNumericRangeOpenButton",
                        editorKind: FilterValueEditorKind.TextBox))
                .WithDialog(
                    "ArmDialog",
                    DialogControlParts.ByAutomationIds(
                        "ArmDialogMessage",
                        "ArmDialogConfirmButton",
                        cancelButtonAutomationId: "ArmDialogCancelButton",
                        dismissButtonAutomationId: "ArmDialogDismissButton"))
                .WithNotification(
                    "ArmNotification",
                    NotificationControlParts.ByAutomationIds(
                        "ArmNotificationText",
                        dismissButtonAutomationId: "ArmNotificationDismissButton"))
                .WithFolderExport(
                    "ArmFolderExport",
                    FolderExportControlParts.ByAutomationIds(
                        "ArmFolderExportOpenButton",
                        "ArmFolderExportPathInput",
                        "ArmFolderExportSelectButton",
                        "ArmFolderExportCancelButton",
                        statusAutomationId: "ArmFolderExportStatusLabel"))
                .WithShellNavigation(
                    "ArmShellNavigation",
                    ShellNavigationParts.ByAutomationIds(
                        "ArmShellNavigationList",
                        paneTabsAutomationId: "ArmShellPaneTabs",
                        activePaneLabelAutomationId: "ArmShellActivePaneLabel",
                        navigationKind: ShellNavigationSourceKind.ListBox)));
    }

    public sealed class HeadlessRuntimeSession : IUiTestSession
    {
        public HeadlessRuntimeSession(DesktopAppSession inner)
        {
            Inner = inner;
        }

        public DesktopAppSession Inner { get; }

        public void Dispose()
        {
            try
            {
                HeadlessRuntime.Dispatch(Inner.MainWindow.Close);
            }
            finally
            {
                Inner.Dispose();
                if (Environment.GetEnvironmentVariable("APPAUTOMATION_SCREENSHOT_FAILURE_SMOKE") == "1")
                {
                    Console.WriteLine("Headless failure smoke cleanup completed");
                }
            }
        }
    }
}
