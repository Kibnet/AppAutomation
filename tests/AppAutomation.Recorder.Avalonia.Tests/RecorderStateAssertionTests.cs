using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia.UI;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TUnit.Assertions;
using TUnit.Core;
using static AppAutomation.Recorder.Avalonia.Tests.RecorderGroupedGridTests;

namespace AppAutomation.Recorder.Avalonia.Tests;

[NotInParallel]
public sealed class RecorderStateAssertionTests
{
    [Test]
    public Task CheckOffersExistsIndependentlyOfAReadableValue() => OnUI(async () =>
    {
        var target = new StackPanel();
        AutomationProperties.SetAutomationId(target, "StatusPanel");
        var root = new StackPanel { Children = { target } };
        using var session = CreateSession(root);
        var overlay = Attach(session);
        var selection = Select(session, target);
        var menu = overlay.CreateCheckMenuForTesting(selection);
        await Assert.That(menu.Items.OfType<MenuItem>()
            .Count(item => Equals(item.Header, "Exists…") && item.IsEnabled)).IsEqualTo(1);
        await Assert.That(session.StepCount).IsEqualTo(0);
        var wait = selection with { StateCheck = selection.ExistsCheck };
        var check = overlay.CreateStateAssertionEditorForTesting(wait);
        await Assert.That(Find<ComboBox>(check, "RecorderStateExpectedValue").SelectedItem is true).IsTrue();
        await Assert.That(check.GetLogicalDescendants().OfType<CheckBox>().Any()).IsFalse();
        Click(check, "RecorderStateCancel");
        await Assert.That(session.StepCount).IsEqualTo(0);

        check = overlay.CreateStateAssertionEditorForTesting(wait);
        Find<ComboBox>(check, "RecorderStateExpectedValue").SelectedItem = false;
        root.Children.Clear();
        Click(check, "RecorderStateAdd");
        const string expected = "Page.WaitUntilExists(static page => page.StatusPanel, false);";
        await Assert.That(session.ExportPreview()).IsEqualTo(expected);
        var id = session.StepJournal.Single().StepId;
        await Assert.That(session.RetryStepValidation(id)).IsTrue();
        await Assert.That(session.StepJournal.Single().CanPersist).IsTrue();
        var editor = OpenEditor(overlay, id);
        await Assert.That(Find<ComboBox>(editor, "RecorderStateExpectedValue").SelectedItem is false).IsTrue();
        Find<ComboBox>(editor, "RecorderStateExpectedValue").SelectedItem = true;
        Click(editor, "RecorderStepEditCancel");
        await Assert.That(session.ExportPreview()).IsEqualTo(expected);
        editor = OpenEditor(overlay, id);
        Find<ComboBox>(editor, "RecorderStateExpectedValue").SelectedItem = true;
        Click(editor, "RecorderStepEditApply");
        await Assert.That(session.StepJournal.Single().StepId).IsEqualTo(id);
        await Assert.That(session.ExportPreview()).IsEqualTo("Page.WaitUntilExists(static page => page.StatusPanel);");

        var duplicate = new StackPanel();
        AutomationProperties.SetAutomationId(duplicate, "StatusPanel");
        root.Children.Add(target);
        root.Children.Add(duplicate);
        session.RetryStepValidation(id);
        await Assert.That(session.StepJournal.Single().CanPersist).IsFalse();
    });

