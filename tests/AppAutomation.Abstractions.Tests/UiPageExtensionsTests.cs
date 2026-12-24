using System.Diagnostics;
using System.Globalization;
using AppAutomation.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Abstractions.Tests;

public sealed class UiPageExtensionsTests
{
    [Test]
    public async Task SelectComboItem_Throws_WhenRequestedItemIsMissing()
    {
        var combo = new FakeComboBoxControl(
            "OperationCombo",
            new[]
            {
                new FakeComboBoxItem("GCD", "GCD"),
                new FakeComboBoxItem("LCM", "LCM")
            });
        var page = new ComboPage(new FakeResolver(("OperationCombo", combo)));

        Exception? exception = null;
        try
        {
            page.SelectComboItem(static candidate => candidate.OperationCombo, "MIN");
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception is InvalidOperationException).IsEqualTo(true);
            await Assert.That(combo.SelectedIndex).IsEqualTo(-1);
        }
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    public async Task WaitUntilListBoxContains_RetriesAReadWithoutTakingAnotherSnapshot(bool appears, bool staleUia)
    {
        const string expected = "Operation completed";
        const int timeoutMs = 400;
        var budgets = new List<UiOperationTimeoutBudget>();
        var listBox = new ProbingListBoxControl((text, budget) =>
        {
            budgets.Add(budget);
            if (budgets.Count == 1)
            {
                if (staleUia) throw new System.Runtime.InteropServices.COMException("A list peer was replaced.", unchecked((int)0x80040201));
                throw new TimeoutException("One list inspection timed out.");
            }
            return appears && text == expected;
        });
        var page = new ListPage(new FakeResolver(("HierarchySelectionList", listBox)));

        if (appears)
            await Assert.That(page.WaitUntilListBoxContains(static candidate => candidate.HierarchySelectionList, expected, timeoutMs))
                .IsSameReferenceAs(page);
        else
        {
            var failure = Assert.Throws<UiOperationException>(() =>
                page.WaitUntilListBoxContains(static candidate => candidate.HierarchySelectionList, expected, timeoutMs));
            await Assert.That(failure.FailureContext.ExpectedValue).Contains(expected);
            await Assert.That(failure.FailureContext.LastObservedValue).DoesNotContain("full list");
            await Assert.That(failure.FailureContext.Timeout).IsEqualTo(TimeSpan.FromMilliseconds(timeoutMs));
        }

        await Assert.That(budgets.Count).IsGreaterThan(1);
        await Assert.That(budgets.Distinct().Count()).IsEqualTo(1);
        await Assert.That(listBox.SnapshotReads).IsEqualTo(0);
    }

