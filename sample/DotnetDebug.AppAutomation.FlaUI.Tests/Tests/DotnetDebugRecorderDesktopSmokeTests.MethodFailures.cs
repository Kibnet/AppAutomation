using System.Text.Json;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI;
using AppAutomation.Recorder.Avalonia;
using AppAutomation.TestHost.Avalonia;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed partial class DotnetDebugRecorderDesktopSmokeTests
{
    [Test]
    public async Task RecorderMethodHostSeparatesBindingFailureCancellationAndLostCompletion()
    {
        var target = new FailingScenario();
        var attempt = Guid.NewGuid();
        var start = RecorderMethodDeclaration.Find(typeof(FailingScenario), nameof(FailingScenario.Complete));
        var invocation = new RecorderMethodHost.Invocation(start);
        var failed = Task.FromException(new InvalidOperationException("private-marker"));
        var binding = await invocation.ResultAsync(attempt, failed);
        await Assert.That(binding.State).IsEqualTo("notStarted");
        await Assert.That(binding.Failure!.Stage).IsEqualTo(RecorderRunStage.WindowBinding);
        await Assert.That(target.Calls).IsEqualTo(0);

        await invocation.Invoke(target);
        var cleanup = await invocation.ResultAsync(attempt, failed);
        await Assert.That(cleanup.State).IsEqualTo("unknown");
        await Assert.That(cleanup.Failure!.Stage).IsEqualTo(RecorderRunStage.Detach);
        var lateCancel = await invocation.ResultAsync(attempt, Task.FromCanceled(new CancellationToken(true)));
        await Assert.That(lateCancel.State).IsEqualTo("unknown");
        await Assert.That(target.Calls).IsEqualTo(1);
        await Assert.That(MethodRunOutcome.FromReply(attempt, null).Status).IsEqualTo(MethodRunResult.Unknown);
        var stale = new RecorderRunMessage(attempt, "notStarted", new(RecorderRunStage.Preparation));
        await Assert.That(MethodRunOutcome.FromReply(attempt, stale).Status).IsEqualTo(MethodRunResult.Unknown);
        await Assert.That(MethodRunOutcome.FromReply(attempt, binding).Status).IsEqualTo(MethodRunResult.NotStarted);

        var cancel = new RecorderMethodHost.Invocation(
            RecorderMethodDeclaration.Find(typeof(FailingScenario), nameof(FailingScenario.Cancel)));
        var cancelled = await cancel.ResultAsync(attempt, Task.Run(() => cancel.Invoke(target)));
        await Assert.That(cancelled.State).IsEqualTo("cancelled");
        await Assert.That(cancelled.Failure).IsNull();
    }

    [Test]
    public async Task RecorderMethodHostReportsOnlySafeDetailsFromTheInvokedHelper()
    {
        var target = new FailingScenario();
        using var temp = TemporaryDirectory.Create("RecorderFailures");
        var writer = new RecorderDiagnosticWriter(new AppAutomationRecorderOptions(),
            new RecorderOutputDescription(false, string.Empty, temp.FullPath, null), NullLogger.Instance);
        async Task<MethodRunOutcome> Run(string name)
        {
            var attempt = Guid.NewGuid();
            var invocation = new RecorderMethodHost.Invocation(RecorderMethodDeclaration.Find(typeof(FailingScenario), name));
            var reply = await invocation.ResultAsync(attempt, Task.Run(() => invocation.Invoke(target)));
            var json = JsonSerializer.Serialize(reply);
            await Assert.That(json).DoesNotContain("private-marker");
            await Assert.That(json).DoesNotContain("TargetInvocationException");
            await Assert.That(json).DoesNotContain("ExpectedValue");
            var received = JsonSerializer.Deserialize<RecorderRunMessage>(json);
            await Assert.That(MethodRunOutcome.FromReply(Guid.NewGuid(), received).Status).IsEqualTo(MethodRunResult.Unknown);
            var result = MethodRunOutcome.FromReply(attempt, received);
            writer.AppendMethodFailure(new("project", nameof(FailingScenario), "sample", nameof(FailingScenario),
                name, null, name == nameof(FailingScenario.SignInAsync)), result);
            return result;
        }

        var sync = await Run(nameof(FailingScenario.Start));
        await Assert.That(sync.Status).IsEqualTo(MethodRunResult.Failed);
        await Assert.That(sync.Failure!.ExceptionType).IsEqualTo(nameof(FormatException));
        await Assert.That(sync.Failure.Stage).IsEqualTo(RecorderRunStage.Execution);
        var asyncFailure = await Run(nameof(FailingScenario.SignInAsync));
        await Assert.That(asyncFailure.Status).IsEqualTo(MethodRunResult.Failed);
        var details = asyncFailure.Failure!;
        await Assert.That(details.ExceptionType).IsEqualTo(nameof(TimeoutException));
        await Assert.That(details.Control).IsEqualTo("PasswordTextBox");
        await Assert.That(details.Operation).IsEqualTo("EnterText");
        await Assert.That(details.TimeoutMs).IsEqualTo(3000L);
        await Assert.That(details.File).IsEqualTo("DotnetDebugRecorderDesktopSmokeTests.MethodFailures.cs");
        await Assert.That(details.Line).IsGreaterThan(0);
        await Assert.That(target.Calls).IsEqualTo(2);
        var log = await File.ReadAllTextAsync(writer.FilePath);
        await Assert.That(writer.EntryCount).IsEqualTo(2);
        await Assert.That(log).Contains("Method=Start Result=Failed Stage=Execution");
        await Assert.That(log).Contains("Exception=FormatException");
        await Assert.That(log).Contains("Method=SignInAsync Result=Failed Stage=Execution");
        await Assert.That(log).Contains("Exception=TimeoutException");
        await Assert.That(log).Contains("Operation=EnterText Control=PasswordTextBox TimeoutMs=3000");
        await Assert.That(log).DoesNotContain("private-marker");
        var untrusted = details with { Operation = "private_marker", Control = "private_marker", File = @"C:\private_marker\file.cs" };
        await Assert.That(untrusted.Describe()).DoesNotContain("private_marker");
        writer.SetEnabled(false);
        writer.AppendMethodFailure(new("project", "Sample", "sample", "Base", "Disabled", null, false), sync);
        await Assert.That(await File.ReadAllTextAsync(writer.FilePath)).IsEqualTo(log);
    }

    private sealed class FailingScenario
    {
        public int Calls { get; private set; }

        public void Complete() => Calls++;
        public static void Cancel() => throw new OperationCanceledException("private-marker");

        public void Start()
        {
            Calls++;
            throw new FormatException("private-marker");
        }

        public async Task SignInAsync()
        {
            Calls++;
            await Task.Yield();
            var context = new UiFailureContext("EnterText", "test", TimeSpan.FromSeconds(3), default, default,
                new UiRuntimeCapabilities("test"), [], ControlPropertyName: "PasswordTextBox",
                LocatorValue: "private-marker", ExpectedValue: "private-marker", LastObservedValue: "private-marker");
            throw new UiOperationException("password=private-marker", context, new TimeoutException("token=private-marker"));
        }
    }
}