    [Test]
    public Task ExistsTargetsTheWholeNotificationAndTrueIsTheDefaultForEveryNewCheck() => OnUI(async () =>
    {
        var target = new Label { Content = "Complete" };
        var notification = new Border { Child = target };
        AutomationProperties.SetAutomationId(notification, "Toast");
        AutomationProperties.SetAutomationId(target, "Message");
        var root = new StackPanel { Children = { notification } };
        var options = new AppAutomationRecorderOptions { ShowOverlay = false };
        options.NotificationHints.Add(new RecorderNotificationHint("Toast", NotificationControlParts.ByAutomationIds("Message")));
        using var session = new RecorderSession(RecorderTestWindow.CreateStub(), options,
            validationRootProvider: () => root, attachWindowHandlers: false);
        session.Start();
        var overlay = Attach(session);
        foreach (var expected in new[] { false, true })
        {
            var selection = Select(session, target);
            await Assert.That(selection.ExistsCheck?.Prototype.Control.ControlType).IsEqualTo(UiControlType.Notification);
            var editor = overlay.CreateStateAssertionEditorForTesting(selection with { StateCheck = selection.ExistsCheck });
            var field = Find<ComboBox>(editor, "RecorderStateExpectedValue");
            await Assert.That(field.SelectedItem is true).IsTrue();
            if (!expected) field.SelectedItem = false;
            Click(editor, "RecorderStateAdd");
        }
        var first = session.StepJournal.First().StepId;
        await Assert.That(session.MoveStepToIndex(first, 1)).IsTrue();
        await Assert.That(session.StepJournal.Last().StepId).IsEqualTo(first);
        root.Children.Clear();
        await Assert.That(session.RetryStepValidation(first)).IsTrue();
        await Assert.That(session.StepJournal.Last().CanPersist).IsTrue();
        await Assert.That(session.ExportPreview()).IsEqualTo(
            "Page.WaitUntilExists(static page => page.Toast);" + Environment.NewLine +
            "Page.WaitUntilExists(static page => page.Toast, false);");
    });

    [Test]
    public Task CheckOffersVisibilityForPanelWithoutTextAndDisabledButton() => OnUI(async () =>
    {
        var button = new Button { IsEnabled = false };
        var panel = new StackPanel { Children = { button } };
        AutomationProperties.SetAutomationId(button, "SaveButton");
        AutomationProperties.SetAutomationId(panel, "DetailsPanel");
        using var session = CreateSession(panel);
        var overlay = Attach(session);

        foreach (var target in new Control[] { panel, button })
        {
            var selection = Select(session, target);
            var menu = overlay.CreateCheckMenuForTesting(selection).Items.OfType<MenuItem>().ToArray();
            await Assert.That(menu.Any(item => Equals(item.Header, "Enable…") && item.IsEnabled)).IsTrue();
            await Assert.That(menu.Any(item => Equals(item.Header, "Exists…") && item.IsEnabled)).IsTrue();
            await Assert.That(menu.Any(item => Equals(item.Header, "Visible…") && item.IsEnabled)).IsTrue();
            Click(overlay.CreateStateAssertionEditorForTesting(selection), "RecorderStateAdd");
        }

        await Assert.That(session.StepCount).IsEqualTo(2);
        await Assert.That(session.ExportPreview()).Contains("Page.ReadIsVisible(static page => page.DetailsPanel)");
        await Assert.That(session.ExportPreview()).Contains("Page.ReadIsVisible(static page => page.SaveButton)");
    });

    [Test]
    public Task DecorativeLabelDoesNotInheritVisibilityAndDuplicateLocatorIsNotAValidTarget() => OnUI(async () =>
    {
        var decoration = new TextBlock { Text = "Caption" };
        var first = new Button();
        var second = new Button();
        var checkbox = new CheckBox();
        var slider = new Slider();
        var panel = new StackPanel { Children = { decoration, first, second, checkbox, slider } };
        AutomationProperties.SetAutomationId(panel, "ParentPanel");
        AutomationProperties.SetAutomationId(first, "Repeated");
        AutomationProperties.SetAutomationId(second, "Repeated");
        using var session = CreateSession(panel);
        foreach (var child in new Control[] { decoration, checkbox, slider })
        {
            var unnamed = Select(session, child);
            await Assert.That(unnamed.ExistsCheck).IsNull();
            await Assert.That(unnamed.StateCheck).IsNull();
            await Assert.That(unnamed.StateCheckError).Contains("control itself");
        }
        var duplicate = Select(session, first);
        await Assert.That(duplicate.ExistsCheck).IsNull();
        await Assert.That(duplicate.StateCheck).IsNull();
        await Assert.That(duplicate.StateCheckError).Contains("ambiguous");
    });