    [Test]
    public async Task SelectListBoxItem_SelectsItem_WhenRuntimeSupportsCapability()
    {
        var listBox = new FakeSelectableListBoxControl(
            "HierarchySelectionList",
            [
                new FakeListBoxItem("Prime", "Prime"),
                new FakeListBoxItem("Fibonacci", "Fibonacci")
            ]);
        var page = new ListPage(new FakeResolver(("HierarchySelectionList", listBox)));

        var returnedPage = page.SelectListBoxItem(static candidate => candidate.HierarchySelectionList, "Fibonacci");

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(listBox.SelectedItemText).IsEqualTo("Fibonacci");
        }
    }

    [Test]
    public async Task SelectListBoxItem_Throws_WhenRuntimeDoesNotSupportCapability()
    {
        var listBox = new FakeListBoxControl(
            "HierarchySelectionList",
            [
                new FakeListBoxItem("Prime", "Prime"),
                new FakeListBoxItem("Fibonacci", "Fibonacci")
            ]);
        var page = new ListPage(new FakeResolver(("HierarchySelectionList", listBox)));

        Exception? exception = null;
        try
        {
            page.SelectListBoxItem(static candidate => candidate.HierarchySelectionList, "Fibonacci");
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception is InvalidOperationException).IsEqualTo(true);
            await Assert.That(exception!.Message).Contains("does not support interactive selection");
        }
    }

    [Test]
    public async Task SelectTreeItem_UsesSelectedItemIdentity_WhenSelectedTextIsUnavailable()
    {
        var tree = new FakeTreeControl("DemoTree");
        var selectedItem = new FakeTreeItemControl("TreeNodeFibonacci", "Different header", string.Empty);
        var targetItem = new FakeTreeItemControl("TreeNodeFibonacci", "Fibonacci", "Fibonacci")
        {
            OnSelect = () => tree.SelectedTreeItem = selectedItem
        };

        tree.SetItems(targetItem);

        var page = new TreePage(new FakeResolver(("DemoTree", tree)));

        var returnedPage = page.SelectTreeItem(static candidate => candidate.DemoTree, "Fibonacci");

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(tree.SelectedTreeItem).IsNotNull();
            await Assert.That(tree.SelectedTreeItem!.AutomationId).IsEqualTo("TreeNodeFibonacci");
        }
    }

    [Test]
    public async Task WaitUntilNameEquals_ThrowsUiOperationException_WithFailureContext()
    {
        var label = new FakeLabelControl("ResultLabel", "Actual");
        var resolver = new FakeResolver(
            [("ResultLabel", (object)label)],
            artifacts:
            [
                new UiFailureArtifact(
                    Kind: "logical-tree",
                    LogicalName: "logical-tree",
                    RelativePath: "artifacts/ui-failures/fake/logical-tree.txt",
                    ContentType: "text/plain",
                    IsRequiredByContract: true,
                    InlineTextPreview: "Window -> ResultLabel")
            ]);
        var page = new DiagnosticsPage(resolver);

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilNameEquals(static candidate => candidate.ResultLabel, "Expected", timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilNameEquals");
            await Assert.That(exception.FailureContext.AdapterId).IsEqualTo("fake-runtime");
            await Assert.That(exception.FailureContext.PageTypeFullName).Contains(nameof(DiagnosticsPage));
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("ResultLabel");
            await Assert.That(exception.FailureContext.LocatorValue).IsEqualTo("ResultLabel");
            await Assert.That(exception.FailureContext.LocatorKind).IsEqualTo(UiLocatorKind.Name);
            await Assert.That(exception.FailureContext.LastObservedValue).IsEqualTo("Actual");
            await Assert.That(exception.FailureContext.Artifacts.Count).IsEqualTo(1);
            await Assert.That(exception.InnerException is TimeoutException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task WaitUntilNameEquals_ThrowsUiOperationException_WhenControlReadFails()
    {
        var label = new ThrowingLabelControl("ResultLabel", "stale element");
        var resolver = new FakeResolver(
            [("ResultLabel", (object)label)],
            artifacts:
            [
                new UiFailureArtifact(
                    Kind: "logical-tree",
                    LogicalName: "logical-tree",
                    RelativePath: "artifacts/ui-failures/fake/logical-tree.txt",
                    ContentType: "text/plain",
                    IsRequiredByContract: true,
                    InlineTextPreview: "Window -> ResultLabel")
            ]);
        var page = new DiagnosticsPage(resolver);

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilNameEquals(static candidate => candidate.ResultLabel, "Expected", timeoutMs: 250);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilNameEquals");
            await Assert.That(exception.FailureContext.LastObservedValue).Contains("stale element");
            await Assert.That(exception.FailureContext.Artifacts.Count).IsEqualTo(1);
            await Assert.That(exception.Message).Contains("Operation failed before timeout");
            await Assert.That(exception.InnerException is InvalidOperationException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task SelectTabItem_ByStableTabItemControl_SelectsTab()
    {
        var tabItem = new FakeTabItemControl("TasksTabItem");
        var page = new TabsPage(new FakeResolver(("TasksTabItem", tabItem)));

        page
            .SelectTabItem(static candidate => candidate.TasksTabItem)
            .WaitUntilIsSelected(static candidate => candidate.TasksTabItem);

        await Assert.That(tabItem.IsSelected).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilTextEquals_OnLabel_ReturnsPage_WhenTextAlreadyMatches()
    {
        var label = new FakeLabelControl("ResultLabel", "Expected");
        var page = new DiagnosticsPage(new FakeResolver(("ResultLabel", label)));

        var returnedPage = page.WaitUntilTextEquals(static candidate => candidate.ResultLabel, "Expected");

        await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilTextContains_OnTextBox_ReturnsPage_WhenTextAlreadyMatches()
    {
        var textBox = new FakeTextBoxControl("SearchBox", "Alpha Beta");
        var page = new TextPage(new FakeResolver(("SearchBox", textBox)));

        var returnedPage = page.WaitUntilTextContains(static candidate => candidate.SearchBox, "Beta");

        await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilExists_ReturnsPage_WhenControlAppearsAfterInitialMissing()
    {
        var label = new FakeLabelControl("ResultLabel", "Ready");
        var resolver = new AppearingResolver("ResultLabel", label, failuresBeforeSuccess: 2);
        var page = new DiagnosticsPage(resolver);

        var returnedPage = page.WaitUntilExists(static candidate => candidate.ResultLabel, timeoutMs: 1000);

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(resolver.ResolveAttempts).IsEqualTo(3);
        }
    }

    [Test]
    public async Task WaitUntilExists_ReturnsPage_WhenFlaUiNotFoundExceptionAppearsThenResolves()
    {
        var label = new FakeLabelControl("ResultLabel", "Ready");
        var resolver = new AppearingResolver(
            "ResultLabel",
            label,
            failuresBeforeSuccess: 1,
            propertyName => new ElementNotAvailableException($"Element with locator [AutomationId:{propertyName}] was not found."));
        var page = new DiagnosticsPage(resolver);

        var returnedPage = page.WaitUntilExists(static candidate => candidate.ResultLabel, timeoutMs: 1000);

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(resolver.ResolveAttempts).IsEqualTo(2);
        }
    }

    [Test]
    public async Task WaitUntilExists_ReturnsPage_ForGeneratedGridCellControlProperty()
    {
        var cell = new FakeGridCellControl("EX-R1");
        var page = new GridCellPage(new FakeResolver(("ResultCell", cell)));

        var returnedPage = page.WaitUntilExists(static candidate => candidate.ResultCell, timeoutMs: 1000);

        await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilTextEquals_OnTypedControl_ReturnsPage_WhenVisibleTextMatches()
    {
        var button = new FakeButtonControl("SaveButton", name: "Automation Name", text: "Save");
        var page = new StatePage(new FakeResolver(("SaveButton", button)));

        var returnedPage = page.WaitUntilTextEquals(static candidate => candidate.SaveButton, "Save");

        await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilExists_ThrowsUiOperationException_WhenControlNeverAppears()
    {
        var page = new DiagnosticsPage(new FakeResolver());

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilExists(static candidate => candidate.ResultLabel, timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilExists");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("ResultLabel");
            await Assert.That(exception.FailureContext.LocatorValue).IsEqualTo("ResultLabel");
            await Assert.That(exception.FailureContext.ExpectedValue).IsEqualTo("Exists=true");
            await Assert.That(exception.FailureContext.LastObservedValue).Contains("Unknown control 'ResultLabel'");
            await Assert.That(exception.InnerException is TimeoutException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task WaitUntilTextAssertions_OnControlsWithVisibleText_UseVisibleTextContracts()
    {
        var combo = new FakeComboBoxControl(
            "OperationCombo",
            [
                new FakeComboBoxItem("GCD", "operation-gcd"),
                new FakeComboBoxItem("LCM", "operation-lcm")
            ])
        {
            SelectedIndex = 1
        };
        var listBox = new FakeListBoxControl(
            "HierarchySelectionList",
            [
                new FakeListBoxItem("Prime", "Prime"),
                new FakeListBoxItem("Fibonacci", "Fibonacci")
            ]);
        var tabItem = new FakeTabItemControl("TasksTabItem", "Tasks");
        var tree = new FakeTreeControl("DemoTree");
        tree.SetItems(new FakeTreeItemControl("RootNode", "RootNode", "Root"));
        tree.SelectedTreeItem = new FakeTreeItemControl("LeafNode", "LeafNode", "Leaf");
        var notification = new FakeNotificationControl("ExportToast", "Export complete");

        var comboPage = new ComboPage(new FakeResolver(("OperationCombo", combo)));
        var listPage = new ListPage(new FakeResolver(("HierarchySelectionList", listBox)));
        var tabsPage = new TabsPage(new FakeResolver(("TasksTabItem", tabItem)));
        var treePage = new TreePage(new FakeResolver(("DemoTree", tree)));
        var workflowPage = new WorkflowPage(new FakeResolver(("ExportToast", notification)));

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(
                comboPage.WaitUntilTextEquals(static candidate => candidate.OperationCombo, "LCM"),
                comboPage)).IsEqualTo(true);
            await Assert.That(ReferenceEquals(
                listPage.WaitUntilTextContains(static candidate => candidate.HierarchySelectionList, "Fibonacci"),
                listPage)).IsEqualTo(true);
            await Assert.That(ReferenceEquals(
                tabsPage.WaitUntilTextEquals(static candidate => candidate.TasksTabItem, "Tasks"),
                tabsPage)).IsEqualTo(true);
            await Assert.That(ReferenceEquals(
                treePage.WaitUntilTextEquals(static candidate => candidate.DemoTree, "Leaf"),
                treePage)).IsEqualTo(true);
            await Assert.That(ReferenceEquals(
                workflowPage.WaitUntilTextContains(static candidate => candidate.ExportToast, "complete"),
                workflowPage)).IsEqualTo(true);
        }
    }

    [Test]
    public async Task WaitUntilExists_FailsFast_WhenResolveFailureIsNotRetryable()
    {
        var page = new DiagnosticsPage(new FakeResolver(("ResultLabel", new object())));
        var stopwatch = Stopwatch.StartNew();

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilExists(static candidate => candidate.ResultLabel, timeoutMs: 1000);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        stopwatch.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilExists");
            await Assert.That(exception.InnerException is InvalidOperationException).IsEqualTo(true);
            await Assert.That(exception.Message).Contains("not of expected type");
            await Assert.That(stopwatch.ElapsedMilliseconds < 500).IsEqualTo(true);
        }
    }

    [Test]
    public async Task WaitUntilExists_ReportsComHResultBeforeClassifyingTheFailure()
    {
        var resolver = new AppearingResolver(
            "ResultLabel",
            new FakeLabelControl("ResultLabel", "Ready"),
            failuresBeforeSuccess: 1,
            _ => new System.Runtime.InteropServices.COMException(
                "Unexpected HRESULT has been returned from a call to a COM component.",
                unchecked((int)0x80070005)));
        var page = new DiagnosticsPage(resolver);

        var failure = Assert.Throws<UiOperationException>(() =>
            page.WaitUntilExists(static candidate => candidate.ResultLabel, timeoutMs: 1000));

        using (Assert.Multiple())
        {
            await Assert.That(failure.Message).Contains("0x80070005");
            await Assert.That(resolver.ResolveAttempts).IsEqualTo(1);
        }
    }

    [Test]
    public async Task WaitUntilExists_RetriesOnlyObservedTransientUiaLookupComFailure()
    {
        var resolver = new AppearingResolver(
            "ResultLabel",
            new FakeLabelControl("ResultLabel", "Ready"),
            failuresBeforeSuccess: 1,
            _ => new System.Runtime.InteropServices.COMException(
                "Сбой чтения UIA",
                unchecked((int)0x80004005)));
        var page = new DiagnosticsPage(resolver);

        var returned = page.WaitUntilExists(
            static candidate => candidate.ResultLabel, timeoutMs: 1000);

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returned, page)).IsTrue();
            await Assert.That(resolver.ResolveAttempts).IsEqualTo(2);
        }
    }

    [Test]
    public async Task WaitUntilTextEquals_OnTypedControl_DoesNotUseNameAsTextFallback()
    {
        var button = new FakeNameOnlyButtonControl("SaveButton", "Save");
        var page = new StatePage(new FakeResolver(("SaveButton", button)));

        var exception = await Assert.ThrowsAsync<UiOperationException>(
            () => Task.FromResult(page.WaitUntilTextEquals(static candidate => candidate.SaveButton, "Save", timeoutMs: 1)));

        await Assert.That(exception!.Message.Contains("does not expose readable visible text", StringComparison.Ordinal)).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilTextEquals_OnValueOnlyControl_DoesNotUseSyntheticValueAsText()
    {
        var filter = new FakeDateRangeFilterControl("CreatedAtFilter");
        filter.SetRange(new DateRangeFilterRequest(new DateTime(2026, 1, 1), null, FilterPopupCommitMode.Apply));
        var page = new FilterPage(new FakeResolver(("CreatedAtFilter", filter)));

        var exception = await Assert.ThrowsAsync<UiOperationException>(
            () => Task.FromResult(page.WaitUntilTextEquals(static candidate => candidate.CreatedAtFilter, "2026-01-01", timeoutMs: 1)));

        await Assert.That(exception!.Message.Contains("does not expose readable visible text", StringComparison.Ordinal)).IsEqualTo(true);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CheckedStateUsesTheReplacementControlWithoutRepeatingTheAction(bool setChecked)
    {
        var writes = 0;
        var reads = 0;
        var replaced = false;
        var missingOnce = false;
        var stale = new ObservedCheckBox(false, () => { writes++; replaced = true; });
        var fresh = new ObservedCheckBox(true, () => writes++);
        var page = new StatePage(new CallbackResolver(() =>
        {
            if (!replaced && (setChecked || reads++ == 0)) return stale;
            if (!missingOnce)
            {
                missingOnce = true;
                throw new UiControlResolutionException(UiControlResolutionFailure.Detached, "The check box is being replaced.");
            }
            return fresh;
        }));

        if (setChecked)
            page.SetChecked(static candidate => candidate.AgreeCheck, true, timeoutMs: 1_000);
        else
            page.WaitUntilIsChecked(static candidate => candidate.AgreeCheck, timeoutMs: 1_000);

        await Assert.That(stale.IsChecked).IsFalse();
        await Assert.That(page.AgreeCheck.IsChecked).IsTrue();
        await Assert.That(writes).IsEqualTo(setChecked ? 1 : 0);
    }

    private sealed class ObservedCheckBox(bool isChecked, Action write) : FakeControlBase("AgreeCheck", "AgreeCheck"), ICheckBoxControl
    {
        public bool? IsChecked { get => isChecked; set => write(); }
    }

    [Test]
    public async Task WaitUntilIsVisible_DoesNotUseMissingOrChangingPublicationAsFalse()
    {
        var reads = 0;
        var page = new StatePage(new StateResolver(() =>
        {
            var revision = ++reads;
            var state = new UiStateSnapshot("Owner", "one", revision, revision != 1,
                revision == 2 ? [] : [UiStateFact.Visible("SaveButton", revision == 4, UiControlType.Button)]);
            var after = revision == 3 ? (state with { Revision = 4 }).Stamp : state.Stamp;
            return (state, after);
        }).WithStateSource("Owner", "Status", "SaveButton"));

        page.WaitUntilIsVisible(static p => p.SaveButton, false);
        await Assert.That(reads).IsEqualTo(5);
    }

    [Test]
    public async Task WaitUntilIsVisible_RejectsReplacedOwnerInsteadOfFollowingItsState()
    {
        var reads = 0;
        var page = new StatePage(new StateResolver(() =>
        {
            var first = ++reads == 1;
            var state = new UiStateSnapshot("Owner", first ? "one" : "another", 1, true,
                [UiStateFact.Visible("SaveButton", first, UiControlType.Button)]);
            return (state, state.Stamp);
        }).WithStateSource("Owner", "Status", "SaveButton"));

        var failure = Assert.Throws<UiOperationException>(() => page.WaitUntilIsVisible(static p => p.SaveButton, false));
        await Assert.That(failure.Message).Contains("owner");
        await Assert.That(reads).IsEqualTo(2);
    }

    [Test]
    public async Task ReadIsVisible_FollowsButtonProxyButNotAnUnrelatedGridOfTheSameName()
    {
        var snapshot = new UiStateSnapshot("Owner", "one", 1, true,
            [UiStateFact.Visible("SaveButton", false), UiStateFact.Visible("ActualButton", true),
             UiStateFact.Visible("OtherGrid", false)]);
        var resolver = new StateResolver(() => (snapshot, snapshot.Stamp))
            .WithButtonProxy("SaveButton", "ActualButton")
            .WithGridAutomation(new GridAutomationCatalog().Add(
                GridAutomationDefinition.ByAutomationIds("SaveButton", "OtherGrid", "OtherGrid")))
            .WithStateSource("Owner", "Status", "SaveButton");

        await Assert.That(new StatePage(resolver).ReadIsVisible(static p => p.SaveButton)).IsTrue();

        var hidden = new StatePage(new StateResolver(() => (snapshot, snapshot.Stamp))
            .WithStateSource("Owner", "Status", "SaveButton"));
        foreach (var fact in new[] { UiStateFact.Visible("SaveButton", false),
                     UiStateFact.Visible("SaveButton", false, UiControlType.Label) })
        {
            snapshot = snapshot with { Facts = [fact] };
            await Assert.That(() => hidden.ReadIsVisible(static p => p.SaveButton))
                .Throws<UiOperationException>().WithMessageContaining("Expected Button");
        }
    }

    [Test]
    public async Task ReadIsVisible_DistinguishesHiddenPropertiesFromOverrides()
    {
        var state = new UiStateSnapshot("Owner", "one", 1, true,
            [UiStateFact.Visible("SaveButton", false, UiControlType.Button), UiStateFact.Visible("OtherSave", true),
             UiStateFact.Visible("AgreeCheck", false), UiStateFact.Visible("OtherCheck", true)]);
        var page = new DerivedStatePage(new StateResolver(() => (state, state.Stamp))
            .WithStateSource("Owner", "Status", "SaveButton", "AgreeCheck"));
        StatePage basePage = page;

        await Assert.That(basePage.ReadIsVisible(static p => p.SaveButton)).IsFalse();
        await Assert.That(page.ReadIsVisible(static p => p.SaveButton)).IsTrue();
        await Assert.That(basePage.ReadIsVisible(static p => p.AgreeCheck)).IsTrue();
    }

    [Test]
    public async Task ColumnVisibility_RequiresAnUnambiguousFactForTheRemovedColumn()
    {
        var definition = new UiControlDefinition("Table", UiControlType.Grid, "Grid")
        {
            StateSource = new("Owner", "Status", ["Table"]),
            StateGrid = GridAutomationDefinition.ByAutomationIds("Table", "Grid", "Grid")
                .WithColumns(GridColumnDefinition.Auto("Id"), GridColumnDefinition.Auto("Amount"))
                .IdentifyRowsBy("Id")
        };
        UiStateObservation Read(NativeColumnVisibility? native, params UiStateFact[] facts)
        {
            var state = new UiStateSnapshot("Owner", "one", 1, true, facts);
            var request = new UiStateRequest("Amount", null, UiOperationTimeoutBudget.Start(5000, "visibility"), false);
            return request.Observe(definition, "window", static (_, id, _, _) => id,
                id => id == "Owner" ? state.Stamp : state.ToAutomationValue(), static _ => true,
                columnVisible: (_, _) => native);
        }

        var hidden = UiStateFact.Column("Grid", "Amount", false);
        var other = UiStateFact.Column("OtherGrid", "Amount", false);
        foreach (var native in new NativeColumnVisibility?[] { NativeColumnVisibility.Missing, null })
        {
            await Assert.That(Read(native, other).Value).IsNull();
            await Assert.That(Read(native, hidden).Value).IsEqualTo(false);
            await Assert.That(() => Read(native, hidden, hidden))
                .Throws<InvalidOperationException>().WithMessageContaining("duplicate facts");
        }
        await Assert.That(() => Read(NativeColumnVisibility.Visible, hidden))
            .Throws<InvalidOperationException>().WithMessageContaining("conflicts");
        await Assert.That(() => Read(NativeColumnVisibility.Missing, hidden with { Value = true }))
            .Throws<InvalidOperationException>().WithMessageContaining("missing from the grid schema");
    }

    [Test]
    public async Task CellReadOnly_UsesPublishedRuleWithoutQueryingColumnVisibility()
    {
        var row = GridRowSelector.ByCell("Id", "42");
        var state = new UiStateSnapshot("Owner", "one", 1, true,
            [UiStateFact.Cell("Table", row, "Amount", readOnly: true, matches: 1)]);
        var definition = new UiControlDefinition("Table", UiControlType.Grid, "Table")
        {
            StateSource = new("Owner", "Status", ["Table"]),
            StateGrid = GridAutomationDefinition.ByAutomationIds("Table", "Table", "Table")
                .WithColumns(GridColumnDefinition.Auto("Id"), GridColumnDefinition.Auto("Amount"))
                .IdentifyRowsBy("Id")
        };
        var request = new UiStateRequest("Amount", row, UiOperationTimeoutBudget.Start(5000, "read-only"), null);
        var result = request.Observe(definition, "window", static (_, id, _, _) => id,
            id => id == "Owner" ? state.Stamp : state.ToAutomationValue(), static _ => true,
            columnVisible: static (_, _) => throw new InvalidOperationException("Ambiguous native column."));

        await Assert.That(result.Value).IsEqualTo(true);
    }

    [Test]
    public async Task VisibilityWait_SkipsUnchangedPublicationAndRechecksUniqueTargetBeforeSuccess()
    {
        var state = new UiStateSnapshot("Owner", "one", 1, true, [UiStateFact.Visible("SaveButton", false)]);
        var definition = new UiControlDefinition("SaveButton", UiControlType.Button, "SaveButton")
        {
            StateSource = new("Owner", "Status", ["SaveButton"])
        };
        var request = new UiStateRequest(null, null, UiOperationTimeoutBudget.Start(5000, "visibility"), true);
        var payloads = 0;
        string Status(string id)
        {
            if (id == "Owner") return state.Stamp;
            payloads++;
            return state.ToAutomationValue();
        }
        UiStateObservation Read() => request.Observe(definition, "window",
            (_, id, _, _) => id == "SaveButton" && state.Revision == 2 ? throw new InvalidOperationException("ambiguous") : id,
            Status, static _ => null, first: static (_, id, _, _) => id);

        await Assert.That(Read().Value).IsEqualTo(false);
        await Assert.That(Read().Value).IsNull();
        await Assert.That(payloads).IsEqualTo(1);
        state = state with { Revision = 2, Facts = [UiStateFact.Visible("SaveButton", true)] };
        var error = Assert.Throws<InvalidOperationException>(() => Read());
        await Assert.That(error.Message).Contains("ambiguous");
    }

    [Test]
    public async Task WaitUntilExists_RequiresAnExplicitCurrentAbsenceAndDoesNotChangeVisibility()
    {
        var reads = 0;
        var page = new StatePage(new StateResolver(() =>
        {
            var n = ++reads;
            var state = new UiStateSnapshot("Owner", "one", n, n != 1, n switch
            {
                2 => [],
                3 => [UiStateFact.Visible("SaveButton", false, UiControlType.Button)],
                _ => [UiStateFact.Absent("SaveButton", UiControlType.Button)]
            });
            return (state, n == 4 ? (state with { Revision = 5 }).Stamp : state.Stamp);
        }).WithStateSource("Owner", "Status", "SaveButton"));
        page.WaitUntilExists(p => p.SaveButton, false);
        await Assert.That(reads).IsEqualTo(5);
        var failure = Assert.Throws<UiOperationException>(() => page.ReadIsVisible(p => p.SaveButton));
        await Assert.That(failure.Message).Contains("absent control");
    }

    [Test]
    public async Task WaitUntilExists_RejectsReusedStateRevision()
    {
        var first = true;
        var page = new StatePage(new StateResolver(() =>
        {
            var state = new UiStateSnapshot("Owner", "one", 1, true,
                [first ? UiStateFact.Visible("SaveButton", false, UiControlType.Button)
                    : UiStateFact.Absent("SaveButton", UiControlType.Button)]);
            first = false;
            return (state, state.Stamp);
        }).WithStateSource("Owner", "Status", "SaveButton"));
        var failure = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.SaveButton, false));
        await Assert.That(failure.Message).Contains("revision");
    }

    [Test]
    public async Task WaitUntilExists_RejectsConflictingPublicationAndChangedScope()
    {
        var snapshot = new UiStateSnapshot("Owner", "one", 1, true,
            [UiStateFact.Absent("AgreeCheck", UiControlType.CheckBox)]);
        var page = new StatePage(new StateResolver(() => (snapshot, snapshot.Stamp))
            .WithStateSource("Owner", "Status", "AgreeCheck"));
        var conflict = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.AgreeCheck, false));
        await Assert.That(conflict.Message).Contains("conflicts");
        var calls = 0;
        var changed = new ManualPage(new PresenceResolver(id => id == "Host" ? (++calls == 1 ? "one" : "another") : null));
        var failure = Assert.Throws<UiOperationException>(() => changed.WaitUntilExists(p => p.Status, false));
        await Assert.That(failure.Message).Contains("changed");
    }

    [Test]
    public async Task WaitUntilExists_OnlyUsesTheRegisteredNotificationRootAndOriginalScope()
    {
        var reads = new List<string>();
        var root = new UiControlDefinition("Toast", UiControlType.AutomationElement, "Notification", FallbackToName: false)
            { Scope = new("Area", FallbackToName: false) };
        var resolver = new PresenceResolver(id =>
        {
            reads.Add(id);
            return id == "Area" ? id : null;
        });
        var page = new ManualPage(resolver.WithNotification(root, NotificationControlParts.ByAutomationIds("Text", "Close")));
        System.Linq.Expressions.Expression<Func<ManualPage, IUiControl>> selector = p => p.Toast;
        page.WaitUntilExists(selector, false);
        await Assert.That(string.Join(",", reads)).IsEqualTo("Area,Notification,Area");
    }

    [Test]
    public async Task WaitUntilExists_KeepsLegacyTimeoutAndSupportsExplicitTrue()
    {
        var page = new DiagnosticsPage(new FakeResolver(("ResultLabel", new FakeLabelControl("ResultLabel", "Ready"))));
        var same = page.WaitUntilExists(p => p.ResultLabel).WaitUntilExists(p => p.ResultLabel, 1000)
            .WaitUntilExists(p => p.ResultLabel, timeoutMs: 1000).WaitUntilExists(p => p.ResultLabel, expected: true);
        await Assert.That(ReferenceEquals(same, page)).IsTrue();
    }

    [Test]
    public async Task WaitUntilExists_AlreadyMissingDoesNotWaitForAppearance()
    {
        var queries = 0;
        var page = new DiagnosticsPage(new PresenceResolver(id => ++queries == 1 && id == "ResultLabel"
            ? null : throw new InvalidOperationException("Unexpected lookup.")));
        await Assert.That(ReferenceEquals(page.WaitUntilExists(p => p.ResultLabel, false), page)).IsTrue();
        await Assert.That(queries).IsEqualTo(1);
    }

    [Test]
    public async Task WaitUntilExists_RetriesDetachedAndTransientUiaThenWaitsThroughReplacement()
    {
        var queries = 0;
        var page = new DiagnosticsPage(new PresenceResolver(_ => ++queries switch
        {
            1 => throw new UiControlResolutionException(UiControlResolutionFailure.Detached, "detached"),
            2 => throw new System.Runtime.InteropServices.COMException("UIA", unchecked((int)0x80004005)),
            3 => "hidden",
            4 => "replacement",
            _ => null
        }));
        page.WaitUntilExists(p => p.ResultLabel, false, timeoutMs: 2000);
        await Assert.That(queries).IsEqualTo(5);
    }

    [Test]
    public async Task WaitUntilExists_DoesNotAcceptUnclassifiedFailuresOrCancellation()
    {
        foreach (var error in new Exception[] { new InvalidOperationException("Control not found"),
            new System.Runtime.InteropServices.COMException("access denied", unchecked((int)0x80070005)) })
        {
            var page = new DiagnosticsPage(new PresenceResolver(_ => throw error));
            var failed = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.ResultLabel, false));
            await Assert.That(ReferenceEquals(failed.InnerException, error)).IsTrue();
            await Assert.That(failed.Message).Contains("ResultLabel");
            await Assert.That(failed.FailureContext.ExpectedValue).IsEqualTo("Exists=false");
            await Assert.That(failed.FailureContext.LastObservedValue).Contains(error.Message);
        }
        var cancelled = new DiagnosticsPage(new PresenceResolver(_ => throw new OperationCanceledException()));
        Assert.Throws<OperationCanceledException>(() => cancelled.WaitUntilExists(p => p.ResultLabel, false));
    }

    [Test]
    public async Task WaitUntilExists_ReportsTheSelectedGetterAndDoesNotInventAManualLocator()
    {
        var resolver = new PresenceResolver(_ => throw new InvalidOperationException("lookup failed"));
        var derived = new DerivedStatePage(resolver);
        StatePage parent = derived;
        var original = Assert.Throws<UiOperationException>(() => parent.WaitUntilExists(p => p.SaveButton, false));
        var hidden = Assert.Throws<UiOperationException>(() => derived.WaitUntilExists(p => p.SaveButton, false));
        var overridden = Assert.Throws<UiOperationException>(() => parent.WaitUntilExists(p => p.AgreeCheck, false));
        await Assert.That(original.FailureContext.LocatorValue).IsEqualTo("SaveButton");
        await Assert.That(hidden.FailureContext.LocatorValue).IsEqualTo("OtherSave");
        await Assert.That(overridden.FailureContext.LocatorValue).IsEqualTo("OtherCheck");
        var manual = new ManualPage(resolver);
        var invalid = Assert.Throws<UiOperationException>(() => manual.WaitUntilExists(p => p.Empty, false));
        await Assert.That(invalid.FailureContext.LocatorValue).IsNull();
        var scoped = Assert.Throws<UiOperationException>(() => manual.WaitUntilExists(p => p.Status, false));
        await Assert.That(scoped.FailureContext.LocatorValue).IsEqualTo("ActualId");
        await Assert.That(scoped.FailureContext.ControlScope?.LocatorValue).IsEqualTo("Host");
        var positive = Assert.Throws<UiOperationException>(() => manual.WaitUntilExists(p => p.Status, true));
        await Assert.That(positive.FailureContext.LocatorValue).IsEqualTo("ActualId");
        await Assert.That(positive.FailureContext.ControlScope?.LocatorValue).IsEqualTo("Host");
        await Assert.That(positive.FailureContext.LastObservedValue).Contains("lookup failed");
        StatePage manualOverride = new ManualOverridePage(resolver);
        var failure = Assert.Throws<UiOperationException>(() => manualOverride.WaitUntilExists(p => p.AgreeCheck, false));
        await Assert.That(failure.FailureContext.LocatorValue).IsEqualTo("ActualCheck");
    }

    private sealed class ManualOverridePage(IUiControlResolver resolver) : StatePage(resolver)
    {
        public override ICheckBoxControl AgreeCheck =>
            Resolve<ICheckBoxControl>(new("AgreeCheck", UiControlType.CheckBox, "ActualCheck"));
    }

    [Test]
    public async Task WaitUntilExists_RechecksOriginalScopeEvenWhenDetachedPublisherIsStillReadable()
    {
        var snapshot = new UiStateSnapshot("Owner", "one", 1, true,
            [UiStateFact.Absent("ActualId", UiControlType.Label)]);
        var definition = new UiControlDefinition("Status", UiControlType.Label, "ActualId")
        {
            ExistenceTargetType = typeof(ILabelControl), Scope = new("Host"),
            StateSource = new("Owner", "Status", ["Status"])
        };
        var checks = 0;
        var request = new UiStateRequest(null, null, UiOperationTimeoutBudget.Start(5000, "exists"), false)
            { IsExistence = true };
        var result = request.Observe(definition, "window", (_, id, _, _) => id switch
        {
            "Host" => ++checks == 1 ? "before" : "after",
            "ActualId" => null,
            _ => id
        }, id => id == "Owner" ? snapshot.Stamp : snapshot.ToAutomationValue(), _ => null);
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.Reason).Contains("changed");
    }

    [Test]
    public async Task WaitUntilExists_DoesNotDropAnUnsupportedAdapter()
    {
        var page = new ManualPage(new PresenceResolver(_ => null).WithAdapters(new CustomStatusAdapter()));
        var failed = Assert.Throws<UiOperationException>(() => page.WaitUntilExists(p => p.Status, false));
        await Assert.That(failed.Message).Contains(nameof(CustomStatusAdapter));
    }

    private sealed class CustomStatusAdapter : IUiControlAdapter
    {
        public bool CanResolve(Type requestedType, UiControlDefinition definition) =>
            requestedType == typeof(ILabelControl) && definition.PropertyName == "Status";
        public object Resolve(Type requestedType, UiControlDefinition definition, IUiControlResolver innerResolver) =>
            throw new InvalidOperationException("The adapter only supports input.");
    }

    private sealed class ManualPage(IUiControlResolver resolver) : UiPage(resolver)
    {
        public ILabelControl Empty => null!;
        public INotificationControl Toast => Resolve<INotificationControl>(new("Toast", UiControlType.Notification, "LogicalId"));
        public ILabelControl Status => Resolve<ILabelControl>(new("Status", UiControlType.Label, "ActualId")
            { Scope = new("Host", FallbackToName: false) });
    }

    private sealed class PresenceResolver(Func<string, string?> find) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities { get; } = new("test-presence");

        public TControl Resolve<TControl>(UiControlDefinition definition) where TControl : class =>
            (TControl)(object)(UiStateProbe)(request => request.Observe(definition, "window",
                (_, id, _, _) => find(id), _ => null, _ => false));
    }

    private sealed class StateResolver(Func<(UiStateSnapshot State, string FinalStamp)> next) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities { get; } = new("test-state-source");

        public TControl Resolve<TControl>(UiControlDefinition definition) where TControl : class
        {
            if (typeof(TControl) != typeof(UiStateProbe))
                throw new InvalidOperationException("The state read must not resolve the hidden button.");
            return (TControl)(object)(UiStateProbe)(request =>
            {
                var (state, finalStamp) = next();
                var initial = true;
                string Read(string id)
                {
                    if (id == "Status") return state.ToAutomationValue();
                    if (!initial) return finalStamp;
                    initial = false;
                    return state.Stamp;
                }
                return request.Observe(definition, "window", static (_, id, _, _) => id == "SaveButton" ? null : id,
                    Read, static _ => null);
            });
        }
    }

    private sealed class CallbackResolver(Func<ICheckBoxControl> resolve) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities { get; } = new("fake-runtime");
        public TControl Resolve<TControl>(UiControlDefinition definition) where TControl : class => (TControl)resolve();
    }

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task InvalidTimeoutPreservesWaitFailureContextWithoutVirtualization(int timeout)
    {
        var checkBox = new FakeCheckBoxControl("AgreeCheck") { IsChecked = false };
        var page = new StatePage(new FakeResolver(("AgreeCheck", checkBox)));
        async Task Check(string operation, Action action)
        {
            var failure = Assert.Throws<UiOperationException>(action);
            await Assert.That(failure.InnerException).IsTypeOf<ArgumentOutOfRangeException>();
            await Assert.That(failure.FailureContext.OperationName).IsEqualTo(operation);
        }
        await Check("WaitUntilExists", () => page.WaitUntilExists(p => p.AgreeCheck, true, timeout));
        await Check("WaitUntilIsEnabled", () => page.WaitUntilIsEnabled(p => p.AgreeCheck, true, timeout));
        await Check("WaitUntilIsChecked", () => page.WaitUntilIsChecked(p => p.AgreeCheck, true, timeout));
        await Check("SetChecked", () => page.SetChecked(p => p.AgreeCheck, true, timeout));
        await Assert.That(checkBox.IsChecked).IsFalse();
    }

    [Test]
    public async Task WaitUntilIsChecked_ThrowsUiOperationException_WithFailureContext()
    {
        var checkBox = new FakeCheckBoxControl("AgreeCheck") { IsChecked = false };
        var page = new StatePage(new FakeResolver(("AgreeCheck", checkBox)));

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilIsChecked(static candidate => candidate.AgreeCheck, expected: true, timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilIsChecked");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("AgreeCheck");
            await Assert.That(exception.FailureContext.LastObservedValue).IsEqualTo("IsChecked=False");
            await Assert.That(exception.InnerException is TimeoutException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task WaitUntilIsEnabled_ThrowsUiOperationException_WithFailureContext()
    {
        var button = new FakeButtonControl("SaveButton") { IsEnabled = false };
        var page = new StatePage(new FakeResolver(("SaveButton", button)));

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilIsEnabled(static candidate => candidate.SaveButton, expected: true, timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilIsEnabled");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("SaveButton");
            await Assert.That(exception.FailureContext.LastObservedValue).IsEqualTo("IsEnabled=False");
            await Assert.That(exception.InnerException is TimeoutException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task WaitUntilGridRowsAtLeast_ReturnsPage_WhenRowsAlreadyPresent()
    {
        var grid = new FakeGridControl(
            "EremexDemoDataGridAutomationBridge",
            [
                new FakeGridRowControl(new FakeGridCellControl("EX-R1")),
                new FakeGridRowControl(new FakeGridCellControl("EX-R2")),
                new FakeGridRowControl(new FakeGridCellControl("EX-R3"))
            ]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        var returnedPage = page.WaitUntilGridRowsAtLeast(static candidate => candidate.EremexDemoDataGridAutomationBridge, 3);

        await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
    }

    [Test]
    public async Task WaitUntilGridCellEquals_ThrowsUiOperationException_WithFailureContext()
    {
        var grid = new FakeGridControl(
            "EremexDemoDataGridAutomationBridge",
            [
                new FakeGridRowControl(new FakeGridCellControl("EX-R1")),
                new FakeGridRowControl(new FakeGridCellControl("EX-R2"))
            ]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilGridCellEquals(
                static candidate => candidate.EremexDemoDataGridAutomationBridge,
                1,
                0,
                "EX-R3",
                timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilGridCellEquals");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("EremexDemoDataGridAutomationBridge");
            await Assert.That(exception.FailureContext.LastObservedValue).IsEqualTo("EX-R2");
            await Assert.That(exception.InnerException is TimeoutException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task GridUserActions_InvokeRuntimeActionControl_WhenSupported()
    {
        var grid = new FakeGridUserActionControl(
            "EremexDemoDataGridAutomationBridge",
            [
                new FakeGridRowControl(new FakeGridCellControl("EX-R1"), new FakeGridCellControl("EX-7")),
                new FakeGridRowControl(new FakeGridCellControl("EX-R2"), new FakeGridCellControl("EX-10"))
            ]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        var returnedPage = page
            .OpenGridRow(static candidate => candidate.EremexDemoDataGridAutomationBridge, 1)
            .SortGridByColumn(static candidate => candidate.EremexDemoDataGridAutomationBridge, "Value")
            .ScrollGridToEnd(static candidate => candidate.EremexDemoDataGridAutomationBridge)
            .CopyGridCell(static candidate => candidate.EremexDemoDataGridAutomationBridge, 1, 0)
            .ExportGrid(static candidate => candidate.EremexDemoDataGridAutomationBridge);

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(grid.OpenedRowIndex).IsEqualTo(1);
            await Assert.That(grid.SortedColumnName).IsEqualTo("Value");
            await Assert.That(grid.ScrollToEndCount).IsEqualTo(1);
            await Assert.That(grid.CopiedCell).IsEqualTo((1, 0, "EX-R2"));
            await Assert.That(grid.ExportCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task GridUserActions_ThrowUiOperationException_WhenRuntimeDoesNotSupportActions()
    {
        var grid = new FakeGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl(new FakeGridCellControl("EX-R1"))]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        UiOperationException? exception = null;
        try
        {
            page.OpenGridRow(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("OpenGridRow");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("EremexDemoDataGridAutomationBridge");
            await Assert.That(exception.Message).Contains("does not support user action 'OpenGridRow'");
            await Assert.That(exception.InnerException is NotSupportedException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task GridCellEditMethods_InvokeRuntimeEditableGrid_WhenSupported()
    {
        var cells = new[]
        {
            new MutableFakeGridCellControl("OldText"),
            new MutableFakeGridCellControl("1"),
            new MutableFakeGridCellControl("2026-01-01"),
            new MutableFakeGridCellControl("08:00:00"),
            new MutableFakeGridCellControl("OldCombo"),
            new MutableFakeGridCellControl("OldSearch"),
            new MutableFakeGridCellControl("#FF000000")
        };
        var grid = new FakeEditableGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl(cells)]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        var returnedPage = page
            .EditGridCellText(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 0, "NewText")
            .EditGridCellNumber(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 1, 12.5)
            .EditGridCellDate(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 2, new DateTime(2026, 4, 22))
            .EditGridCellTime(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 3, new TimeSpan(9, 45, 30))
            .SelectGridCellComboItem(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 4, "ComboValue")
            .SearchAndSelectGridCell(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 5, "Combo", "SearchValue")
            .EditGridCellColor(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 6, "#336699");

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(grid.Requests.Count).IsEqualTo(7);
            await Assert.That(grid.Requests[0].EditorKind).IsEqualTo(GridCellEditorKind.Text);
            await Assert.That(grid.Requests[1].EditorKind).IsEqualTo(GridCellEditorKind.Number);
            await Assert.That(grid.Requests[1].Value).IsEqualTo("12.5");
            await Assert.That(grid.Requests[2].EditorKind).IsEqualTo(GridCellEditorKind.Date);
            await Assert.That(grid.Requests[2].Value).IsEqualTo("2026-04-22");
            await Assert.That(grid.Requests[3].EditorKind).IsEqualTo(GridCellEditorKind.Time);
            await Assert.That(grid.Requests[3].Value).IsEqualTo("09:45:30");
            await Assert.That(grid.Requests[4].EditorKind).IsEqualTo(GridCellEditorKind.ComboBox);
            await Assert.That(grid.Requests[5].EditorKind).IsEqualTo(GridCellEditorKind.SearchPicker);
            await Assert.That(grid.Requests[5].SearchText).IsEqualTo("Combo");
            await Assert.That(cells[5].Value).IsEqualTo("SearchValue");
            await Assert.That(grid.Requests[6].EditorKind).IsEqualTo(GridCellEditorKind.Color);
            await Assert.That(grid.Requests[6].Value).IsEqualTo("#FF336699");
        }
    }

    [Test]
    public async Task GridCellNumberEdit_PreservesFormattedInputTextInRuntimeRequest()
    {
        var cell = new MutableFakeGridCellControl("10");
        var grid = new FakeEditableGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl([cell])]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        page.EditGridCellNumber(
            static candidate => candidate.EremexDemoDataGridAutomationBridge,
            0,
            0,
            10001d,
            numericInputText: "10\u00A0001");

        using (Assert.Multiple())
        {
            await Assert.That(grid.Requests.Single().Value).IsEqualTo("10001");
            await Assert.That(grid.Requests.Single().NumericInput?.Text).IsEqualTo("10\u00A0001");
            await Assert.That(cell.Value).IsEqualTo("10\u00A0001");
        }
    }

    [Test]
    public async Task GridCellNumberEdit_RejectsFormattedTextForDifferentNumber()
    {
        var cell = new MutableFakeGridCellControl("10");
        var grid = new FakeEditableGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl([cell])]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        var exception = await Assert.That(() => page.EditGridCellNumber(
                static candidate => candidate.EremexDemoDataGridAutomationBridge,
                0,
                0,
                1200d,
                numericInputText: "999"))
            .Throws<ArgumentException>();

        using (Assert.Multiple())
        {
            await Assert.That(exception!.ParamName).IsEqualTo("numericInputText");
            await Assert.That(grid.Requests).IsEmpty();
        }
    }

    [Test]
    public async Task GridCellNumberEdit_MatchesInvariantResultUnderDifferentInputCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            var cell = new MutableFakeGridCellControl("0");
            var grid = new FakeEditableGridControl(
                "EremexDemoDataGridAutomationBridge",
                [new FakeGridRowControl([cell])],
                useCanonicalNumberOutput: true);
            var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

            page.EditGridCellNumber(
                static candidate => candidate.EremexDemoDataGridAutomationBridge,
                0,
                0,
                1.234d,
                numericInputText: "1,234",
                numericInputCultureName: "de-DE");

            using (Assert.Multiple())
            {
                await Assert.That(cell.Value).IsEqualTo("1.234");
                await Assert.That(grid.Requests.Single().NumericInput?.CultureName).IsEqualTo("de-DE");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Test]
    public async Task GridCellNumberEdit_MatchesRoundedDisplayUsingConfiguredFormat()
    {
        var cell = new MutableFakeGridCellControl("0");
        var grid = new FakeEditableGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl([cell])],
            afterEdit: static (editedCell, _) =>
                editedCell.SemanticSnapshot = new GridCellValueSnapshot(
                    "1.23",
                    null,
                    GridCellValueKind.Number)
                {
                    CultureName = "en-US",
                    IsDisplayOnly = true
                });
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds(
                    "EremexDemoDataGridAutomationBridge",
                    "EremexDemoDataGridAutomationBridge",
                    "EremexDemoDataGridAutomationBridge")
                .WithColumns(
                    GridColumnDefinition.Auto("Amount")
                        .FormatWith("N2", "en-US")
                        .AsValue(GridCellValueKind.Number)
                        .EditWith(GridCellEditorKind.Number)));
        var page = new GridPage(
            new FakeResolver(("EremexDemoDataGridAutomationBridge", grid))
                .WithGridAutomation(catalog));

        page.EditGridCellNumber(
            static candidate => candidate.EremexDemoDataGridAutomationBridge,
            0,
            0,
            1.234d);

        await Assert.That(grid.Requests.Single().Value).IsEqualTo("1.234");
    }

    [Test]
    public async Task GridCellNumberEdit_UsesDisplayCultureForAmbiguousFormattedResult()
    {
        var cell = new MutableFakeGridCellControl("0");
        var grid = new FakeEditableGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl([cell])],
            afterEdit: static (editedCell, _) =>
                editedCell.SemanticSnapshot = new GridCellValueSnapshot(
                    "1.234",
                    null,
                    GridCellValueKind.Number)
                {
                    CultureName = "de-DE",
                    IsDisplayOnly = true
                });
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        page.EditGridCellNumber(
            static candidate => candidate.EremexDemoDataGridAutomationBridge,
            0,
            0,
            1234d,
            numericInputText: "1.234",
            numericInputCultureName: "de-DE");

        await Assert.That(cell.ValueSnapshot.DisplayText).IsEqualTo("1.234");
    }

    [Test]
    public async Task GridEditRequests_PreservePositionalContractAndRejectInconsistentNumericInput()
    {
        var indexed = new GridCellEditRequest(
            RowIndex: 0,
            ColumnIndex: 1,
            Value: "1200",
            EditorKind: GridCellEditorKind.Number);
        var stable = new GridCellValueEditRequest(
            Value: "1200",
            EditorKind: GridCellEditorKind.Number);
        var incompatible = indexed with
        {
            NumericInput = new GridNumericInput(999d, "999", CultureInfo.InvariantCulture.Name)
        };
        var (rowIndex, columnIndex, value, editorKind, commitMode, searchText) = indexed;
        var (stableValue, stableEditorKind, _, _) = stable;

        var exception = await Assert.That(() => GridCellEditRequestValidation.Validate(incompatible))
            .Throws<ArgumentException>();

        using (Assert.Multiple())
        {
            await Assert.That(exception!.ParamName).IsEqualTo("numericInput");
            await Assert.That(rowIndex).IsEqualTo(0);
            await Assert.That(columnIndex).IsEqualTo(1);
            await Assert.That(value).IsEqualTo("1200");
            await Assert.That(editorKind).IsEqualTo(GridCellEditorKind.Number);
            await Assert.That(commitMode).IsEqualTo(GridCellEditCommitMode.Commit);
            await Assert.That(searchText).IsNull();
            await Assert.That(stableValue).IsEqualTo("1200");
            await Assert.That(stableEditorKind).IsEqualTo(GridCellEditorKind.Number);
        }
    }

    [Test]
    public async Task GridNumericInput_ReportsInvalidCultureParameter()
    {
        var exception = await Assert.That(() => new GridNumericInput(1200d, "1 200", "invalid culture!"))
            .Throws<ArgumentException>();

        await Assert.That(exception!.ParamName).IsEqualTo("cultureName");
    }

    [Test]
    public async Task GridCellEdit_CancelMode_KeepsOriginalCellValue()
    {
        var cell = new MutableFakeGridCellControl("Original");
        var grid = new FakeEditableGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl(cell)]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        page.EditGridCellText(
            static candidate => candidate.EremexDemoDataGridAutomationBridge,
            0,
            0,
            "Changed",
            GridCellEditCommitMode.Cancel);

        using (Assert.Multiple())
        {
            await Assert.That(grid.Requests.Count).IsEqualTo(1);
            await Assert.That(grid.Requests[0].CommitMode).IsEqualTo(GridCellEditCommitMode.Cancel);
            await Assert.That(cell.Value).IsEqualTo("Original");
        }
    }

    [Test]
    public async Task GridCellEdit_ThrowsUiOperationException_WhenRuntimeDoesNotSupportEditing()
    {
        var grid = new FakeGridControl(
            "EremexDemoDataGridAutomationBridge",
            [new FakeGridRowControl(new FakeGridCellControl("EX-R1"))]);
        var page = new GridPage(new FakeResolver(("EremexDemoDataGridAutomationBridge", grid)));

        UiOperationException? exception = null;
        try
        {
            page.EditGridCellText(static candidate => candidate.EremexDemoDataGridAutomationBridge, 0, 0, "EX-R2", timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("EditGridCell");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("EremexDemoDataGridAutomationBridge");
            await Assert.That(exception.Message).Contains("does not support cell editing");
            await Assert.That(exception.InnerException is NotSupportedException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task SetDateRangeFilter_InvokesRuntimeFilterAndVerifiesApply()
    {
        var filter = new FakeDateRangeFilterControl("CreatedAtFilter");
        var page = new FilterPage(new FakeResolver(("CreatedAtFilter", filter)));

        var returnedPage = page.SetDateRangeFilter(
            static candidate => candidate.CreatedAtFilter,
            new DateTime(2026, 4, 1),
            new DateTime(2026, 4, 30));

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(filter.Requests.Count).IsEqualTo(1);
            await Assert.That(filter.Requests[0].CommitMode).IsEqualTo(FilterPopupCommitMode.Apply);
            await Assert.That(filter.FromValue).IsEqualTo(new DateTime(2026, 4, 1));
            await Assert.That(filter.ToValue).IsEqualTo(new DateTime(2026, 4, 30));
            await Assert.That(filter.OpenCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task SetNumericRangeFilter_CancelModeInvokesRuntimeFilterWithoutMutatingAppliedRange()
    {
        var filter = new FakeNumericRangeFilterControl("AmountFilter")
        {
            FromValue = 1,
            ToValue = 5
        };
        var page = new FilterPage(new FakeResolver(("AmountFilter", filter)));

        page.SetNumericRangeFilter(
            static candidate => candidate.AmountFilter,
            10,
            20,
            FilterPopupCommitMode.Cancel);

        using (Assert.Multiple())
        {
            await Assert.That(filter.Requests.Count).IsEqualTo(1);
            await Assert.That(filter.Requests[0].CommitMode).IsEqualTo(FilterPopupCommitMode.Cancel);
            await Assert.That(filter.FromValue).IsEqualTo(1);
            await Assert.That(filter.ToValue).IsEqualTo(5);
            await Assert.That(filter.OpenCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task SetDateRangeFilter_ThrowsUiOperationException_WhenRuntimeFilterFails()
    {
        var filter = new FakeDateRangeFilterControl("CreatedAtFilter")
        {
            Failure = new InvalidOperationException("popup part missing")
        };
        var page = new FilterPage(new FakeResolver(("CreatedAtFilter", filter)));

        UiOperationException? exception = null;
        try
        {
            page.SetDateRangeFilter(
                static candidate => candidate.CreatedAtFilter,
                new DateTime(2026, 4, 1),
                new DateTime(2026, 4, 30),
                timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("SetDateRangeFilter");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("CreatedAtFilter");
            await Assert.That(exception.Message).Contains("popup part missing");
            await Assert.That(exception.InnerException is InvalidOperationException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task DialogActions_InvokeCanonicalAndRegisteredButtons()
    {
        var dialog = new FakeDialogControl("DeleteDialog", "Delete selected record?");
        var page = new WorkflowPage(new FakeResolver(("DeleteDialog", dialog)));

        var returnedPage = page.ConfirmDialog(
            static candidate => candidate.DeleteDialog,
            "delete selected");
        page.InvokeDialogButton(
            static candidate => candidate.DeleteDialog,
            "AddDeleteButton",
            "delete selected");

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(dialog.CompletedActions.Count).IsEqualTo(1);
            await Assert.That(dialog.CompletedActions[0]).IsEqualTo(DialogActionKind.Confirm);
            await Assert.That(dialog.InvokedButtonLocators).IsEquivalentTo(["AddDeleteButton"]);
        }
    }

    [Test]
    public async Task CancelDialog_ThrowsUiOperationException_WhenRuntimeDialogFails()
    {
        var dialog = new FakeDialogControl("DeleteDialog", "Delete selected record?")
        {
            Failure = new NotSupportedException("CancelButton is not configured")
        };
        var page = new WorkflowPage(new FakeResolver(("DeleteDialog", dialog)));

        UiOperationException? exception = null;
        try
        {
            page.CancelDialog(
                static candidate => candidate.DeleteDialog,
                "Delete",
                timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("CompleteDialog");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("DeleteDialog");
            await Assert.That(exception.Message).Contains("CancelButton is not configured");
            await Assert.That(exception.InnerException is NotSupportedException).IsEqualTo(true);
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task NotificationHelpers_WaitAndDismissNotification(int transientReadCount)
    {
        var notification = new FakeNotificationControl("ExportToast", "Export completed")
        {
            TransientReadsRemaining = transientReadCount
        };
        var page = new WorkflowPage(new FakeResolver(("ExportToast", notification)));

        var returnedPage = page
            .WaitUntilNotificationContains(static candidate => candidate.ExportToast, "completed")
            .DismissNotification(static candidate => candidate.ExportToast);

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(notification.DismissCount).IsEqualTo(1);
            await Assert.That(notification.ReadCount).IsEqualTo(1 + transientReadCount);
        }
    }

    [Test]
    public async Task WaitUntilNotificationContains_ThrowsUiOperationException_WhenTextIsMissing()
    {
        var notification = new FakeNotificationControl("ExportToast", "Export queued");
        var page = new WorkflowPage(new FakeResolver(("ExportToast", notification)));

        UiOperationException? exception = null;
        try
        {
            page.WaitUntilNotificationContains(
                static candidate => candidate.ExportToast,
                "completed",
                timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("WaitUntilNotificationContains");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("ExportToast");
            await Assert.That(exception.FailureContext.LastObservedValue).IsEqualTo("Export queued");
            await Assert.That(exception.InnerException is TimeoutException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task SelectExportFolder_InvokesRuntimeExportAndWaitsStatus()
    {
        var export = new FakeFolderExportControl("ReportExport")
        {
            StatusText = "Export completed"
        };
        var page = new WorkflowPage(new FakeResolver(("ReportExport", export)));

        var returnedPage = page.SelectExportFolder(
            static candidate => candidate.ReportExport,
            @"C:\Exports\Reports",
            expectedStatusContains: "completed");

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(export.Requests.Count).IsEqualTo(1);
            await Assert.That(export.Requests[0]).IsEqualTo((@"C:\Exports\Reports", FolderExportCommitMode.Select));
            await Assert.That(export.SelectedFolderPath).IsEqualTo(@"C:\Exports\Reports");
        }
    }

    [Test]
    public async Task SelectExportFolder_ThrowsUiOperationException_WhenRuntimeExportFails()
    {
        var export = new FakeFolderExportControl("ReportExport")
        {
            Failure = new InvalidOperationException("folder picker unavailable")
        };
        var page = new WorkflowPage(new FakeResolver(("ReportExport", export)));

        UiOperationException? exception = null;
        try
        {
            page.SelectExportFolder(
                static candidate => candidate.ReportExport,
                @"C:\Exports\Reports",
                timeoutMs: 60);
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("SelectExportFolder");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("ReportExport");
            await Assert.That(exception.Message).Contains("folder picker unavailable");
            await Assert.That(exception.InnerException is InvalidOperationException).IsEqualTo(true);
        }
    }

    [Test]
    public async Task OpenOrActivateShellPane_InvokesRuntimeShellAndVerifiesActivePane()
    {
        var shell = new FakeShellNavigationControl("Shell");
        var page = new WorkflowPage(new FakeResolver(("Shell", shell)));

        var returnedPage = page.OpenOrActivateShellPane(
            static candidate => candidate.Shell,
            "Customers");

        using (Assert.Multiple())
        {
            await Assert.That(ReferenceEquals(returnedPage, page)).IsEqualTo(true);
            await Assert.That(shell.Requests.Count).IsEqualTo(1);
            await Assert.That(shell.Requests[0].PaneName).IsEqualTo("Customers");
            await Assert.That(shell.Requests[0].Mode).IsEqualTo(ShellPaneNavigationMode.OpenOrActivate);
            await Assert.That(shell.ActivePaneName).IsEqualTo("Customers");
            await Assert.That(shell.OpenPaneNames).Contains("Customers");
        }
    }

    [Test]
    [Arguments(false, 10_000)]
    [Arguments(true, 60)]
    public async Task ActivateShellPane_ThrowsUiOperationException_WhenRuntimeShellFails(bool useExplicitTimeout, int expectedTimeoutMs)
    {
        var shell = new FakeShellNavigationControl("Shell")
        {
            Failure = new NotSupportedException("pane tabs are not configured")
        };
        var page = new WorkflowPage(new FakeResolver(("Shell", shell)));

        UiOperationException? exception = null;
        try
        {
            if (useExplicitTimeout)
                page.ActivateShellPane(static candidate => candidate.Shell, "Customers", timeoutMs: expectedTimeoutMs);
            else
                page.ActivateShellPane(static candidate => candidate.Shell, "Customers");
        }
        catch (UiOperationException ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.FailureContext.OperationName).IsEqualTo("ActivateShellPane");
            await Assert.That(exception.FailureContext.ControlPropertyName).IsEqualTo("Shell");
            await Assert.That(exception.FailureContext.Timeout).IsEqualTo(TimeSpan.FromMilliseconds(expectedTimeoutMs));
            await Assert.That(exception.Message).Contains("pane tabs are not configured");
            await Assert.That(exception.InnerException is NotSupportedException).IsEqualTo(true);
        }
    }

    public static class ComboPageDefinitions
    {
        public static UiControlDefinition OperationCombo { get; } = new(
            "OperationCombo",
            UiControlType.ComboBox,
            "OperationCombo");
    }

    public static class DiagnosticsPageDefinitions
    {
        public static UiControlDefinition ResultLabel { get; } = new(
            "ResultLabel",
            UiControlType.Label,
            "ResultLabel",
            UiLocatorKind.Name,
            FallbackToName: false);
    }

    public static class TabsPageDefinitions
    {
        public static UiControlDefinition TasksTabItem { get; } = new(
            "TasksTabItem",
            UiControlType.TabItem,
            "TasksTabItem");
    }

    public static class TextPageDefinitions
    {
        public static UiControlDefinition SearchBox { get; } = new(
            "SearchBox",
            UiControlType.TextBox,
            "SearchBox");
    }

    public static class StatePageDefinitions
    {
        public static UiControlDefinition AgreeCheck { get; } = new(
            "AgreeCheck",
            UiControlType.CheckBox,
            "AgreeCheck");

        public static UiControlDefinition SaveButton { get; } = new(
            "SaveButton",
            UiControlType.Button,
            "SaveButton");
    }

    public static class ListPageDefinitions
    {
        public static UiControlDefinition HierarchySelectionList { get; } = new(
            "HierarchySelectionList",
            UiControlType.ListBox,
            "HierarchySelectionList");
    }

    public static class TreePageDefinitions
    {
        public static UiControlDefinition DemoTree { get; } = new(
            "DemoTree",
            UiControlType.Tree,
            "DemoTree");
    }

    public static class GridPageDefinitions
    {
        public static UiControlDefinition EremexDemoDataGridAutomationBridge { get; } = new(
            "EremexDemoDataGridAutomationBridge",
            UiControlType.Grid,
            "EremexDemoDataGridAutomationBridge");
    }

    public static class GridCellPageDefinitions
    {
        public static UiControlDefinition ResultCell { get; } = new(
            "ResultCell",
            UiControlType.GridCell,
            "ResultCell");
    }

    public static class FilterPageDefinitions
    {
        public static UiControlDefinition CreatedAtFilter { get; } = new(
            "CreatedAtFilter",
            UiControlType.DateRangeFilter,
            "CreatedAtFilter");

        public static UiControlDefinition AmountFilter { get; } = new(
            "AmountFilter",
            UiControlType.NumericRangeFilter,
            "AmountFilter");
    }

    public static class WorkflowPageDefinitions
    {
        public static UiControlDefinition DeleteDialog { get; } = new(
            "DeleteDialog",
            UiControlType.Dialog,
            "DeleteDialog");

        public static UiControlDefinition ExportToast { get; } = new(
            "ExportToast",
            UiControlType.Notification,
            "ExportToast");

        public static UiControlDefinition ReportExport { get; } = new(
            "ReportExport",
            UiControlType.FolderExport,
            "ReportExport");

        public static UiControlDefinition Shell { get; } = new(
            "Shell",
            UiControlType.ShellNavigation,
            "Shell");
    }

    private sealed class ComboPage : UiPage
    {
        public ComboPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IComboBoxControl OperationCombo => Resolve<IComboBoxControl>(ComboPageDefinitions.OperationCombo);
    }

    private sealed class DiagnosticsPage : UiPage
    {
        public DiagnosticsPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public ILabelControl ResultLabel => Resolve<ILabelControl>(DiagnosticsPageDefinitions.ResultLabel);
    }

    private sealed class TabsPage : UiPage
    {
        public TabsPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public ITabItemControl TasksTabItem => Resolve<ITabItemControl>(TabsPageDefinitions.TasksTabItem);
    }

    private sealed class TextPage : UiPage
    {
        public TextPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public ITextBoxControl SearchBox => Resolve<ITextBoxControl>(TextPageDefinitions.SearchBox);
    }

    private class StatePage : UiPage
    {
        public StatePage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public virtual ICheckBoxControl AgreeCheck => Resolve<ICheckBoxControl>(StatePageDefinitions.AgreeCheck);

        public IButtonControl SaveButton => Resolve<IButtonControl>(StatePageDefinitions.SaveButton);
    }

    [UiControl("SaveButton", UiControlType.Button, "OtherSave")]
    [UiControl("AgreeCheck", UiControlType.CheckBox, "OtherCheck")]
    private sealed class DerivedStatePage(IUiControlResolver resolver) : StatePage(resolver)
    {
        public new IButtonControl SaveButton => throw new NotSupportedException();
        public override ICheckBoxControl AgreeCheck => throw new NotSupportedException();
    }

    private sealed class ListPage : UiPage
    {
        public ListPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IListBoxControl HierarchySelectionList => Resolve<IListBoxControl>(ListPageDefinitions.HierarchySelectionList);
    }

    private sealed class TreePage : UiPage
    {
        public TreePage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public ITreeControl DemoTree => Resolve<ITreeControl>(TreePageDefinitions.DemoTree);
    }

    private sealed class GridPage : UiPage
    {
        public GridPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IGridControl EremexDemoDataGridAutomationBridge => Resolve<IGridControl>(GridPageDefinitions.EremexDemoDataGridAutomationBridge);
    }

    private sealed class GridCellPage : UiPage
    {
        public GridCellPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IGridCellControl ResultCell => Resolve<IGridCellControl>(GridCellPageDefinitions.ResultCell);
    }

    private sealed class FilterPage : UiPage
    {
        public FilterPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IDateRangeFilterControl CreatedAtFilter => Resolve<IDateRangeFilterControl>(FilterPageDefinitions.CreatedAtFilter);

        public INumericRangeFilterControl AmountFilter => Resolve<INumericRangeFilterControl>(FilterPageDefinitions.AmountFilter);
    }

    private sealed class WorkflowPage : UiPage
    {
        public WorkflowPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IDialogControl DeleteDialog => Resolve<IDialogControl>(WorkflowPageDefinitions.DeleteDialog);

        public INotificationControl ExportToast => Resolve<INotificationControl>(WorkflowPageDefinitions.ExportToast);

        public IFolderExportControl ReportExport => Resolve<IFolderExportControl>(WorkflowPageDefinitions.ReportExport);

        public IShellNavigationControl Shell => Resolve<IShellNavigationControl>(WorkflowPageDefinitions.Shell);
    }

    private sealed class FakeResolver : IUiControlResolver, IUiArtifactCollector
    {
        private readonly Dictionary<string, object> _controls;
        private readonly IReadOnlyList<UiFailureArtifact> _artifacts;

        public FakeResolver(params (string PropertyName, object Control)[] controls)
            : this(controls, artifacts: Array.Empty<UiFailureArtifact>())
        {
        }

        public FakeResolver((string PropertyName, object Control)[] controls, IReadOnlyList<UiFailureArtifact> artifacts)
        {
            _controls = controls.ToDictionary(static entry => entry.PropertyName, static entry => entry.Control, StringComparer.Ordinal);
            _artifacts = artifacts;
        }

        public UiRuntimeCapabilities Capabilities { get; } = new("fake-runtime");

        public ValueTask<IReadOnlyList<UiFailureArtifact>> CollectAsync(
            UiFailureContext failureContext,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(_artifacts);
        }

        public TControl Resolve<TControl>(UiControlDefinition definition)
            where TControl : class
        {
            return _controls.TryGetValue(definition.PropertyName, out var control)
                ? (control as TControl
                    ?? throw new InvalidOperationException($"Control '{definition.PropertyName}' is not of expected type."))
                : throw new InvalidOperationException($"Unknown control '{definition.PropertyName}'.");
        }
    }

    private sealed class AppearingResolver : IUiControlResolver
    {
        private readonly string _propertyName;
        private readonly object _control;
        private readonly int _failuresBeforeSuccess;
        private readonly Func<string, Exception> _notFoundExceptionFactory;

        public AppearingResolver(
            string propertyName,
            object control,
            int failuresBeforeSuccess,
            Func<string, Exception>? notFoundExceptionFactory = null)
        {
            _propertyName = propertyName;
            _control = control;
            _failuresBeforeSuccess = failuresBeforeSuccess;
            _notFoundExceptionFactory = notFoundExceptionFactory
                ?? (static propertyName => new InvalidOperationException($"Unknown control '{propertyName}'."));
        }

        public int ResolveAttempts { get; private set; }

        public UiRuntimeCapabilities Capabilities { get; } = new("fake-runtime");

        public TControl Resolve<TControl>(UiControlDefinition definition)
            where TControl : class
        {
            ResolveAttempts++;
            if (!string.Equals(definition.PropertyName, _propertyName, StringComparison.Ordinal)
                || ResolveAttempts <= _failuresBeforeSuccess)
            {
                throw _notFoundExceptionFactory(definition.PropertyName);
            }

            return _control as TControl
                ?? throw new InvalidOperationException($"Control '{definition.PropertyName}' is not of expected type.");
        }
    }

    private sealed class ElementNotAvailableException : Exception
    {
        public ElementNotAvailableException(string message)
            : base(message)
        {
        }
    }

    private abstract class FakeControlBase : IUiControl
    {
        protected FakeControlBase(string automationId, string name)
        {
            AutomationId = automationId;
            Name = name;
        }

        public string AutomationId { get; }

        public string Name { get; protected set; }

        public bool IsEnabled { get; init; } = true;
    }

    private sealed class FakeDateRangeFilterControl : FakeControlBase, IDateRangeFilterControl
    {
        public FakeDateRangeFilterControl(string automationId)
            : base(automationId, automationId)
        {
        }

        public DateTime? FromValue { get; private set; }

        public DateTime? ToValue { get; private set; }

        public Exception? Failure { get; init; }

        public int OpenCount { get; private set; }

        public List<DateRangeFilterRequest> Requests { get; } = [];

        public void Open()
        {
            OpenCount++;
        }

        public void SetRange(DateRangeFilterRequest request)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Requests.Add(request);
            Open();
            if (request.CommitMode == FilterPopupCommitMode.Cancel)
            {
                return;
            }

            FromValue = request.From ?? FromValue;
            ToValue = request.To ?? ToValue;
        }
    }

    private sealed class FakeNumericRangeFilterControl : FakeControlBase, INumericRangeFilterControl
    {
        public FakeNumericRangeFilterControl(string automationId)
            : base(automationId, automationId)
        {
        }

        public double? FromValue { get; set; }

        public double? ToValue { get; set; }

        public int OpenCount { get; private set; }

        public List<NumericRangeFilterRequest> Requests { get; } = [];

        public void Open()
        {
            OpenCount++;
        }

        public void SetRange(NumericRangeFilterRequest request)
        {
            Requests.Add(request);
            Open();
            if (request.CommitMode == FilterPopupCommitMode.Cancel)
            {
                return;
            }

            FromValue = request.From ?? FromValue;
            ToValue = request.To ?? ToValue;
        }
    }

    private sealed class FakeDialogControl : FakeControlBase, IAddressableDialogControl
    {
        public FakeDialogControl(string automationId, string messageText)
            : base(automationId, automationId)
        {
            MessageText = messageText;
        }

        public string MessageText { get; set; }

        public Exception? Failure { get; init; }

        public List<DialogActionKind> CompletedActions { get; } = [];

        public List<string> InvokedButtonLocators { get; } = [];

        public void Complete(DialogActionKind actionKind = DialogActionKind.Confirm)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            CompletedActions.Add(actionKind);
        }

        public void InvokeButton(string buttonLocator)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            InvokedButtonLocators.Add(buttonLocator);
        }
    }

    private sealed class FakeNotificationControl : FakeControlBase, INotificationControl
    {
        private string _text;

        public FakeNotificationControl(string automationId, string text)
            : base(automationId, automationId)
        {
            _text = text;
        }

        public string Text
        {
            get
            {
                ReadCount++;
                if (TransientReadsRemaining > 0)
                {
                    TransientReadsRemaining--;
                    throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                        "Notification text is being materialized.");
                }

                return _text;
            }
            set => _text = value;
        }

        public int TransientReadsRemaining { get; set; }

        public int ReadCount { get; private set; }

        public Exception? Failure { get; init; }

        public int DismissCount { get; private set; }

        public void Dismiss()
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            DismissCount++;
        }
    }

    private sealed class FakeFolderExportControl : FakeControlBase, IFolderExportControl
    {
        public FakeFolderExportControl(string automationId)
            : base(automationId, automationId)
        {
        }

        public string? SelectedFolderPath { get; private set; }

        public string? StatusText { get; init; }

        public Exception? Failure { get; init; }

        public List<(string FolderPath, FolderExportCommitMode CommitMode)> Requests { get; } = [];

        public void SelectFolder(string folderPath, FolderExportCommitMode commitMode = FolderExportCommitMode.Select)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Requests.Add((folderPath, commitMode));
            if (commitMode == FolderExportCommitMode.Select)
            {
                SelectedFolderPath = folderPath;
            }
        }
    }

    private sealed class FakeShellNavigationControl : FakeControlBase, IShellNavigationControl
    {
        private readonly List<string> _openPaneNames = [];

        public FakeShellNavigationControl(string automationId)
            : base(automationId, automationId)
        {
        }

        public string? ActivePaneName { get; private set; }

        public IReadOnlyList<string> OpenPaneNames => _openPaneNames;

        public Exception? Failure { get; init; }

        public List<ShellPaneNavigationRequest> Requests { get; } = [];

        public void OpenOrActivate(ShellPaneNavigationRequest request)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Requests.Add(request);
            ActivePaneName = request.PaneName;
            if (!_openPaneNames.Contains(request.PaneName, StringComparer.OrdinalIgnoreCase))
            {
                _openPaneNames.Add(request.PaneName);
            }
        }
    }

    private sealed class FakeLabelControl : FakeControlBase, ILabelControl
    {
        public FakeLabelControl(string automationId, string text)
            : base(automationId, text)
        {
        }

        public string Text => Name;
    }

    private sealed class ThrowingLabelControl : ILabelControl
    {
        private readonly string _errorMessage;

        public ThrowingLabelControl(string automationId, string errorMessage)
        {
            AutomationId = automationId;
            _errorMessage = errorMessage;
        }

        public string AutomationId { get; }

        public string Name => throw new InvalidOperationException(_errorMessage);

        public bool IsEnabled => true;

        public string Text => throw new InvalidOperationException(_errorMessage);
    }

    private sealed class FakeComboBoxControl : FakeControlBase, IComboBoxControl
    {
        private readonly IReadOnlyList<IComboBoxItem> _items;

        public FakeComboBoxControl(string automationId, IReadOnlyList<IComboBoxItem> items)
            : base(automationId, automationId)
        {
            _items = items;
        }

        public IReadOnlyList<IComboBoxItem> Items => _items;

        public IComboBoxItem? SelectedItem => SelectedIndex >= 0 && SelectedIndex < _items.Count
            ? _items[SelectedIndex]
            : null;

        public int SelectedIndex { get; set; } = -1;

        public void SelectByIndex(int index)
        {
            if (index < 0 || index >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            SelectedIndex = index;
        }

        public void Expand()
        {
        }
    }

    private sealed class FakeTextBoxControl : FakeControlBase, ITextBoxControl
    {
        public FakeTextBoxControl(string automationId, string text)
            : base(automationId, automationId)
        {
            Text = text;
        }

        public string Text { get; set; }

        public void Enter(string value)
        {
            Text = value;
        }
    }

    private sealed class FakeCheckBoxControl : FakeControlBase, ICheckBoxControl
    {
        public FakeCheckBoxControl(string automationId)
            : base(automationId, automationId)
        {
        }

        public bool? IsChecked { get; set; }
    }

    private sealed class FakeButtonControl : FakeControlBase, IButtonControl, IReadableTextControl
    {
        public FakeButtonControl(string automationId, string? name = null, string? text = null)
            : base(automationId, name ?? automationId)
        {
            Text = text ?? name ?? automationId;
        }

        public string Text { get; }

        public int InvokeCount { get; private set; }

        public void Invoke()
        {
            InvokeCount++;
        }
    }

    private sealed class FakeNameOnlyButtonControl : FakeControlBase, IButtonControl
    {
        public FakeNameOnlyButtonControl(string automationId, string name)
            : base(automationId, name)
        {
        }

        public void Invoke()
        {
        }
    }

    private sealed class FakeTabItemControl : FakeControlBase, ITabItemControl, IReadableTextControl
    {
        public FakeTabItemControl(string automationId, string? text = null)
            : base(automationId, automationId)
        {
            Text = text ?? automationId;
        }

        public string Text { get; }

        public bool IsSelected { get; private set; }

        public void SelectTab()
        {
            IsSelected = true;
        }
    }

    private sealed class ProbingListBoxControl(Func<string, UiOperationTimeoutBudget, bool> probe)
        : FakeControlBase("HierarchySelectionList", "HierarchySelectionList"), IListBoxControl, IListBoxTextProbe
    {
        public int SnapshotReads { get; private set; }
        public IReadOnlyList<IListBoxItem> Items
        {
            get
            {
                SnapshotReads++;
                throw new InvalidOperationException("Reading the full list is not part of this wait.");
            }
        }

        public bool ContainsText(string expectedText, UiOperationTimeoutBudget budget) => probe(expectedText, budget);
    }

    private class FakeListBoxControl : FakeControlBase, IListBoxControl
    {
        public FakeListBoxControl(string automationId, IReadOnlyList<IListBoxItem> items)
            : base(automationId, automationId)
        {
            Items = items;
        }

        public IReadOnlyList<IListBoxItem> Items { get; }
    }

    private sealed class FakeSelectableListBoxControl : FakeListBoxControl, ISelectableListBoxControl
    {
        public FakeSelectableListBoxControl(string automationId, IReadOnlyList<IListBoxItem> items)
            : base(automationId, items)
        {
        }

        public string? SelectedItemText { get; private set; }

        public void SelectItem(string itemText)
        {
            var match = Items.FirstOrDefault(candidate =>
                string.Equals(candidate.Text, itemText, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                throw new InvalidOperationException($"ListBox item '{itemText}' was not found.");
            }

            SelectedItemText = match.Text;
        }
    }

    private sealed class FakeTreeControl : FakeControlBase, ITreeControl
    {
        private IReadOnlyList<ITreeItemControl> _items = Array.Empty<ITreeItemControl>();

        public FakeTreeControl(string automationId)
            : base(automationId, automationId)
        {
        }

        public IReadOnlyList<ITreeItemControl> Items => _items;

        public ITreeItemControl? SelectedTreeItem { get; set; }

        public void SetItems(params ITreeItemControl[] items)
        {
            _items = items;
        }
    }

    private sealed class FakeTreeItemControl : FakeControlBase, ITreeItemControl
    {
        private IReadOnlyList<ITreeItemControl> _items = Array.Empty<ITreeItemControl>();

        public FakeTreeItemControl(string automationId, string name, string text)
            : base(automationId, name)
        {
            Text = text;
        }

        public bool IsSelected { get; set; }

        public string Text { get; }

        public IReadOnlyList<ITreeItemControl> Items => _items;

        public Action? OnSelect { get; init; }

        public void SetItems(params ITreeItemControl[] items)
        {
            _items = items;
        }

        public void Expand()
        {
        }

        public void SelectNode()
        {
            OnSelect?.Invoke();
        }
    }

    private class FakeGridControl : FakeControlBase, IGridControl
    {
        public FakeGridControl(string automationId, IReadOnlyList<IGridRowControl> rows)
            : base(automationId, automationId)
        {
            Rows = rows;
        }

        public IReadOnlyList<IGridRowControl> Rows { get; }

        public IGridRowControl? GetRowByIndex(int index)
        {
            return index >= 0 && index < Rows.Count
                ? Rows[index]
                : null;
        }
    }

    private sealed class FakeGridUserActionControl : FakeGridControl, IGridUserActionControl
    {
        public FakeGridUserActionControl(string automationId, IReadOnlyList<IGridRowControl> rows)
            : base(automationId, rows)
        {
        }

        public int? OpenedRowIndex { get; private set; }

        public string? SortedColumnName { get; private set; }

        public int ScrollToEndCount { get; private set; }

        public (int RowIndex, int ColumnIndex, string Value)? CopiedCell { get; private set; }

        public int ExportCount { get; private set; }

        public void OpenRow(int rowIndex)
        {
            OpenedRowIndex = rowIndex;
        }

        public void SortByColumn(string columnName)
        {
            SortedColumnName = columnName;
        }

        public void ScrollToEnd()
        {
            ScrollToEndCount++;
        }

        public string CopyCell(int rowIndex, int columnIndex)
        {
            var value = GetRowByIndex(rowIndex)?.Cells[columnIndex].Value
                ?? throw new InvalidOperationException("Cell was not found.");
            CopiedCell = (rowIndex, columnIndex, value);
            return value;
        }

        public void Export()
        {
            ExportCount++;
        }
    }

    private sealed class FakeEditableGridControl : FakeGridControl, IEditableGridControl
    {
        private readonly bool _useCanonicalNumberOutput;
        private readonly Action<MutableFakeGridCellControl, GridCellEditRequest>? _afterEdit;

        public FakeEditableGridControl(
            string automationId,
            IReadOnlyList<IGridRowControl> rows,
            bool useCanonicalNumberOutput = false,
            Action<MutableFakeGridCellControl, GridCellEditRequest>? afterEdit = null)
            : base(automationId, rows)
        {
            _useCanonicalNumberOutput = useCanonicalNumberOutput;
            _afterEdit = afterEdit;
        }

        public List<GridCellEditRequest> Requests { get; } = [];

        public void EditCell(GridCellEditRequest request)
        {
            Requests.Add(request);
            if (request.CommitMode == GridCellEditCommitMode.Cancel)
            {
                return;
            }

            var cell = GetRowByIndex(request.RowIndex)?.Cells[request.ColumnIndex] as MutableFakeGridCellControl
                ?? throw new InvalidOperationException("Editable fake grid cell was not found.");
            cell.Value = request.EditorKind == GridCellEditorKind.Number
                ? _useCanonicalNumberOutput
                    ? request.Value
                    : request.NumericInput?.Text ?? request.Value
                : request.Value;
            if (request.EditorKind == GridCellEditorKind.Number
                && _useCanonicalNumberOutput
                && double.TryParse(
                    request.Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var numericValue))
            {
                cell.SemanticSnapshot = new GridCellValueSnapshot(
                    request.Value,
                    numericValue,
                    GridCellValueKind.Number)
                {
                    CultureName = CultureInfo.InvariantCulture.Name
                };
            }
            _afterEdit?.Invoke(cell, request);
        }
    }

    private sealed record FakeGridRowControl(params IGridCellControl[] Cells) : IGridRowControl
    {
        IReadOnlyList<IGridCellControl> IGridRowControl.Cells => Cells;
    }

    private sealed record FakeGridCellControl(string Value) : IGridCellControl;

    private sealed class MutableFakeGridCellControl : IGridCellControl, IGridCellValueControl
    {
        public MutableFakeGridCellControl(string value)
        {
            Value = value;
        }

        public string Value { get; set; }

        public GridCellValueSnapshot? SemanticSnapshot { get; set; }

        public GridCellValueSnapshot ValueSnapshot =>
            SemanticSnapshot ?? new GridCellValueSnapshot(Value, Value) { IsDisplayOnly = true };
    }

    private sealed record FakeComboBoxItem(string Text, string Name) : IComboBoxItem;

    private sealed record FakeListBoxItem(string Text, string Name) : IListBoxItem;
}
