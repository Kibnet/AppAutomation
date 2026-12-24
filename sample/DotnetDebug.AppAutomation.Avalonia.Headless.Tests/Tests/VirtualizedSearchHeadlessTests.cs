using AppAutomation.Abstractions;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.TestHost;
using TUnit.Assertions;
using TUnit.Core;
using AppAutomation.Avalonia.Headless.Automation;
using AppAutomation.Avalonia.Headless.Session;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace DotnetDebug.AppAutomation.Avalonia.Headless.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class VirtualizedSearchHeadlessTests
{
    [Test]
    public async Task VirtualizedSearchFindsAndVerifiesOnlyTheScopedCheckBox()
    {
        using var session = Launch();
        var page = CreatePage(session);
        await Assert.That(LastIsRealized(session)).IsFalse();
        Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Last, true, 300));
        await Assert.That(LastIsRealized(session)).IsFalse();
        var absent = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Last, false, 300));
        await Assert.That(absent.FailureContext.LastObservedValue).Contains("published absence");
        await Assert.That(LastIsRealized(session)).IsFalse();
        page.VerifySelection();
        await Assert.That(page.Changes.Text).IsEqualTo("Primary:0:False:5");
        page.VerifyTextAndButton();
    }

    [Test]
    public async Task VirtualizedSearchIgnoresClippedTargetsButAcceptsAPartialIntersection()
    {
        using var session = Launch();
        var (viewer, box) = HeadlessRuntime.Dispatch(() =>
        {
            var check = new CheckBox { Width = 70, Height = 32 };
            AutomationProperties.SetAutomationId(check, "Option:0");
            var row = new Canvas { Width = 600, Height = 80, Children = { check } };
            Canvas.SetLeft(check, 320);
            var scroll = new ScrollViewer
            {
                Width = 200, Height = 130, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible, Content = row
            };
            AutomationProperties.SetAutomationId(scroll, "OptionsScroll");
            var card = new Border { Child = scroll };
            AutomationProperties.SetAutomationId(card, "Primary");
            session.MainWindow.Content = card;
            session.MainWindow.UpdateLayout();
            return (scroll, check);
        });
        var page = CreatePage(session);
        var error = Assert.Throws<UiControlResolutionException>(() => page.SetChecked(p => p.First, true));
        await Assert.That(error.Failure).IsEqualTo(UiControlResolutionFailure.NotFound);
        await Assert.That(HeadlessRuntime.Dispatch(() => box.IsChecked)).IsFalse();
        HeadlessRuntime.Dispatch(() =>
        {
            Canvas.SetLeft(box, viewer.Viewport.Width - box.Bounds.Width / 2);
            session.MainWindow.UpdateLayout();
        });
        page.SetChecked(p => p.First, true);
        await Assert.That(HeadlessRuntime.Dispatch(() => box.IsChecked)).IsTrue();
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
        new(new HeadlessControlResolver(session.MainWindow));

    private static bool LastIsRealized(DesktopAppSession session) => HeadlessRuntime.Dispatch(() =>
        session.MainWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => AutomationProperties.GetAutomationId(c) == "Option:10"));

    private static DesktopAppSession Launch()
    {
        const string key = "APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE";
        var before = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, "virtualized-search");
            var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
            try
            {
                HeadlessRuntime.Dispatch(() =>
                {
                    session.MainWindow.Show();
                    session.MainWindow.Dispatcher.RunJobs();
                    session.MainWindow.UpdateLayout();
                });
                return session;
            }
            catch { session.Dispose(); throw; }
        }
        finally { Environment.SetEnvironmentVariable(key, before); }
    }
}
