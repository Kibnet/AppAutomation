using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Session;
using AppAutomation.Session.Contracts;
using AppAutomation.TestHost.Avalonia;
using AppAutomation.Windows.Media;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using DotnetDebug.AppAutomation.TestHost;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Assertions;
using TUnit.Core;
using Regex = System.Text.RegularExpressions.Regex;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed partial class DotnetDebugRecorderDesktopSmokeTests
{
    private const string DesktopUiConstraint = "DesktopUi";
    private const string RecorderEnabledEnvironmentVariable = "APPAUTOMATION_RECORDER";
    private const string RecorderScenarioEnvironmentVariable = "APPAUTOMATION_RECORDER_SCENARIO";
    private const string RecorderOutputDirectoryEnvironmentVariable = "APPAUTOMATION_RECORDER_OUTPUT_DIRECTORY";
    private const string RecorderAuthoringProjectEnvironmentVariable = "APPAUTOMATION_RECORDER_AUTHORING_PROJECT";
    private const string RecorderOverlayEnvironmentVariable = "APPAUTOMATION_RECORDER_OVERLAY";
    private const string RecorderDiagnosticsEnvironmentVariable = "APPAUTOMATION_RECORDER_DIAGNOSTICS";
    private const string RecorderSaveHotkeyEnvironmentVariable = "APPAUTOMATION_RECORDER_SAVE_HOTKEY";
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

    [Test]
    public async Task RecorderLaunchOptionsMergeRecorderEnvironmentAndPreserveBaseOptions()
    {
        var disposeCalled = false;
        var windowPlacement = DesktopWindowPlacement.Centered(
            DesktopMonitorSelector.LastAvailable,
            width: 800,
            height: 600);
        var baseOptions = new DesktopAppLaunchOptions
        {
            ExecutablePath = Path.Combine(Path.GetTempPath(), "DotnetDebug.Avalonia.exe"),
            WorkingDirectory = Path.GetTempPath(),
            Arguments = ["--smoke"],
            EnvironmentVariables = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EXISTING_VALUE"] = "42"
            },
            DisposeCallback = () => disposeCalled = true,
            MainWindowTimeout = TimeSpan.FromSeconds(11),
            PollInterval = TimeSpan.FromMilliseconds(123),
            WindowPlacement = windowPlacement
        };

        var options = CreateRecorderLaunchOptions(baseOptions, "ScenarioA", @"C:\Temp\RecorderOut");
        options.DisposeCallback!();

        using (Assert.Multiple())
        {
            await Assert.That(options.ExecutablePath).IsEqualTo(baseOptions.ExecutablePath);
            await Assert.That(options.WorkingDirectory).IsEqualTo(baseOptions.WorkingDirectory);
            await Assert.That(options.Arguments).IsEqualTo(baseOptions.Arguments);
            await Assert.That(options.MainWindowTimeout).IsEqualTo(baseOptions.MainWindowTimeout);
            await Assert.That(options.PollInterval).IsEqualTo(baseOptions.PollInterval);
            await Assert.That(options.WindowPlacement).IsEqualTo(windowPlacement);
            await Assert.That(options.EnvironmentVariables["EXISTING_VALUE"]).IsEqualTo("42");
            await Assert.That(options.EnvironmentVariables[RecorderEnabledEnvironmentVariable]).IsEqualTo("1");
            await Assert.That(options.EnvironmentVariables[RecorderScenarioEnvironmentVariable]).IsEqualTo("ScenarioA");
            await Assert.That(options.EnvironmentVariables[RecorderOutputDirectoryEnvironmentVariable]).IsEqualTo(@"C:\Temp\RecorderOut");
            await Assert.That(options.EnvironmentVariables[RecorderAuthoringProjectEnvironmentVariable]).IsEqualTo(
                ResolveAuthoringProjectDirectory());
            await Assert.That(options.EnvironmentVariables[RecorderOverlayEnvironmentVariable]).IsEqualTo("0");
            await Assert.That(options.EnvironmentVariables[RecorderDiagnosticsEnvironmentVariable]).IsEqualTo("1");
            await Assert.That(options.EnvironmentVariables[RecorderSaveHotkeyEnvironmentVariable]).IsEqualTo("1");
            await Assert.That(disposeCalled).IsEqualTo(true);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeSpinnerSavesTypedSpinnerStep()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("Spinner");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath));
        var page = MainWindowFlaUiPageFactory.Create(session);
        page.SelectTabItem(static candidate => candidate.ControlMixTabItem);
        page.SetSpinnerValue(static candidate => candidate.MixCountSpinner, 7);

        var scenarioSource = await SaveAndReadScenarioSourceAsync(session, outputDirectory.FullPath, scenarioName);

        using (Assert.Multiple())
        {
            await Assert.That(scenarioSource.Contains(
                "Page.SetSpinnerValue(static page => page.MixCountSpinner, 7);",
                StringComparison.Ordinal)).IsEqualTo(true);
            await Assert.That(scenarioSource.Contains(
                "Page.EnterText(static page => page.MixCountSpinner",
                StringComparison.Ordinal)).IsEqualTo(false);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeGeneratedNumberReplaysInFlaUi()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("GeneratedNumber");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(
            CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath, showOverlay: true));
        using var automation = new UIA3Automation();

        var desktop = automation.GetDesktop();
        var conditions = automation.ConditionFactory;
        var processId = session.MainWindow.Properties.ProcessId.Value;
        var owned = conditions.ByProcessId(processId);
        var wait = new UiWaitOptions { Timeout = TimeSpan.FromSeconds(10), PollInterval = PollInterval };
        var overlay = UiWait.Until(
            () => desktop.FindFirstChild(owned.And(conditions.ByName("AppAutomation Recorder")))?.AsWindow(),
            static window => window is not null, wait, "Recorder overlay window was not found.")!;
        var app = UiWait.Until(
            () => desktop.FindFirstChild(owned.And(conditions.ByName("DotnetDebug - Math Operations Showcase")))?.AsWindow(),
            static window => window is not null, wait, "DotnetDebug application window was not found.")!;
        var page = new MainWindowPage(new FlaUiControlResolver(app, conditions));
        page.SelectTabItem(static candidate => candidate.ControlMixTabItem);
        var record = FindElement(overlay, session, "RecordButton").AsButton();
        var save = FindElement(overlay, session, "SaveButton").AsButton();

        // Explicit local evidence only: the normal passing test does not keep a video.
        var evidenceDirectory = Environment.GetEnvironmentVariable("APPAUTOMATION_RECORDER_NUMBER_ARTIFACTS");
        await using var video = string.IsNullOrWhiteSpace(evidenceDirectory)
            ? null
            : WindowMediaRecording.Start((nint)overlay.Properties.NativeWindowHandle.Value, processId,
                Path.Combine(Directory.CreateDirectory(evidenceDirectory).FullName, $"{scenarioName}.mp4"),
                includeOwnedPopupsInVideo: true);

        AutomationElement FindInOverlay(ConditionBase condition, string description, Predicate<AutomationElement>? match = null) =>
            UiWait.Until(
                () => overlay.FindAllDescendants(condition)
                    .FirstOrDefault(element => !element.IsOffscreen && (match is null || match(element))),
                static element => element is not null, wait, $"Recorder element '{description}' was not visible.")!;
        AutomationElement FindPopup(string automationId) => FindInOverlay(conditions.ByAutomationId(automationId), automationId);
        AutomationElement FindMenuItem(Predicate<AutomationElement> match, string description) =>
            FindInOverlay(conditions.ByControlType(ControlType.MenuItem), description, match);
        static void Click(AutomationElement element) => global::AppAutomation.FlaUI.Input.DesktopPointer.Click(element);
        void ClickPopupItem(AutomationElement item)
        {
            // Use the ordinary popup gesture without reactivating the owner mid-click.
            // Avalonia submenu items need not expose an Invoke pattern.
            var bounds = item.BoundingRectangle;
            if (bounds.IsEmpty) throw new InvalidOperationException($"Popup item '{item.Name}' has no bounds.");
            var point = new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            Mouse.MoveTo(point.X, point.Y);
            if (automation.FromPoint(point).Properties.ProcessId.Value != processId
                || Mouse.Position != point || item.IsOffscreen || !item.BoundingRectangle.Contains(point))
                throw new InvalidOperationException($"The Recorder popup item '{item.Name}' no longer owns the click point.");

            Mouse.Down(MouseButton.Left);
            Mouse.Up(MouseButton.Left);
        }

        void OpenGenerateMenu()
        {
            var valueButton = FindElement(overlay, session, "RecorderGenerateValueButton");
            UiWait.Until(() => valueButton.IsEnabled, static enabled => enabled, wait,
                "The Value button did not become available after Recorder autosave.");
            overlay.SetForeground();
            Click(valueButton);
            ClickPopupItem(FindMenuItem(static element => element.Name == "Generate value", "Generate value"));
        }

        void ApplyTo(string automationId)
        {
            app.SetForeground();
            Click(FindElement(app, session, automationId));
            var target = $"Target: {automationId}";
            FindInOverlay(conditions.ByName(target), target);
            overlay.SetForeground();
            ClickPopupItem(FindInOverlay(conditions.ByName("Add").And(conditions.ByControlType(ControlType.Button)), "Add"));
        }

        OpenGenerateMenu();
        ClickPopupItem(FindPopup("RecorderGenerateNumber"));
        var zeroOnly = FindPopup("RecorderNumberZeroOnly");
        ClickPopupItem(zeroOnly);
        FindInOverlay(conditions.ByName("Example: 0"), "fixed-zero preview");
        ClickPopupItem(zeroOnly);
        FindPopup("RecorderNumberMode").AsComboBox().Select("By range");
        FindPopup("RecorderNumberType").AsComboBox().Select("Decimal");
        FindPopup("RecorderNumberFractionDigits").AsTextBox().Text = "5";
        FindPopup("RecorderNumberMinimum").AsTextBox().Text = "0,00050";
        FindPopup("RecorderNumberMaximum").AsTextBox().Text = "0,00055";
        var chooseField = FindPopup("RecorderNumberChooseField").AsButton();
        UiWait.Until(() => chooseField.IsEnabled, static enabled => enabled, wait, "Number settings were not accepted.");
        chooseField.Invoke();
        ApplyTo("MixCountSpinner");

        const string spinnerStep = "Page.SetSpinnerValueExact(static page => page.MixCountSpinner, generatedNumber);";
        const string reuseStep = "Page.EnterText(static page => page.MixInput, generatedNumber.ToString(\"F5\"";
        WaitForRecorderPreviews(overlay, () => record is { Name: "Stop", IsEnabled: true },
            previews => previews.Any(preview => preview.Text.Contains(spinnerStep, StringComparison.Ordinal)),
            "Recorder did not write the generated decimal to the spinner.");

        OpenGenerateMenu();
        ClickPopupItem(FindMenuItem(static element => element.Name.StartsWith("generatedNumber (", StringComparison.Ordinal),
            "generatedNumber"));
        ApplyTo("MixInput");
        WaitForRecorderPreviews(overlay, () => record is { Name: "Stop", IsEnabled: true },
            previews => previews.Any(preview => preview.Text.Contains(reuseStep, StringComparison.Ordinal)),
            "Recorder did not reuse the number in the text field.");
        await AssertValues("Recording");

        record.Invoke();
        UiWait.Until(() => record.Name == "Record" && save.IsEnabled, static ready => ready, wait,
            "Recorder did not stop and make Save available.");
        save.Invoke();
        var scenarioPath = await WaitForScenarioFileAsync(outputDirectory.FullPath, scenarioName);
        var source = await File.ReadAllTextAsync(scenarioPath);
        await Assert.That(Regex.Matches(source, @"\.CreateNumber\(").Count).IsEqualTo(1);
        await Assert.That(source).Contains(spinnerStep);
        await Assert.That(source).Contains(reuseStep);

        page.SetSpinnerValue(static candidate => candidate.MixCountSpinner, 7);
        page.EnterText(static candidate => candidate.MixInput, "before replay");
        CompileSavedNumberScenario(source)(page);
        await AssertValues("FlaUI replay");
        app.SetForeground();
        var spinner = FindElement(app, session, "MixCountSpinner");
        var editor = spinner.FindFirstDescendant(conditions.ByControlType(ControlType.Edit)).AsTextBox();
        editor.Focus();
        editor.Text = string.Empty;
        Keyboard.Type(VirtualKeyShort.RETURN);
        UiWait.Until(
            () => string.IsNullOrEmpty(editor.Text) && spinner.Patterns.RangeValue.Pattern.Value.Value == 0d,
            static empty => empty, wait, "The spinner did not accept an empty value.");
        await Assert.That(() => NumericDisplayValueReader.ReadSpinner(page.MixCountSpinner))
            .Throws<InvalidOperationException>();
        page.SetSpinnerValueExact(static candidate => candidate.MixCountSpinner, 0m);
        await Assert.That(NumericDisplayValueReader.ReadSpinner(page.MixCountSpinner)).IsEqualTo(0d);

        if (video is not null)
        {
            var result = await video.FinishAsync();
            Console.WriteLine(result.VideoPath ?? $"Recorder video unavailable: {result.Error}");
        }
        app.Close();

        async Task AssertValues(string phase)
        {
            var number = (decimal)NumericDisplayValueReader.ReadSpinner(page.MixCountSpinner);
            var appliedText = page.MixInput.Text;
            Console.WriteLine($"{phase}: spinner={number.ToString(CultureInfo.InvariantCulture)}; text={appliedText}");
            await Assert.That(number is >= 0.00050m and <= 0.00055m).IsTrue();
            await Assert.That(appliedText)
                .IsEqualTo(number.ToString("F5", CultureInfo.CurrentCulture));
        }
    }

    private static Action<MainWindowPage> CompileSavedNumberScenario(string source)
    {
        var method = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(candidate => candidate.Body?.ToString().Contains(".CreateNumber(", StringComparison.Ordinal) == true);
        var wrapper = $$"""
            using AppAutomation.Abstractions;
            using DotnetDebug.AppAutomation.Authoring.Pages;

            public static class RecordedNumberReplay
            {
                public static void Run(MainWindowPage Page) {{method.Body}}
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Concat([typeof(MainWindowPage).Assembly.Location, typeof(ISpinnerControl).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("RecordedNumberReplay",
            [CSharpSyntaxTree.ParseText(wrapper)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        if (!emitted.Success)
            throw new InvalidOperationException("Saved Recorder scenario did not compile:" + Environment.NewLine
                + string.Join(Environment.NewLine, emitted.Diagnostics));

        return System.Reflection.Assembly.Load(image.ToArray()).GetType("RecordedNumberReplay")!.GetMethod("Run")!
            .CreateDelegate<Action<MainWindowPage>>();
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderInteractiveDestinationSelectsRecordsAndSaves()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        const string scenarioName = "MainWindowScenariosBase";
        using var workspace = TemporaryDirectory.Create("DotnetDebugRecorderInteractive");
        var authoringProject = workspace.CreateDirectory("Authoring");
        CopyInteractiveAuthoringProject(ResolveAuthoringProjectDirectory(), authoringProject);
        var outputDirectory = Path.Combine(authoringProject, "Recorded");
        using var session = DesktopAppSession.Launch(CreateInteractiveRecorderLaunchOptions(authoringProject, outputDirectory));
        using var automation = new UIA3Automation();
        var overlayWindow = UiWait.Until(
            () => automation.GetDesktop()
                .FindAllChildren(session.ConditionFactory.ByControlType(ControlType.Window))
                .Select(static element => element.AsWindow())
                .FirstOrDefault(window =>
                    string.Equals(window.Name, "AppAutomation Recorder", StringComparison.Ordinal)
                    && window.Properties.ProcessId.Value == session.MainWindow.Properties.ProcessId.Value),
            static candidate => candidate is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(10), PollInterval = PollInterval },
            "Recorder overlay window was not found.")!;
        var appWindow = UiWait.Until(
            () => automation.GetDesktop()
                .FindAllChildren(session.ConditionFactory.ByControlType(ControlType.Window))
                .Select(static element => element.AsWindow())
                .FirstOrDefault(window =>
                    string.Equals(window.Name, "DotnetDebug - Math Operations Showcase", StringComparison.Ordinal)
                    && window.Properties.ProcessId.Value == overlayWindow.Properties.ProcessId.Value),
            static candidate => candidate is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(10), PollInterval = PollInterval },
            "DotnetDebug application window was not found.")!;
        var entityInput = FindElement(overlayWindow, session, "RecorderScenarioEntity").AsTextBox();
        var entityOpen = FindElement(overlayWindow, session, "RecorderScenarioEntityOpen");
        var destinationCombo = FindElement(overlayWindow, session, "RecorderScenarioDestination").AsComboBox();
        var nameTextBox = FindElement(overlayWindow, session, "RecorderScenarioName").AsTextBox();
        var resetFields = FindElement(overlayWindow, session, "RecorderResetScenarioTarget");
        var restoreDraft = FindElement(overlayWindow, session, "RecorderRestoreAutosave");
        var recordButton = FindElement(overlayWindow, session, "RecordButton").AsButton();
        var saveButton = FindElement(overlayWindow, session, "SaveButton").AsButton();

        UiWait.Until(() => entityInput.IsEnabled, static enabled => enabled,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(10), PollInterval = PollInterval },
            "Recorder scenario entities were not loaded.");
        entityInput.Focus();
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(resetFields);
        await Assert.That(nameTextBox.Text ?? string.Empty).IsEmpty();
        await Assert.That(restoreDraft.IsEnabled).IsFalse();
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(entityOpen);
        AutomationElement? FindEntityItem() => overlayWindow
            .FindAllDescendants(session.ConditionFactory.ByName("UIAutomationTests"))
            .FirstOrDefault(element => element.ControlType == ControlType.Button && !element.IsOffscreen);
        UiWait.Until(FindEntityItem, static item => item is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "The selector did not open from its arrow.");
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(entityInput);
        Keyboard.Type("Automation");
        var query = UiWait.TryUntil(() => entityInput.Text, static text => text == "Automation",
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval });
        await Assert.That(query.Value).IsEqualTo("Automation");
        await Assert.That(recordButton.IsEnabled).IsFalse();
        TryCaptureDesktopElement(overlayWindow, "recorder-entity-search.png");
        UiWait.Until(
            FindEntityItem,
            static item => item is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "The matching entity was not visible in the Recorder selector.");
        await global::AppAutomation.FlaUI.Input.DesktopPointer.ClickAsync(() => FindEntityItem()
            ?? throw new InvalidOperationException("The matching entity disappeared before the click."));
        UiWait.Until(() => entityInput.Text, static text => text == "UIAutomationTests",
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "A pointer click on the entity did not confirm the selection.");
        UiWait.Until(() => destinationCombo.IsEnabled, static enabled => enabled,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(10), PollInterval = PollInterval },
            "Recorder scenario operations were not enabled after choosing an entity.");
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(destinationCombo);
        var operationItem = UiWait.Until(
            () => destinationCombo.Items.FirstOrDefault(item => item.Text == scenarioName && !item.IsOffscreen),
            static item => item is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "The scenario operation was not visible in its selector.")!;
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(operationItem);
        UiWait.Until(
            () => nameTextBox.Text,
            text => string.Equals(text, scenarioName, StringComparison.Ordinal),
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "Recorder scenario name was not updated.");
        UiWait.Until(
            () => recordButton.IsEnabled,
            static enabled => enabled,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "Recorder Record button did not become enabled.");

        var fieldBounds = new[] { entityInput.BoundingRectangle, destinationCombo.BoundingRectangle, nameTextBox.BoundingRectangle };
        await Assert.That(fieldBounds.Max(bounds => bounds.Height) - fieldBounds.Min(bounds => bounds.Height))
            .IsLessThanOrEqualTo(1);
        await Assert.That(fieldBounds.Max(bounds => bounds.Width) - fieldBounds.Min(bounds => bounds.Width))
            .IsLessThanOrEqualTo(1);
        await Assert.That(fieldBounds.Max(bounds => bounds.Top) - fieldBounds.Min(bounds => bounds.Top))
            .IsLessThanOrEqualTo(1);
        await Assert.That(resetFields.BoundingRectangle.Bottom).IsLessThanOrEqualTo(saveButton.BoundingRectangle.Top);
        await Assert.That(restoreDraft.BoundingRectangle.Top).IsGreaterThan(saveButton.BoundingRectangle.Bottom);
        await Assert.That(restoreDraft.IsEnabled).IsTrue();
        TryCaptureDesktopElement(overlayWindow, "recorder-destination-selection.png");
        recordButton.Invoke();
        var numbersInput = FindElement(appWindow, session, "NumbersInput");
        numbersInput.Focus();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("4 2");
        UiWait.Until(
            () => numbersInput.AsTextBox().Text,
            text => string.Equals(text, "4 2", StringComparison.Ordinal),
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "User-entered numbers were not displayed.");

        const string numberEntry = "Page.EnterText(static page => page.NumbersInput, \"4 2\");";
        var saveWait = new UiWaitOptions { Timeout = SaveTimeout, PollInterval = PollInterval };
        WaitForRecorderPreviews(
            overlayWindow,
            () => recordButton is { Name: "Stop", IsEnabled: true },
            previews => previews.Any(preview => preview.Text.Contains(numberEntry, StringComparison.Ordinal)),
            "Recorder did not capture the number entry or make Stop available after autosave.");

        const string methodCall = "SelectMathTab();";
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(FindElement(overlayWindow, session, "RecorderCallMethod"));
        AutomationElement? FindMethodControl(string automationId)
        {
            var condition = session.ConditionFactory.ByAutomationId(automationId);
            return overlayWindow.FindFirstDescendant(condition) ?? automation.GetDesktop().FindAllChildren()
                .Where(element => element.Properties.ProcessId.ValueOrDefault == overlayWindow.Properties.ProcessId.Value)
                .Select(element => element.FindFirstDescendant(condition)).FirstOrDefault(static element => element is not null);
        }
        var method = UiWait.Until(() => FindMethodControl("RecorderMethod_SelectMathTab"),
            static item => item is { IsOffscreen: false }, saveWait,
            "The method declared in the selected authoring class did not appear in Recorder.")!;
        if (FindMethodControl("RecorderMethodPicker") is { } methodPicker)
            TryCaptureDesktopElement(methodPicker, "recorder-method-picker.png");
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(method);
        WaitForRecorderPreviews(
            overlayWindow,
            () => recordButton is { Name: "Stop", IsEnabled: true },
            previews => previews.Any(preview => preview.Text.Contains(methodCall, StringComparison.Ordinal)),
            "Selecting a method did not append one step while recording.");
        TryCaptureDesktopElement(overlayWindow, "recorder-method-step.png");

        recordButton.Invoke();
        UiWait.Until(
            () => recordButton.Name == "Record" && saveButton.IsEnabled,
            static ready => ready,
            saveWait,
            "Recorder did not stop and make Save available.");
        saveButton.Invoke();

        var selectedOutputDirectory = Path.Combine(outputDirectory, "UIAutomationTests");
        var scenarioPath = await WaitForScenarioFileAsync(
            selectedOutputDirectory,
            scenarioName,
            patternOverride: "MainWindowScenariosBase.RecorderScenarios.g.cs");
        var scenarioSource = await File.ReadAllTextAsync(scenarioPath);

        using (Assert.Multiple())
        {
            await Assert.That(scenarioSource).Contains(
                "namespace DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;");
            await Assert.That(scenarioSource).Contains(
                "partial class MainWindowScenariosBase<TSession>");
            await Assert.That(Regex.IsMatch(scenarioSource,
                @"\bMainWindowScenariosBase_\d{8}_\d{6}\(")).IsTrue();
            await Assert.That(scenarioSource).Contains(numberEntry);
            await Assert.That(scenarioSource).Contains(methodCall);
            await Assert.That(scenarioSource).DoesNotContain("this.SelectMathTab();");
            await Assert.That(scenarioSource.IndexOf(methodCall, StringComparison.Ordinal))
                .IsGreaterThan(scenarioSource.IndexOf(numberEntry, StringComparison.Ordinal));
            await Assert.That(Regex.Matches(scenarioSource, Regex.Escape(methodCall)).Count).IsEqualTo(1);
        }
    }

    private static void TryCaptureDesktopElement(AutomationElement element, string fileName)
    {
        try
        {
            var screenshotDirectory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "TestResults"));
            var screenshotPath = Path.Combine(screenshotDirectory.FullName, fileName);
            Capture.Element(element).ToFile(screenshotPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ExternalException)
        {
            Console.WriteLine($"Recorder overlay screenshot is unavailable: {exception.Message}");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderStepDragDropAndUndoSavesFinalOrder()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        var scenarioName = CreateScenarioName("DragUndo");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderDragUndo");
        using var session = DesktopAppSession.Launch(
            CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath, showOverlay: true));
        using var automation = new UIA3Automation();
        Window FindWindow(string title) => UiWait.Until(
            () => automation.GetDesktop().FindAllChildren(session.ConditionFactory.ByControlType(ControlType.Window))
                .Select(element => element.AsWindow()).FirstOrDefault(window => window.Name == title
                    && window.Properties.ProcessId.Value == session.MainWindow.Properties.ProcessId.Value),
            window => window is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(10), PollInterval = PollInterval })!;
        var overlay = FindWindow("AppAutomation Recorder");
        var app = FindWindow("DotnetDebug - Math Operations Showcase");
        var record = FindElement(overlay, session, "RecordButton").AsButton();
        var save = FindElement(overlay, session, "SaveButton").AsButton();
        var artifactDirectory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "TestResults"));
        void ForegroundOverlay()
        {
            overlay.SetForeground();
            UiWait.Until(GetForegroundWindow,
                handle => handle == new IntPtr(overlay.Properties.NativeWindowHandle.Value),
                new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
                "Recorder window did not become foreground.");
        }
        void CaptureState(string state)
        {
            ForegroundOverlay();
            Capture.Element(overlay).ToFile(Path.Combine(artifactDirectory.FullName, $"recorder-step-{state}.png"));
        }
        (string Id, string Text)[] WaitForPreviews(
            Predicate<(string Id, string Text)[]> ready,
            string timeoutMessage) => WaitForRecorderPreviews(overlay, () => record.IsEnabled, ready, timeoutMessage);

        void WaitForOrder(string[] expected) => WaitForPreviews(
            actual => actual.Select(static preview => preview.Id).SequenceEqual(expected),
            "Recorder order or autosave did not settle.");

        FindElement(app, session, "ApplyFilterButton").AsButton().Invoke();
        FindElement(app, session, "CalculateButton").AsButton().Invoke();
        FindElement(app, session, "ShowDelayedStatusButton").AsButton().Invoke();
        var previews = WaitForPreviews(static values => values.Length == 3,
            "The three recorded steps were not displayed.");
        var originalOrder = previews.Select(static preview => preview.Id).ToArray();
        var sourceId = previews.Single(preview => preview.Text.Contains("ShowDelayedStatusButton", StringComparison.Ordinal)).Id;
        var targetId = previews.Single(preview => preview.Text.Contains("ApplyFilterButton", StringComparison.Ordinal)).Id;
        var movedOrder = new[] { sourceId }.Concat(originalOrder.Where(id => id != sourceId)).ToArray();
        var savedCursor = Mouse.Position;

        void BeginDrag()
        {
            ForegroundOverlay();
            var gripId = "RecorderStepDragHandle_" + sourceId["RecorderStepPreview_".Length..];
            var grip = FindElement(overlay, session, gripId);
            var target = FindElement(overlay, session, targetId);
            var gripBounds = grip.BoundingRectangle;
            var targetBounds = target.BoundingRectangle;
            Mouse.MoveTo((int)(gripBounds.Left + gripBounds.Width / 2), (int)(gripBounds.Top + gripBounds.Height / 2));
            Mouse.Down(MouseButton.Left);
            Mouse.MoveTo((int)(targetBounds.Left + 5), (int)(targetBounds.Top + 1));
            UiWait.Until(
                () => overlay.FindFirstDescendant(session.ConditionFactory.ByAutomationId("RecorderStepDropIndicator")),
                indicator => indicator is not null && !indicator.IsOffscreen,
                new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
                "Recorder did not show the insertion indicator while dragging.");
        }

        try
        {
            CaptureState("before");
            BeginDrag();
            CaptureState("dragging");
            app.SetForeground();
            Mouse.Up(MouseButton.Left);
            WaitForOrder(originalOrder);
            BeginDrag();
            Mouse.Up(MouseButton.Left);
            WaitForOrder(movedOrder);
            CaptureState("after");
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
            WaitForOrder(originalOrder);
            CaptureState("undo");
            BeginDrag();
            Mouse.Up(MouseButton.Left);
            WaitForOrder(movedOrder);
            record.Invoke();
            UiWait.Until(() => save.IsEnabled, enabled => enabled,
                new UiWaitOptions { Timeout = SaveTimeout, PollInterval = PollInterval });
            save.Invoke();
            var scenarioPath = await WaitForScenarioFileAsync(outputDirectory.FullPath, scenarioName);
            var source = await File.ReadAllTextAsync(scenarioPath);
            await File.WriteAllTextAsync(Path.Combine(artifactDirectory.FullName, "recorder-step-final-source.txt"), source);
            var finalOrder = WaitForPreviews(values => values.Length == originalOrder.Length,
                    "Recorder did not display the recorded steps after saving.")
                .Select(static preview => preview.Id).ToArray();
            using (Assert.Multiple())
            {
                await Assert.That(finalOrder).IsEquivalentTo(originalOrder);
                await Assert.That(source).Contains("Page.ClickButton(static page => page.ShowDelayedStatusButton);");
                await Assert.That(source).Contains("Page.ClickButton(static page => page.ApplyFilterButton);");
                await Assert.That(source).Contains("Page.ClickButton(static page => page.CalculateButton);");
                await Assert.That(source.IndexOf("Page.ClickButton(static page => page.ShowDelayedStatusButton)", StringComparison.Ordinal))
                    .IsLessThan(source.IndexOf("Page.ClickButton(static page => page.ApplyFilterButton)", StringComparison.Ordinal));
            }
        }
        finally
        {
            Mouse.Up(MouseButton.Left);
            Mouse.MoveTo(savedCursor);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeSearchControlSavesHistoryStepAndKeepsPopupAdjacent()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("SearchControl");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath));
        using var automation = new UIA3Automation();
        var page = MainWindowFlaUiPageFactory.Create(session);

        page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem);
        var searchInput = FindElement(session, "ArmTableSearchInput");

        page.ArmTableSearch.OpenHistory();
        var historyItem = UiWait.Until(
            () => automation.GetDesktop()
                .FindAllDescendants(session.ConditionFactory.ByAutomationId("ArmTableSearchHistoryItemButton"))
                .FirstOrDefault(element =>
                    element.Properties.ProcessId.Value == session.MainWindow.Properties.ProcessId.Value),
            static candidate => candidate is not null && candidate.IsAvailable && !candidate.IsOffscreen,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "SearchControl history item was not found.")!;
        _ = UiWait.Until(
            () => historyItem.BoundingRectangle.Top - searchInput.BoundingRectangle.Bottom,
            static offset => offset >= -1 && offset <= 100,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "SearchControl history popup did not stay adjacent to its editor.");

        page.ApplySearchFromHistory(static candidate => candidate.ArmTableSearch, "orders");

        var scenarioSource = await SaveAndReadScenarioSourceAsync(
            session,
            outputDirectory.FullPath,
            scenarioName);

        using (Assert.Multiple())
        {
            await Assert.That(page.ArmTableSearch.IsHistoryOpen).IsFalse();
            await Assert.That(scenarioSource).Contains(
                "Page.ApplySearchFromHistory(static page => page.ArmTableSearch, \"orders\");");
            await Assert.That(scenarioSource).DoesNotContain("Page.EnterText(static page => page.ArmTableSearch");
            await Assert.That(scenarioSource).DoesNotContain("ArmTableSearchHistoryItemButton");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeMultiSelectCapturesConfirmedAndCanceledSelections()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("MultiSelect");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath));
        var page = MainWindowFlaUiPageFactory.Create(session);

        page
            .SelectTabItem(static candidate => candidate.ControlMixTabItem)
            .SelectMultiItems(
                static candidate => candidate.MultiSelection,
                ["Alpha", "Omega"])
            .CancelMultiSelection(
                static candidate => candidate.MultiSelection,
                ["Beta", "Psi"]);

        var scenarioSource = await WaitForAutosaveScenarioSourceAsync(
            outputDirectory.FullPath,
            scenarioName);

        using (Assert.Multiple())
        {
            await Assert.That(scenarioSource.Contains(
                "Page.SelectMultiItems(static page => page.MultiSelection, new[] { \"Alpha\", \"Omega\" });",
                StringComparison.Ordinal)).IsTrue();
            await Assert.That(scenarioSource.Contains(
                "Page.CancelMultiSelection(static page => page.MultiSelection, new[] { \"Beta\", \"Psi\" });",
                StringComparison.Ordinal)).IsTrue();
            await Assert.That(scenarioSource.Contains("Page.SetChecked", StringComparison.Ordinal)).IsFalse();
            await Assert.That(scenarioSource.Contains("MultiSelection_OpenButton", StringComparison.Ordinal)).IsFalse();
            await Assert.That(scenarioSource.Contains("MultiSelection_ApplyButton", StringComparison.Ordinal)).IsFalse();
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeComboBoxFilterCapturesValuesAndCommitOutcome()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("ComboBoxFilter");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath));
        var page = MainWindowFlaUiPageFactory.Create(session);

        page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem);
        var armScrollViewer = FindElement(session, "ArmDesktopScrollViewer");
        var initialScrollPosition = ReadVerticalScrollPercent(armScrollViewer);

        var filter = page.ArmStatusFilter;
        filter.Open();
        filter.SetSelectedItems(["Pending"]);
        filter.Apply();
        TryCaptureDesktopElement(session.MainWindow, "combo-box-filter-one-value.png");
        page.WaitUntilTextEquals(static candidate => candidate.ArmStatusFilter, "Pending");

        filter.Open();
        filter.SetSelectedItems(["Pending", "Closed"]);
        filter.Apply();
        TryCaptureDesktopElement(session.MainWindow, "combo-box-filter-several-values.png");
        page.WaitUntilTextEquals(static candidate => candidate.ArmStatusFilter, "Pending;Closed");

        filter.Open();
        filter.SetSelectedItems([]);
        filter.Cancel();
        page.WaitUntilTextEquals(static candidate => candidate.ArmStatusFilter, "Pending;Closed");

        var scenarioSource = await WaitForAutosaveScenarioSourceAsync(
            outputDirectory.FullPath,
            scenarioName);
        var finalScrollPosition = ReadVerticalScrollPercent(armScrollViewer);

        using (Assert.Multiple())
        {
            await Assert.That(finalScrollPosition).IsEqualTo(initialScrollPosition);
            await Assert.That(scenarioSource).Contains(
                "Page.ApplyFilterSelection(static page => page.ArmStatusFilter, new[] { \"Pending\" });");
            await Assert.That(scenarioSource).Contains(
                "Page.ApplyFilterSelection(static page => page.ArmStatusFilter, new[] { \"Closed\", \"Pending\" });");
            await Assert.That(scenarioSource).Contains(
                "Page.CancelFilterSelection(static page => page.ArmStatusFilter, global::System.Array.Empty<string>());");
            await Assert.That(scenarioSource).DoesNotContain("Page.SetChecked");
            await Assert.That(scenarioSource).DoesNotContain("ArmStatusFilter_ApplyButton");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderCheckHotkeyCapturesAppliedFilterFromOpenPopup()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("CheckOpenFilter");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(
            CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath, showOverlay: true));
        using var automation = new UIA3Automation();
        var page = MainWindowFlaUiPageFactory.Create(session);
        page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem);
        page.ApplyFilterSelection(static candidate => candidate.ArmStatusFilter, ["Pending"]);

        page.ArmStatusFilter.Open();
        AutomationElement? FindPopupResults() => automation.GetDesktop()
            .FindAllDescendants(session.ConditionFactory.ByAutomationId("ArmStatusFilter_Results"))
            .FirstOrDefault(element => element.Properties.ProcessId.Value ==
                session.MainWindow.Properties.ProcessId.Value && !element.IsOffscreen);
        var results = UiWait.Until(
            FindPopupResults,
            static element => element is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "The filter popup did not expose its result list.")!;

        results.Focus();
        Keyboard.TypeSimultaneously(
            VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_Q);
        await Assert.That(FindPopupResults() is not null).IsTrue();

        var otherItem = UiWait.Until(
            () => results.FindAllDescendants(session.ConditionFactory.ByName("Closed"))
                .FirstOrDefault(element => !element.IsOffscreen),
            static element => element is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "The other filter item was not visible.")!;
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(otherItem);

        var assertFilter = UiWait.Until(
            () => automation.GetDesktop()
                .FindAllDescendants(session.ConditionFactory.ByName("Assert active filter"))
                .FirstOrDefault(element => element.Properties.ProcessId.Value ==
                    session.MainWindow.Properties.ProcessId.Value && !element.IsOffscreen),
            static element => element is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            "Check did not offer the applied-filter assertion.")!;
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(assertFilter);

        var scenarioPath = await WaitForScenarioFileAsync(
            outputDirectory.FullPath,
            scenarioName,
            patternOverride: $"MainWindowScenariosBase.{scenarioName}.autosave.*.g.cs.autosave");
        var scenarioSource = UiWait.Until(
            () => TryReadScenarioSource(scenarioPath),
            source => source?.Contains(
                "WaitUntilSelectedItemsEqual(static page => page.ArmStatusFilter",
                StringComparison.Ordinal) == true,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(8), PollInterval = PollInterval },
            "Recorder did not save the applied-filter assertion.")!;
        using (Assert.Multiple())
        {
            await Assert.That(page.ArmStatusFilter.SelectedItems).IsEquivalentTo(["Pending"]);
            await Assert.That(scenarioSource)
                .Contains("Page.WaitUntilSelectedItemsEqual(static page => page.ArmStatusFilter, new[] { \"Pending\" });");
            await Assert.That(scenarioSource)
                .Contains("Page.WaitUntilTextEquals(static page => page.ArmStatusFilter, \"Pending\");");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeRangeAndFolderSaveCompositeSteps()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("RangeFolder");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath));
        var page = MainWindowFlaUiPageFactory.Create(session);

        ClickElement(session, "ArmDesktopTabItem");
        page.SetDateRangeFilter(
            static candidate => candidate.ArmDateRangeFilter,
            new DateTime(2026, 4, 1),
            new DateTime(2026, 4, 30));
        ClickElement(session, "ArmDateRangeApplyButton");
        ReplaceText(session, "ArmNumericRangeFrom", "10.5");
        ReplaceText(session, "ArmNumericRangeTo", "42.25");
        ClickElement(session, "ArmNumericRangeApplyButton");
        ReplaceText(session, "ArmFolderExportPathInput", @"C:\Exports\Arm");
        ClickElement(session, "ArmFolderExportSelectButton");

        var scenarioSource = await SaveAndReadScenarioSourceAsync(session, outputDirectory.FullPath, scenarioName);

        using (Assert.Multiple())
        {
            await Assert.That(scenarioSource.Contains(
                "Page.SetDateRangeFilter(static page => page.ArmDateRangeFilter, new global::System.DateTime(2026, 4, 1), new global::System.DateTime(2026, 4, 30));",
                StringComparison.Ordinal)).IsEqualTo(true);
            await Assert.That(scenarioSource.Contains(
                "Page.SetNumericRangeFilter(static page => page.ArmNumericRangeFilter, 10.5, 42.25);",
                StringComparison.Ordinal)).IsEqualTo(true);
            await Assert.That(scenarioSource.Contains(
                "Page.SelectExportFolder(static page => page.ArmFolderExport, \"C:\\\\Exports\\\\Arm\");",
                StringComparison.Ordinal)).IsEqualTo(true);
            await Assert.That(scenarioSource.Contains("ArmDateRangeOpenButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmDateRangeApplyButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmNumericRangeOpenButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmNumericRangeApplyButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmFolderExportOpenButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmFolderExportSelectButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains(
                "Page.EnterText(static page => page.ArmFolderExportPathInput",
                StringComparison.Ordinal)).IsEqualTo(false);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderSmokeDialogNotificationAndShellSaveCompositeSteps()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        var scenarioName = CreateScenarioName("Composite");
        using var outputDirectory = TemporaryDirectory.Create("DotnetDebugRecorderSmoke");
        using var session = DesktopAppSession.Launch(CreateRecorderLaunchOptions(scenarioName, outputDirectory.FullPath));
        var page = MainWindowFlaUiPageFactory.Create(session);

        page
            .SelectTabItem(static candidate => candidate.ArmDesktopTabItem)
            .ConfirmDialog(static candidate => candidate.ArmDialog, "Delete selected")
            .WaitUntilNameEquals(static candidate => candidate.ArmDialogResultLabel, "Dialog confirmed")
            .DismissNotification(static candidate => candidate.ArmNotification)
            .WaitUntilNameEquals(static candidate => candidate.ArmNotificationStatusLabel, "Notification dismissed")
            .ActivateShellPane(static candidate => candidate.ArmShellNavigation, "Reports")
            .WaitUntilNameEquals(static candidate => candidate.ArmShellActivePaneLabel, "Reports");

        var scenarioSource = await SaveAndReadScenarioSourceAsync(session, outputDirectory.FullPath, scenarioName);
        var hasShellCompositeStep = scenarioSource.Contains(
                "Page.OpenOrActivateShellPane(static page => page.ArmShellNavigation, \"Reports\");",
                StringComparison.Ordinal)
            || scenarioSource.Contains(
                "Page.ActivateShellPane(static page => page.ArmShellNavigation, \"Reports\");",
                StringComparison.Ordinal);

        using (Assert.Multiple())
        {
            await Assert.That(scenarioSource.Contains(
                "Page.ConfirmDialog(static page => page.ArmDialog);",
                StringComparison.Ordinal)).IsEqualTo(true);
            await Assert.That(scenarioSource.Contains(
                "Page.DismissNotification(static page => page.ArmNotification);",
                StringComparison.Ordinal)).IsEqualTo(true);
            await Assert.That(hasShellCompositeStep).IsEqualTo(true);
            await Assert.That(scenarioSource.Contains("ArmDialogConfirmButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmNotificationDismissButton", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmShellNavigationList", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmShellPaneTabs", StringComparison.Ordinal)).IsEqualTo(false);
            await Assert.That(scenarioSource.Contains("ArmShellPaneReports", StringComparison.Ordinal)).IsEqualTo(false);
        }
    }

    private static DesktopAppLaunchOptions CreateRecorderLaunchOptions(
        string scenarioName,
        string outputDirectory,
        bool showOverlay = false)
    {
        var baseOptions = DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions(buildConfiguration: "Debug");
        return CreateRecorderLaunchOptions(baseOptions, scenarioName, outputDirectory, showOverlay);
    }

    private static void CopyInteractiveAuthoringProject(string source, string destination)
    {
        var solutionRoot = Path.GetFullPath(Path.Combine(source, "..", ".."));
        foreach (var buildFile in new[] { "Directory.Build.props", "Directory.Packages.props" })
            File.Copy(Path.Combine(solutionRoot, buildFile), Path.Combine(destination, buildFile));

        var projectPath = Directory.GetFiles(source, "*.csproj").Single();
        var project = XDocument.Load(projectPath);
        foreach (var reference in project.Descendants("ProjectReference").Attributes("Include"))
            reference.Value = Path.GetFullPath(reference.Value, source);
        project.Save(Path.Combine(destination, Path.GetFileName(projectPath)));

        foreach (var sourceDirectory in new[] { "Pages", "Tests" })
        foreach (var sourceFile in Directory.EnumerateFiles(Path.Combine(source, sourceDirectory), "*.cs", SearchOption.AllDirectories))
        {
            var destinationFile = Path.Combine(destination, Path.GetRelativePath(source, sourceFile));
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
            File.Copy(sourceFile, destinationFile);
        }
    }

    private static DesktopAppLaunchOptions CreateInteractiveRecorderLaunchOptions(string authoringProject, string outputDirectory)
    {
        var baseOptions = DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions(buildConfiguration: "Debug");
        var environmentVariables = new Dictionary<string, string?>(baseOptions.EnvironmentVariables, StringComparer.Ordinal)
        {
            [RecorderEnabledEnvironmentVariable] = "1",
            [RecorderScenarioEnvironmentVariable] = null,
            [RecorderOutputDirectoryEnvironmentVariable] = Path.GetFullPath(outputDirectory),
            [RecorderAuthoringProjectEnvironmentVariable] = authoringProject,
            [RecorderOverlayEnvironmentVariable] = "1",
            [RecorderDiagnosticsEnvironmentVariable] = "0"
        };

        return new DesktopAppLaunchOptions
        {
            ExecutablePath = baseOptions.ExecutablePath,
            WorkingDirectory = baseOptions.WorkingDirectory,
            Arguments = baseOptions.Arguments,
            EnvironmentVariables = environmentVariables,
            DisposeCallback = CreateRecorderDisposeCallback(baseOptions.DisposeCallback),
            MainWindowTimeout = baseOptions.MainWindowTimeout,
            PollInterval = baseOptions.PollInterval,
            WindowPlacement = baseOptions.WindowPlacement
        };
    }

    private static DesktopAppLaunchOptions CreateRecorderLaunchOptions(
        DesktopAppLaunchOptions baseOptions,
        string scenarioName,
        string outputDirectory,
        bool showOverlay = false)
    {
        ArgumentNullException.ThrowIfNull(baseOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(scenarioName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        var environmentVariables = new Dictionary<string, string?>(baseOptions.EnvironmentVariables, StringComparer.Ordinal)
        {
            [RecorderEnabledEnvironmentVariable] = "1",
            [RecorderScenarioEnvironmentVariable] = scenarioName,
            [RecorderOutputDirectoryEnvironmentVariable] = Path.GetFullPath(outputDirectory),
            [RecorderAuthoringProjectEnvironmentVariable] = ResolveAuthoringProjectDirectory(),
            [RecorderOverlayEnvironmentVariable] = showOverlay ? "1" : "0",
            [RecorderDiagnosticsEnvironmentVariable] = "1",
            [RecorderSaveHotkeyEnvironmentVariable] = "1"
        };

        return new DesktopAppLaunchOptions
        {
            ExecutablePath = baseOptions.ExecutablePath,
            WorkingDirectory = baseOptions.WorkingDirectory,
            Arguments = baseOptions.Arguments,
            EnvironmentVariables = environmentVariables,
            DisposeCallback = CreateRecorderDisposeCallback(baseOptions.DisposeCallback),
            MainWindowTimeout = baseOptions.MainWindowTimeout,
            PollInterval = baseOptions.PollInterval,
            WindowPlacement = baseOptions.WindowPlacement
        };
    }

    private static Action CreateRecorderDisposeCallback(Action? baseDisposeCallback)
    {
        var generatedControlsPath = Path.Combine(
            ResolveAuthoringProjectDirectory(),
            "Pages",
            "MainWindowPage.RecorderControls.g.cs");
        var removeGeneratedControls = !File.Exists(generatedControlsPath);

        return () =>
        {
            try
            {
                baseDisposeCallback?.Invoke();
            }
            finally
            {
                if (removeGeneratedControls)
                {
                    File.Delete(generatedControlsPath);
                }
            }
        };
    }

    private static async Task<string> SaveAndReadScenarioSourceAsync(
        DesktopAppSession session,
        string outputDirectory,
        string scenarioName)
    {
        var previousScenarioWriteTime = GetLatestScenarioWriteTimeUtc(outputDirectory, scenarioName);

        var scenarioPath = await WaitForScenarioFileAsync(
            outputDirectory,
            scenarioName,
            previousScenarioWriteTime,
            () =>
            {
                session.MainWindow.SetForeground();
                SendSaveHotkey(session.MainWindow);
            });
        return await File.ReadAllTextAsync(scenarioPath);
    }

    private static async Task<string> WaitForAutosaveScenarioSourceAsync(
        string outputDirectory,
        string scenarioName)
    {
        var pattern = $"MainWindowScenariosBase.{scenarioName}.autosave.*.g.cs.autosave";
        var scenarioPath = await WaitForScenarioFileAsync(
            outputDirectory,
            scenarioName,
            patternOverride: pattern);
        return await File.ReadAllTextAsync(scenarioPath);
    }

    private static string? TryReadScenarioSource(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void ClickElement(DesktopAppSession session, string automationId)
    {
        var element = FindElement(session, automationId);
        element.Focus();
        global::AppAutomation.FlaUI.Input.DesktopPointer.Click(element);
    }

    private static void ReplaceText(DesktopAppSession session, string automationId, string value)
    {
        var element = FindElement(session, automationId);
        element.Focus();
        element.AsTextBox().Text = value;
    }

    private static AutomationElement FindElement(DesktopAppSession session, string automationId)
    {
        return UiWait.Until(
            () => session.MainWindow.FindFirstDescendant(session.ConditionFactory.ByAutomationId(automationId)),
            static candidate => candidate is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            $"Element '{automationId}' was not found.")!;
    }

    private static AutomationElement FindElement(
        AutomationElement root,
        DesktopAppSession session,
        string automationId)
    {
        return UiWait.Until(
            () => root.FindFirstDescendant(session.ConditionFactory.ByAutomationId(automationId)),
            static candidate => candidate is not null,
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5), PollInterval = PollInterval },
            $"Element '{automationId}' was not found in the selected window.")!;
    }

    private static (string Id, string Text)[] WaitForRecorderPreviews(
        Window overlay,
        Func<bool> isRecorderReady,
        Predicate<(string Id, string Text)[]> ready,
        string timeoutMessage)
    {
        var conditions = overlay.Automation.ConditionFactory;
        var journalLocator = conditions.ByAutomationId("RecorderStepJournal");
        var textLocator = conditions.ByControlType(ControlType.Text);
        var wait = new UiWaitOptions { Timeout = SaveTimeout, PollInterval = PollInterval };
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            return UiWait.Until(
                () => FlaUiControlResolver.ReadTransientUiaLookup<(string Id, string Text)[]?>(() =>
                {
                    if (!isRecorderReady() || overlay.FindFirstDescendant(journalLocator) is not { } journal)
                    {
                        return null;
                    }

                    var previews = journal.FindAllDescendants(textLocator)
                        .Select(element => (Element: element, Id: element.Properties.AutomationId.ValueOrDefault))
                        .Where(preview => preview.Id?.StartsWith("RecorderStepPreview_", StringComparison.Ordinal) == true)
                        .OrderBy(preview => preview.Element.BoundingRectangle.Top)
                        .Select(preview => (preview.Id!, preview.Element.Name))
                        .ToArray();
                    return ready(previews) && isRecorderReady() ? previews : null;
                }, () => wait.Timeout - Stopwatch.GetElapsedTime(startedAt)),
                static previews => previews is not null, wait, timeoutMessage)!;
        }
        catch (COMException exception)
        {
            throw new InvalidOperationException(
                $"Recorder step journal read failed (HRESULT 0x{exception.HResult:X8}). {timeoutMessage}",
                exception);
        }
    }

    private static double ReadVerticalScrollPercent(AutomationElement element)
    {
        return element.Patterns.Scroll.PatternOrDefault?.VerticalScrollPercent.ValueOrDefault
            ?? throw new InvalidOperationException(
                $"Element '{element.AutomationId}' does not expose a Scroll pattern.");
    }

    private static void SendSaveHotkey(Window window)
    {
        var windowHandle = new IntPtr(window.Properties.NativeWindowHandle.Value);
        SendMessage(windowHandle, 0x0100u, new IntPtr((int)VirtualKeyShort.KEY_1), new IntPtr(0x00020001));
        SendMessage(windowHandle, 0x0101u, new IntPtr((int)VirtualKeyShort.KEY_1), new IntPtr(unchecked((int)0xC0020001)));
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(
        IntPtr windowHandle,
        uint message,
        IntPtr wordParameter,
        IntPtr longParameter);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static async Task<string> WaitForScenarioFileAsync(
        string outputDirectory,
        string scenarioName,
        DateTime? newerThanUtc = null,
        Action? retryAction = null,
        string? patternOverride = null)
    {
        var pattern = patternOverride
            ?? "MainWindowScenariosBase.RecorderScenarios.g.cs";
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Exception? lastReadError = null;
        var nextRetryAt = TimeSpan.Zero;

        while (stopwatch.Elapsed < SaveTimeout)
        {
            if (retryAction is not null && stopwatch.Elapsed >= nextRetryAt)
            {
                retryAction();
                nextRetryAt = stopwatch.Elapsed.Add(TimeSpan.FromSeconds(1));
            }

            var candidate = Directory.Exists(outputDirectory)
                ? Directory.EnumerateFiles(outputDirectory, pattern, SearchOption.TopDirectoryOnly)
                    .Where(path => newerThanUtc is null || File.GetLastWriteTimeUtc(path) > newerThanUtc.Value)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault()
                : null;

            if (candidate is not null)
            {
                try
                {
                    _ = await File.ReadAllTextAsync(candidate);
                    return candidate;
                }
                catch (IOException ex)
                {
                    lastReadError = ex;
                }
                catch (UnauthorizedAccessException ex)
                {
                    lastReadError = ex;
                }
            }

            await Task.Delay(PollInterval);
        }

        var existingFiles = Directory.Exists(outputDirectory)
            ? string.Join(", ", Directory.EnumerateFiles(outputDirectory).Select(Path.GetFileName))
            : "<missing output directory>";
        var diagnostics = ReadRecorderDiagnostics(outputDirectory);
        var message = $"Recorder scenario file '{pattern}' was not created in '{outputDirectory}'. Existing files: {existingFiles}. {diagnostics}";
        throw lastReadError is null ? new TimeoutException(message) : new TimeoutException(message, lastReadError);
    }

    private static DateTime? GetLatestScenarioWriteTimeUtc(string outputDirectory, string scenarioName)
    {
        if (!Directory.Exists(outputDirectory))
        {
            return null;
        }

        const string pattern = "MainWindowScenariosBase.RecorderScenarios.g.cs";
        return Directory.EnumerateFiles(outputDirectory, pattern, SearchOption.TopDirectoryOnly)
            .Select(File.GetLastWriteTimeUtc)
            .OrderByDescending(static timestamp => timestamp)
            .Cast<DateTime?>()
            .FirstOrDefault();
    }

    private static string ReadRecorderDiagnostics(string outputDirectory)
    {
        if (!Directory.Exists(outputDirectory))
        {
            return "Recorder diagnostics: <output directory missing>.";
        }

        var diagnosticFile = Directory.EnumerateFiles(outputDirectory, "*.recorder-diagnostics.log", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (diagnosticFile is null)
        {
            return "Recorder diagnostics: <none>.";
        }

        try
        {
            var content = File.ReadAllText(diagnosticFile);
            return $"Recorder diagnostics from '{Path.GetFileName(diagnosticFile)}': {content}";
        }
        catch (IOException ex)
        {
            return $"Recorder diagnostics file '{Path.GetFileName(diagnosticFile)}' could not be read: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            return $"Recorder diagnostics file '{Path.GetFileName(diagnosticFile)}' could not be read: {ex.Message}";
        }
    }

    private static string CreateScenarioName(string prefix)
    {
        return $"{prefix}_{Guid.NewGuid():N}";
    }

    private static string ResolveAuthoringProjectDirectory()
    {
        return Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "DotnetDebug.AppAutomation.Authoring"));
    }
}
