using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Session;
using AppAutomation.TestHost.Avalonia;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed partial class DotnetDebugRecorderDesktopSmokeTests
{
    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderLogsTextWaitFailuresAndBlocksLegacyInputAfterFocusLoss()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var workspace = TemporaryDirectory.Create("RecorderFailures");
        var project = workspace.CreateDirectory("Authoring");
        File.WriteAllText(Path.Combine(project, "FailureScenario.cs"), FailureMethods);
        var (host, hash) = await BuildIsolatedHost(workspace, project, program: FailureHost);
        var output = Path.Combine(project, "Recorded");
        var options = CreateRecorderLaunchOptions("LiveFailures", output, showOverlay: true);
        var environment = (Dictionary<string, string?>)options.EnvironmentVariables;
        environment[RecorderAuthoringProjectEnvironmentVariable] = project;
        environment["APPAUTOMATION_METHOD_HOST"] = host;
        environment["APPAUTOMATION_METHOD_HOST_SHA256"] = hash;
        using var session = DesktopAppSession.Launch(options);
        using var automation = new UIA3Automation();
        var conditions = automation.ConditionFactory;
        var owned = conditions.ByProcessId(session.MainWindow.Properties.ProcessId.Value);
        var desktop = automation.GetDesktop();
        var wait = new UiWaitOptions { Timeout = SaveTimeout, PollInterval = PollInterval };
        Window WindowNamed(string name) => UiWait.Until(
            () => desktop.FindFirstChild(owned.And(conditions.ByName(name)))?.AsWindow(),
            window => window != null, wait, name)!;
        var overlay = WindowNamed("AppAutomation Recorder");
        var app = WindowNamed("DotnetDebug - Math Operations Showcase");
        var page = new MainWindowPage(new FlaUiControlResolver(app, conditions));
        var input = page.NumbersInput.Text;
        var history = page.HistoryList.Items.Count;
        var record = FindElement(overlay, session, "RecordButton").AsButton();
        var count = 0;

        async Task<string> RunFailure(string method, string exception, bool asynchronous = false)
        {
            var (step, run) = AddMethodStep(session, overlay, method, ++count, wait, asynchronous);
            var file = Directory.EnumerateFiles(output, "*.recorder-diagnostics.log", SearchOption.AllDirectories).Single();
            const string marker = "EventName=MethodRunFailed";
            await Assert.That((await File.ReadAllTextAsync(file)).Split(marker).Length).IsEqualTo(count);
            run.Invoke();
            UiWait.Until(() => overlay.FindFirstDescendant(conditions.ByAutomationId("RecorderRunStatus_" + step))?.Name,
                text => text?.StartsWith("Метод завершился с ошибкой", StringComparison.Ordinal) == true,
                wait, $"Expected a failure for {method}.");
            var log = await File.ReadAllTextAsync(file);
            var entries = log.Split(marker);
            await Assert.That(entries.Length).IsEqualTo(count + 1);
            await Assert.That(log).DoesNotContain("private-marker");
            await Assert.That(log).DoesNotContain("SaveFailed");
            var line = entries[^1].Trim().Split('\n')[0];
            await Assert.That(line).Contains($"Method={method} Result=Failed Stage=Execution");
            await Assert.That(line).Contains($"Exception={exception}");
            FindElement(overlay, session, "RecorderResumeMethod_" + step).AsButton().Invoke();
            WaitForRecorderPreviews(overlay, () => record is { Name: "Stop", IsEnabled: true },
                rows => rows.Length == count, "Method input leaked into the recording.");
            return line;
        }

        var equals = await RunFailure("CheckEquals", "TimeoutException");
        var contains = await RunFailure("CheckContainsAsync", "TimeoutException", asynchronous: true);
        await RunFailure("CheckLostFocus", "PointerInterferenceException");
        await Assert.That(page.NumbersInput.Text).IsEqualTo(input);
        await Assert.That(page.HistoryList.Items.Count).IsEqualTo(history);
        await Assert.That(equals).Contains("Operation=WaitUntilTextEquals Control=ResultText TimeoutMs=1200");
        await Assert.That(contains).Contains("Operation=WaitUntilTextContains Control=NumbersInput TimeoutMs=1200");
    }

    private const string FailureMethods = """
        using System;
        using System.Threading.Tasks;
        using AppAutomation.Abstractions;
        namespace DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;

        public abstract partial class MainWindowScenariosBase<TSession>
        {
            public Action LegacyInput { get; set; } = null!;

            [RecorderMethod]
            protected void CheckEquals()
            {
                Console.WriteLine("private-marker-stdout");
                Page.WaitUntilTextEquals(p => p.ResultText, "private-marker-value", 1200);
            }

            [RecorderMethod]
            protected async Task CheckContainsAsync()
            {
                await Task.Yield();
                Console.Error.WriteLine("private-marker-stderr");
                Page.WaitUntilTextContains(p => p.NumbersInput, "private-marker-token", 1200);
            }

            [RecorderMethod]
            protected void CheckLostFocus() => LegacyInput();
        }
        """;

    private const string FailureHost = """
        using System.Runtime.InteropServices;
        using AppAutomation.FlaUI;
        using AppAutomation.FlaUI.Extensions;
        using AppAutomation.FlaUI.Input;
        using AppAutomation.FlaUI.Session;
        using AppAutomation.TUnit;
        using DotnetDebug.AppAutomation.Authoring.Pages;
        using DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;
        using DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;
        using FlaUI.Core.AutomationElements;

        return await new RecorderMethodHost<Probe>(typeof(MainWindowScenariosBase<>), Probe.Bind).RunAsync(args);

        sealed class Probe : MainWindowScenariosBase<SessionStub>
        {
            public static Task Bind(Probe scenario, DesktopAppSession desktop, Func<Task> invoke)
            {
                scenario.LegacyInput = () =>
                {
                    var app = desktop.MainWindow;
                    var cf = desktop.ConditionFactory;
                    var button = app.FindFirstDescendant(cf.ByAutomationId("CalculateButton")).AsButton();
                    var input = app.FindFirstDescendant(cf.ByAutomationId("NumbersInput")).AsTextBox();
                    var recorder = app.Automation.GetDesktop().FindFirstChild(cf.ByProcessId(app.Properties.ProcessId.Value)
                        .And(cf.ByName("AppAutomation Recorder"))).AsWindow();
                    var recorderHandle = recorder.Properties.NativeWindowHandle.Value;
                    recorder.SetForeground();
                    AppAutomation.Abstractions.UiWait.Until(GetForegroundWindow, handle => handle == recorderHandle,
                        timeoutMessage: "The focus change was not confirmed.");
                    try { button.ClickButton(); }
                    catch (PointerInterferenceException)
                    {
                        TextBoxExtensions.EnterText(input, "100 50");
                        throw new InvalidOperationException("Text input was not blocked.");
                    }
                    throw new InvalidOperationException("The button was not blocked.");
                };
                return scenario.WithBorrowedPageAsync(new SessionStub(), MainWindowFlaUiPageFactory.Create(desktop), invoke);
            }

            [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
            protected override SessionStub LaunchSession() => throw new NotSupportedException();
            protected override MainWindowPage CreatePage(SessionStub session) => throw new NotSupportedException();
        }

        sealed class SessionStub : IUiTestSession { public void Dispose() { } }
        """;
}