    [Test]
    public Task CheckKeepsTheTabAsOwnerOfItsNamedHeader() => OnUI(async () =>
    {
        var header = new Label { Content = "Orders" };
        var tab = new TabItem { Header = header, Content = new StackPanel() };
        AutomationProperties.SetAutomationId(header, "OrdersCaption");
        AutomationProperties.SetAutomationId(tab, "OrdersTab");
        using var session = CreateSession(tab);
        var selection = Select(session, header);
        await Assert.That(selection.ValueSnapshot?.Prototype.ValueAccessorKind).IsEqualTo(RecorderValueAccessorKind.IsSelected);
        await Assert.That(selection.ExistsCheck?.Prototype.Control.LocatorValue).IsEqualTo("OrdersTab");
    });

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public Task VisibilityKeepsTheNamedPanelInsideAnInteractiveOwner(bool useTab) => OnUI(async () =>
    {
        var panel = new StackPanel();
        AutomationProperties.SetAutomationId(panel, "NestedPanel");
        Control owner = useTab
            ? new TabControl { Items = { new TabItem { Header = "Tab", Content = panel } } }
            : new ListBox { Items = { panel } };
        AutomationProperties.SetAutomationId(owner, "OuterOwner");
        Arrange(owner);
        using var session = CreateSession(owner);
        var overlay = Attach(session);
        var selection = Select(session, panel);
        await Assert.That(selection.StateCheck?.Prototype.Control.LocatorValue)
            .IsEqualTo("NestedPanel").Because(selection.StateCheckError ?? string.Empty);
        Click(overlay.CreateStateAssertionEditorForTesting(selection), "RecorderStateAdd");
        await Assert.That(session.ExportPreview()).Contains("Page.ReadIsVisible(static page => page.NestedPanel)");
    });

    [Test]
    public Task StateCheckShowsAnErrorIfItsControlWasRemovedBeforeAdd() => OnUI(async () =>
    {
        var button = new Button();
        AutomationProperties.SetAutomationId(button, "RemovedButton");
        var panel = new StackPanel { Children = { button } };
        using var session = CreateSession(panel);
        var check = Attach(session).CreateStateAssertionEditorForTesting(Select(session, button));
        panel.Children.Clear();
        Click(check, "RecorderStateAdd");
        await Assert.That(session.StepCount).IsEqualTo(0);
        await Assert.That(Find<TextBlock>(check, "RecorderStateValidation").Text).Contains("RemovedButton");
    });

    [Test]
    public Task FilterWithoutReadableSelectionChecksRegisteredRootInsteadOfTheInnerField() => OnUI(async () =>
    {
        var input = new TextBox { Text = "uncommitted search" };
        var filter = new Border { Child = input };
        AutomationProperties.SetAutomationId(input, "StatusFilterInput");
        AutomationProperties.SetAutomationId(filter, "StatusFilter");
        var options = new AppAutomationRecorderOptions { ShowOverlay = false };
        options.ComboBoxFilterHints.Add(new RecorderComboBoxFilterHint("StatusFilter",
            ComboBoxFilterParts.ByAutomationIds("StatusFilter", "StatusFilterOpen", "StatusFilterResults")));
        using var session = new RecorderSession(RecorderTestWindow.CreateStub(), options,
            validationRootProvider: () => filter, attachWindowHandlers: false);
        session.Start();
        var selection = Select(session, input);
        await Assert.That(selection.ValueSnapshot).IsNull();
        var editor = Attach(session).CreateStateAssertionEditorForTesting(selection);
        Click(editor, "RecorderStateAdd");
        await Assert.That(session.ExportPreview()).IsEqualTo(
            "await Assert.That(Page.ReadIsVisible(static page => page.StatusFilter)).IsEqualTo(true);");
    });

