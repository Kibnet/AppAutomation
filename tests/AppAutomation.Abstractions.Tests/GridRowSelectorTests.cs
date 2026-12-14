using AppAutomation.Abstractions;
using System.Globalization;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Abstractions.Tests;

public sealed class GridRowSelectorTests
{
    [Test]
    public async Task Selector_BuildsImmutableCompositeKey()
    {
        var order = GridRowSelector.ByCell("OrderId", "ORD-42");
        var line = order.AndCell("Item", "Pump");
        var identity = new GridRowSetIdentity(["OrderId", "Item"],
            [new GridRuntimeColumn(0, "OrderId", null, null, null, GridCellValueKind.Text, null, null),
             new GridRuntimeColumn(1, "Item", null, null, null, GridCellValueKind.Text, null, null)], string.Empty);

        using (Assert.Multiple())
        {
            await Assert.That(order.Conditions.Count).IsEqualTo(1);
            await Assert.That(line.Conditions.Count).IsEqualTo(2);
            await Assert.That(line.Conditions[0].ColumnName).IsEqualTo("OrderId");
            await Assert.That(line.Conditions[1].Value).IsEqualTo("Pump");
            await Assert.That(identity.Read(column => column.ColumnIndex == 0 ? "ORD-42" : string.Empty)
                .Conditions[1].Value).IsEqualTo(string.Empty);
            await Assert.That(identity.TryRead(column => column.ColumnIndex == 0 ? "ORD-42" : null)).IsNull();
            await Assert.That(() => identity.Read(column => column.ColumnIndex == 0 ? "ORD-42" : null))
                .Throws<InvalidOperationException>();
        }
    }

