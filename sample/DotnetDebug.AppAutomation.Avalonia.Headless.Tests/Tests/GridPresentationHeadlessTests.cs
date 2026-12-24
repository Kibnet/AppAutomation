using System.Collections.ObjectModel;
using System.Globalization;
using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation;
using AppAutomation.Avalonia.Headless.Session;
using AppAutomation.Recorder.Avalonia;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.VisualTree;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.TestHost;
using DotnetDebug.Avalonia;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.Avalonia.Headless.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class GridPresentationHeadlessTests
{
    [Test]
    public async Task StateOnExistingElement()
    {
        using var fixture = Launch(stateMode: "element");
        var page = GridStatePage.CreateOnElement(new HeadlessControlResolver(fixture.Window),
            GridPresentationFixture.CreateStateCatalog(false));
        await page.VerifyElementState();
    }

    [Test]
    public async Task StatePublisherRespectsExistingBindingsAndForeignStatus()
    {
        using var fixture = Launch();
        var result = HeadlessRuntime.Dispatch(() =>
        {
            var owner = new StackPanel();
            var boundOwner = new StackPanel();
            AutomationProperties.SetAutomationId(boundOwner, "BoundHost");
            AutomationProperties.SetAutomationId(owner, "Host");
            AutomationProperties.SetName(owner, "Application name");
            fixture.Window.Content = new StackPanel { Children = { owner, boundOwner } };
            fixture.Window.Dispatcher.RunJobs();
            UiStatePublisher Attach() => UiStatePublisher.Attach(owner, () => true, () => []);
            var input = new TextBox { Text = "" };
            boundOwner.Bind(AutomationProperties.ItemStatusProperty, new Binding(nameof(TextBox.Text)) { Source = input });
            Assert.Throws<InvalidOperationException>(() => UiStatePublisher.Attach(boundOwner, () => true, () => []));
            using var publication = Attach();
            Assert.Throws<InvalidOperationException>(() => Attach());
            publication.Invalidate();
            AutomationProperties.SetItemStatus(owner, "Taken over");
            fixture.Window.Dispatcher.RunJobs();
            publication.Dispose();
            input.Text = "Application status";
            fixture.Window.Dispatcher.RunJobs();
            var bound = AutomationProperties.GetItemStatus(boundOwner);
            return (bound, name: AutomationProperties.GetName(owner), status: AutomationProperties.GetItemStatus(owner),
                children: owner.Children.Count);
        });
        await Assert.That(result.bound).IsEqualTo("Application status");
        await Assert.That(result.name).IsEqualTo("Application name");
        await Assert.That(result.status).IsEqualTo("Taken over");
        await Assert.That(result.children).IsEqualTo(0);
    }

    [Test]
    public async Task StatePublisherWithdrawsReadyOnFailureAndDuringAReentrantRead()
    {
        using var fixture = Launch();
        var result = HeadlessRuntime.Dispatch(() =>
        {
            var owner = new StackPanel();
            AutomationProperties.SetAutomationId(owner, "Host");
            fixture.Window.Content = owner;
            fixture.Window.Dispatcher.RunJobs();
            var fail = false;
            var changing = false;
            var stalePublished = false;
            var seen = false;
            using var publisher = UiStatePublisher.Attach(owner, () => true, () =>
            {
                if (fail) throw new InvalidOperationException("Private application details");
                if (!changing) return [UiStateFact.Visible("Target", false)];
                changing = false;
                owner.Tag = "new revision";
                owner.Dispatcher.RunJobs();
                return [UiStateFact.Visible("Target", true)];
            }, w => w.Observe(owner));
            owner.PropertyChanged += (_, args) =>
            {
                if (args.Property != AutomationProperties.ItemStatusProperty) return;
                var status = AutomationProperties.GetItemStatus(owner);
                seen |= status?.Contains("\"Ready\":true", StringComparison.Ordinal) == true;
                stalePublished |= status?.Contains("\"Value\":true", StringComparison.Ordinal) == true;
            };
            fail = true;
            publisher.Invalidate();
            fixture.Window.Dispatcher.RunJobs();
            var pending = AutomationProperties.GetItemStatus(owner);
            fail = false;
            changing = true;
            publisher.Invalidate();
            fixture.Window.Dispatcher.RunJobs();
            return (pending, seen, stalePublished);
        });
        await Assert.That(result.pending).Contains("\"Ready\":false");
        await Assert.That(result.pending).DoesNotContain("Private application details");
        await Assert.That(result.seen).IsTrue();
        await Assert.That(result.stalePublished).IsFalse();
    }

    [Test]
    public async Task StatePublisherRebindsCollectionsAndRetiresQueuedWork()
    {
        using var fixture = Launch();
        var result = HeadlessRuntime.Dispatch(() =>
        {
            var root = new StackPanel();
            var owner = new StackPanel();
            AutomationProperties.SetAutomationId(owner, "Host");
            var first = new ObservableCollection<int>();
            var active = first;
            var reads = 0;
            using var publisher = UiStatePublisher.Attach(owner, () => true, () =>
            {
                reads++;
                return [UiStateFact.Visible("Target", active.Count != 0)];
            }, w => w.Observe(owner).ObserveCollection(() => active));
            void Drain()
            {
                fixture.Window.UpdateLayout();
                fixture.Window.Dispatcher.RunJobs();
            }
            string? Status() => AutomationProperties.GetItemStatus(owner);
            fixture.Window.Content = root;
            root.Children.Add(owner);
            Drain();
            var initial = Status();
            active = [];
            owner.Tag = active;
            var pending = Status();
            Drain();
            var before = reads;
            first.Add(1);
            Drain();
            var ignored = reads == before;
            active.Add(2);
            active.Add(3);
            Drain();
            var count = reads - before;
            var current = Status();
            root.Children.Remove(owner);
            Drain();
            var cleared = !owner.IsSet(AutomationProperties.ItemStatusProperty);
            var detached = reads;
            active.Add(4);
            Drain();
            var suspended = reads == detached;
            root.Children.Add(owner);
            Drain();
            var reloaded = Status();
            publisher.Invalidate();
            publisher.Dispose();
            Drain();
            return (initial, pending, ignored, count, current, cleared, suspended, reloaded,
                disposed: !owner.IsSet(AutomationProperties.ItemStatusProperty));
        });
        await Assert.That(result.initial).Contains("\"Ready\":true");
        await Assert.That(result.pending).Contains("\"Ready\":false");
        await Assert.That(result.ignored).IsTrue();
        await Assert.That(result.count).IsEqualTo(1);
        await Assert.That(result.current).Contains("\"Value\":true");
        await Assert.That(result.cleared).IsTrue();
        await Assert.That(result.suspended).IsTrue();
        await Assert.That(result.reloaded).Contains("\"Ready\":true");
        await Assert.That(result.reloaded).IsNotEqualTo(result.current);
        await Assert.That(result.disposed).IsTrue();
    }

    [Test]
    public async Task WaitUntilExists_RejectsDifferentScopesMatchingIdAndName()
    {
        using var fixture = Launch();
        var (byId, byName) = HeadlessRuntime.Dispatch(() =>
        {
            var first = new StackPanel();
            var second = new StackPanel();
            var label = new Label { Content = "Loading" };
            AutomationProperties.SetAutomationId(first, "StatusPanel");
            AutomationProperties.SetName(second, "StatusPanel");
            AutomationProperties.SetAutomationId(label, "Loading");
            second.Children.Add(label);
            fixture.Window.Content = new StackPanel { Children = { first, second } };
            fixture.Window.UpdateLayout();
            return (first, second);
        });
        fixture.Page.WaitUntilExists(p => p.Loading);
        await Assert.That(() => fixture.Page.WaitUntilExists(p => p.Loading, false))
            .Throws<UiOperationException>().WithMessageContaining("Ambiguous");

        HeadlessRuntime.Dispatch(() =>
        {
            AutomationProperties.SetName(byName, "Other");
            AutomationProperties.SetName(byId, "StatusPanel");
        });
        fixture.Page.WaitUntilExists(p => p.Loading, false);
    }

    [Test]
    public async Task WaitUntilExists_DistinguishesHiddenFromRemovedInTheSameScope()
    {
        using var fixture = Launch(stateMode: "named");
        var page = new GridStatePage(new HeadlessControlResolver(fixture.Window));
        var hidden = Assert.Throws<UiOperationException>(() =>
            page.WaitUntilExists(p => p.SaveButton, false, timeoutMs: 600));
        await Assert.That(hidden.FailureContext.LastObservedValue).IsEqualTo("present");
        var peerState = HeadlessRuntime.Dispatch(() =>
        {
            var save = fixture.Window.GetVisualDescendants().OfType<Button>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "StateSave");
            var host = (Panel)save.Parent!;
            var peer = ControlAutomationPeer.CreatePeerForElement(host);
            bool Listed() => peer.GetChildren().Any(p => p.GetAutomationId() == "StateSave");
            var before = Listed();
            host.Children.Remove(save);
            return (before, after: Listed(), attached: save.IsAttachedToVisualTree());
        });
        Console.WriteLine($"Avalonia peer list: hidden={peerState.before}, removed={peerState.after}");
        await Assert.That(peerState.attached).IsFalse();
        page.WaitUntilExists(p => p.SaveButton, false);
    }

    [Test]
    public async Task WaitUntilExists_UsesTheLastAttachedNotificationAndHonorsNameLookup()
    {
        using var fixture = Launch(stateMode: "named");
        var (panel, first, second) = HeadlessRuntime.Dispatch(() =>
        {
            var parent = fixture.Window.GetVisualDescendants().OfType<StackPanel>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "StatePanel");
            Border Add()
            {
                var toast = new Border();
                AutomationProperties.SetAutomationId(toast, "ToastRoot");
                parent.Children.Add(toast);
                return toast;
            }
            return (parent, Add(), Add());
        });
        var page = new NotificationPage(new HeadlessControlResolver(fixture.Window));
        foreach (var item in new[] { first, second })
        {
            var present = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Toast, false, 500));
            await Assert.That(present.FailureContext.LastObservedValue).IsEqualTo("present");
            await Assert.That(present.FailureContext.LocatorValue).IsEqualTo("ToastRoot");
            HeadlessRuntime.Dispatch(() => panel.Children.Remove(item));
        }
        page.WaitUntilExists(p => p.Toast, false);
        HeadlessRuntime.Dispatch(() => AutomationProperties.SetName(panel, "Status"));
        page.WaitUntilExists(p => p.Named);
        var named = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Named, false, 500));
        await Assert.That(named.FailureContext.LastObservedValue).IsEqualTo("present");
    }

    private sealed class NotificationPage(IUiControlResolver resolver) : UiPage(resolver.WithNotification(
        new UiControlDefinition("Toast", UiControlType.AutomationElement, "ToastRoot", FallbackToName: false),
        NotificationControlParts.ByAutomationIds("Part")))
    {
        public INotificationControl Toast => Resolve<INotificationControl>(new("Toast", UiControlType.Notification, "Alias"));
        public IUiControl Named => Resolve<IUiControl>(
            new("Named", UiControlType.AutomationElement, "status", UiLocatorKind.Name));
    }

    [Test]
    public Task WaitUntilExists_RequiresRemovalOfExistingControls() => VerifyState(page => page.VerifyExistence());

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
    public async Task StateFromNativeControlsDoesNotGuessCellRules()
    {
        using var fixture = Launch(stateMode: "named");
        var page = new GridStatePage(new HeadlessControlResolver(fixture.Window)
            .WithGridAutomation(GridPresentationFixture.CreateStateCatalog(false)));
        await Assert.That(page.ReadIsVisible(static p => p.SaveButton)).IsFalse();
        await Assert.That(page.ReadIsVisible(static p => p.OtherTable, "Volume")).IsFalse();
        await Assert.That(page.ReadIsVisible(static p => p.Table, "Volume")).IsTrue();
        var row = GridRowSelector.ByCell("Area", "east").AndCell("Code", "A");
        await Assert.That(() => page.ReadIsReadOnly(static p => p.Table, row, "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("WithStateSource");

        page.ClickButton(p => p.ToggleUnitInGrid);
        await Assert.That(() => page.WaitUntilIsVisible(p => p.Table, "Unit", false))
            .Throws<UiOperationException>().WithMessageContaining("missing from the grid schema");
    }

    [Test]
    public async Task StateResolvesVisualGridAndUsesTheBoundFieldBeforeTheSortKey()
    {
        using var fixture = Launch();
        HeadlessRuntime.Dispatch(() =>
        {
            var grid = new DataGrid { AutoGenerateColumns = false };
            grid.Columns.Add(new DataGridTextColumn
            {
                Binding = new global::Avalonia.Data.Binding("Unit"), SortMemberPath = "Volume"
            });
            grid.Columns.Add(new DataGridTextColumn
            {
                Binding = new global::Avalonia.Data.Binding("Volume"), SortMemberPath = "Rank", IsVisible = false
            });
            grid.Columns.Add(new DataGridTextColumn { Binding = new global::Avalonia.Data.Binding("Unit") });
            AutomationProperties.SetAutomationId(grid, "PresentationGrid");
            var row = new StackPanel();
            var cell = new TextBox();
            AutomationProperties.SetAutomationId(cell, "ComparisonGrid_Row0_Cell0");
            row.Children.Add(cell);
            AutomationProperties.SetAutomationId(row, "ComparisonGrid_Row0");
            var visual = new StackPanel { Children = { row } };
            AutomationProperties.SetAutomationId(visual, "ComparisonGrid");
            AutomationProperties.SetName(visual, "GridByName");
            fixture.Window.Content = new StackPanel { Children = { grid, visual } };
            fixture.Window.UpdateLayout();
        });
        var resolver = new HeadlessControlResolver(fixture.Window)
            .WithGridAutomation(GridPresentationFixture.CreateStateCatalog(false));
        var page = new GridStatePage(resolver);
        await Assert.That(page.ReadIsVisible(static p => p.Table, "Volume")).IsFalse();
        await Assert.That(() => page.ReadIsVisible(p => p.Table, "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("Ambiguous source column");
        await Assert.That(page.ReadIsVisible(static p => p.OtherTable)).IsTrue();
        var composite = new GridStatePage(resolver.WithSingleSelect(nameof(GridStatePage.Composite),
            SingleSelectParts.ByAutomationIds("GridByName", "Items") with { FallbackToName = true }));
        await Assert.That(composite.ReadIsVisible(static p => p.Composite)).IsTrue();
    }

    [Test]
    public async Task StateFixtureEnforcesRealEditorRules()
    {
        using var fixture = Launch(stateMode: "named");
        var grid = fixture.Grid;
        var editable = HeadlessRuntime.Dispatch(() =>
        {
            bool Open(string area, string code, string field)
            {
                var row = fixture.Rows.Single(item => item.Area == area && item.Code == code);
                grid.FocusedRowIndex = Array.IndexOf(fixture.Rows, row);
                grid.FocusedColumn = grid.Columns[field];
                grid.UpdateLayout();
                grid.ShowEditor();
                var active = grid.ActiveEditor is not null;
                if (active) grid.HideEditor();
                return active;
            }

            return (Open("east", "A", "Unit"), Open("east", "B", "Unit"),
                Open("east", "A", "Volume"), Open("east", "B", "Volume"));
        });
        await Assert.That(editable).IsEqualTo((false, true, true, false));
    }

    private static async Task VerifyState(Func<GridStatePage, Task> scenario, bool objectKeys = false)
    {
        using var fixture = Launch(stateMode: objectKeys ? "objects" : "named");
        await scenario(GridStatePage.Create(new HeadlessControlResolver(fixture.Window),
            GridPresentationFixture.CreateStateCatalog(objectKeys)));
    }

    [Test]
    public async Task ObjectRowRemainsTheSameAfterFillReorderAndDoubleClick()
    {
        using var fixture = Launch();
        var page = fixture.Page;
        var originals = fixture.Rows;
        await Assert.That(originals[0].Equals(originals[1])).IsTrue();
        var first = GridRowKeyReader.CaptureFirst(page.Table);
        var second = GridRowKeyReader.CaptureFirst(page.Table, [first]);
        await Assert.That(second.Conditions.Single().Value).IsEqualTo(GridRowObjectKey.Get(originals[1]));

        page.SelectGridRows(static p => p.Table, [first, second]);
        page.WaitUntilSelectedGridRowsEqual(static p => p.Table, [second, first]);
        page.SelectGridRows(static p => p.Table, [first]);
        page.WaitUntilSelectedGridRowsEqual(static p => p.Table, [first]);

        page.SelectGridRow(static p => p.Table, first);
        page.SelectGridRow(static p => p.Table, second);
        await Assert.That(HeadlessRuntime.Dispatch(() => ReferenceEquals(
            fixture.Grid.GetSourceItemByRowIndex(fixture.Grid.FocusedRowIndex), originals[1]))).IsTrue();
        await Assert.That(HeadlessRuntime.Dispatch(() => fixture.Grid.SelectedItems!.Cast<object>()
            .Any(item => ReferenceEquals(item, originals[1])))).IsTrue();
        page.SelectGridCellComboItem(static p => p.Table, second, "Product", "Second");
        page.EditGridCellNumber(static p => p.Table, second, "Volume", 1000);
        page.ClickButton(static p => p.ReverseRows);
        page.OpenGridRow(static p => p.Table, second);

        await Assert.That(page.Opened.Text).IsEqualTo(second.Conditions.Single().Value);
        await Assert.That(GridValueReader.ReadCellNumber(page.Table, second, "Volume")).IsEqualTo(1000d);
        await Assert.That(originals[1].Product).IsEqualTo("Second");
        await Assert.That(originals[1].Volume).IsEqualTo(1000m);
        await Assert.That(originals[0].Product).IsEqualTo(string.Empty);
        await Assert.That(originals[0].Volume).IsEqualTo(0m);

        // Expected keys come from the fixture's original references, not captured business IDs.
        var previousRows = originals.Select(item => GridRowSelector.ByCell("RowKey", GridRowObjectKey.Get(item))).ToArray();
        page.ClickButton(static p => p.AddEmptyRow);
        var added = GridRowKeyReader.CaptureFirst(page.Table, previousRows);
        await Assert.That(previousRows.Any(previous => previous.Conditions.Single().Value == added.Conditions.Single().Value)).IsFalse();
        page.EditGridCellNumber(static p => p.Table, added, "Volume", 7);
        await Assert.That(GridValueReader.ReadCellNumber(page.Table, added, "Volume")).IsEqualTo(7d);
    }

    [Test]
    [Arguments("ru-RU", "12,3 kg/hour")]
    [Arguments("en-US", "12.3 kg/hour")]
    public async Task PublishedTextIsReadWithoutChangingTheRawValue(string cultureName, string expectedRate)
    {
        using var fixture = Launch(cultureName);
        var page = fixture.Page;
        var row = GridRowKeyReader.CaptureFirst(page.Table);
        await Assert.That(GridValueReader.ReadCellText(page.Table, row, "Components")).IsEmpty();
        await Assert.That(GridValueReader.ReadCellText(page.Table, row, "Rate")).IsEmpty();
        page.ClickButton(static p => p.PopulateFirst);

        var componentSnapshot = ((IAddressableGridControl)page.Table).ReadCell(new GridCellAddress(row, "Components"), 5000);
        var rateSnapshot = ((IAddressableGridControl)page.Table).ReadCell(new GridCellAddress(row, "Rate"), 5000);
        await Assert.That(componentSnapshot.DisplayText).IsEqualTo($"Alpha{Environment.NewLine}Beta");
        await Assert.That(rateSnapshot.DisplayText).IsEqualTo(expectedRate);
        await Assert.That(rateSnapshot.RawValue).IsEqualTo(12.345m);
        await Assert.That(ReferenceEquals(componentSnapshot.RawValue, fixture.Rows[0].Components)).IsTrue();
        await Assert.That(fixture.Rows[0].Rate).IsEqualTo(12.345m);
        await Assert.That(rateSnapshot.HasAuthoritativeDisplayText).IsTrue();
        HeadlessRuntime.Dispatch(() => { fixture.Rows[0].Rate = -12.345m; fixture.Grid.RefreshData(); });
        var negative = ((IAddressableGridControl)page.Table).ReadCell(new GridCellAddress(row, "Rate"), 5000);
        await Assert.That(negative.DisplayText).IsEqualTo("-" + expectedRate);
        await Assert.That(negative.RawValue).IsEqualTo(-12.345m);
        await Assert.That(fixture.Rows[0].Rate).IsEqualTo(-12.345m);
    }

    [Test]
    public async Task FilteredAndReplacedObjectsAreNotReadOrActedOn()
    {
        using var fixture = Launch();
        var page = fixture.Page;
        var row = GridRowKeyReader.CaptureFirst(page.Table);
        page.ClickButton(static p => p.FilterFirstRow);
        await Assert.That(HeadlessRuntime.Dispatch(() => fixture.Grid.ItemsSource!.Cast<GridPresentationFixture.Row>()
            .Any(r => ReferenceEquals(r, fixture.Rows[0])))).IsTrue();
        var grid = (IAddressableGridControl)page.Table;
        await Assert.That(grid.ResolveRow(row, 500).State).IsEqualTo(GridRowResolutionState.NotFound);
        await Assert.That(() => grid.ReadCell(new GridCellAddress(row, "Volume"), 100)).Throws<InvalidOperationException>();
        await Assert.That(() => page.EditGridCellNumber(static p => p.Table, row, "Volume", 99, timeoutMs: 100))
            .Throws<UiOperationException>();
        await Assert.That(fixture.Rows[0].Volume).IsEqualTo(0m);
        await Assert.That(() => grid.OpenRow(row, 100)).Throws<InvalidOperationException>();
        await Assert.That(() => ((IGridRowSelectionControl)page.Table).SelectRow(row, 100)).Throws<InvalidOperationException>();
        await Assert.That(page.Opened.Text).IsEqualTo("None");
        page.ClickButton(static p => p.RestoreRows);
        page.ClickButton(static p => p.CloneRows);
        await Assert.That(grid.ResolveRow(row, 500).State).IsEqualTo(GridRowResolutionState.NotFound);
        var newRow = GridRowKeyReader.CaptureFirst(page.Table);
        await Assert.That(newRow.Conditions.Single().Value).IsNotEqualTo(row.Conditions.Single().Value);
    }

    [Test]
    public async Task RepeatedReferenceAcrossTheViewIsAmbiguousBeforeTheGesture()
    {
        using var fixture = Launch();
        var page = fixture.Page;
        var row = GridRowKeyReader.CaptureFirst(page.Table);
        page.ClickButton(static p => p.DuplicateFirstRow);
        await Assert.That(((IAddressableGridControl)page.Table).ResolveRow(row, 500).State).IsEqualTo(GridRowResolutionState.Ambiguous);
        await Assert.That(() => ((IAddressableGridControl)page.Table).OpenRow(row, 100)).Throws<InvalidOperationException>();
        await Assert.That(() => page.SelectGridRows(static p => p.Table, [row], timeoutMs: 100)).Throws<InvalidOperationException>();
        await Assert.That(page.Opened.Text).IsEqualTo("None");
    }

    private static Fixture Launch(string cultureName = "en-US", string? stateMode = null)
    {
        const string variable = "APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE";
        var previous = Environment.GetEnvironmentVariable(variable);
        var previousState = Environment.GetEnvironmentVariable(GridPresentationFixture.StateEnvironmentVariable);
        Environment.SetEnvironmentVariable(variable, "presentation");
        Environment.SetEnvironmentVariable(GridPresentationFixture.StateEnvironmentVariable, stateMode);
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
        try
        {
            var options = DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions();
            // Session owns its dispatcher; culture and fixture construction must run on that dispatcher.
            var desktop = DesktopAppSession.Launch(options);
            HeadlessRuntime.Dispatch(() =>
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
                desktop.MainWindow.Show();
                desktop.MainWindow.Dispatcher.RunJobs();
                desktop.MainWindow.UpdateLayout();
            });
            return new Fixture(desktop, new Page(new HeadlessControlResolver(desktop.MainWindow)
                .WithGridAutomation(GridPresentationFixture.CreateCatalog())), previousCulture);
        }
        catch
        {
            CultureInfo.CurrentCulture = previousCulture;
            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            Environment.SetEnvironmentVariable(GridPresentationFixture.StateEnvironmentVariable, previousState);
        }
    }

    private sealed class Fixture(DesktopAppSession session, Page page, CultureInfo previousCulture) : IDisposable
    {
        public Window Window => session.MainWindow;
        public Page Page { get; } = page;
        public Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl Grid { get; } = HeadlessRuntime.Dispatch(() =>
            session.MainWindow.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl>()
                .Single(grid => AutomationProperties.GetAutomationId(grid) == "PresentationGrid"));
        public GridPresentationFixture.Row[] Rows { get; } = HeadlessRuntime.Dispatch(() =>
            session.MainWindow.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl>()
                .Single(grid => AutomationProperties.GetAutomationId(grid) == "PresentationGrid").ItemsSource!.Cast<GridPresentationFixture.Row>().ToArray());
        public void Dispose()
        {
            try { session.Dispose(); }
            finally { CultureInfo.CurrentCulture = previousCulture; }
        }
    }

    private sealed class Page(IUiControlResolver resolver) : UiPage(resolver)
    {
        public ILabelControl Loading => Resolve<ILabelControl>(new(nameof(Loading), UiControlType.Label, "Loading")
            { Scope = new("StatusPanel") });
        public IGridControl Table => Resolve<IGridControl>(new("PresentationGrid", UiControlType.Grid, "PresentationGrid"));
        public ILabelControl Opened => Resolve<ILabelControl>(new("Opened", UiControlType.Label, "PresentationOpenedRow"));
        public IButtonControl ReverseRows => Button("ReverseRows");
        public IButtonControl PopulateFirst => Button("PopulateFirst");
        public IButtonControl FilterFirstRow => Button("FilterFirstRow");
        public IButtonControl RestoreRows => Button("RestoreRows");
        public IButtonControl CloneRows => Button("CloneRows");
        public IButtonControl DuplicateFirstRow => Button("DuplicateFirstRow");
        public IButtonControl AddEmptyRow => Button("AddEmptyRow");
        private IButtonControl Button(string id) => Resolve<IButtonControl>(new(id, UiControlType.Button, id));
    }
}
