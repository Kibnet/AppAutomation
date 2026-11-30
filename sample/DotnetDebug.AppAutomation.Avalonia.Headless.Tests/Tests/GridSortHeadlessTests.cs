using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation;
using AppAutomation.Avalonia.Headless.Session;
using AppAutomation.Recorder.Avalonia;
using AppAutomation.Recorder.Avalonia.CodeGeneration;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.TestHost;
using DotnetDebug.Avalonia;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.Avalonia.Headless.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class GridSortHeadlessTests
{
    [Test]
    [Arguments("Descending", 0)]
    [Arguments("Ascending", 1)]
    [Arguments("Other", 2)]
    [Arguments("None", 2)]
    public async Task AppliesTheSameServerOrderFromAnyInitialState(string initial, int expectedClicks)
    {
        using var session = Launch(initial);
        await Page(session).VerifyDescendingReplay(initial, expectedClicks);
    }

    [Test]
    public async Task DoesNotCompleteWhileTheNewDirectionStillShowsTheOldPage()
    {
        using var session = Launch("Held");
        var page = Page(session);
        var replay = Task.Run(() => page.SortGridByColumn(static p => p.SortGrid, "UpdatedAt", GridSortDirection.Descending));
        try
        {
            await UiWait.UntilAsync(() => page.SortStatus.Text, phase => phase == "Pending");
            var requestsBeforePaging = page.SortRequests.Text;
            page.ClickButton(static p => p.SortNextPage);
            await Assert.That(page.SortRequests.Text).IsEqualTo(requestsBeforePaging);
            await Assert.That(page.SortRows.Text).IsEqualTo("older-1,older-2");
            await Assert.That(page.SortLayoutWrites.Text).IsEqualTo("1");
            await Assert.That(replay.IsCompleted).IsFalse();
        }
        finally
        {
            page.ClickButton(static p => p.SortReleaseReply);
            await replay;
        }
        await Assert.That(page.SortRows.Text).IsEqualTo("updated,older-3");
        await Assert.That(page.SortLayoutWrites.Text).IsEqualTo("1");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RecordsTheFinalDirectionWithoutCrossingAnotherAction(bool interveningAction)
    {
        using var session = Launch("None");
        var artifacts = Directory.CreateTempSubdirectory("appautomation-grid-sort-");
        await File.WriteAllTextAsync(Path.Combine(artifacts.FullName, "Targets.cs"), """
            using AppAutomation.Abstractions;
            namespace GridSortCapture;
            public partial class CapturePage(IUiControlResolver resolver) : UiPage(resolver) { }
            public partial class CaptureScenarios
            {
                private CapturePage Page => throw new System.NotImplementedException();
            }
            """);

        var result = HeadlessRuntime.Session.Dispatch(async () =>
        {
            var window = session.MainWindow;
            using var recorder = (RecorderSession)AppAutomationRecorder.Attach(window, new()
            {
                ShowOverlay = false,
                GridAutomation = GridSortFixture.CreateCatalog(captureByName: !interveningAction),
                AuthoringProjectDirectory = artifacts.FullName,
                PageNamespace = "GridSortCapture",
                PageClassName = "CapturePage",
                ScenarioNamespace = "GridSortCapture",
                ScenarioClassName = "CaptureScenarios"
            });
            var header = window.GetVisualDescendants().OfType<DataGridColumnHeader>()
                .Single(control => control.Content is "Last update");
            recorder.Start();
            Click(header);
            if (interveningAction)
                Click(window.GetVisualDescendants().OfType<Button>()
                    .Single(control => AutomationProperties.GetAutomationId(control) == "SortNextPage"));
            Click(header);
            recorder.Stop();

            var journal = recorder.StepJournal.ToArray();
            await UiWait.UntilAsync(() => recorder.IsBusy, static busy => !busy);
            var draft = Directory.EnumerateFiles(artifacts.FullName, "CaptureScenarios*.g.cs.autosave",
                SearchOption.AllDirectories).SingleOrDefault()
                ?? throw new InvalidOperationException($"No recorded sort draft: {recorder.LatestStatus}");
            if (!RecorderAutosaveStateSerializer.TryRead(draft, out var restored, out var error))
                throw new InvalidOperationException(error ?? "The recorded sort draft did not round-trip.");
            var saved = await recorder.SaveAsync();
            return (journal, restored: restored!.Steps.ToArray(), saved);

            void Click(Control control)
            {
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                window.Dispatcher.RunJobs();
            }
        }, CancellationToken.None).GetAwaiter().GetResult();

        await Assert.That(result.journal.Length).IsEqualTo(interveningAction ? 3 : 1);
        if (interveningAction)
        {
            await Assert.That(result.restored[0].SortDirection).IsEqualTo(GridSortDirection.Ascending);
            await Assert.That(result.restored[1].ActionKind).IsEqualTo(RecordedActionKind.ClickButton);
        }
        await Assert.That(result.restored[^1].SortDirection).IsEqualTo(GridSortDirection.Descending);
        await Assert.That(result.restored[^1].StringValue).IsEqualTo("UpdatedAt");
        await Assert.That(result.saved.Success).IsTrue().Because(result.saved.Message);
        var generated = await File.ReadAllTextAsync(result.saved.ScenarioFilePath!);
        await Assert.That(generated).Contains(
            "Page.SortGridByColumn(static page => page.SortGrid, \"UpdatedAt\", GridSortDirection.Descending);");
        if (!interveningAction) await Assert.That(generated).DoesNotContain("GridSortDirection.Ascending");
        await Assert.That(Page(session).SortRows.Text).IsEqualTo("updated,older-3");
    }

    private static GridSortSamplePage Page(DesktopAppSession session) => new(
        new HeadlessControlResolver(session.MainWindow).WithGridAutomation(GridSortFixture.CreateCatalog()));

    private static DesktopAppSession Launch(string initial)
    {
        var variable = GridSortFixture.EnvironmentVariable;
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, initial);
        try
        {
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
            catch
            {
                session.Dispose();
                throw;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }
}