    [Test]
    public async Task Selector_RejectsEmptyAndDuplicateColumnNames()
    {
        await Assert.That(() => GridRowSelector.ByCell(" ", "ORD-42"))
            .Throws<ArgumentException>();
        await Assert.That(() => GridRowSelector.ByCell("OrderId", "ORD-42").AndCell("OrderId", "ORD-43"))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task NamedOperations_ResolveCurrentRowAfterInsertAndReorder()
    {
        var fixture = new GridFixture(
            Row("ORD-1", "Draft", "10"),
            Row("ORD-2", "Ready", "20"));
        var page = fixture.CreatePage();
        var order = GridRowSelector.ByCell("OrderId", "ORD-2");

        fixture.Rows.Insert(0, Row("ORD-NEW", "New", "5"));
        fixture.Rows.Reverse();

        page
            .WaitUntilGridContainsRow(static candidate => candidate.Orders, order)
            .WaitUntilGridCellEquals(static candidate => candidate.Orders, order, "Status", "Ready")
            .OpenGridRow(static candidate => candidate.Orders, order)
            .CopyGridCell(static candidate => candidate.Orders, order, "Amount")
            .EditGridCellText(static candidate => candidate.Orders, order, "Status", "Done");

        using (Assert.Multiple())
        {
            await Assert.That(fixture.Grid.OpenedOrderId).IsEqualTo("ORD-2");
            await Assert.That(fixture.Grid.CopiedValue).IsEqualTo("20");
            await Assert.That(fixture.Rows.Single(row => row.Cells[0].Value == "ORD-2").Cells[1].Value).IsEqualTo("Done");
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GridCellTextWait_OnlyTreatsAnExistingNullCellAsEmpty(bool addressable)
    {
        var emptyCell = new GridCellValueSnapshot(null) { IsDisplayOnly = true };
        var row = Row("ORD-1", string.Empty, "10");
        ((MutableCell)row.Cells[1]).SemanticSnapshot = emptyCell;
        var nativeGrid = new NativeAddressableGrid(row, ["OrderId", "Status", "Amount"])
        {
            ReadCellOverride = () => emptyCell
        };
        var page = addressable
            ? new GridPage(new GridResolver(nativeGrid))
            : new GridFixture(row).CreatePage();
        var key = GridRowSelector.ByCell("OrderId", "ORD-1");
        var missingKey = GridRowSelector.ByCell("OrderId", "ORD-2");

        GridPage WaitForText(GridRowSelector selector, string column, string expected) =>
            page.WaitUntilGridCellEquals(static p => p.Orders, selector, column, expected, timeoutMs: 250);

        await Assert.That(GridValueReader.ReadCellText(page.Orders, key, "Status")).IsEqualTo(string.Empty);
        await Assert.That(GridValueReader.ReadCellValue(page.Orders, key, "Status").IsNull).IsTrue();
        await Assert.That(GridValueReader.ReadCellNumber(page.Orders, key, "Status")).IsNull();
        await Assert.That(GridValueReader.ReadCellDate(page.Orders, key, "Status")).IsNull();
        await Assert.That(ReferenceEquals(WaitForText(key, "Status", string.Empty), page)).IsTrue();
        await Assert.That(() => WaitForText(key, "Status", "Ready")).Throws<UiOperationException>();
        await Assert.That(() => WaitForText(missingKey, "Status", string.Empty)).Throws<UiOperationException>();

        if (addressable)
        {
            await Assert.That(() => WaitForText(key, "Missing", string.Empty)).Throws<UiOperationException>();
            nativeGrid.ReadCellOverride = () => throw new TimeoutException("The provider did not read the cell.");
            await Assert.That(() => WaitForText(key, "Status", string.Empty)).Throws<UiOperationException>();
        }
        else
        {
            await Assert.That(ReferenceEquals(page.WaitUntilGridCellEquals(
                static p => p.Orders, 0, 1, string.Empty, timeoutMs: 250), page)).IsTrue();
            await Assert.That(() => page.WaitUntilGridCellEquals(
                static p => p.Orders, 0, 3, string.Empty, timeoutMs: 250)).Throws<UiOperationException>();
        }
    }

    [Test]
    public async Task TableRowKeyBootstrapReadsCurrentPositionThenSurvivesReorder()
    {
        var fixture = new GridFixture(
            Row("ORD-1", "Draft", "10"),
            Row("ORD-2", "Ready", "20"),
            Row("ORD-3", "New", "30"));
        var grid = fixture.CreateCatalogPage().Orders;
        var selector = GridRowKeyReader.Capture(grid, 1);
        var available = GridRowKeyReader.CaptureFirst(grid);
        var other = GridRowKeyReader.CaptureFirst(grid, excludingRows: [available, selector]);
        await Assert.That(other.Conditions.Single().Value).IsEqualTo("ORD-3");
        await Assert.That(() => GridRowKeyReader.CaptureFirst(grid, excludingRows: [available, selector, other]))
            .Throws<InvalidOperationException>();
        await Assert.That(() => GridRowKeyReader.CaptureFirst(grid, excludingRows: [GridRowSelector.ByCell("WrongKey", "x")]))
            .Throws<ArgumentException>();
        fixture.Rows.Reverse();

        using (Assert.Multiple())
        {
            await Assert.That(selector.Conditions.Single().Value).IsEqualTo("ORD-2");
            await Assert.That(GridValueReader.ReadCellText(grid, selector, "State")).IsEqualTo("Ready");
            await Assert.That(GridRowKeyReader.Capture(grid, 0).Conditions.Single().Value).IsEqualTo("ORD-3");
            await Assert.That(GridValueReader.ReadCellText(grid, available, "State")).IsEqualTo("Draft");
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task AvailableRowCaptureRechecksReloadedIdentityWithoutHidingAmbiguity(bool ambiguous, bool alwaysReload)
    {
        var fixture = new GridFixture(Row("OLD", "Draft", "10"));
        fixture.Grid.IdentityIsUnique = false;
        fixture.Grid.AfterIdentityRead = () =>
        {
            if (!alwaysReload) fixture.Grid.AfterIdentityRead = null;
            fixture.Rows.Clear();
            fixture.Rows.Add(Row(alwaysReload ? $"NEXT-{fixture.Grid.IdentityReads}" : ambiguous ? "OLD" : "CURRENT", "Ready", "20"));
            if (ambiguous) fixture.Rows.Add(Row("OLD", "New", "30"));
        };
        var grid = fixture.CreateCatalogPage().Orders;
        if (alwaysReload)
        {
            var failure = Assert.Throws<TimeoutException>(() => GridRowKeyReader.CaptureFirst(grid, timeoutMs: 150));
            await Assert.That(failure.Message).Contains("attempts=");
            await Assert.That(failure.Message).Contains("candidate=");
            // The budget can expire after reading the last candidate but before resolving it.
            await Assert.That(failure.Message.Contains("state=NotFound;", StringComparison.Ordinal)
                || failure.Message.Contains("state=<not resolved>;", StringComparison.Ordinal)).IsTrue();
            await Assert.That(failure.Message).Contains("remaining=");
            await Assert.That(fixture.Grid.IdentityReads > 1).IsTrue();
        }
        else if (ambiguous)
        {
            await Assert.That(() => GridRowKeyReader.CaptureFirst(grid, timeoutMs: 500))
                .Throws<InvalidOperationException>();
            await Assert.That(fixture.Grid.IdentityReads).IsEqualTo(1);
        }
        else
        {
            var key = GridRowKeyReader.CaptureFirst(grid, timeoutMs: 500);
            await Assert.That(key.Conditions.Single().Value).IsEqualTo("CURRENT");
            await Assert.That(fixture.Grid.IdentityReads).IsEqualTo(2);
            await Assert.That(fixture.Grid.IdentityTimeouts[1] < fixture.Grid.IdentityTimeouts[0]).IsTrue();
        }
    }

    [Test]
    public async Task TableRowKeyBootstrapRejectsMissingEmptyAndDuplicateKeys()
    {
        var missing = new GridFixture(Row("ORD-1", "Draft", "10")).CreateCatalogPage().Orders;
        var empty = new GridFixture(Row(string.Empty, "Draft", "10")).CreateCatalogPage().Orders;
        var duplicate = new GridFixture(
            Row("ORD-1", "Draft", "10"), Row("ORD-1", "Ready", "20")).CreateCatalogPage().Orders;

        using (Assert.Multiple())
        {
            await Assert.That(() => GridRowKeyReader.Capture(missing, 2)).Throws<InvalidOperationException>();
            await Assert.That(() => GridRowKeyReader.Capture(empty, 0)).Throws<InvalidOperationException>();
            await Assert.That(() => GridRowKeyReader.Capture(duplicate, 0)).Throws<InvalidOperationException>();
            await Assert.That(() => GridRowKeyReader.CaptureFirst(empty)).Throws<InvalidOperationException>();
            await Assert.That(() => GridRowKeyReader.CaptureFirst(duplicate)).Throws<InvalidOperationException>();
        }
    }

    [Test]
    public async Task TableRowKeyBootstrapReadsCompositeIdentityFromOneRow()
    {
        var grid = new ActionEditableGrid("OrdersGrid", new[]
        {
            Row("ORD-1", "Draft", "10"),
            Row("ORD-2", "Ready", "20"),
            Row("ORD-2", "Draft", "30")
        })
        {
            ColumnNames = ["OrderId", "Status", "Amount"]
        };
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId")
                        .ReadIdentityFromRow(GridRowAutomationProperty.ItemStatus),
                    GridColumnDefinition.Map("State").FromField("Status"),
                    GridColumnDefinition.Auto("Amount"))
                .IdentifyRowsBy("Code", "State"));
        var page = new GridPage(new GridResolver(grid).WithGridAutomation(catalog));

        var selector = GridRowKeyReader.Capture(page.Orders, 1);
        var available = GridRowKeyReader.CaptureFirst(page.Orders);
        var other = GridRowKeyReader.CaptureFirst(page.Orders, excludingRows: [selector, available]);
        await Assert.That(other.Conditions.Select(static part => part.Value).ToArray()).IsEquivalentTo(new[] { "ORD-2", "Draft" });

        using (Assert.Multiple())
        {
            await Assert.That(selector.Conditions.Count).IsEqualTo(2);
            await Assert.That(selector.Conditions[0].Value).IsEqualTo("ORD-2");
            await Assert.That(selector.Conditions[1].Value).IsEqualTo("Ready");
            await Assert.That(grid.ResolveRowCount).IsEqualTo(0);
            await Assert.That(GridValueReader.ReadCellText(page.Orders, selector, "Amount")).IsEqualTo("20");
        }
    }

    [Test]
    public async Task SelectGridRow_UsesStableIdentityAfterReorder()
    {
        var fixture = new GridFixture(
            Row("ORD-1", "Draft", "10"),
            Row("ORD-2", "Ready", "20"),
            Row("ORD-3", "New", "30"));
        fixture.Rows.Reverse();

        fixture.CreateCatalogPage().SelectGridRow(
            static page => page.Orders,
            GridRowSelector.ByCell("Code", "ORD-2"),
            timeoutMs: 250);

        using (Assert.Multiple())
        {
            await Assert.That(fixture.Grid.SelectedOrderId).IsEqualTo("ORD-2");
            await Assert.That(fixture.Grid.OpenedOrderId).IsNull();
        }
    }

    [Test]
    public async Task NamedEdit_FollowsRowWhenEditChangesItsPosition()
    {
        var fixture = new GridFixture(
            Row("ORD-1", "Draft", "10"),
            Row("ORD-2", "Ready", "20"));
        fixture.Grid.AfterEdit = _ => fixture.Rows.Reverse();

        fixture.CreatePage().EditGridCellText(
            static page => page.Orders,
            GridRowSelector.ByCell("OrderId", "ORD-2"),
            "Status",
            "Done",
            timeoutMs: 250);

        using (Assert.Multiple())
        {
            await Assert.That(fixture.Rows[0].Cells[0].Value).IsEqualTo("ORD-2");
            await Assert.That(fixture.Rows[0].Cells[1].Value).IsEqualTo("Done");
            await Assert.That(fixture.Grid.LastRequest!.TimeoutMs).IsEqualTo(250);
        }
    }

    [Test]
    public async Task NamedNumberEdit_PreservesFormattedInputTextInRuntimeRequest()
    {
        var fixture = new GridFixture(Row("ORD-1", "Draft", "10"));

        fixture.CreatePage().EditGridCellNumber(
            static page => page.Orders,
            GridRowSelector.ByCell("OrderId", "ORD-1"),
            "Amount",
            1200d,
            numericInputText: "1\u00A0200");

        using (Assert.Multiple())
        {
            await Assert.That(fixture.Grid.LastRequest!.Value).IsEqualTo("1200");
            await Assert.That(fixture.Grid.LastRequest.NumericInput?.Text).IsEqualTo("1\u00A0200");
            await Assert.That(fixture.Rows[0].Cells[2].Value).IsEqualTo("1\u00A0200");
        }
    }

    [Test]
    public async Task NamedNumberEdit_MatchesRoundedCommittedValueUsingCanonicalDouble()
    {
        var fixture = new GridFixture(Row("ORD-1", "Draft", "0"));
        fixture.Grid.AfterEdit = _ =>
        {
            var cell = (MutableCell)fixture.Rows[0].Cells[2];
            cell.Value = "533,60";
            cell.SemanticSnapshot = new GridCellValueSnapshot(
                "533,60",
                533.6m,
                GridCellValueKind.Number)
            {
                CultureName = "ru-RU"
            };
        };

        fixture.CreatePage().EditGridCellNumber(
            static page => page.Orders,
            GridRowSelector.ByCell("OrderId", "ORD-1"),
            "Amount",
            533.6d,
            numericInputText: "533,60",
            numericInputCultureName: "ru-RU");

        await Assert.That(fixture.Grid.LastRequest!.Value).IsEqualTo("533.60000000000002");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CatalogGrid_ReResolvesStableAddressForActionAndPostcondition(bool cancel)
    {
        var fixture = new GridFixture(
            Row("ITEM-01", "Draft", "10"),
            Row("ITEM-02", "Ready", "20"));
        fixture.Grid.AfterEdit = _ => fixture.Rows.Reverse();
        var page = fixture.CreateCatalogPage();

        page
            .EditGridCellText(
                static candidate => candidate.Orders,
                GridRowSelector.ByCell("Code", "ITEM-02"),
                "State",
                "Done",
                cancel ? GridCellEditCommitMode.Cancel : GridCellEditCommitMode.Commit,
                timeoutMs: 250)
            .CopyGridCell(
                static candidate => candidate.Orders,
                GridRowSelector.ByCell("Code", "ITEM-02"),
                "Amount",
                timeoutMs: 250);

        using (Assert.Multiple())
        {
            await Assert.That(page.Orders is IAddressableGridControl).IsTrue();
            await Assert.That(fixture.Rows[0].Cells[0].Value).IsEqualTo("ITEM-02");
            await Assert.That(fixture.Rows[0].Cells[1].Value).IsEqualTo(cancel ? "Ready" : "Done");
            await Assert.That(fixture.Grid.CopiedValue).IsEqualTo("20");
            await Assert.That(fixture.Grid.IndexedOperationCount).IsGreaterThan(0);
            await Assert.That(fixture.Grid.IndexedCellReadCount).IsEqualTo(cancel ? 2 : 1);
        }
    }

    [Test]
    public async Task CatalogGrid_UsesNativeStableAddressAndMergesOnlyMappedColumns()
    {
        var nativeRow = Row("ITEM-42", "internal-state", "raw-amount") with
        {
            ValueSource = new NativeProjection(
                new NativeStatus("Ready"),
                20m)
        };
        var nativeGrid = new NativeAddressableGrid(
            nativeRow,
            ["Order identifier", "Status caption", "Required amount"]);
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds(
                    pagePropertyName: "Orders",
                    captureAutomationId: "OrdersGridVisual",
                    runtimeAutomationId: "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code")
                        .FromField("OrderId")
                        .AtRuntime("Order identifier"),
                    GridColumnDefinition.Auto("Status")
                        .AtRuntime("Status caption")
                        .DisplayValueFrom("Status.Name"),
                    GridColumnDefinition.Auto("Amount")
                        .AtRuntime("Required amount")
                        .DisplayValueFrom("Amount")
                        .FormatWith("N1", "en-US")
                        .AsValue(GridCellValueKind.Number),
                    GridColumnDefinition.Auto("HiddenNote"))
                .IdentifyRowsBy("Code"));
        var page = new GridPage(new GridResolver(nativeGrid).WithGridAutomation(catalog));
        nativeGrid.TransientNotFoundResolutions = 2;

        page.WaitUntilGridCellEquals(
            static candidate => candidate.Orders,
            GridRowSelector.ByCell("Code", "ITEM-42"),
            "Status",
            "Ready",
            timeoutMs: 1000);

        var value = GridValueReader.ReadCellText(
            page.Orders,
            GridRowSelector.ByCell("Code", "ITEM-42"),
            "Status");
        var statusAddress = nativeGrid.LastAddress;
        var metadata = (IGridColumnMetadataControl)page.Orders;
        var amount = GridValueReader.ReadCellText(
            page.Orders,
            GridRowSelector.ByCell("Code", "ITEM-42"),
            "Amount");
        foreach (var cell in nativeRow.Cells.Cast<MutableCell>())
        {
            cell.SemanticSnapshot = new GridCellValueSnapshot(cell.Value, cell.Value)
            {
                ValueSource = nativeRow.ValueSource
            };
        }

        var fallbackPage = new GridPage(new GridResolver(new ReadOnlyGrid("OrdersGrid", [nativeRow]))
            .WithGridAutomation(catalog));
        var projectedIdentity = GridRowSelector.ByCell("Code", "ITEM-42").AndCell("Status", "Ready");
        var fallbackValue = GridValueReader.ReadCellValue(fallbackPage.Orders, projectedIdentity, "Amount");
        var fallbackStatus = GridValueReader.ReadCellText(fallbackPage.Orders, projectedIdentity, "Status");
        var indexedDisplay = GridValueReader.ReadCellText(fallbackPage.Orders, rowIndex: 0, columnIndex: 2);
        var displayRow = Row("ITEM-42", "Ready", "20.0");
        displayRow = displayRow with
        {
            Cells = displayRow.Cells.Select(static cell => (IGridCellControl)new DisplayCell(cell.Value)).ToArray()
        };

        var displayPage = new GridPage(new GridResolver(new ReadOnlyGrid("OrdersGrid", [displayRow]))
            .WithGridAutomation(catalog));
        var displayValue = GridValueReader.ReadCellValue(displayPage.Orders, projectedIdentity, "Amount");
        ((MutableCell)nativeRow.Cells[1]).SemanticSnapshot = new GridCellValueSnapshot(null)
        { ValueSource = new NativeProjection(null, 20m) };
        var nullProjection = GridValueReader.ReadCellValue(
            fallbackPage.Orders, GridRowSelector.ByCell("Code", "ITEM-42"), "Status");
        var invalidPathCatalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code")
                        .FromField("OrderId")
                        .AtRuntime("Order identifier"),
                    GridColumnDefinition.Auto("Status")
                        .AtRuntime("Status caption")
                        .DisplayValueFrom("Status.Caption"),
                    GridColumnDefinition.Auto("Amount").AtRuntime("Required amount"))
                .IdentifyRowsBy("Code"));
        var invalidPathPage = new GridPage(
            new GridResolver(nativeGrid).WithGridAutomation(invalidPathCatalog));
        var invalidPathException = await Assert.That(() => GridValueReader.ReadCellText(
                invalidPathPage.Orders,
                GridRowSelector.ByCell("Code", "ITEM-42"),
                "Status"))
            .Throws<InvalidOperationException>();
        var displayOnlyGrid = new NativeAddressableGrid(
            Row("ITEM-54", "Rendered status", "25"),
            ["OrderId", "Status", "Amount"],
            isDisplayOnly: true);
        var displayOnlyCatalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Auto("Status").DisplayValueFrom("Status.Name"),
                    GridColumnDefinition.Auto("Amount"))
                .IdentifyRowsBy("Code"));
        var displayOnlyPage = new GridPage(
            new GridResolver(displayOnlyGrid).WithGridAutomation(displayOnlyCatalog));
        var displayOnlyStatus = GridValueReader.ReadCellText(
            displayOnlyPage.Orders,
            GridRowSelector.ByCell("Code", "ITEM-54"),
            "Status");
        var unmarkedDisplayGrid = new NativeAddressableGrid(
            Row("ITEM-55", "Rendered status", "25"),
            ["OrderId", "Status", "Amount"]);
        var unmarkedDisplayPage = new GridPage(
            new GridResolver(unmarkedDisplayGrid).WithGridAutomation(displayOnlyCatalog));
        var unmarkedDisplayException = await Assert.That(() => GridValueReader.ReadCellText(
                unmarkedDisplayPage.Orders,
                GridRowSelector.ByCell("Code", "ITEM-55"),
                "Status"))
            .Throws<InvalidOperationException>();
        var localizedNativeGrid = new NativeAddressableGrid(
            new MutableRow("ITEM-53", "Да", "533,60 kg"),
            ["OrderId", "Approved", "Amount"]);
        var localizedCatalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Auto("Approved")
                        .AsValue(GridCellValueKind.Boolean)
                        .WithBooleanDisplayText("Да", "Нет"),
                    GridColumnDefinition.Auto("Amount")
                        .FormatWith("N2", "ru-RU")
                        .AsValue(GridCellValueKind.Number))
                .IdentifyRowsBy("Code"));
        var localizedPage = new GridPage(
            new GridResolver(localizedNativeGrid).WithGridAutomation(localizedCatalog));
        var localizedBoolean = GridValueReader.ReadCellBoolean(
            localizedPage.Orders,
            GridRowSelector.ByCell("Code", "ITEM-53"),
            "Approved");
        var localizedNumber = GridValueReader.ReadCellNumber(
            localizedPage.Orders,
            GridRowSelector.ByCell("Code", "ITEM-53"),
            "Amount");

        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        InvalidOperationException? ambiguousCultureException;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
            var ambiguousCatalog = new GridAutomationCatalog().Add(
                GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                    .WithColumns(
                        GridColumnDefinition.Map("Code").FromField("OrderId"),
                        GridColumnDefinition.Auto("Amount").AsValue(GridCellValueKind.Number))
                    .IdentifyRowsBy("Code"));
            var ambiguousPage = new GridPage(
                new GridResolver(localizedNativeGrid).WithGridAutomation(ambiguousCatalog));
            ambiguousCultureException = await Assert.That(() => GridValueReader.ReadCellNumber(
                    ambiguousPage.Orders,
                    GridRowSelector.ByCell("Code", "ITEM-53"),
                    "Amount"))
                .Throws<InvalidOperationException>();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }

        using (Assert.Multiple())
        {
            await Assert.That(value).IsEqualTo("Ready");
            await Assert.That(amount).IsEqualTo("20.0");
            await Assert.That(fallbackStatus).IsEqualTo(value);
            await Assert.That(fallbackValue.DisplayText).IsEqualTo(amount);
            await Assert.That(fallbackValue.ValueKind).IsEqualTo(GridCellValueKind.Number);
            await Assert.That(fallbackValue.CultureName).IsEqualTo("en-US");
            await Assert.That(fallbackValue.RawValue).IsEqualTo(20m);
            await Assert.That(indexedDisplay).IsEqualTo(amount);
            await Assert.That(displayValue.DisplayText).IsEqualTo(amount);
            await Assert.That(displayValue.RawValue).IsEqualTo(20m);
            await Assert.That(nullProjection.IsNull).IsTrue();
            await Assert.That(metadata.ColumnNames).IsEquivalentTo(
                ["Order identifier", "Status caption", "Required amount"]);
            await Assert.That(metadata.TryGetColumnIndex("HiddenNote", out _)).IsFalse();
            await Assert.That(statusAddress!.ColumnName).IsEqualTo("Status caption");
            await Assert.That(statusAddress.Row.Conditions[0].ColumnName).IsEqualTo("Order identifier");
            await Assert.That(statusAddress.Row.FindColumnDefinition(statusAddress.ColumnName)?.SourceFieldName)
                .IsEqualTo("Status");
            await Assert.That(statusAddress.Row.IsDifferentKnownSourceField(statusAddress.ColumnName, "OrderId"))
                .IsTrue();
            await Assert.That(statusAddress.Row.IsDifferentKnownSourceField(statusAddress.ColumnName, "CustomCell_01"))
                .IsFalse();
            await Assert.That(displayOnlyStatus).IsEqualTo("Rendered status");
            await Assert.That(unmarkedDisplayException!.Message).Contains("Status.Name");
            await Assert.That(nativeGrid.ResolveRowCallCount).IsGreaterThanOrEqualTo(4);
            await Assert.That(localizedBoolean).IsTrue();
            await Assert.That(localizedNumber).IsEqualTo(533.6d);
            await Assert.That(ambiguousCultureException!.Message).Contains("culture-ambiguous");
            await Assert.That(ambiguousCultureException.Message).Contains("53360");
            await Assert.That(invalidPathException!.Message).Contains("Orders");
            await Assert.That(invalidPathException.Message).Contains("Status");
            await Assert.That(invalidPathException.Message).Contains("Caption");
        }
    }

    [Test]
    public async Task CatalogGrid_LocalizesBooleanIdentityAndCopiedValue()
    {
        var grid = new ActionEditableGrid(
            "OrdersGrid",
            [Row("True", "Payload", "10")]);
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Auto("Approved")
                        .AsValue(GridCellValueKind.Boolean)
                        .WithBooleanDisplayText("Да", "Нет"),
                    GridColumnDefinition.Auto("Value"),
                    GridColumnDefinition.Auto("Amount"))
                .IdentifyRowsBy("Approved"));
        var page = new GridPage(new GridResolver(grid).WithGridAutomation(catalog));
        var addressable = (IAddressableGridControl)page.Orders;
        var selector = GridRowSelector.ByCell("Approved", "Да");

        var resolution = addressable.ResolveRow(selector, 1000);
        var copied = addressable.CopyCell(new GridCellAddress(selector, "Approved"), 1000);

        using (Assert.Multiple())
        {
            await Assert.That(resolution.State).IsEqualTo(GridRowResolutionState.Unique);
            await Assert.That(copied).IsEqualTo("Да");
            await Assert.That(grid.IndexedOperationCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task GridAutomationCatalog_IsImmutableAndRejectsConflictingCaptureLocators()
    {
        var first = CreateCatalog();
        var sameDefinitionInDifferentCatalog = CreateCatalog();
        var conflictingRuntime = GridAutomationDefinition.ByAutomationIds(
            "OtherGrid",
            "OtherGridVisual",
            "OrdersGrid");
        var delimiterCatalogA = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("A", "B|AutomationId:C", "Runtime"));
        var delimiterCatalogB = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("A|AutomationId:B", "C", "Runtime"));
        var keyboardEditorCatalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("KeyboardGrid", "KeyboardGrid", "KeyboardGrid")
                .WithColumns(GridColumnDefinition.Auto("Amount")
                    .AsValue(GridCellValueKind.Number)
                    .EditWith(
                        GridCellEditorKind.Number,
                        new GridCellEditorParts(
                            Input: new GridRelativeLocator("AmountInput"),
                            CommitTarget: new GridRelativeLocator(
                                "RowCommitTarget",
                                GridRelativeLocatorScope.Row),
                            UseKeyboardInput: true))));
        var defaultEditorCatalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("KeyboardGrid", "KeyboardGrid", "KeyboardGrid")
                .WithColumns(GridColumnDefinition.Auto("Amount")
                    .AsValue(GridCellValueKind.Number)
                    .EditWith(
                        GridCellEditorKind.Number,
                        new GridCellEditorParts(
                            Input: new GridRelativeLocator("AmountInput")))));

        using (Assert.Multiple())
        {
            await Assert.That(first.Count).IsEqualTo(1);
            await Assert.That(first.Fingerprint).IsEqualTo(sameDefinitionInDifferentCatalog.Fingerprint);
            await Assert.That(delimiterCatalogA.Fingerprint).IsNotEqualTo(delimiterCatalogB.Fingerprint);
            await Assert.That(keyboardEditorCatalog.Fingerprint).IsNotEqualTo(defaultEditorCatalog.Fingerprint);
            await Assert.That(() => first.Add(
                    GridAutomationDefinition.ByAutomationIds("OtherGrid", "OrdersGridVisual", "OtherGridRuntime")))
                .Throws<ArgumentException>();
            await Assert.That(() => first.Add(conflictingRuntime)).Throws<ArgumentException>();
            await Assert.That(() => GridAutomationDefinition
                    .ByAutomationIds("InvalidGrid", "InvalidGridVisual", "InvalidGrid")
                    .IdentifyRowsBy("Code")
                    .WithColumns(GridColumnDefinition.Auto("State")))
                .Throws<ArgumentException>();
            await Assert.That(() => GridColumnDefinition.Map("Value").DisplayValueFrom("Item..Name"))
                .Throws<ArgumentException>();
            await Assert.That(() => new GridAutomationCatalog().Add(
                    GridAutomationDefinition.ByAutomationIds("InvalidKinds", "InvalidKinds", "InvalidKinds")
                        .WithColumns(GridColumnDefinition.Auto("Value")
                            .AsValue(GridCellValueKind.Number)
                            .EditWith(GridCellEditorKind.CheckBox))))
                .Throws<ArgumentException>();
            await Assert.That(() => new GridAutomationCatalog().Add(
                    GridAutomationDefinition.ByAutomationIds("InvalidEnum", "InvalidEnum", "InvalidEnum")
                        .WithColumns(GridColumnDefinition.Auto("Value")
                            .AsValue((GridCellValueKind)int.MaxValue))))
                .Throws<ArgumentException>();
            await Assert.That(() => new GridAutomationCatalog().Add(
                    GridAutomationDefinition
                        .ByAutomationIds("InvalidIdentitySource", "InvalidIdentitySource", "InvalidIdentitySource")
                        .WithColumns(GridColumnDefinition.Auto("Value")
                            .ReadIdentityFromRow(GridRowAutomationProperty.ItemStatus))))
                .Throws<ArgumentException>();
            await Assert.That(() => GridColumnDefinition.Auto("Approved")
                    .WithBooleanDisplayText("Да", "Да"))
                .Throws<ArgumentException>();
            await Assert.That(() => new GridAutomationCatalog().Add(
                    GridAutomationDefinition
                        .ByAutomationIds("InvalidBoolean", "InvalidBoolean", "InvalidBoolean")
                        .WithColumns(GridColumnDefinition.Auto("Approved")
                            .WithBooleanDisplayText("Да", "Нет"))))
                .Throws<ArgumentException>();
            await Assert.That(() => new GridAutomationCatalog().Add(
                    GridAutomationDefinition
                        .ByAutomationIds("AmbiguousCommit", "AmbiguousCommit", "AmbiguousCommit")
                        .WithColumns(GridColumnDefinition.Auto("Amount")
                            .AsValue(GridCellValueKind.Number)
                            .EditWith(
                                GridCellEditorKind.Number,
                                new GridCellEditorParts(
                                    ConfirmButton: new GridRelativeLocator("ConfirmButton"),
                                    CommitTarget: new GridRelativeLocator(
                                        "RowCommitTarget",
                                        GridRelativeLocatorScope.Row))))))
                .Throws<ArgumentException>();
            await Assert.That(() => GridAutomationDefinition
                    .ByAutomationIds("CrossCollision", "CrossCollision", "CrossCollision")
                    .WithColumns(
                        GridColumnDefinition.Map("Code").FromField("Id"),
                        GridColumnDefinition.Map("Id").FromField("Status")))
                .Throws<ArgumentException>();
            await Assert.That(() => GridAutomationDefinition
                    .ByAutomationIds("RuntimeCrossCollision", "RuntimeCrossCollision", "RuntimeCrossCollision")
                    .WithColumns(
                        GridColumnDefinition.Map("Code").FromField("Id").AtRuntime("State"),
                        GridColumnDefinition.Map("State").FromField("Status")))
                .Throws<ArgumentException>();
        }

        var strictRuntimeGrid = new NativeAddressableGrid(
            Row("ITEM-1", "10", string.Empty),
            ["OrderId", "RequiredVolume"],
            isDisplayOnly: true);
        var strictRuntimeCatalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Map("Required")
                        .FromField("RequiredVolume")
                        .AtRuntime("Required amount"))
                .IdentifyRowsBy("Code"));
        var strictRuntimePage = new GridPage(
            new GridResolver(strictRuntimeGrid).WithGridAutomation(strictRuntimeCatalog));

        var strictRuntimeException = await Assert.That(() => _ = strictRuntimePage.Orders)
            .Throws<InvalidOperationException>();
        await Assert.That(strictRuntimeException!.Message).Contains("Required amount");
    }

    [Test]
    public async Task WaitUntilGridContainsRow_ObservesRowAddedDuringWait()
    {
        var fixture = new GridFixture(Row("ORD-1", "Draft", "10"));
        var page = fixture.CreatePage();
        var delayedRow = GridRowSelector.ByCell("OrderId", "ORD-2");
        GridPage? returnedPage = null;
        await ControlledStateChange.RunAsync(
            observed =>
            {
                fixture.Grid.OnReadRows = observed;
                returnedPage = page.WaitUntilGridContainsRow(static candidate => candidate.Orders, delayedRow);
            },
            () =>
            {
                lock (fixture.Rows)
                {
                    fixture.Rows.Add(Row("ORD-2", "Ready", "20"));
                }
            });

        await Assert.That(ReferenceEquals(returnedPage, page)).IsTrue();
        await Assert.That(fixture.Rows.Count).IsEqualTo(2);
    }

    [Test]
    public async Task NamedOperation_RejectsAmbiguousRowInsteadOfUsingFirstMatch()
    {
        var fixture = new GridFixture(
            Row("ORD-1", "Draft", "10"),
            Row("ORD-1", "Ready", "20"));
        var page = fixture.CreatePage();

        var exception = await Assert.That(() => page.OpenGridRow(
                static candidate => candidate.Orders,
                GridRowSelector.ByCell("OrderId", "ORD-1")))
            .Throws<UiOperationException>();

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).Contains("matched 2 rows");
            await Assert.That(fixture.Grid.OpenedOrderId).IsNull();
        }
    }

    [Test]
    public async Task GridColumnAdapter_PreservesActualRuntimeCapabilities()
    {
        var readOnly = new ReadOnlyGrid("ReadOnly", []);
        var combined = new ActionEditableGrid("Combined", []);

        var resolvedReadOnly = new GridResolver(readOnly)
            .WithGridColumns("Orders", ["OrderId"])
            .Resolve<IGridControl>(GridPage.Definition);
        var resolvedCombined = new GridResolver(combined)
            .WithGridColumns("Orders", ["OrderId"])
            .Resolve<IGridControl>(GridPage.Definition);

        using (Assert.Multiple())
        {
            await Assert.That(resolvedReadOnly is IGridColumnMetadataControl).IsTrue();
            await Assert.That(resolvedReadOnly is IGridUserActionControl).IsFalse();
            await Assert.That(resolvedReadOnly is IEditableGridControl).IsFalse();
            await Assert.That(resolvedCombined is IGridColumnMetadataControl).IsTrue();
            await Assert.That(resolvedCombined is IGridUserActionControl).IsTrue();
            await Assert.That(resolvedCombined is IEditableGridControl).IsTrue();
        }
    }

    [Test]
    public async Task GridValueReader_StableSelectorFollowsRowAfterReorder()
    {
        var fixture = new GridFixture(
            Row("ITEM-1", "Draft", "10"),
            Row("ITEM-2", "Ready", "20"));
        var page = fixture.CreatePage();
        var selector = GridRowSelector.ByCell("OrderId", "ITEM-2");

        fixture.Rows.Insert(0, Row("ITEM-NEW", "New", "5"));
        fixture.Rows.Reverse();

        var value = GridValueReader.ReadCellText(page.Orders, selector, "Status");

        await Assert.That(value).IsEqualTo("Ready");
    }

    [Test]
    [Arguments("en-US")]
    [Arguments("ru-RU")]
    public async Task GridValueReader_IndexFallbackReadsConfiguredCell(string cultureName)
    {
        var fixture = new GridFixture(Row("ITEM-1", "Ready", "20"));
        var page = fixture.CreatePage();
        var row = GridRowSelector.ByCell("OrderId", "ITEM-1");
        var cell = (MutableCell)fixture.Rows[0].Cells[2];
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            await Assert.That(GridValueReader.ReadCellText(page.Orders, rowIndex: 0, columnIndex: 2))
                .IsEqualTo("20");

            cell.SemanticSnapshot = new GridCellValueSnapshot(533.6m.ToString("N2", culture))
            { CultureName = cultureName };
            await Assert.That(GridValueReader.ReadCellNumber(page.Orders, row, "Amount")).IsEqualTo(533.6d);

            cell.SemanticSnapshot = new GridCellValueSnapshot("03/09/2026") { CultureName = cultureName };
            var expectedDate = cultureName == "ru-RU" ? new DateTime(2026, 9, 3) : new DateTime(2026, 3, 9);
            await Assert.That(GridValueReader.ReadCellDate(page.Orders, row, "Amount")).IsEqualTo(expectedDate);

            var expectedTime = new TimeSpan(0, 12, 34, 56, 700);
            cell.SemanticSnapshot = new GridCellValueSnapshot(expectedTime.ToString("g", culture))
            { CultureName = cultureName };
            await Assert.That(GridValueReader.ReadCellTime(page.Orders, row, "Amount")).IsEqualTo(expectedTime);

            cell.SemanticSnapshot = new GridCellValueSnapshot(null) { CultureName = cultureName };
            await Assert.That(GridValueReader.ReadCellDate(page.Orders, row, "Amount")).IsNull();
            await Assert.That(GridValueReader.ReadCellTime(page.Orders, row, "Amount")).IsNull();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Test]
    public async Task GridDateReader_UsesConfiguredCultureForDottedDisplay()
    {
        var fixture = new GridFixture(Row("ITEM-1", "Ready", "07.10.2026 19:48"));
        var page = fixture.CreatePage();
        var row = GridRowSelector.ByCell("OrderId", "ITEM-1");
        var cell = (MutableCell)fixture.Rows[0].Cells[2];
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
            cell.SemanticSnapshot = new GridCellValueSnapshot(cell.Value)
            { CultureName = "ru-RU" };
            await Assert.That(GridValueReader.ReadCellDate(page.Orders, row, "Amount"))
                .IsEqualTo(new DateTime(2026, 10, 7));

            cell.Value = "03/09/2026";
            cell.SemanticSnapshot = null;
            var ambiguous = await Assert.That(() => GridValueReader.ReadCellDate(page.Orders, row, "Amount"))
                .Throws<InvalidOperationException>();
            await Assert.That(ambiguous!.Message).Contains("culture-ambiguous");
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Test]
    public async Task CatalogGrid_ReadCellDateHonorsConfiguredFormatBeforeCulture()
    {
        var grid = new ActionEditableGrid(
            "OrdersGrid",
            [Row("ITEM-1", "Ready", "03/09/2026")]);
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Auto("Status"),
                    GridColumnDefinition.Map("ReadyDate")
                        .FromField("Amount")
                        .AsValue(GridCellValueKind.Date)
                        .FormatWith("MM'/'dd'/'yyyy", "ru-RU"))
                .IdentifyRowsBy("Code"));
        var page = new GridPage(new GridResolver(grid).WithGridAutomation(catalog));
        var row = GridRowSelector.ByCell("Code", "ITEM-1");

        var value = GridValueReader.ReadCellDate(page.Orders, row, "ReadyDate");
        ((MutableCell)grid.GetRowByIndex(0)!.Cells[2]).Value = "09.03.2026";
        var invalidFormat = await Assert.That(() => GridValueReader.ReadCellDate(
                page.Orders,
                row,
                "ReadyDate"))
            .Throws<InvalidOperationException>();

        using (Assert.Multiple())
        {
            await Assert.That(value).IsEqualTo(new DateTime(2026, 3, 9));
            await Assert.That(invalidFormat!.Message).Contains("configured format 'MM'/'dd'/'yyyy'");
            await Assert.That(invalidFormat.Message).Contains("culture 'ru-RU'");
        }
    }

    [Test]
    [Arguments("ru-RU", false)]
    [Arguments("en-US", false)]
    [Arguments("", false)]
    [Arguments("ru-RU", true)]
    [Arguments("en-US", true)]
    [Arguments("", true)]
    public async Task CatalogGrid_DateTimeKeepsWallClockAtDisplayedPrecision(string processCulture, bool displayOnly)
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(processCulture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(processCulture);
            var grid = new ReadOnlyGrid("OrdersGrid", [Row("ITEM-1", "Ready", "03.11.2026 16:21")]);
            var cell = (MutableCell)grid.GetRowByIndex(0)!.Cells[2];
            var expected = new DateTime(2026, 11, 3, 16, 21, 0);
            var column = GridColumnDefinition.Map("Timestamp").FromField("Amount")
                .AsValue(GridCellValueKind.DateTime).FormatWith("dd.MM.yyyy HH:mm", "ru-RU");
            var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Auto("Status"), column).IdentifyRowsBy("Code"));
            var page = new GridPage(new GridResolver(grid).WithGridAutomation(catalog));
            var row = GridRowSelector.ByCell("Code", "ITEM-1");
            foreach (var offset in new[] { -7, 3 })
            {
                cell.SemanticSnapshot = new GridCellValueSnapshot(cell.Value,
                    displayOnly ? cell.Value : new DateTimeOffset(expected.AddSeconds(47).AddTicks(123), TimeSpan.FromHours(offset)))
                { IsDisplayOnly = displayOnly };
                var read = GridValueReader.ReadCellDateTime(page.Orders, row, "Timestamp");
                await Assert.That(read).IsEqualTo(expected);
                await Assert.That(read!.Value.Kind).IsEqualTo(DateTimeKind.Unspecified);
            }
            cell.Value = "03.11.2026 16:22";
            cell.SemanticSnapshot = new GridCellValueSnapshot(cell.Value,
                displayOnly ? cell.Value : expected.AddMinutes(1).AddSeconds(59))
            { IsDisplayOnly = displayOnly };
            await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Timestamp")).IsEqualTo(expected.AddMinutes(1));
            if (displayOnly)
            {
                cell.SemanticSnapshot = cell.SemanticSnapshot with { RawValue = expected.AddYears(1) };
                await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Timestamp")).IsEqualTo(expected.AddMinutes(1));
            }
            cell.SemanticSnapshot = new GridCellValueSnapshot(null) { IsDisplayOnly = displayOnly };
            await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Timestamp")).IsNull();
            cell.SemanticSnapshot = new GridCellValueSnapshot("", "") { IsDisplayOnly = displayOnly };
            await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Timestamp")).IsNull();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    [Test]
    [Arguments("ru-RU", "dd.MM.yyyy HH:mm", "03.11.2026 16:21")]
    [Arguments("en-US", "MM/dd/yyyy hh:mm tt", "11/03/2026 04:21 PM")]
    [Arguments("", "yyyy-MM-dd HH:mm", "2026-11-03 16:21")]
    public async Task GridDateTimeReaderHonorsExplicitCultureAndRejectsGuessing(string culture, string format, string text)
    {
        var fixture = new GridFixture(Row("ITEM-1", "Ready", text));
        var page = fixture.CreatePage();
        var row = GridRowSelector.ByCell("OrderId", "ITEM-1");
        var cell = (MutableCell)fixture.Rows[0].Cells[2];
        cell.SemanticSnapshot = new GridCellValueSnapshot(text)
        { CultureName = culture, FormatString = format };
        await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Amount"))
            .IsEqualTo(new DateTime(2026, 11, 3, 16, 21, 0));
        cell.SemanticSnapshot = new GridCellValueSnapshot("03.11.2026 16:21");
        var failure = await Assert.That(() => GridValueReader.ReadCellDateTime(page.Orders, row, "Amount"))
            .Throws<InvalidOperationException>();
        await Assert.That(failure!.Message).Contains("culture-ambiguous");
        cell.SemanticSnapshot = new GridCellValueSnapshot("not a timestamp") { CultureName = culture, FormatString = format };
        await Assert.That(() => GridValueReader.ReadCellDateTime(page.Orders, row, "Amount"))
            .Throws<InvalidOperationException>();
        cell.SemanticSnapshot = new GridCellValueSnapshot("16:21") { CultureName = culture };
        await Assert.That(() => GridValueReader.ReadCellDateTime(page.Orders, row, "Amount"))
            .Throws<InvalidOperationException>();
        var full = new DateTime(2026, 11, 3, 16, 21, 42, DateTimeKind.Utc).AddTicks(1234567);
        cell.SemanticSnapshot = new GridCellValueSnapshot("", full);
        await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Amount"))
            .IsEqualTo(DateTime.SpecifyKind(full, DateTimeKind.Unspecified));
        await Assert.That(GridValueReader.ReadCellDate(page.Orders, row, "Amount")).IsEqualTo(full.Date);
        await Assert.That(GridValueReader.ReadCellTime(page.Orders, row, "Amount")).IsEqualTo(full.TimeOfDay);
        cell.SemanticSnapshot = new GridCellValueSnapshot("0001-01-01 00:00", DateTime.MinValue)
        { CultureName = "", FormatString = "yyyy-MM-dd HH:mm" };
        await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Amount")).IsEqualTo(DateTime.MinValue);
        foreach (var offset in new[] { "+03:00", "-07:00" })
        {
            cell.SemanticSnapshot = new GridCellValueSnapshot($"2026-11-03T16:21:00{offset}")
            { CultureName = "", IsDisplayOnly = true };
            await Assert.That(GridValueReader.ReadCellDateTime(page.Orders, row, "Amount"))
                .IsEqualTo(new DateTime(2026, 11, 3, 16, 21, 0));
        }
    }

    [Test]
    public async Task CatalogGrid_PreservesDeclaredColumnOrderWhenRuntimeShowsOnlyOtherColumns()
    {
        var grid = new ActionEditableGrid("OrdersGrid", [Row("ITEM-1", "Ready", "10")])
        {
            ColumnNames = ["OrderId", "Amount"]
        };
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("Orders", "OrdersGridVisual", "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Map("State").FromField("Status").AtRuntime("Status caption"),
                    GridColumnDefinition.Auto("Amount"))
                .IdentifyRowsBy("Code"));
        var page = new GridPage(new GridResolver(grid).WithGridAutomation(catalog));

        _ = GridValueReader.ReadCellText(page.Orders, GridRowSelector.ByCell("Code", "ITEM-1"), "State");

        using (Assert.Multiple())
        {
            await Assert.That(grid.LastIndexedColumn!.ColumnIndex).IsEqualTo(2);
            await Assert.That(string.Join("|", grid.LastIndexedColumn.DeclaredRuntimeColumnNames))
                .IsEqualTo("OrderId|Status caption|Amount");
        }
    }

    private static MutableRow Row(string orderId, string status, string amount)
    {
        return new MutableRow(orderId, status, amount);
    }

    private sealed class GridFixture
    {
        public GridFixture(params MutableRow[] rows)
        {
            Rows = [.. rows];
            Grid = new ActionEditableGrid("OrdersGrid", Rows);
        }

        public List<MutableRow> Rows { get; }

        public ActionEditableGrid Grid { get; }

        public GridPage CreatePage()
        {
            var resolver = new GridResolver(Grid).WithGridColumns(
                "Orders",
                ["OrderId", "Status", "Amount"]);
            return new GridPage(resolver);
        }

        public GridPage CreateCatalogPage()
        {
            var resolver = new GridResolver(Grid).WithGridAutomation(CreateCatalog());
            return new GridPage(resolver);
        }
    }

    private static GridAutomationCatalog CreateCatalog()
    {
        return new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds(
                    pagePropertyName: "Orders",
                    captureAutomationId: "OrdersGridVisual",
                    runtimeAutomationId: "OrdersGrid")
                .WithColumns(
                    GridColumnDefinition.Map("Code").FromField("OrderId"),
                    GridColumnDefinition.Map("State").FromField("Status").EditWith(GridCellEditorKind.Text),
                    GridColumnDefinition.Auto("Amount").AsValue(GridCellValueKind.Number))
                .IdentifyRowsBy("Code"));
    }

    private sealed class GridPage : UiPage
    {
        public static UiControlDefinition Definition { get; } = new(
            "Orders",
            UiControlType.Grid,
            "OrdersGrid");

        public GridPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public IGridControl Orders => Resolve<IGridControl>(Definition);
    }

    private sealed class GridResolver(IGridControl grid) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities { get; } = new("grid-selector-test");

        public TControl Resolve<TControl>(UiControlDefinition definition)
            where TControl : class
        {
            return grid as TControl
                ?? throw new InvalidOperationException($"Unexpected control type: {typeof(TControl).Name}.");
        }
    }

    private class ReadOnlyGrid(string automationId, IReadOnlyList<MutableRow> rows) : IGridControl
    {
        public string AutomationId { get; } = automationId;

        public string Name => AutomationId;

        public bool IsEnabled => true;

        public Action? OnReadRows { get; set; }

        public IReadOnlyList<IGridRowControl> Rows
        {
            get
            {
                IGridRowControl[] snapshot;
                lock (rows)
                {
                    snapshot = rows.ToArray();
                }

                OnReadRows?.Invoke();
                return snapshot;
            }
        }

        public IGridRowControl? GetRowByIndex(int index)
        {
            return index >= 0 && index < rows.Count ? rows[index] : null;
        }
    }

    private sealed class ActionEditableGrid(string automationId, IReadOnlyList<MutableRow> rows)
        : ReadOnlyGrid(automationId, rows), IGridUserActionControl, IEditableGridControl,
            IIndexedAddressableGridControl, IIndexedGridRowSelectionControl, IGridColumnMetadataControl,
            IGridRowPositionIdentityControl
    {
        public IReadOnlyList<string> ColumnNames { get; init; } = Array.Empty<string>();

        public GridRuntimeColumn? LastIndexedColumn { get; private set; }

        public int ResolveRowCount { get; private set; }

        public bool IdentityIsUnique { get; set; } = true;
        public Action? AfterIdentityRead { get; set; }
        public int IdentityReads { get; private set; }
        public List<int> IdentityTimeouts { get; } = [];

        public GridRowPositionIdentity ReadFirstAvailableRowIdentity(
            IReadOnlyList<GridRuntimeColumn> identityColumns, string rowPath, int timeoutMs) =>
            ReadRowIdentityAtPosition(0, identityColumns, rowPath, timeoutMs);

        public GridRowPositionIdentity ReadFirstAvailableRowIdentity(
            IReadOnlyList<GridRuntimeColumn> identityColumns, string rowPath,
            IReadOnlyList<IReadOnlyList<string?>> excludedIdentities, int timeoutMs)
        {
            var rows = Rows;
            for (var index = 0; index < rows.Count; index++)
            {
                var values = identityColumns.Select(column => rows[index].Cells[column.ColumnIndex].Value).ToArray();
                if (!excludedIdentities.Any(excluded => excluded.SequenceEqual(values, StringComparer.Ordinal)))
                    return ReadRowIdentityAtPosition(index, identityColumns, rowPath, timeoutMs);
            }
            throw new InvalidOperationException("No other available row exists.");
        }

        public GridRowPositionIdentity ReadRowIdentityAtPosition(
            int position,
            IReadOnlyList<GridRuntimeColumn> identityColumns,
            string rowPath,
            int timeoutMs)
        {
            var row = GetRowByIndex(position)
                ?? throw new InvalidOperationException($"No logical row exists at position {position}.");
            var values = identityColumns.Select(column =>
                column.ColumnIndex < row.Cells.Count ? row.Cells[column.ColumnIndex].Value : null).ToArray();
            var matches = Rows.Count(candidate => identityColumns.Select(column =>
                    column.ColumnIndex < candidate.Cells.Count ? candidate.Cells[column.ColumnIndex].Value : null)
                .SequenceEqual(values, StringComparer.Ordinal));
            if (matches != 1)
            {
                throw new InvalidOperationException("The positioned row identity is not unique.");
            }

            IdentityReads++;
            IdentityTimeouts.Add(timeoutMs);
            AfterIdentityRead?.Invoke();
            return new GridRowPositionIdentity(values, IsUnique: IdentityIsUnique);
        }

        public bool TryGetColumnIndex(string columnName, out int columnIndex)
        {
            for (var index = 0; index < ColumnNames.Count; index++)
            {
                if (string.Equals(ColumnNames[index], columnName, StringComparison.Ordinal))
                {
                    columnIndex = index;
                    return true;
                }
            }

            columnIndex = -1;
            return false;
        }

        public Action<GridCellEditRequest>? AfterEdit { get; set; }

        public GridCellEditRequest? LastRequest { get; private set; }

        public string? OpenedOrderId { get; private set; }

        public string? SelectedOrderId { get; private set; }

        public string? CopiedValue { get; private set; }

        public int IndexedOperationCount { get; private set; }

        public int IndexedCellReadCount { get; private set; }

        public void OpenRow(int rowIndex)
        {
            OpenedOrderId = GetRowByIndex(rowIndex)?.Cells[0].Value;
        }

        public void SortByColumn(string columnName)
        {
        }

        public void ScrollToEnd()
        {
        }

        public string CopyCell(int rowIndex, int columnIndex)
        {
            CopiedValue = GetRowByIndex(rowIndex)?.Cells[columnIndex].Value
                ?? throw new InvalidOperationException("Cell was not found.");
            return CopiedValue;
        }

        public void Export()
        {
        }

        public void EditCell(GridCellEditRequest request)
        {
            LastRequest = request;
            if (request.CommitMode == GridCellEditCommitMode.Commit
                && GetRowByIndex(request.RowIndex)?.Cells[request.ColumnIndex] is MutableCell cell)
            {
                cell.Value = request.EditorKind == GridCellEditorKind.Number
                    ? request.NumericInput?.Text ?? request.Value
                    : request.Value;
            }

            AfterEdit?.Invoke(request);
        }

        public GridRowResolution ResolveRow(GridIndexedRowSelector row, int timeoutMs)
        {
            ResolveRowCount++;
            var matches = FindMatches(row);
            return matches.Count switch
            {
                0 => GridRowResolution.NotFound("no match"),
                1 => GridRowResolution.Unique("unique match"),
                _ => GridRowResolution.Ambiguous(matches.Count, "ambiguous match")
            };
        }

        public GridCellValueSnapshot ReadCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            IndexedOperationCount++;
            IndexedCellReadCount++;
            LastIndexedColumn = column;
            var rowIndex = ResolveUniqueIndex(row);
            var value = GetRowByIndex(rowIndex)?.Cells[column.ColumnIndex].Value;
            return new GridCellValueSnapshot(value, value, column.ValueKind);
        }

        public string CopyCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            IndexedOperationCount++;
            var rowIndex = ResolveUniqueIndex(row);
            CopiedValue = GetRowByIndex(rowIndex)?.Cells[column.ColumnIndex].Value
                ?? throw new InvalidOperationException("Cell was not found.");
            return CopiedValue;
        }

        public void EditCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            GridCellValueEditRequest request,
            int timeoutMs)
        {
            IndexedOperationCount++;
            EditCell(GridCellEditRequestValidation.CreateIndexedRequest(
                ResolveUniqueIndex(row),
                column.ColumnIndex,
                request,
                timeoutMs));
        }

        public void OpenRow(GridIndexedRowSelector row, int timeoutMs)
        {
            IndexedOperationCount++;
            OpenRow(ResolveUniqueIndex(row));
        }

        public void SelectRow(GridIndexedRowSelector row, int timeoutMs)
        {
            IndexedOperationCount++;
            SelectedOrderId = GetRowByIndex(ResolveUniqueIndex(row))?.Cells[0].Value;
        }

        private int ResolveUniqueIndex(GridIndexedRowSelector row)
        {
            var matches = FindMatches(row);
            return matches.Count == 1
                ? matches[0]
                : throw new InvalidOperationException($"Expected one row, found {matches.Count}.");
        }

        private List<int> FindMatches(GridIndexedRowSelector row)
        {
            var matches = new List<int>();
            for (var rowIndex = 0; rowIndex < Rows.Count; rowIndex++)
            {
                var cells = Rows[rowIndex].Cells;
                if (row.Conditions.All(condition =>
                        condition.ColumnIndex < cells.Count
                        && string.Equals(
                            ReadExpectedCellText(cells[condition.ColumnIndex], condition.Column),
                            condition.ExpectedText,
                            StringComparison.Ordinal)))
                {
                    matches.Add(rowIndex);
                }
            }

            return matches;
        }

        private static string ReadExpectedCellText(
            IGridCellControl cell,
            GridRuntimeColumn column)
        {
            if (column.ValueKind == GridCellValueKind.Boolean
                && bool.TryParse(cell.Value, out var boolean)
                && column.BooleanTrueDisplayText is not null
                && column.BooleanFalseDisplayText is not null)
            {
                return boolean
                    ? column.BooleanTrueDisplayText
                    : column.BooleanFalseDisplayText;
            }

            return cell.Value;
        }
    }

    private sealed class NativeAddressableGrid(
        MutableRow row,
        IReadOnlyList<string> columnNames,
        bool isDisplayOnly = false)
        : ReadOnlyGrid("OrdersGrid", [row]), IAddressableGridControl, IGridColumnMetadataControl
    {
        public IReadOnlyList<string> ColumnNames { get; } = columnNames;

        public GridCellAddress? LastAddress { get; private set; }

        public int TransientNotFoundResolutions { get; set; }

        public int ResolveRowCallCount { get; private set; }

        public Func<GridCellValueSnapshot>? ReadCellOverride { get; set; }

        public GridRowResolution ResolveRow(GridRowSelector selector, int timeoutMs)
        {
            ResolveRowCallCount++;
            if (TransientNotFoundResolutions > 0)
            {
                TransientNotFoundResolutions--;
                return GridRowResolution.NotFound("native row is loading");
            }

            return selector.Conditions.Count == 1
                && string.Equals(selector.Conditions[0].ColumnName, ColumnNames[0], StringComparison.Ordinal)
                && string.Equals(selector.Conditions[0].Value, row.Cells[0].Value, StringComparison.Ordinal)
                    ? GridRowResolution.Unique("native stable address")
                    : GridRowResolution.NotFound("native stable address");
        }

        public GridCellValueSnapshot ReadCell(GridCellAddress address, int timeoutMs)
        {
            LastAddress = address;
            var resolution = ResolveRow(address.Row, timeoutMs);
            if (resolution.State != GridRowResolutionState.Unique)
            {
                throw new InvalidOperationException("Grid row selector matched 0 rows.");
            }

            if (!TryGetColumnIndex(address.ColumnName, out var columnIndex))
            {
                throw new InvalidOperationException("Column was not found.");
            }

            if (ReadCellOverride is { } readCell)
            {
                return readCell();
            }

            var value = row.Cells[columnIndex].Value;
            return new GridCellValueSnapshot(value, value, GridCellValueKind.Text)
            {
                ValueSource = row.ValueSource,
                IsDisplayOnly = isDisplayOnly
            };
        }

        public bool TryGetColumnIndex(string columnName, out int columnIndex)
        {
            for (var index = 0; index < ColumnNames.Count; index++)
            {
                if (string.Equals(ColumnNames[index], columnName, StringComparison.Ordinal))
                {
                    columnIndex = index;
                    return true;
                }
            }

            columnIndex = -1;
            return false;
        }

        public string CopyCell(GridCellAddress address, int timeoutMs)
        {
            return ReadCell(address, timeoutMs).DisplayText ?? string.Empty;
        }

        public void EditCell(GridCellAddress address, GridCellValueEditRequest request, int timeoutMs)
        {
            throw new NotSupportedException();
        }

        public void OpenRow(GridRowSelector selector, int timeoutMs)
        {
            throw new NotSupportedException();
        }
    }

    private sealed record NativeStatus(string Name);

    private sealed record NativeProjection(NativeStatus? Status, decimal Amount);

    private sealed record MutableRow : IGridRowControl
    {
        public MutableRow(params string[] values)
        {
            Cells = values
            .Select(static value => (IGridCellControl)new MutableCell(value))
            .ToArray();
        }

        public IReadOnlyList<IGridCellControl> Cells { get; init; }

        public object? ValueSource { get; init; }
    }

    private sealed class MutableCell(string value) : IGridCellControl, IGridCellValueControl
    {
        public string Value { get; set; } = value;

        public GridCellValueSnapshot? SemanticSnapshot { get; set; }

        public GridCellValueSnapshot ValueSnapshot => SemanticSnapshot ?? new GridCellValueSnapshot(Value, Value);
    }

    private sealed record DisplayCell(string Value) : IGridCellControl;
}