    [Test]
    public Task VisibilityCanBeEditedAfterHidingAndCancelDoesNotRecordOrChangeTheControl() => OnUI(async () =>
    {
        var target = new TextBox { Text = "not part of the assertion" };
        AutomationProperties.SetAutomationId(target, "Editor");
        var root = new StackPanel { Children = { target } };
        using var session = CreateSession(root);
        var overlay = Attach(session);
        var selection = Select(session, target);
        var check = overlay.CreateStateAssertionEditorForTesting(selection);
        await Assert.That(Find<ComboBox>(check, "RecorderStateExpectedValue").SelectedItem is true).IsTrue();
        await Assert.That(Find<CheckBox>(check, "RecorderStateWaitUntil").IsChecked is false).IsTrue();
        Click(check, "RecorderStateCancel");
        await Assert.That(session.StepCount).IsEqualTo(0);

        check = overlay.CreateStateAssertionEditorForTesting(Select(session, target));
        Click(check, "RecorderStateAdd");
        var initial = session.ExportPreview();
        await Assert.That(initial).IsEqualTo("await Assert.That(Page.ReadIsVisible(static page => page.Editor)).IsEqualTo(true);");
        target.IsVisible = false;
        var editor = OpenEditor(overlay, session.StepJournal.Single().StepId);
        Find<ComboBox>(editor, "RecorderStateExpectedValue").SelectedItem = false;
        Click(editor, "RecorderStepEditCancel");
        await Assert.That(session.ExportPreview()).IsEqualTo(initial);
        editor = OpenEditor(overlay, session.StepJournal.Single().StepId);
        Find<ComboBox>(editor, "RecorderStateExpectedValue").SelectedItem = false;
        Find<CheckBox>(editor, "RecorderStateWaitUntil").IsChecked = true;
        const string expected = "Page.WaitUntilIsVisible(static page => page.Editor, false);";
        await Assert.That(Find<TextBlock>(editor, "RecorderStepEditCodePreview").Text).IsEqualTo(expected);
        Click(editor, "RecorderStepEditApply");
        await Assert.That(session.ExportPreview()).IsEqualTo(expected);
        await Assert.That(session.StepJournal.Single().StatusMessage).Contains("Wait until Editor · IsVisible = False");
        await Assert.That(session.RetryStepValidation(session.StepJournal.Single().StepId)).IsTrue();
        await Assert.That(target.Text).IsEqualTo("not part of the assertion");
        await Assert.That(target.IsVisible).IsFalse();
    });

