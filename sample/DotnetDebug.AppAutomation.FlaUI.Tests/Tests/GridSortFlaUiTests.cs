using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Session;
using AppAutomation.Session.Contracts;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using DotnetDebug.AppAutomation.TestHost;
using DotnetDebug.Avalonia;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class GridSortFlaUiTests
{
    [Test]
    [Arguments("Descending", 0)]
    [Arguments("Ascending", 1)]
    [Arguments("Other", 2)]
    [Arguments("None", 2)]
    public async Task AppliesTheSameServerOrderFromAnyInitialState(string initial, int expectedClicks)
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch(initial);
        var page = new GridSortSamplePage(
            new FlaUiControlResolver(session.MainWindow, session.ConditionFactory)
                .WithGridAutomation(GridSortFixture.CreateCatalog()));
        await page.VerifyDescendingReplay(initial, expectedClicks);
    }

    private static DesktopAppSession Launch(string initial)
    {
        var defaults = DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions(buildBeforeLaunch: false);
        return DesktopAppSession.Launch(new DesktopAppLaunchOptions
        {
            ExecutablePath = defaults.ExecutablePath,
            WorkingDirectory = defaults.WorkingDirectory,
            Arguments = defaults.Arguments,
            DisposeCallback = defaults.DisposeCallback,
            MainWindowTimeout = defaults.MainWindowTimeout,
            PollInterval = defaults.PollInterval,
            WindowPlacement = defaults.WindowPlacement,
            EnvironmentVariables = new Dictionary<string, string?>(defaults.EnvironmentVariables, StringComparer.Ordinal)
            {
                [GridSortFixture.EnvironmentVariable] = initial
            }
        });
    }
}
