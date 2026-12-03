using AppAutomation.Abstractions;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using DotnetDebug.AppAutomation.TestHost;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Session;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed class FlaUiArtifactCollectorTests
{
    [Test]
    [Arguments("pass")]
    [Arguments("short-failure")]
    [Arguments("full-length-failure")]
    [NotInParallel("DesktopUi")]
    public async Task FailureMediaDesktopSmoke(string scenario)
    {
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_FAILURE_MEDIA_DESKTOP_SMOKE") != "1")
        {
            Skip.Test("Opt-in sample for the FlaUI failure media batch.");
            return;
        }

        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions());
        var page = MainWindowFlaUiPageFactory.Create(session);
        page.EnterText(static page => page.NumbersInput, "111");
        if (scenario == "full-length-failure")
            await Task.Delay(TimeSpan.FromSeconds(16));
        page.EnterText(static page => page.NumbersInput, "222");
        if (scenario == "full-length-failure")
            await Task.Delay(TimeSpan.FromSeconds(16));
        page.EnterText(static page => page.NumbersInput, "333");
        // Keep the final marker visible long enough to make it an independent
        // visual checkpoint in the optional capture smoke, not a replay wait.
        await Task.Delay(TimeSpan.FromMilliseconds(250));
        await Assert.That(page.NumbersInput.Text).IsEqualTo(scenario == "pass" ? "333" : "intentional-failure");
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task CollectAsync_ReturnsFlaUiSpecificArtifacts()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();

        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions());
        var resolver = new FlaUiControlResolver(session.MainWindow, session.ConditionFactory);
        var failureContext = new UiFailureContext(
            OperationName: "WaitUntilNameEquals",
            AdapterId: resolver.Capabilities.AdapterId,
            Timeout: TimeSpan.FromSeconds(1),
            StartedAtUtc: DateTimeOffset.UtcNow,
            FinishedAtUtc: DateTimeOffset.UtcNow,
            Capabilities: resolver.Capabilities,
            Artifacts: Array.Empty<UiFailureArtifact>(),
            PageTypeFullName: "DotnetDebug.AppAutomation.Authoring.Pages.MainWindowPage",
            ControlPropertyName: "ResultText",
            LocatorValue: "ResultText",
            LocatorKind: UiLocatorKind.AutomationId,
            LastObservedValue: string.Empty);

        var artifacts = await resolver.CollectAsync(failureContext);
        var kinds = artifacts.Select(static artifact => artifact.Kind).ToArray();

        using (Assert.Multiple())
        {
            await Assert.That(kinds).Contains("logical-tree");
            await Assert.That(kinds).Contains("process-info");
            await Assert.That(kinds).Contains("window-handle");
            await Assert.That(kinds.Any(static kind => kind is "screenshot" or "screenshot-unavailable")).IsEqualTo(true);
        }
    }
}
