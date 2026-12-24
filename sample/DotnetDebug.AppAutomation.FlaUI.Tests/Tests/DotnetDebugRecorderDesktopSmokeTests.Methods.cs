using System.Diagnostics;
using System.Xml.Linq;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Session;
using AppAutomation.TestHost.Avalonia;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed partial class DotnetDebugRecorderDesktopSmokeTests
{
    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderMethodHostDescribesOnlyTheBoundProjectAndRefusesChangedSource()
    {
        using var workspace = TemporaryDirectory.Create("RecorderMethodBuild");
        var project = workspace.CreateDirectory("Authoring");
        var (host, fingerprint) = await BuildIsolatedHost(workspace, project);
        var manifest = host + ".recorder.json";
        var bytes = await File.ReadAllBytesAsync(manifest);
        await Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))).IsEqualTo(fingerprint);
        using var document = System.Text.Json.JsonDocument.Parse(bytes);
        var method = document.RootElement.GetProperty("Methods").EnumerateArray().Single();
        await Assert.That(method.GetProperty("Name").GetString()).IsEqualTo("CalculateExample");
        var source = Directory.GetFiles(project, "MainWindowScenariosBase.cs", SearchOption.AllDirectories).Single();
        await File.AppendAllTextAsync(source, "// simulate a stale build");
        await Assert.That(async () => { await RunToolAsync(host, "--describe"); }).Throws<InvalidOperationException>();
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderRunsMethodInOriginalWindowAndKeepsOnlyManualSteps()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var workspace = TemporaryDirectory.Create("RecorderRunMethod");
        var project = workspace.CreateDirectory("Authoring");
        var (host, fingerprint) = await BuildIsolatedHost(workspace, project);
        var output = Path.Combine(project, "Recorded");
        const string scenario = "TryLiveMethod";
        var options = CreateRecorderLaunchOptions(scenario, output, true);
        var environment = (Dictionary<string, string?>)options.EnvironmentVariables;
        environment[RecorderAuthoringProjectEnvironmentVariable] = project;
        environment["APPAUTOMATION_METHOD_HOST"] = host;
        environment["APPAUTOMATION_METHOD_HOST_SHA256"] = fingerprint;
        using var session = DesktopAppSession.Launch(options);
        using var automation = new UIA3Automation();
        var (_, save) = await RecordMethodAndContinue(session, automation, "CalculateExample", 6);
        save.Invoke();
        var source = await File.ReadAllTextAsync(await WaitForScenarioFileAsync(output, scenario));
        await Assert.That(source.Split("CalculateExample();").Length).IsEqualTo(2);
        await Assert.That(source).DoesNotContain("48 18 30");
        await Assert.That(source).Contains("7 5");
        await Assert.That(source).DoesNotContain("CalculateButton");
        await RunToolAsync("dotnet", "build", project, "-c", "Release", "--no-restore", "-v:q");
    }

    private static async Task<(Window Overlay, Button Save)> RecordMethodAndContinue(
        DesktopAppSession session, UIA3Automation automation, string method, int result,
        Action<Window, UiWaitOptions>? selectAndStart = null)
    {
        var pid = session.MainWindow.Properties.ProcessId.Value;
        var conditions = automation.ConditionFactory;
        var desktop = automation.GetDesktop();
        var owned = conditions.ByProcessId(pid);
        var wait = new UiWaitOptions { Timeout = SaveTimeout, PollInterval = PollInterval };
        Window WindowNamed(string name) => UiWait.Until(
            () => desktop.FindFirstChild(owned.And(conditions.ByName(name)))?.AsWindow(),
            window => window != null, wait, name)!;
        var overlay = WindowNamed("AppAutomation Recorder");
        var app = WindowNamed("DotnetDebug - Math Operations Showcase");
        var hwnd = app.Properties.NativeWindowHandle.Value;
        var page = new MainWindowPage(new FlaUiControlResolver(app, conditions));
        if (selectAndStart is not null)
        {
            // Reusing the window must not require UIA to enumerate earlier, virtualized calculations.
            page.ClickButton(p => p.ClearHistoryButton);
            UiWait.Until(() => page.HistoryList.Items.Count, count => count == 0, wait,
                "The calculation history was not cleared before recording.");
            selectAndStart(overlay, wait);
        }

        var record = FindElement(overlay, session, "RecordButton").AsButton();
        var save = FindElement(overlay, session, "SaveButton").AsButton();
        bool RecordingReady() => record is { Name: "Stop", IsEnabled: true };
        var (step, runButton) = AddMethodStep(session, overlay, method, 1, wait);
        await Assert.That(runButton.Name).IsEqualTo("Run method");
        await Assert.That(FindElement(overlay, session, "RecorderRunStatus_" + step).Name)
            .Contains("Actions inside the method won’t be recorded.");
        await Assert.That(page.HistoryList.Items.Count).IsEqualTo(0);
        runButton.Invoke();
        UiWait.Until(() => overlay.FindFirstDescendant(conditions.ByAutomationId("RecorderRunStatus_" + step))?.Name,
            text => text?.StartsWith("Completed", StringComparison.Ordinal) == true, wait, "Live execution did not complete.");

        await Assert.That(app.Properties.NativeWindowHandle.Value).IsEqualTo(hwnd);
        var expected = $"GCD = {result}";
        var history = UiWait.Until(() => page.HistoryList.Items,
            items => items.Any(item => item.Text?.Contains($"| Result: {expected} |", StringComparison.Ordinal) == true),
            wait, $"No history entry for {method} with result {expected}.");
        await Assert.That(history.Count).IsEqualTo(1);
        await Assert.That(page.ResultText.Text).IsEqualTo(expected);
        var input = FindElement(app, session, "NumbersInput");
        input.Focus();
        UiWait.Until(() => GetForegroundWindow() == hwnd && input.Properties.HasKeyboardFocus.Value,
            ready => ready, wait, "The original client did not regain keyboard focus on NumbersInput.");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type("7 5");
        WaitForRecorderPreviews(overlay, RecordingReady, rows => rows.Length == 2 && rows[1].Text.Contains("7 5", StringComparison.Ordinal),
            "Next manual edit was not captured exactly once.");
        record.Invoke();
        UiWait.Until(() => record.Name == "Record" && save.IsEnabled, ready => ready, wait, "Save is unavailable.");
        await Assert.That(page.HistoryList.Items.Count).IsEqualTo(1);
        return (overlay, save);
    }

    private static (string Step, Button Run) AddMethodStep(DesktopAppSession session, Window overlay, string method,
        int count, UiWaitOptions wait, bool asynchronous = false)
    {
        var conditions = overlay.Automation.ConditionFactory;
        var desktop = overlay.Automation.GetDesktop();
        var owned = conditions.ByProcessId(overlay.Properties.ProcessId.Value);
        var record = FindElement(overlay, session, "RecordButton").AsButton();
        // Invoke the actual buttons without taking the foreground away from the client.
        FindElement(overlay, session, "RecorderCallMethod").AsButton().Invoke();
        var item = UiWait.Until(() => desktop.FindAllChildren(owned)
                .Select(window => window.FindFirstDescendant(conditions.ByAutomationId("RecorderMethod_" + method)))
                .FirstOrDefault(candidate => candidate is { IsOffscreen: false, IsEnabled: true }),
            candidate => candidate != null, wait, "The registered method was not offered.")!;
        item.AsButton().Invoke();
        var statement = (asynchronous ? "await " : "") + $"{method}();";
        var previews = WaitForRecorderPreviews(overlay, () => record is { Name: "Stop", IsEnabled: true },
            rows => rows.Length == count && rows[^1].Text == statement, $"Expected a new step: {statement}");
        var step = previews[^1].Id["RecorderStepPreview_".Length..];
        var run = conditions.ByAutomationId("RecorderRunMethod_" + step);
        var runButton = UiWait.Until(() => overlay.FindFirstDescendant(run),
            button => button is { IsEnabled: true, IsOffscreen: false }, wait, "The registered method is unavailable.")!;
        return (step, runButton.AsButton());
    }

    private static async Task<(string Host, string Hash)> BuildIsolatedHost(TemporaryDirectory workspace, string project,
        bool multiple = false, string? program = null, string? destinations = null, string configuration = "Release")
    {
        var authoring = ResolveAuthoringProjectDirectory();
        CopyInteractiveAuthoringProject(authoring, project);
        var source = Path.GetFullPath(Path.Combine(authoring, "..", "DotnetDebug.RecorderHost"));
        var host = workspace.CreateDirectory("Host");
        var authoringFile = Directory.GetFiles(project, "*.csproj").Single();
        var authoringXml = XDocument.Load(authoringFile);
        var import = authoringXml.Root!.Elements("Import").Single();
        import.SetAttributeValue("Project", Path.GetFullPath(import.Attribute("Project")!.Value, authoring));
        import.Attribute("Condition")?.Remove();
        if (multiple) AddMethodDestinations(workspace, project, authoringXml, import.Attribute("Project")!.Value);
        if (destinations != null) File.WriteAllText(Path.Combine(project, "Destinations.cs"), destinations);
        authoringXml.Save(authoringFile);

        var hostXml = XDocument.Load(Path.Combine(source, "DotnetDebug.RecorderHost.csproj"));
        foreach (var item in hostXml.Descendants().Attributes("Include"))
            item.Value = item.Value.Contains("DotnetDebug.AppAutomation.Authoring", StringComparison.Ordinal)
                ? authoringFile : Path.GetFullPath(item.Value, source);
        hostXml.Save(Path.Combine(host, "DotnetDebug.RecorderHost.csproj"));
        if (multiple || program != null)
            File.WriteAllText(Path.Combine(host, "Program.cs"), program ?? MultipleDestinationHost);
        else
            File.Copy(Path.Combine(source, "Program.cs"), Path.Combine(host, "Program.cs"));
        File.Copy(Path.Combine(project, "Directory.Build.props"), Path.Combine(host, "Directory.Build.props"));
        File.Copy(Path.Combine(project, "Directory.Packages.props"), Path.Combine(host, "Directory.Packages.props"));
        if (multiple) await RunToolAsync("dotnet", "build", project, "-c", "Debug", "-v:q");
        return await BuildAndDescribeHost(host, configuration);
    }

    private static async Task<(string Host, string Hash)> BuildAndDescribeHost(string host, string configuration)
    {
        await RunToolAsync("dotnet", "build", host, "-c", configuration, "-v:q");
        var exe = Path.Combine(host, "bin", configuration, "net10.0-windows7.0", "DotnetDebug.RecorderHost.exe");
        return (exe, (await RunToolAsync(exe, "--describe")).Trim());
    }

    private static async Task<string> RunToolAsync(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var tool = Process.Start(start)!;
        var stdout = tool.StandardOutput.ReadToEndAsync();
        var stderr = tool.StandardError.ReadToEndAsync();
        await tool.WaitForExitAsync();
        if (tool.ExitCode != 0) throw new InvalidOperationException($"{executable}: {await stdout} {await stderr}");
        return await stdout;
    }
}
