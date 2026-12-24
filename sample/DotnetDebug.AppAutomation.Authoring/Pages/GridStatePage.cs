using AppAutomation.Abstractions;
using TUnit.Assertions;

namespace DotnetDebug.AppAutomation.Authoring.Pages;

[UiControl("Table", UiControlType.Grid, "PresentationGrid", FallbackToName = false)]
[UiControl("OtherTable", UiControlType.Grid, "ComparisonGrid", FallbackToName = false)]
[UiControl("SaveButton", UiControlType.Button, "StateSave")]
[UiControl("Editor", UiControlType.TextBox, "StateInput")]
[UiControl("Panel", UiControlType.AutomationElement, "StatePanel")]
[UiControl("Composite", UiControlType.ComboBox, "LogicalEditor")]
[UiControl("More", UiControlType.Button, "StateMore")]
[UiControl("Unknown", UiControlType.Button, "StateSvae", FallbackToName = false)]
[UiControl("Audit", UiControlType.Label, "StateAudit")]
[UiControl("SwitchPanel", UiControlType.Button, "SwitchPanel")]
[UiControl("ToggleUnit", UiControlType.Button, "ToggleUnit")]
[UiControl("ToggleUnitInGrid", UiControlType.Button, "ToggleUnitInGrid")]
[UiControl("ToggleVolume", UiControlType.Button, "ToggleVolume")]
[UiControl("MoveVolume", UiControlType.Button, "MoveVolume")]
[UiControl("ScrollEnd", UiControlType.Button, "ScrollEnd")]
[UiControl("EmptyTable", UiControlType.Button, "EmptyTable")]
[UiControl("DisableTable", UiControlType.Button, "DisableTable")]
[UiControl("LockTable", UiControlType.Button, "LockTable")]
[UiControl("ReverseRows", UiControlType.Button, "ReverseRows")]
[UiControl("CloneRows", UiControlType.Button, "CloneRows")]
[UiControl("DuplicateFirstRow", UiControlType.Button, "DuplicateFirstRow")]
[UiControl("StaleState", UiControlType.Button, "StaleState")]
[UiControl("PendingState", UiControlType.Button, "PendingState")]
[UiControl("ConflictState", UiControlType.Button, "ConflictState")]
[UiControl("ReadyState", UiControlType.Button, "ReadyState")]
[UiControl("DuplicateInput", UiControlType.Button, "DuplicateInput")]
[UiControl("DetachState", UiControlType.Button, "DetachState")]
[UiControl("Card", UiControlType.TabItem, "StateCard", FallbackToName = false)]
[UiControl("CloseCard", UiControlType.Button, "CloseCard")]
public sealed partial class GridStatePage(IUiControlResolver resolver) : UiPage(resolver)
{
    public static GridStatePage CreateOnElement(IUiControlResolver resolver, GridAutomationCatalog catalog) =>
        new(new SaveScope(resolver.WithGridAutomation(catalog)
            .WithElementStateSource("StateScope", nameof(Table), nameof(OtherTable), nameof(SaveButton),
                nameof(Editor), nameof(Panel), nameof(Card), nameof(Unknown))));

