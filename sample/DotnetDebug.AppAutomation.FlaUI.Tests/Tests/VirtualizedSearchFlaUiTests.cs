using AppAutomation.Abstractions;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.TestHost;
using TUnit.Assertions;
using TUnit.Core;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Session;
using AppAutomation.Session.Contracts;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class VirtualizedSearchFlaUiTests
{
    [Test]
    public async Task VirtualizedSearchFindsAndVerifiesOnlyTheScopedCheckBox()
    {
        using var session = Launch();
        var page = CreatePage(session);
        await Assert.That(LastIsRealized(session)).IsFalse();
        Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Last, true, 1200));
        await Assert.That(LastIsRealized(session)).IsFalse();
        var absent = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Last, false, 1200));
        await Assert.That(absent.FailureContext.LastObservedValue).Contains("published absence");
        await Assert.That(LastIsRealized(session)).IsFalse();
        page.VerifySelection();
        await Assert.That(page.Changes.Text).IsEqualTo("Primary:0:False:5");
        page.VerifyTextAndButton();
    }

    [Test]
    public async Task VirtualizedSearchFailsBeforeChangingTheWrongItem()
    {
        using var session = Launch();
        var page = CreatePage(session);
        Assert.Throws<UiOperationException>(() => page.ReadIsVisible(p => p.Missing));
        var duplicate = Assert.Throws<UiControlResolutionException>(() => page.SetChecked(p => p.Duplicate, true));
        await Assert.That(duplicate.Failure).IsEqualTo(UiControlResolutionFailure.Ambiguous);
        var missing = Assert.Throws<UiControlResolutionException>(() => page.SetChecked(p => p.Missing, true));
        await Assert.That(missing.Failure).IsEqualTo(UiControlResolutionFailure.NotFound);
        Assert.Throws<UiOperationException>(() => page.SetChecked(p => p.Disabled, true, timeoutMs: 1200));
        await Assert.That(page.Changes.Text).IsEqualTo("none");
    }

    private static VirtualizedSearchPage CreatePage(DesktopAppSession session) =>
        new(new FlaUiControlResolver(session.MainWindow, session.ConditionFactory));

    private static bool LastIsRealized(DesktopAppSession session) =>
        session.MainWindow.FindFirstDescendant(cf => cf.ByAutomationId("Option:10")) is not null;

    private static DesktopAppSession Launch()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        var defaults = DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions(buildBeforeLaunch: false);
        return DesktopAppSession.Launch(new DesktopAppLaunchOptions
        {
            ExecutablePath = defaults.ExecutablePath, WorkingDirectory = defaults.WorkingDirectory,
            Arguments = defaults.Arguments, DisposeCallback = defaults.DisposeCallback,
            MainWindowTimeout = defaults.MainWindowTimeout, PollInterval = defaults.PollInterval,
            WindowPlacement = defaults.WindowPlacement,
            EnvironmentVariables = new Dictionary<string, string?>(defaults.EnvironmentVariables, StringComparer.Ordinal)
            {
                ["APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE"] = "virtualized-search"
            }
        });
    }
}
