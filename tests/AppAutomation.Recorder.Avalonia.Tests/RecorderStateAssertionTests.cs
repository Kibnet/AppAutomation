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
            await Assert.That(unnamed.StateCheck).IsNull();
            await Assert.That(unnamed.StateCheckError).Contains("control itself");
        }
        var duplicate = Select(session, first);
        await Assert.That(duplicate.StateCheck).IsNull();
        await Assert.That(duplicate.StateCheckError).Contains("ambiguous");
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

    private sealed class CaptionOnlyColumnHeader : Border;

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