    [Test]
    public Task HeaderUsesTheSelectedLogicalColumnWithoutSortingOrDependingOnTheCaption() => OnUI(async () =>
    {
        var grid = new GridHost
        {
            Columns = [new("Planned", "План"), new("Actual", "План"), new("Volume", "План")]
        };
        AutomationProperties.SetAutomationId(grid, "LiveGrid");
        foreach (var column in grid.Columns)
            grid.Children.Add(new ColumnHeader { Column = column, Child = new TextBlock { Text = column.Header } });
        Arrange(grid);
        var definition = GridAutomationDefinition.ByAutomationIds("Table", "LiveGrid", "LiveGrid")
            .WithColumns(GridColumnDefinition.Auto("Planned"), GridColumnDefinition.Map("Volume").FromField("Actual"));
        using var session = CreateSession(grid, definition);
        var overlay = Attach(session);
        var selected = Select(session, ((ColumnHeader)grid.Children[1]).Child!);
        await Assert.That(selected.StateCheck).IsNotNull().Because(selected.StateCheckError ?? selected.ValueDescriptionError ?? string.Empty);
        var menu = overlay.CreateCheckMenuForTesting(selected);
        await Assert.That(menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Visible…"))).IsTrue();
        var check = overlay.CreateStateAssertionEditorForTesting(selected);
        await Assert.That(Find<TextBlock>(check, "RecorderStateAddress").Text).IsEqualTo("Table · Volume");
        await Assert.That(session.StepCount).IsEqualTo(0);
        Click(check, "RecorderStateAdd");
        await Assert.That(session.ExportPreview()).IsEqualTo(
            """await Assert.That(Page.ReadIsVisible(static page => page.Table, "Volume")).IsEqualTo(true);""");
        grid.Children[1].IsVisible = false;
        var edit = OpenEditor(overlay, session.StepJournal.Single().StepId);
        Find<ComboBox>(edit, "RecorderStateExpectedValue").SelectedItem = false;
        Find<CheckBox>(edit, "RecorderStateWaitUntil").IsChecked = true;
        Click(edit, "RecorderStepEditApply");
        await Assert.That(session.ExportPreview()).IsEqualTo(
            """Page.WaitUntilIsVisible(static page => page.Table, "Volume", false);""");

        // A different physical field happens to have the configured logical name.
        var unmapped = Select(session, ((ColumnHeader)grid.Children[2]).Child!);
        await Assert.That(unmapped.StateCheck).IsNull();
        await Assert.That(unmapped.StateCheckError).Contains("source field");

        grid.Children.Clear();
        grid.Columns = [new("Actual", "Unique caption")];
        var caption = new TextBlock { Text = "Unique caption" };
        grid.Children.Add(new CaptionOnlyColumnHeader { Child = caption });
        Arrange(grid);
        var captionOnly = Select(session, caption);
        await Assert.That(captionOnly.ValueSnapshot?.Prototype.GridHeader).IsEqualTo(GridHeaderSelector.Column("Volume"));
        await Assert.That(captionOnly.StateCheck).IsNull();
        await Assert.That(captionOnly.StateCheckError).Contains("source field");
    });

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public Task CellRequiresEveryKeyAndKeepsItsAddressThroughEditAndRestore(bool emptyNumber) => OnUI(async () =>
    {
        var selected = new StateRow("west", "A", emptyNumber ? null : 12);
        var other = new StateRow("east", "A", 12);
        var input = new TextBox
        {
            Text = emptyNumber ? "" : "12",
            IsReadOnly = true,
            DataContext = new StateCell(selected, new Column("Amount", "Amount"), selected.Amount)
        };
        var grid = new StateGrid
        {
            ItemsSource = [other, selected, new StateRow("west", "A", 55)],
            CollectionView = [selected, other],
            Children = { new Border { DataContext = selected, Child = input } }
        };
        AutomationProperties.SetAutomationId(grid, "LiveGrid");
        var area = new TextBox { Text = "west" };
        var code = new TextBox { Text = "A" };
        AutomationProperties.SetAutomationId(area, "AreaInput");
        AutomationProperties.SetAutomationId(code, "CodeInput");
        var root = new StackPanel { Children = { area, code, grid } };
        Arrange(root);
        var definition = GridAutomationDefinition.ByAutomationIds("Table", "LiveGrid", "LiveGrid")
            .WithColumns(GridColumnDefinition.Auto("Area"), GridColumnDefinition.Auto("Code"),
                GridColumnDefinition.Map("Volume").FromField("Amount").AsValue(GridCellValueKind.Number))
            .IdentifyRowsBy("Area", "Code");
        IReadOnlyList<RecordedStep> captured = [];
        using var session = CreateSession(root, definition, steps => captured = steps);
        var details = (IRecorderCheckpointSessionDetails)session;
        details.CaptureCheckpoint(Select(session, area), "areaKey");
        details.CaptureCheckpoint(Select(session, code), "codeKey");
        var overlay = Attach(session);
        var selection = Select(session, input);
        await Assert.That(selection.StateCheck).IsNotNull().Because(selection.StateCheckError ?? selection.ValueDescriptionError ?? string.Empty);
        await Assert.That(overlay.CreateCheckMenuForTesting(selection).Items.OfType<MenuItem>()
            .Any(item => Equals(item.Header, "Read-only…"))).IsTrue();
        var check = overlay.CreateStateAssertionEditorForTesting(selection);
        var expected = Find<ComboBox>(check, "RecorderStateExpectedValue");
        var add = Find<Button>(check, "RecorderStateAdd");
        await Assert.That((AutomationProperties.GetLabeledBy(expected) as TextBlock)?.Text).IsEqualTo("Read-only");
        await Assert.That(expected.SelectedItem).IsNull();
        var firstPart = Find<ComboBox>(check, "RecorderStateKeySource0");
        var secondPart = Find<ComboBox>(check, "RecorderStateKeySource1");
        await Assert.That(firstPart.SelectedItem).IsNull();
        await Assert.That(secondPart.SelectedItem).IsNull();
        firstPart.SelectedItem = firstPart.Items.OfType<RecorderGridRowVariableOption>().Single();
        await Assert.That(Find<TextBlock>(check, "RecorderStateValidation").Text).Contains("Code");
        Click(check, "RecorderStateAdd");
        await Assert.That(session.StepCount).IsEqualTo(2);
        secondPart.SelectedItem = secondPart.Items.OfType<RecorderGridRowVariableOption>().Single();
        await Assert.That(add.IsEnabled).IsFalse();
        expected.SelectedItem = false;
        await Assert.That(add.IsEnabled).IsTrue();
        Click(check, "RecorderStateAdd");
        await Assert.That(session.StepCount).IsEqualTo(3);
        const string address = "static page => page.Table, GridRowSelector.ByCell(\"Area\", areaKey).AndCell(\"Code\", codeKey), \"Volume\"";
        await Assert.That(session.ExportPreview()).Contains($"Page.ReadIsReadOnly({address})).IsEqualTo(false);");
        var checkId = session.StepJournal[^1].StepId;
        grid.CollectionView = [other, selected];
        var edit = OpenEditor(overlay, checkId);
        var target = Find<TextBlock>(edit, "RecorderStateAddress").Text;
        await Assert.That(target).Contains("Area: areaKey");
        await Assert.That(target).Contains("Code: codeKey");
        await Assert.That(edit.GetLogicalDescendants().OfType<ComboBox>().Count()).IsEqualTo(1);
        Find<ComboBox>(edit, "RecorderStateExpectedValue").SelectedItem = true;
        Find<CheckBox>(edit, "RecorderStateWaitUntil").IsChecked = true;
        Click(edit, "RecorderStepEditApply");
        var preview = session.ExportPreview();
        await Assert.That(preview).Contains($"Page.WaitUntilIsReadOnly({address}, true);");
        await Assert.That(preview).DoesNotContain("GridRowKeyReader.Capture");
        await Assert.That(preview).DoesNotContain("west");
        await Assert.That(captured[^1].GridCapturedRowPosition).IsNull();
        await Assert.That(captured[^1].CapturedDisplayText).IsNull();
        await Assert.That(captured[^1].GridHeader).IsNull();
        await Assert.That(input.Text).IsEqualTo(emptyNumber ? "" : "12");

        using var project = RecorderScenarioDestinationProject.Create(
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            RecorderScenarioDestinationSources.CompilableScenario);
        var options = new AppAutomationRecorderOptions
        {
            AuthoringProjectDirectory = project.RootPath,
            PageNamespace = project.Options.PageNamespace,
            PageClassName = project.Options.PageClassName,
            ScenarioSelection = project.Options.ScenarioSelection,
            GridAutomation = project.Options.GridAutomation.Add(definition)
        };
        var context = project.CreateSaveContext("Cell state", "cell-state");
        var window = RecorderTestWindow.CreateStub();
        var saved = await project.Generator.AutosaveAsync(window, options, captured, null, context);
        await Assert.That(saved.Success).IsTrue().Because(saved.Message);
        var restored = await project.Generator.RestoreAutosaveAsync(window, options, null, context);
        await Assert.That(restored.Success).IsTrue().Because(restored.Message);
        await Assert.That(project.Generator.GeneratePreview(restored.Steps)).IsEqualTo(preview);

        await Assert.That(session.MoveStepToIndex(checkId, 0)).IsTrue();
        await Assert.That(session.InvalidStepCount).IsGreaterThan(0);
        await Assert.That(session.UndoStepMove()).IsTrue();
        await Assert.That(session.InvalidStepCount).IsEqualTo(0);
        var sourceId = session.StepJournal[0].StepId;
        session.SetStepIgnored(sourceId, true);
        await Assert.That(session.InvalidStepCount).IsGreaterThan(0);
        session.SetStepIgnored(sourceId, false);
        await Assert.That(session.ExportPreview()).IsEqualTo(preview);
        session.RemoveStep(sourceId);
        await Assert.That(session.InvalidStepCount).IsGreaterThan(0);
    });

    [Test]
    public Task ObjectKeyCellUsesOnlyThePreviouslyRememberedRow() => OnUI(async () =>
    {
        var first = new Row("first", "text");
        var second = new Row("second", "text");
        var grid = new GridHost { ItemsSource = [first, second], CollectionView = [first, second] };
        AutomationProperties.SetAutomationId(grid, "Table");
        foreach (var row in grid.ItemsSource)
        {
            var input = new TextBox { Text = "text", DataContext = new Cell(row, new Column("Value", "Value"), row.Value) };
            var owner = new Border { Child = input, DataContext = row, Height = 30 };
            AutomationProperties.SetItemStatus(owner, GridRowObjectKey.Get(row));
            grid.Children.Add(owner);
        }
        Arrange(grid);
        var definition = GridAutomationDefinition.ByAutomationIds("Table", "Table", "Table")
            .WithColumns(GridColumnDefinition.ObjectKey("RowKey"), GridColumnDefinition.Auto("Value"))
            .IdentifyRowsBy("RowKey");
        using var session = CreateSession(grid, definition);
        var overlay = Attach(session);
        var target = ((Border)grid.Children[1]).Child!;
        var selected = Select(session, target);
        var unbound = overlay.CreateStateAssertionEditorForTesting(selected);
        Find<ComboBox>(unbound, "RecorderStateExpectedValue").SelectedItem = true;
        await Assert.That(Find<Button>(unbound, "RecorderStateAdd").IsEnabled).IsFalse();
        await Assert.That(Find<TextBlock>(unbound, "RecorderStateValidation").Text).Contains("Remember");
        ((IRecorderCheckpointSessionDetails)session).CaptureCheckpoint(selected, "observedRow");
        var other = overlay.CreateStateAssertionEditorForTesting(Select(session, ((Border)grid.Children[0]).Child!));
        await Assert.That(Find<TextBlock>(other, "RecorderStateValidation").Text).Contains("Remember");
        grid.CollectionView = [second, first];
        var check = overlay.CreateStateAssertionEditorForTesting(Select(session, target));
        await Assert.That(Find<TextBlock>(check, "RecorderStateAddress").Text).Contains("observedRow");
        Find<ComboBox>(check, "RecorderStateExpectedValue").SelectedItem = true;
        Click(check, "RecorderStateAdd");
        var preview = session.ExportPreview();
        await Assert.That(preview.Split("GridRowKeyReader.Capture(").Length - 1).IsEqualTo(1);
        await Assert.That(preview).Contains("""Page.ReadIsReadOnly(static page => page.Table, gridRow, "Value")""");
        await Assert.That(preview).DoesNotContain(GridRowObjectKey.Get(second));
        await Assert.That(preview).DoesNotContain("CaptureFirst");
        session.RemoveStep(session.StepJournal[0].StepId);
        await Assert.That(session.StepJournal.Single().CanPersist).IsFalse();
    });

    [Test]
    public Task CheckConsumesPointerAndRejectsDuplicateKeyOutsideTheVisibleRows() => OnUI(async () =>
    {
        var selected = new StateRow("west", "A", 12);
        var input = new TextBox { Text = "12", Height = 32, DataContext = new StateCell(selected, new Column("Amount", "Amount"), 12) };
        var grid = new StateGrid
        {
            ItemsSource = [selected],
            CollectionView = [selected],
            Children = { new Border { DataContext = selected, Child = input } }
        };
        AutomationProperties.SetAutomationId(grid, "Table");
        var definition = GridAutomationDefinition.ByAutomationIds("Table", "Table", "Table")
            .WithColumns(GridColumnDefinition.Auto("Area"), GridColumnDefinition.Auto("Code"), GridColumnDefinition.Auto("Amount"))
            .IdentifyRowsBy("Area", "Code");
        var window = new Window { Width = 320, Height = 180 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var pressed = 0;
            input.AddHandler(InputElement.PointerPressedEvent, (_, _) => ++pressed, handledEventsToo: true);
            using var session = new RecorderSession(window, new AppAutomationRecorderOptions
            {
                ShowOverlay = false, GridAutomation = new GridAutomationCatalog().Add(definition)
            });
            session.Start();
            RecorderCheckTargetSelection? selection = null;
            session.CheckTargetSelected += (_, args) => selection = args.Selection;
            session.BeginCheckTargetSelection();
            window.Content = grid;
            window.UpdateLayout();
            var point = input.TranslatePoint(new Point(14, 14), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            await Assert.That(pressed).IsEqualTo(0);
            await Assert.That(session.StepCount).IsEqualTo(0);
            await Assert.That(selection?.StateCheck?.Prototype.GridTargetColumnName).IsEqualTo("Amount");
            var check = Attach(session).CreateStateAssertionEditorForTesting(selection!);
            Find<ComboBox>(check, "RecorderStateExpectedValue").SelectedItem = true;
            Find<ComboBox>(check, "RecorderStateKeySource0").SelectedIndex = 0;
            Find<ComboBox>(check, "RecorderStateKeySource1").SelectedIndex = 0;
            Click(check, "RecorderStateAdd");
            await Assert.That(session.ExportPreview()).Contains("""GridRowSelector.ByCell("Area", "west").AndCell("Code", "A")""");
            grid.CollectionView = [selected, new StateRow("west", "A", null)];
            var ambiguous = Select(session, input);
            await Assert.That(ambiguous.StateCheck).IsNull();
            await Assert.That(ambiguous.StateCheckError).Contains("matched 2 rows");
            grid.CollectionView = [selected with { }];
            await Assert.That(Select(session, input).StateCheck).IsNull();
            await Assert.That(session.StepCount).IsEqualTo(1);
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class CaptionOnlyColumnHeader : Border;
    private sealed record StateRow(string Area, string Code, int? Amount);
    private sealed record StateCell(StateRow Row, Column Column, int? Value);

    private sealed class StateGrid : StackPanel
    {
        public IReadOnlyList<StateRow> ItemsSource { get; init; } = [];
        public IReadOnlyList<StateRow> CollectionView { get; set; } = [];
    }

    private static void Arrange(Control root)
    {
        root.Measure(new Size(500, 400));
        root.Arrange(new Rect(0, 0, 500, 400));
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Control editor, string name) =>
        Find<Button>(editor, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static RecorderStepEditor OpenEditor(RecorderOverlay overlay, Guid id)
    {
        overlay.RefreshForTesting();
        overlay.GetLogicalDescendants().OfType<Button>()
            .Single(button => Equals(button.Tag, id) && Equals(button.Content, "Edit"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return overlay.LastStepEditorForTesting as RecorderStepEditor
            ?? throw new InvalidOperationException("The state editor did not open.");
    }

    private static RecorderSession CreateSession(Control root, GridAutomationDefinition? grid = null,
        Action<IReadOnlyList<RecordedStep>>? autosaved = null)
    {
        var options = new AppAutomationRecorderOptions
        {
            ShowOverlay = false,
            GridAutomation = grid is null ? new() : new GridAutomationCatalog().Add(grid),
            Validation = new() { ValidateSelectors = true, ValidateRuntimeTargets = true, CaptureInvalidSteps = true }
        };
        var session = new RecorderSession(RecorderTestWindow.CreateStub(), options,
            validationRootProvider: () => root, attachWindowHandlers: false,
            autosaveOperation: (steps, _, _) =>
            {
                autosaved?.Invoke(steps);
                return Task.FromResult(RecorderSaveResult.Completed("Saved", "Page.cs", "Scenario.cs", steps.Count, 0));
            });
        session.Start();
        return session;
    }

    private static RecorderOverlay Attach(RecorderSession session)
    {
        var overlay = new RecorderOverlay();
        overlay.Attach(session, new AppAutomationRecorderOptions());
        return overlay;
    }

    private static RecorderCheckTargetSelection Select(RecorderSession session, Control target)
    {
        RecorderCheckTargetSelection? selection = null;
        void Selected(object? sender, RecorderCheckTargetSelectedEventArgs args) => selection = args.Selection;
        session.CheckTargetSelected += Selected;
        session.BeginCheckTargetSelection();
        session.SelectCheckTargetForTesting(target);
        session.CheckTargetSelected -= Selected;
        return selection ?? throw new InvalidOperationException("Check did not select a target.");
    }

    private static Task<bool> OnUI(Func<Task> action) =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RecorderStateAssertionTests).Assembly)
            .Dispatch(async () => { await action(); return true; }, CancellationToken.None);
}