    private sealed class SaveScope(IUiControlResolver inner) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities => inner.Capabilities;
        public T Resolve<T>(UiControlDefinition definition) where T : class =>
            inner.Resolve<T>(definition.PropertyName == nameof(SaveButton)
                ? definition with { Scope = new("StateScope", FallbackToName: true) } : definition);
    }

    public async Task VerifyElementState()
    {
        this.WaitUntilIsVisible(p => p.Editor, true);
        await Assert.That(() => this.ReadIsVisible(p => p.SaveButton))
            .Throws<UiOperationException>().WithMessageContaining("Ambiguous");
        await Assert.That(() => this.WaitUntilIsVisible(p => p.SaveButton, false))
            .Throws<UiOperationException>().WithMessageContaining("Ambiguous");
        await StillPresent(() => this.WaitUntilExists(p => p.Card, false, 1200)); // Inactive, but not closed.
        this.ClickButton(p => p.CloseCard);
        this.WaitUntilExists(p => p.Card, false);
        this.WaitUntilIsVisible(p => p.SaveButton, false);
        this.ClickButton(p => p.SwitchPanel);
        this.WaitUntilIsVisible(p => p.Panel, false);
        this.WaitUntilIsVisible(p => p.Editor, false);
        await StillPresent(() => this.WaitUntilExists(p => p.Editor, false, 1200));
        this.ClickButton(p => p.SwitchPanel);
        this.WaitUntilIsVisible(p => p.Editor, true);

        var row = GridRowSelector.ByCell("Code", "A").AndCell("Area", "west");
        await Assert.That(this.ReadIsReadOnly(p => p.Table, row, "Volume")).IsTrue();
        await Assert.That(this.ReadIsReadOnly(p => p.Table, row, "Unit")).IsFalse();
        await Assert.That(Audit.Text).Contains("edits=0/0/0/0;");
        this.ClickButton(p => p.ToggleUnit);
        this.WaitUntilIsVisible(p => p.Table, "Unit", false);
        this.ClickButton(p => p.ToggleUnit);
        this.WaitUntilIsVisible(p => p.Table, "Unit", true);
        this.ClickButton(p => p.ToggleUnitInGrid);
        this.WaitUntilIsVisible(p => p.Table, "Unit", false);
        await Assert.That(this.ReadIsVisible(p => p.Table, "Unit")).IsFalse();
        await Assert.That(this.ReadIsVisible(p => p.OtherTable, "Unit")).IsTrue();
        await Assert.That(this.ReadIsVisible(p => p.Table, "Volume")).IsTrue();
        this.ClickButton(p => p.ToggleUnitInGrid);
        this.WaitUntilIsVisible(p => p.Table, "Unit", true);
        this.ClickButton(p => p.PendingState);
        await Assert.That(() => this.ReadIsVisible(p => p.SaveButton))
            .Throws<UiOperationException>().WithMessageContaining("pending");
        this.ClickButton(p => p.ReadyState);
        this.WaitUntilIsVisible(p => p.SaveButton, false);
        await Assert.That(() => this.ReadIsVisible(p => p.Unknown)).Throws<UiOperationException>();
        await Assert.That(Audit.Text).Contains("edits=0/0/0/0;");
        // The same column checks as the original publisher, including the loaded empty table.
        await VerifyColumns();
    }

    public static GridStatePage Create(IUiControlResolver resolver, GridAutomationCatalog catalog) =>
        new(resolver.WithGridAutomation(catalog)
            .WithSingleSelect(nameof(Composite), SingleSelectParts.ByAutomationIds("StatePanel", "ClosedList"))
            .WithStateSource("StateScope", "StateStatus",
                nameof(Table), nameof(OtherTable), nameof(SaveButton), nameof(Editor), nameof(Panel),
                nameof(Composite), nameof(More), nameof(Unknown)));

    // Same calls as RecorderStateAssertionExportTests.SaveAndRestoreEmitOnlyTheRequestedObservations.
    private static async Task VerifyExport(GridStatePage Page)
    {
        Page.WaitUntilIsVisible(static page => page.SaveButton, false);
        await Assert.That(Page.ReadIsVisible(static page => page.Editor)).IsTrue();
        Page.WaitUntilIsVisible(static page => page.Panel, true);
        Page.WaitUntilIsVisible(static page => page.Table, "Volume", true);
        await Assert.That(Page.ReadIsVisible(static page => page.OtherTable, "Volume")).IsFalse();
        await Assert.That(Page.ReadIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "east").AndCell("Code", "A"), "Unit")).IsTrue();
        Page.WaitUntilIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "east").AndCell("Code", "A"), "Volume", false);
        await Assert.That(Page.ReadIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "west").AndCell("Code", "A"), "Unit")).IsFalse();
        Page.WaitUntilIsReadOnly(static page => page.Table, GridRowSelector.ByCell("Area", "west").AndCell("Code", "A"), "Volume", true);
    }

    private ILabelControl WrongType => Resolve<ILabelControl>(new(nameof(WrongType), UiControlType.Label, "StateInput"));
    private IButtonControl MissingScope => Resolve<IButtonControl>(new(nameof(MissingScope), UiControlType.Button, "StateSave")
        { Scope = new("DetachedHost", FallbackToName: false) });

    private static async Task StillPresent(Action wait)
    {
        var failure = Assert.Throws<UiOperationException>(wait);
        await Assert.That(failure.FailureContext.LastObservedValue).IsEqualTo("present");
        await Assert.That(failure.InnerException is TimeoutException).IsTrue();
    }

    public async Task VerifyExistence()
    {
        var mismatch = Assert.Throws<UiOperationException>(() => this.WaitUntilExists(p => p.WrongType, false));
        await Assert.That(mismatch.Message).Contains("Expected Label");
        var unavailable = Assert.Throws<UiOperationException>(() => this.WaitUntilExists(p => p.MissingScope, false, 1200));
        await Assert.That(unavailable.FailureContext.LastObservedValue).Contains("DetachedHost");
        await StillPresent(() => this.WaitUntilExists(p => p.SaveButton, false, 1200)); // hidden
        await StillPresent(() => this.WaitUntilExists(p => p.More, false, 1200)); // outside the viewport
        this.ClickButton(p => p.SwitchPanel);
        this.WaitUntilIsVisible(p => p.SaveButton, true);
        this.WaitUntilIsEnabled(p => p.SaveButton, false);
        await StillPresent(() => this.WaitUntilExists(p => p.SaveButton, false, 1200)); // disabled
        await StillPresent(() => this.WaitUntilExists(p => p.Editor, false, 1200)); // parent hidden
        this.ClickButton(p => p.SwitchPanel);
        this.WaitUntilIsVisible(p => p.Editor, true);
        this.ClickButton(p => p.DuplicateInput);
        var duplicate = Assert.Throws<UiOperationException>(() => this.WaitUntilExists(p => p.Editor, false));
        await Assert.That(duplicate.Message).Contains("Ambiguous");
    }

    public async Task VerifyElements()
    {
        await Assert.That(this.ReadIsVisible(static page => page.Composite)).IsTrue();
        await Assert.That(this.ReadIsVisible(static page => page.More)).IsTrue();
        this.WaitUntilExists(static page => page.Editor);
        await Assert.That(Editor.IsReadOnly).IsFalse();

        this.ClickButton(static page => page.SwitchPanel);
        this.WaitUntilIsVisible(static page => page.SaveButton, true);
        this.WaitUntilIsEnabled(static page => page.SaveButton, false);
        this.WaitUntilIsVisible(static page => page.Editor, false);
        this.WaitUntilIsVisible(static page => page.Composite, false);
        await Assert.That(this.ReadIsVisible(static page => page.Panel)).IsFalse();
        this.ClickButton(static page => page.SwitchPanel);
        this.WaitUntilIsVisible(static page => page.Panel, true);
        this.WaitUntilIsVisible(static page => page.Editor, true);
        await Assert.That(this.ReadIsVisible(static page => page.SaveButton)).IsFalse();
    }

    public async Task VerifyColumns()
    {
        var before = Audit.Text;
        this.WaitUntilIsVisible(static page => page.Table, "Volume", true);
        await Assert.That(this.ReadIsVisible(static page => page.OtherTable, "Volume")).IsFalse();
        await Assert.That(this.ReadIsVisible(static page => page.Table, "Unit")).IsTrue();
        await Assert.That(Audit.Text).IsEqualTo(before);

        this.ClickButton(static page => page.MoveVolume);
        this.ClickButton(static page => page.ToggleUnit);
        this.WaitUntilIsVisible(static page => page.Table, "Unit", false);
        await Assert.That(this.ReadIsVisible(static page => page.OtherTable, "Unit")).IsTrue();
        await Assert.That(this.ReadIsVisible(static page => page.Table, "Volume")).IsTrue();
        this.ClickButton(static page => page.ToggleVolume);
        this.WaitUntilIsVisible(static page => page.Table, "Volume", false);
        this.ClickButton(static page => page.ToggleUnit);
        this.ClickButton(static page => page.EmptyTable);
        this.WaitUntilIsVisible(static page => page.Table, "Unit", true);
        await Assert.That(this.ReadIsVisible(static page => page.Table, "Volume")).IsFalse();
        this.ClickButton(static page => page.ToggleVolume);
        this.WaitUntilIsVisible(static page => page.Table, "Volume", true);
    }

    public async Task VerifyRemovedColumn()
    {
        this.ClickButton(p => p.ToggleUnit);
        this.WaitUntilIsVisible(p => p.Table, "Unit", false);
        await Assert.That(this.ReadIsVisible(p => p.Table, "Unit")).IsFalse();
        this.ClickButton(p => p.ToggleUnit);
        this.WaitUntilIsVisible(p => p.Table, "Unit", true);

        // Remove a visible column, not one whose IsVisible flag is already false.
        this.ClickButton(p => p.ToggleUnitInGrid);
        await Assert.That(this.ReadIsVisible(p => p.Table, "Unit")).IsFalse();
        this.WaitUntilIsVisible(p => p.Table, "Unit", false);
        await Assert.That(this.ReadIsVisible(p => p.Table, "Volume")).IsTrue();
        await Assert.That(this.ReadIsVisible(p => p.OtherTable, "Unit")).IsTrue();

        this.ClickButton(p => p.StaleState);
        await Assert.That(() => this.ReadIsVisible(p => p.Table, "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("stale");
        this.ClickButton(p => p.PendingState);
        await Assert.That(() => this.ReadIsVisible(p => p.Table, "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("pending");
        this.ClickButton(p => p.ReadyState);
        this.ClickButton(p => p.ToggleUnitInGrid);
        this.WaitUntilIsVisible(p => p.Table, "Unit", true);
        await Assert.That(this.ReadIsVisible(p => p.Table, "Unit")).IsTrue();
    }

    public async Task VerifyCells()
    {
        var east = GridRowSelector.ByCell("Area", "east").AndCell("Code", "B");
        var west = GridRowSelector.ByCell("Code", "B").AndCell("Area", "west");
        var initial = Audit.Text;
        await VerifyExport(this);
        await Assert.That(Audit.Text).IsEqualTo(initial);
        await CheckView();
        this.ClickButton(static page => page.ScrollEnd);
        this.WaitUntilTextContains(static page => page.Audit, "scrolled=True");
        await Assert.That(this.ReadIsVisible(static page => page.Table, "Volume")).IsTrue();
        await CheckView();
        this.ClickButton(static page => page.ReverseRows);
        this.WaitUntilTextContains(static page => page.Audit, "rows=west/B:kg/17");
        await CheckView();
        this.ClickButton(static page => page.DisableTable);
        this.WaitUntilIsReadOnly(static page => page.Table, east, "Unit", false);
        this.ClickButton(static page => page.LockTable);
        this.WaitUntilIsReadOnly(static page => page.Table, east, "Unit", true);
        await Assert.That(Audit.Text).Contains("edits=0/0/0/0;");

        async Task CheckView()
        {
            var before = Audit.Text;
            await Assert.That(before).Contains("edits=0/0/0/0;");
            await Assert.That(this.ReadIsReadOnly(static page => page.Table, east, "Unit")).IsFalse();
            await Assert.That(this.ReadIsReadOnly(static page => page.Table, east, "Volume")).IsTrue();
            await Assert.That(this.ReadIsReadOnly(static page => page.Table, west, "Unit")).IsTrue();
            await Assert.That(this.ReadIsReadOnly(static page => page.Table, west, "Volume")).IsFalse();
            await Assert.That(Audit.Text).IsEqualTo(before);
        }
    }

    public async Task VerifyBoundObjectKey()
    {
        var row = GridRowKeyReader.CaptureFirst(Table);
        this.WaitUntilIsReadOnly(static page => page.Table, row, "Unit", true);
        this.ClickButton(static page => page.ReverseRows);
        await Assert.That(this.ReadIsReadOnly(static page => page.Table, row, "Volume")).IsFalse();
        this.ClickButton(static page => page.CloneRows);
        await Assert.That(() => this.ReadIsReadOnly(static page => page.Table, row, "Volume"))
            .Throws<UiOperationException>().WithMessageContaining("not present");
        var replacement = GridRowKeyReader.CaptureFirst(Table);
        await Assert.That(this.ReadIsReadOnly(static page => page.Table, replacement, "Unit")).IsTrue();
        await Assert.That(Audit.Text).Contains("edits=0/0/0/0;");
    }

    public async Task VerifyInvalidState()
    {
        var wrongType = new GridStatePage(Resolver.WithButtonProxy(nameof(SaveButton), "StateInput"));
        await Assert.That(() => wrongType.ReadIsVisible(static page => page.SaveButton))
            .Throws<UiOperationException>().WithMessageContaining("Expected Button");
        var partial = GridRowSelector.ByCell("Area", "east");
        var row = partial.AndCell("Code", "A");
        await Assert.That(() => this.ReadIsVisible(static page => page.Unknown))
            .Throws<UiOperationException>().WithMessageContaining("Unknown");
        await Assert.That(() => this.ReadIsVisible(static page => page.Table, "Volum"))
            .Throws<UiOperationException>().WithMessageContaining("Volum");
        await Assert.That(() => this.ReadIsReadOnly(static page => page.Table, partial, "Volume"))
            .Throws<UiOperationException>().WithMessageContaining("identity");
        await Assert.That(() => this.ReadIsReadOnly(static page => page.Table, partial.AndCell("Code", "X"), "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("not present");
        this.ClickButton(static page => page.DuplicateFirstRow);
        foreach (var expected in new[] { false, true })
            await Assert.That(() => this.WaitUntilIsReadOnly(static page => page.Table, row, "Unit", expected))
                .Throws<UiOperationException>().WithMessageContaining("ambiguous");
        this.ClickButton(static page => page.StaleState);
        await Assert.That(() => this.ReadIsVisible(static page => page.Table, "Unit"))
            .Throws<UiOperationException>().WithMessageContaining("stale");
        this.ClickButton(static page => page.PendingState);
        await Assert.That(() => this.ReadIsVisible(static page => page.SaveButton))
            .Throws<UiOperationException>().WithMessageContaining("pending");
        this.ClickButton(static page => page.ReadyState);
        this.WaitUntilIsVisible(static page => page.SaveButton, false);
        this.ClickButton(static page => page.ConflictState);
        await Assert.That(() => this.ReadIsVisible(static page => page.Editor))
            .Throws<UiOperationException>().WithMessageContaining("conflict");
        this.ClickButton(static page => page.ReadyState);
        this.ClickButton(static page => page.DuplicateInput);
        await Assert.That(() => this.ReadIsVisible(static page => page.Editor))
            .Throws<UiOperationException>().WithMessageContaining("Ambiguous");
        this.ClickButton(static page => page.DetachState);
        await Assert.That(() => this.ReadIsVisible(static page => page.SaveButton))
            .Throws<UiOperationException>().WithMessageContaining("StateStatus");
        await Assert.That(Audit.Text).Contains("edits=0/0/0/0;");
    }
}
