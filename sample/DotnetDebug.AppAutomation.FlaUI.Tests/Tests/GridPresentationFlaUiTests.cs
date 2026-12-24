using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation;
using AppAutomation.FlaUI.Input;
using AppAutomation.FlaUI.Session;
using AppAutomation.Session.Contracts;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using DotnetDebug.AppAutomation.TestHost;
using DotnetDebug.Avalonia;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class GridPresentationFlaUiTests
{
    [Test]
    public async Task StateOnExistingElement()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch("en-US", stateMode: "element");
        var page = GridStatePage.CreateOnElement(new FlaUiControlResolver(session.MainWindow, session.ConditionFactory),
            GridPresentationFixture.CreateStateCatalog(false));
        await page.VerifyElementState();
    }

    [Test]
    public Task WaitUntilExists_RequiresRemovalOfExistingControls() => VerifyState(page => page.VerifyExistence());

    [Test]
    public async Task WaitUntilExists_MissingPeerAloneDoesNotProveAbsence()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch("en-US", stateMode: "named");
        var page = new GridStatePage(new FlaUiControlResolver(session.MainWindow, session.ConditionFactory));
        page.WaitUntilExists(p => p.Editor);
        var missing = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Unknown, false));
        await Assert.That(missing.Message).Contains("UiStateFact.Absent");
        var hidden = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.SaveButton, false, 1200));
        await Assert.That(hidden.FailureContext.ExpectedValue).IsEqualTo("Exists=false");
    }

    [Test]
    public Task StateOfElements() => VerifyState(page => page.VerifyElements());

    [Test]
    public Task StateOfColumns() => VerifyState(page => page.VerifyColumns());

    [Test]
    public Task StateOfRemovedColumn() => VerifyState(page => page.VerifyRemovedColumn());

    [Test]
    public Task StateOfCells() => VerifyState(page => page.VerifyCells());

    [Test]
    public Task StateOfObjectKey() => VerifyState(page => page.VerifyBoundObjectKey(), objectKeys: true);

    [Test]
    public Task StateOfInvalidTargets() => VerifyState(page => page.VerifyInvalidState());

    [Test]
    public async Task StateFromNativeControlsDoesNotGuessMissingPeersOrCellRules()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch("en-US", stateMode: "named");
        var page = new GridStatePage(new FlaUiControlResolver(session.MainWindow, session.ConditionFactory)
            .WithGridAutomation(GridPresentationFixture.CreateStateCatalog(false)));
        page.WaitUntilIsVisible(static p => p.Editor, true);
        await Assert.That(() => page.ReadIsVisible(static p => p.SaveButton)).Throws<UiOperationException>();
        await Assert.That(() => page.ReadIsVisible(static p => p.OtherTable, "Volume"))
            .Throws<UiOperationException>().WithMessageContaining("WithStateSource");
        var row = GridRowSelector.ByCell("Area", "east").AndCell("Code", "A");
        await Assert.That(() => page.ReadIsReadOnly(static p => p.Table, row, "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("WithStateSource");

        page.ClickButton(p => p.ToggleUnitInGrid);
        await Assert.That(() => page.WaitUntilIsVisible(p => p.Table, "Unit", false))
            .Throws<UiOperationException>().WithMessageContaining("WithStateSource");
    }

    private static async Task VerifyState(Func<GridStatePage, Task> scenario, bool objectKeys = false)
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch("en-US", stateMode: objectKeys ? "objects" : "named");
        var page = GridStatePage.Create(new FlaUiControlResolver(session.MainWindow, session.ConditionFactory),
            GridPresentationFixture.CreateStateCatalog(objectKeys));
        page.WaitUntilIsVisible(static p => p.Editor, true);
        await scenario(page);
    }

    [Test]
    [Arguments("ru-RU", "12,3 kg/hour")]
    [Arguments("en-US", "12.3 kg/hour")]
    public async Task PublishedTextAndObjectRowsUseTheSameContractAsHeadless(string cultureName, string expectedRate)
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch(cultureName);
        var page = CreatePage(session);
        var first = GridRowKeyReader.CaptureFirst(page.Table);
        var second = GridRowKeyReader.CaptureFirst(page.Table, [first]);
        await Assert.That(first.Conditions.Single().Value).IsNotEqualTo(second.Conditions.Single().Value);
        await Assert.That(GridValueReader.ReadCellText(page.Table, first, "Components")).IsEmpty();
        await Assert.That(GridValueReader.ReadCellText(page.Table, first, "Rate")).IsEmpty();
        page.ClickButton(static p => p.PopulateFirst);
        await Assert.That(GridValueReader.ReadCellText(page.Table, first, "Components"))
            .IsEqualTo($"Alpha{Environment.NewLine}Beta");
        await Assert.That(GridValueReader.ReadCellText(page.Table, first, "Rate")).IsEqualTo(expectedRate);
        var artifacts = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "TestResults"));
        Capture.Element(session.MainWindow).ToFile(Path.Combine(artifacts.FullName, $"grid-presentation-{cultureName}.png"));

        page.SelectGridRow(static p => p.Table, second);
        page.SelectGridCellComboItem(static p => p.Table, second, "Product", "Second");
        page.EditGridCellNumber(static p => p.Table, second, "Volume", 1000);
        page.ClickButton(static p => p.ReverseRows);
        page.OpenGridRow(static p => p.Table, second);
        await Assert.That(page.Opened.Text).IsEqualTo(second.Conditions.Single().Value);
        await Assert.That(GridValueReader.ReadCellNumber(page.Table, second, "Volume")).IsEqualTo(1000d);
        await Assert.That(GridValueReader.ReadCellText(page.Table, first, "Product")).IsEmpty();
    }

    [Test]
    public async Task FilteredClonedAndDuplicateObjectsFailBeforeOpeningARow()
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch("en-US");
        var page = CreatePage(session);
        var first = GridRowKeyReader.CaptureFirst(page.Table);
        var grid = (IAddressableGridControl)page.Table;
        page.ClickButton(static p => p.FilterFirstRow);
        await Assert.That(grid.ResolveRow(first, 5000).State).IsEqualTo(GridRowResolutionState.NotFound);
        await Assert.That(() => page.OpenGridRow(static p => p.Table, first)).Throws<UiOperationException>();
        await Assert.That(page.Opened.Text).IsEqualTo("None");
        page.ClickButton(static p => p.RestoreRows);
        page.ClickButton(static p => p.CloneRows);
        await Assert.That(grid.ResolveRow(first, 5000).State).IsEqualTo(GridRowResolutionState.NotFound);
        page.ClickButton(static p => p.RestoreRows);
        page.ClickButton(static p => p.DuplicateFirstRow);
        await Assert.That(() => page.OpenGridRow(static p => p.Table, first)).Throws<UiOperationException>();
        await Assert.That(() => page.SelectGridRow(static p => p.Table, first)).Throws<UiOperationException>();
        await Assert.That(page.Opened.Text).IsEqualTo("None");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PublishedGroupsWithTheSameFieldAreCapturedInVisibleOrder(bool scroll)
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var session = Launch("en-US", groupHeaders: scroll ? "scroll" : "1");
        var grid = CreatePage(session).Table;
        string[] fields = ["Unit"];
        var first = GridHeaderKeyReader.Capture(grid, fields, 0, expectedCount: scroll ? 1 : 2);
        await Assert.That(GridValueReader.ReadHeaderText(grid, first)).IsEqualTo("Unit: kg");
        if (scroll)
        {
            var root = session.MainWindow.FindFirstDescendant(session.ConditionFactory.ByAutomationId("PresentationGrid"));
            DesktopPointer.Scroll(root, element =>
            {
                var bounds = element.BoundingRectangle;
                return new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            }, amount: -24);
            UiWait.Until(() => IsInViewport("pcs") && !IsInViewport("kg"), static changed => changed,
                new UiWaitOptions(), "The later group did not replace the first group in the grid viewport.");
            var error = Assert.Throws<InvalidOperationException>(() => GridHeaderKeyReader.Capture(grid, fields, 0, expectedCount: 1));
            await Assert.That(error!.Message).Contains("not at a proven start");

            bool IsInViewport(string unit) =>
                root.FindFirstDescendant(session.ConditionFactory.ByName($"Unit: {unit}")) is { } header
                && root.BoundingRectangle.IntersectsWith(header.BoundingRectangle) && !header.IsOffscreen;
        }
        else
        {
            var second = GridHeaderKeyReader.Capture(grid, fields, 1, expectedCount: 2, distinctFrom: [first]);
            await Assert.That(GridValueReader.ReadHeaderText(grid, second)).IsEqualTo("Unit: pcs");
            Assert.Throws<InvalidOperationException>(() => GridHeaderKeyReader.Capture(grid, fields, 0, expectedCount: 1));
        }
    }

    private static DesktopAppSession Launch(string culture, string? groupHeaders = null, string? stateMode = null)
    {
        var defaults = DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions(buildBeforeLaunch: false);
        var session = DesktopAppSession.Launch(new DesktopAppLaunchOptions
        {
            ExecutablePath = defaults.ExecutablePath, WorkingDirectory = defaults.WorkingDirectory,
            Arguments = defaults.Arguments, DisposeCallback = defaults.DisposeCallback,
            MainWindowTimeout = defaults.MainWindowTimeout, PollInterval = defaults.PollInterval,
            WindowPlacement = defaults.WindowPlacement,
            EnvironmentVariables = new Dictionary<string, string?>(defaults.EnvironmentVariables, StringComparer.Ordinal)
            {
                ["APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE"] = "presentation",
                ["APPAUTOMATION_NATIVE_GRID_CULTURE"] = culture,
                [GridPresentationFixture.GroupHeadersEnvironmentVariable] = groupHeaders,
                [GridPresentationFixture.StateEnvironmentVariable] = stateMode
            }
        });
        try
        {
            session.MainWindow.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Maximized);
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    private static Page CreatePage(DesktopAppSession session) => new(new FlaUiControlResolver(
        session.MainWindow, session.ConditionFactory).WithGridAutomation(GridPresentationFixture.CreateCatalog()));

    private sealed class Page(IUiControlResolver resolver) : UiPage(resolver)
    {
        public IGridControl Table => Resolve<IGridControl>(new("PresentationGrid", UiControlType.Grid, "PresentationGrid"));
        public ILabelControl Opened => Resolve<ILabelControl>(new("Opened", UiControlType.Label, "PresentationOpenedRow"));
        public IButtonControl PopulateFirst => Button("PopulateFirst");
        public IButtonControl ReverseRows => Button("ReverseRows");
        public IButtonControl FilterFirstRow => Button("FilterFirstRow");
        public IButtonControl RestoreRows => Button("RestoreRows");
        public IButtonControl CloneRows => Button("CloneRows");
        public IButtonControl DuplicateFirstRow => Button("DuplicateFirstRow");
        private IButtonControl Button(string id) => Resolve<IButtonControl>(new(id, UiControlType.Button, id));
    }
}
