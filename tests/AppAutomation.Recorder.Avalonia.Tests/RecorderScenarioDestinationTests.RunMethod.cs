using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia.UI;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Recorder.Avalonia.Tests;

public sealed partial class RecorderScenarioDestinationTests
{
    [Test]
    public async Task RunMethodRejectsChangedSourceOrUntrustedHostBeforeTakingFocus()
    {
        if (!OperatingSystem.IsWindows()) Skip.Test("The Recorder method host requires Windows.");
        using var project = CreateMethodProject();
        var catalog = await ReadMethodCatalogAsync(project, MethodContext(project));
        var allowed = catalog.Choices.Single(choice => choice.Name == "Start").Reference;
        var source = project.SourcePath("Methods.cs");
        var executable = project.SourcePath("fixture.exe");
        var manifest = executable + ".recorder.json";
        static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        File.WriteAllText(executable, "never executed");
        File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(new
        {
            Protocol = 1, Configuration = "Release", Methods = new[] { allowed },
            Inputs = Directory.EnumerateFiles(project.RootPath, "*", SearchOption.AllDirectories)
                .Where(path => path != executable).ToDictionary(path => path, Hash),
            Runtime = new Dictionary<string, string> { [executable] = Hash(executable) }
        }));
        var config = new RecorderMethodRunner(executable, Hash(manifest));
        var runner = new LocalMethodRunner(config, project.RootPath);
        using var other = CreateMethodProject();
        await Assert.That(async () => { await new LocalMethodRunner(config, other.RootPath).ReadMethodsAsync(default); })
            .Throws<InvalidDataException>();
        await Assert.That((await runner.ReadMethodsAsync(default)).Single()).IsEqualTo(allowed);
        var requests = 0;
        (nint, nint) Confirm() { requests++; return default; }
        var noWindow = await runner.RunAsync(allowed, Confirm, default);
        await Assert.That(noWindow.Status).IsEqualTo(MethodRunResult.NotStarted);
        await Assert.That(noWindow.Failure!.Stage).IsEqualTo(RecorderRunStage.WindowBinding);
        await Assert.That(requests).IsEqualTo(1);
        await runner.RunAsync(allowed with { ScenarioType = "Other" }, Confirm, default);
        await runner.RunAsync(allowed with { DeclaringAssembly = "Other" }, Confirm, default);
        await runner.RunAsync(allowed with { DeclaringType = "Other" }, Confirm, default);
        var partial = project.SourcePath("Partial.cs");
        File.WriteAllText(partial, "namespace Sample.Authoring.Tests; public partial class MethodScenarios<T> { }");
        await runner.RunAsync(allowed, Confirm, default);
        File.Delete(partial);
        var original = File.ReadAllText(source);
        File.AppendAllText(source, "// changed without renaming");
        var stale = await runner.RunAsync(allowed, Confirm, default);
        await Assert.That(stale.Status).IsEqualTo(MethodRunResult.NotStarted);
        await Assert.That(stale.Failure!.Stage).IsEqualTo(RecorderRunStage.Preparation);
        await Assert.That(stale.Failure.ExceptionType).IsEqualTo(nameof(InvalidDataException));
        File.WriteAllText(source, original);
        File.AppendAllText(executable, "changed");
        await runner.RunAsync(allowed, Confirm, default);
        File.WriteAllText(executable, "never executed");
        File.AppendAllText(manifest, " ");
        await runner.RunAsync(allowed, Confirm, default);
        await Assert.That(requests).IsEqualTo(1);
    }

    [Test]
    public async Task RunMethodKeepsOneCallBetweenManualStepsAndProtectsTheRecording()
    {
        using var project = CreateMethodProject();
        var context = MethodContext(project);
        var catalog = await ReadMethodCatalogAsync(project, context);
        var method = catalog.Choices.Single(choice => choice.Name == "PrepareAsync");
        var runner = new ControlledRunner(method.Reference);
        var headless = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RecorderScenarioDestinationTests).Assembly);
        await headless.Dispatch<bool>(async () =>
        {
            var input = new TextBox();
            AutomationProperties.SetAutomationId(input, "ScenarioText");
            var applicationButton = new Button { Content = "Calculate" };
            AutomationProperties.SetAutomationId(applicationButton, "CalculateButton");
            var app = new Window { Content = new StackPanel { Children = { input, applicationButton } } };
            app.Show();
            var snapshots = new List<string>();
            using var session = new RecorderSession(app, project.Options, () => input, attachWindowHandlers: true,
                autosaveOperation: (steps, _, _) =>
                {
                    snapshots.AddRange(steps.Select(step => step.StringValue ?? ""));
                    return Task.FromResult(RecorderSaveResult.Completed("Fixture", null, null, 0, 0));
                }, methodRunner: runner);
            var overlay = new RecorderOverlay();
            overlay.Attach(session, project.Options);
            var panel = new Window { Width = 900, Height = 750, Content = overlay };
            panel.Show();

            void Enter(string text)
            {
                input.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });
                input.Text = text;
            }

            try
            {
                await session.ScenarioDiscoveryTaskForTesting;
                await session.MethodRegistration;
                await Assert.That(session.TrySelectScenarioDestination(context.Destination)).IsTrue();
                session.Start();
                Enter("before");
                await Assert.That(session.TryAppendMethodCall(session.MethodCallTarget, method, out _)).IsTrue();
                var id = session.StepJournal[^1].StepId;
                await Assert.That(runner.Calls).IsEqualTo(0);
                var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                session.SessionChanged += (_, _) =>
                {
                    if (runner.Calls > 0 && !session.MethodCapturePaused) finished.TrySetResult();
                };

                var button = overlay.GetVisualDescendants().OfType<Button>().Single(control =>
                    AutomationProperties.GetAutomationId(control) == $"RecorderRunMethod_{id:N}");
                await Assert.That(button.IsEnabled).IsTrue();
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
                await session.RunMethodAsync(id);
                await Assert.That(runner.Calls).IsEqualTo(1);
                await Assert.That(session.IsBusy).IsTrue();
                await Assert.That((await session.SaveAsync()).Success).IsFalse();
                Enter("hidden-synthetic-marker");
                applicationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                session.RemoveStep(id);
                await Assert.That(session.StepCount).IsEqualTo(2);
                runner.End.SetResult(new(MethodRunResult.Completed));
                await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));

                // A delayed application event is not the first manual action after the method.
                applicationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.That(session.StepCount).IsEqualTo(2);
                await session.RunMethodAsync(id);
                await Assert.That(runner.Calls).IsEqualTo(1);
                Enter("after");
                session.Stop();
                await Assert.That(session.MethodRunStatus).IsNull();
                await Assert.That(session.StepCount).IsEqualTo(3);
                await Assert.That(session.StepJournal[0].Preview).Contains("before");
                await Assert.That(session.StepJournal[1].Preview).IsEqualTo("await PrepareAsync();");
                await Assert.That(session.StepJournal[2].Preview).Contains("after");
                var save = await session.SaveAsync();
                await Assert.That(save.Success).IsTrue().Because(save.Message);
                var source = await File.ReadAllTextAsync(save.ScenarioFilePath!);
                await Assert.That(source.Split("await PrepareAsync();").Length).IsEqualTo(2);
                await Assert.That(source + string.Join("", snapshots)).DoesNotContain("hidden-synthetic-marker");
                await Assert.That(runner.Calls).IsEqualTo(1);
            }
            finally
            {
                panel.Close();
                app.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    [Test]
    public async Task RunMethodHonoursRegistrationFailureCancellationAndStop()
    {
        using var project = CreateMethodProject();
        var context = MethodContext(project);
        var catalog = await ReadMethodCatalogAsync(project, context);
        var method = catalog.Choices.Single(choice => choice.Name == "Start");
        var headless = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RecorderScenarioDestinationTests).Assembly);
        await headless.Dispatch<bool>(async () =>
        {
            var runner = new ControlledRunner(method.Reference);
            using var session = new RecorderSession(new Window(), project.Options, null, false,
                autosaveOperation: (_, _, _) => Task.FromResult(RecorderSaveResult.Completed("Fixture", null, null, 0, 0)),
                methodRunner: runner);
            await session.ScenarioDiscoveryTaskForTesting;
            await Assert.That(session.TrySelectScenarioDestination(context.Destination)).IsTrue();
            session.Start();
            await Assert.That(session.TryAppendMethodCall(session.MethodCallTarget, method, out _)).IsTrue();
            var id = session.StepJournal.Single().StepId;
            session.SetStepIgnored(id, true);
            await session.RunMethodAsync(id);
            session.SetStepIgnored(id, false);
            await Assert.That(session.TryAppendMethodCall(session.MethodCallTarget,
                catalog.Choices.Single(choice => choice.Name == "FromRoot"), out _)).IsTrue();
            await session.RunMethodAsync(session.StepJournal[^1].StepId);
            await session.RunMethodAsync(id); // Earlier step requires confirmation.
            await Assert.That(runner.Calls).IsEqualTo(0);

            session.SetDiagnosticLogFileEnabled(true);
            var failure = new RecorderRunFailure(RecorderRunStage.Execution, nameof(TimeoutException),
                "SignIn", "Scenario.cs", 27, "EnterText", "PasswordTextBox", 3000);
            runner.End.SetResult(new(MethodRunResult.Failed, failure));
            await session.RunMethodAsync(id, confirmed: true);
            await Assert.That(session.AwaitingMethodResume).IsTrue();
            var log = await File.ReadAllTextAsync(session.DiagnosticLogFilePath);
            await Assert.That(log).Contains("EventId=4110 EventName=MethodRunFailed");
            await Assert.That(log).Contains($"Scenario={method.Reference.ScenarioType} Method=Start Result=Failed");
            await Assert.That(log).Contains("Exception=TimeoutException");
            await Assert.That(log).Contains("Source=Scenario.cs:27");
            await Assert.That(log).Contains("Operation=EnterText Control=PasswordTextBox TimeoutMs=3000");
            await Assert.That(log).DoesNotContain("SaveFailed");
            await Assert.That(log).DoesNotContain("FromRoot");
            session.ResumeAfterMethod();
            await Assert.That(session.IsBusy).IsFalse();

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var stop = attempt == 1;
                runner.Reset();
                var run = session.RunMethodAsync(id, confirmed: true);
                await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
                if (stop) session.Stop();
                else session.CancelMethodRun();
                await Assert.That(runner.Token.IsCancellationRequested).IsTrue();
                await Assert.That(session.IsBusy).IsTrue();
                runner.End.SetResult(new(stop ? MethodRunResult.Unknown : MethodRunResult.Cancelled));
                await run;
                await Assert.That(session.AwaitingMethodResume).IsEqualTo(!stop);
                var events = await File.ReadAllTextAsync(session.DiagnosticLogFilePath);
                await Assert.That(events.Split("EventName=MethodRunFailed").Length).IsEqualTo(stop ? 3 : 2);
                session.ResumeAfterMethod();
            }
            await Assert.That(session.State).IsEqualTo(RecorderSessionState.Off);
            await Assert.That(session.LatestStatus).Contains("The result is unknown");
            session.Start();
            await Assert.That(session.MethodRunStatus).IsNull();
            await Assert.That(session.RunWarning(id)).Contains("has already run");
            await Assert.That(runner.Calls).IsEqualTo(3);
            await Assert.That(session.StepCount).IsEqualTo(2);
            return true;
        }, CancellationToken.None);
    }

    [Test]
    public async Task RunMethodUsesOnlyTheSelectedRegisteredDestination()
    {
        using var project = CreateMethodProject();
        File.WriteAllText(project.SourcePath("Targets.cs"), """
            namespace Sample.Authoring.Tests;
            public class CommonBase<T,U> { protected void OpenWorkspace() {} }
            public class OrdersBase<T,U> : CommonBase<U,T>
            {
                protected void CreateEmpty() {}
                protected static void CreateWithItem() {}
            }
            public partial class CreateTests<T,U> : OrdersBase<T,U> {}
            public partial class UpdateTests<T,U> : OrdersBase<T,U> {}
            public partial class ContactsTests<T,U> : CommonBase<T,U> {}
            """);
        var contexts = new[] { MethodContext(project, "CreateTests"), MethodContext(project, "UpdateTests"),
            MethodContext(project, "ContactsTests") };
        var catalogs = await Task.WhenAll(contexts.Select(context => ReadMethodCatalogAsync(project, context)));
        var registered = catalogs.SelectMany(catalog => catalog.Choices).Select(item => item.Reference).ToArray();
        await Assert.That(registered.Distinct().Count()).IsEqualTo(7);
        var headless = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RecorderScenarioDestinationTests).Assembly);
        await headless.Dispatch<bool>(async () =>
        {
            var runner = new ControlledRunner(registered);
            runner.End.SetResult(new(MethodRunResult.Completed));
            using var session = new RecorderSession(new Window(), project.Options, null, false,
                autosaveOperation: (_, _, _) => Task.FromResult(RecorderSaveResult.Completed("Fixture", null, null, 0, 0)),
                methodRunner: runner);
            await session.ScenarioDiscoveryTaskForTesting;
            await session.MethodRegistration;
            string? oldTarget = null;
            var first = catalogs[0].Choices.Single(item => item.Name == "OpenWorkspace");
            for (var i = 0; i < contexts.Length; i++)
            {
                await Assert.That(session.TrySelectScenarioDestination(contexts[i].Destination)).IsTrue();
                session.Start();
                if (oldTarget is not null)
                {
                    await Assert.That(session.TryAppendMethodCall(oldTarget, first, out _)).IsFalse();
                    await Assert.That(session.TryAppendMethodCall(session.MethodCallTarget, first, out _)).IsFalse();
                }
                var entry = catalogs[i].Choices.Single(item => item.Name == "OpenWorkspace");
                await Assert.That(session.TryAppendMethodCall(session.MethodCallTarget, entry, out _)).IsTrue();
                var id = session.StepJournal.Single().StepId;
                await Assert.That(session.RunBlockedReason(id)).IsNull();
                await Assert.That(runner.Calls).IsEqualTo(i);
                await session.RunMethodAsync(id);
                await Assert.That(runner.Last).IsEqualTo(entry.Reference);
                await Assert.That(runner.Calls).IsEqualTo(i + 1);
                oldTarget = session.MethodCallTarget;
                session.Stop();
                session.Clear();
            }
            return true;
        }, CancellationToken.None);
    }

    private sealed class ControlledRunner(params RecordedMethodReference[] allowed) : IRecorderMethodRunner
    {
        public RecordedMethodReference? Last { get; private set; }
        public int Calls { get; private set; }
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource Started { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MethodRunOutcome> End { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Reset()
        {
            Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            End = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task<IReadOnlySet<RecordedMethodReference>> ReadMethodsAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlySet<RecordedMethodReference>>(allowed.ToHashSet());

        public Task<MethodRunOutcome> RunAsync(RecordedMethodReference reference,
            Func<(nint Window, nint Overlay)> confirm, CancellationToken token)
        {
            if (!allowed.Contains(reference)) throw new InvalidOperationException();
            Last = reference;
            Calls++;
            Token = token;
            Started.TrySetResult();
            return End.Task;
        }
    }
}
