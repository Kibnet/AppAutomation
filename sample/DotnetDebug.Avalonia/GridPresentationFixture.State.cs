using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Eremex.AvaloniaUI.Controls.DataGrid;
using Eremex.AvaloniaUI.Controls.Editors;

namespace DotnetDebug.Avalonia;

public static partial class GridPresentationFixture
{
    public const string StateEnvironmentVariable = "APPAUTOMATION_GRID_PRESENTATION_STATE";

    public static GridAutomationCatalog CreateStateCatalog(bool objectKeys)
    {
        var table = GridAutomationDefinition.ByAutomationIds("Table", "PresentationGrid", "PresentationGrid");
        table = objectKeys
            ? table.WithColumns(CreateCatalog().Single().Columns.ToArray()).IdentifyRowsBy("RowKey")
            : table.WithColumns(GridColumnDefinition.Auto("Area"), GridColumnDefinition.Auto("Code"),
                    GridColumnDefinition.Auto("Unit"), GridColumnDefinition.Auto("Volume").AsValue(GridCellValueKind.Number))
                .IdentifyRowsBy("Area", "Code");
        return new GridAutomationCatalog().Add(table)
            .Add(GridAutomationDefinition.ByAutomationIds("OtherTable", "ComparisonGrid", "ComparisonGrid")
                .WithColumns(GridColumnDefinition.Auto("Unit"), GridColumnDefinition.Auto("Volume")));
    }

    private static Row[] CreateStateRows() =>
    [
        new() { Area = "east", Code = "A" },
        new() { Area = "east", Code = "B" },
        .. Enumerable.Range(1, 28).Select(n => new Row { Area = "middle", Code = $"M{n}" }),
        new() { Area = "west", Code = "A", Unit = "kg", Volume = 17 },
        new() { Area = "west", Code = "B", Unit = "kg", Volume = 17 }
    ];

    private static Action AddStateControls(StackPanel root, DataGridControl grid, bool objectKeys, bool onElement,
        Action<string, Action> addButton)
    {
        Mark(root, "StateScope");
        var audit = Mark(new TextBlock { Width = 620, HorizontalAlignment = HorizontalAlignment.Left }, "StateAudit");
        var save = Mark(new Button { Content = "Save", IsVisible = false, IsEnabled = false }, "StateSave");
        var input = Mark(new TextBox { Width = 96, Text = "Sample" }, "StateInput");
        var panel = Mark(new StackPanel { Children = { input } }, "StatePanel");
        var distant = Mark(new Button { Content = "More", Margin = new Thickness(360, 0, 0, 0) }, "StateMore");
        var viewport = new ScrollViewer
        {
            Width = 90, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { distant } }
        };
        grid.Width = 320;
        grid.Height = 155;
        var unit = grid.Columns["Unit"]!;
        var volume = grid.Columns["Volume"]!;
        unit.ReadOnly = false;
        unit.EditorProperties = new TextEditorProperties();
        // The separate object-key scenario captures through the existing grid metadata path.
        if (!objectKeys) unit.Header = volume.Header = "Value";
        grid.Columns["Product"]!.Width = new GridLength(360);
        foreach (var key in new[] { "Area", "Code" })
            grid.Columns.Add(new GridColumn { FieldName = key, Header = key, IsVisible = false, ReadOnly = true });
        var other = Mark(new DataGridControl
        {
            Width = 220, Height = grid.Height, ShowGroupPanel = false, ItemsSource = Array.Empty<Row>(),
            Columns =
            {
                new GridColumn { FieldName = "Unit", Header = "Value" },
                new GridColumn { FieldName = "Volume", Header = "Value", IsVisible = false }
            }
        }, "ComparisonGrid");
        AutomationProperties.SetControlTypeOverride(other, AutomationControlType.DataGrid);
        var tables = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        root.Children[root.Children.IndexOf(grid)] = tables;
        tables.Children.Add(grid);
        tables.Children.Add(other);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Children = { panel, save, viewport }
        };
        root.Children.Add(actions);
        root.Children.Add(audit);

        var attempts = 0;
        var opened = 0;
        var writes = 0;
        var closed = 0;
        var selections = 0;
        grid.ShowingEditor += (_, args) =>
        {
            attempts++;
            if (grid.GetSourceItemByRowIndex(args.RowIndex) is Row row && IsReadOnly(row, args.Column))
                args.Cancel = true;
            RefreshAudit();
        };
        grid.ShownEditor += (_, _) => { opened++; RefreshAudit(); };
        grid.CellValueChanged += (_, _) => { writes++; RefreshAudit(); };
        grid.HiddenEditor += (_, _) => { closed++; RefreshAudit(); };
        grid.SelectionChanged += (_, _) => { selections++; RefreshAudit(); };
        grid.LayoutUpdated += (_, _) => RefreshAudit();

        IEnumerable<ScrollBar> ScrollBars() => grid.GetVisualDescendants().OfType<ScrollBar>()
            .Where(bar => bar.IsEffectivelyVisible && bar.Maximum > bar.Minimum);

        void RefreshAudit()
        {
            var focus = TopLevel.GetTopLevel(root)?.FocusManager?.GetFocusedElement() as Control;
            var bars = ScrollBars().ToArray();
            var scroll = string.Join(",", bars.Select(bar => $"{bar.Orientation}:{bar.Value}"));
            var scrolled = bars.Where(bar => bar.Value > bar.Minimum).Select(bar => bar.Orientation).Distinct().Count() == 2;
            var selected = string.Join(",", grid.SelectedItems?.OfType<Row>().Select(row => row.Area + row.Code) ?? []);
            var rows = string.Join(",", View().Select(row => $"{row.Area}/{row.Code}:{row.Unit}/{row.Volume}"));
            var text = $"edits={attempts}/{opened}/{writes}/{closed}; selection={selections}:{selected}; "
                + $"focus={(focus is null ? null : AutomationProperties.GetAutomationId(focus) ?? focus.GetType().Name)}"
                + $"/{grid.FocusedRowIndex}/{grid.FocusedColumn?.FieldName}; "
                + $"scroll={scroll}; scrolled={scrolled}; rows={rows}";
            if (audit.Text != text) audit.Text = text;
        }

        bool IsReadOnly(Row row, GridColumn column)
        {
            if (column.ReadOnly || !(column.AllowEditing ?? grid.AllowEditing)) return true;
            var lockText = (row.Area == "east") == (row.Code == "A");
            return column.FieldName switch { "Unit" => lockText, "Volume" => !lockText, _ => false };
        }

        IEnumerable<Row> View() => Enumerable.Range(0, grid.VisibleRowCount)
            .Select(grid.GetSourceItemByVisibleRowIndex).OfType<Row>();

        var instanceId = Guid.NewGuid().ToString("N");
        long revision = 0;
        var publication = "ready";
        addButton("SwitchPanel", () => { panel.IsVisible = !panel.IsVisible; save.IsVisible = !panel.IsVisible; });
        addButton("ToggleUnit", () => unit.IsVisible = !unit.IsVisible);
        addButton("ToggleUnitInGrid", () =>
        {
            if (grid.Columns.Contains(unit)) grid.Columns.Remove(unit);
            else grid.Columns.Add(unit);
        });
        addButton("ToggleVolume", () => volume.IsVisible = !volume.IsVisible);
        addButton("MoveVolume", () => volume.VisibleIndex = 0);
        addButton("ScrollEnd", () =>
        {
            foreach (var bar in ScrollBars().ToArray()) bar.SetCurrentValue(RangeBase.ValueProperty, bar.Maximum);
            grid.UpdateLayout();
        });
        addButton("EmptyTable", () => grid.ItemsSource = new ObservableCollection<Row>());
        addButton("DisableTable", () => grid.IsEnabled = false);
        addButton("LockTable", () => grid.AllowEditing = false);
        addButton("StaleState", () => publication = "stale");
        addButton("PendingState", () => publication = "pending");
        addButton("ConflictState", () => publication = "conflict");
        addButton("ReadyState", () => publication = "ready");
        addButton("DuplicateInput", () => panel.Children.Add(Mark(new TextBox(), "StateInput")));
        if (onElement)
        {
            var tab = Mark(new TabItem { Header = "Card" }, "StateCard");
            // Until the card closes, its name collides with the state panel's ID.
            AutomationProperties.SetName(tab, "StateScope");
            var tabs = new TabControl { Items = { new TabItem { Header = "Home" }, tab }, SelectedIndex = 0 };
            actions.Children.Add(tabs);
            addButton("CloseCard", () => tabs.Items.Remove(tab));
            var binding = UiStatePublisher.Attach(root,
                // A populated source needs its first view; an explicitly empty result has a valid schema too.
                isReady: () => publication != "pending" &&
                    (grid.VisibleRowCount > 0 || grid.ItemsSource is System.Collections.ICollection { Count: 0 }),
                read: () =>
                {
                    var facts = ReadFacts();
                    facts.Add(tabs.Items.Contains(tab)
                        ? UiStateFact.Visible("StateCard", tab.IsEffectivelyVisible, UiControlType.TabItem)
                        : UiStateFact.Absent("StateCard", UiControlType.TabItem));
                    return facts;
                },
                watch: w => w.Observe(grid, unit, volume, panel, save)
                    .ObserveCollection(() => grid.Columns)
                    .ObserveCollection(() => grid.ItemsSource as INotifyCollectionChanged)
                    .ObserveCollection(() => tabs.Items));
            return binding.Invalidate;
        }

        var status = Mark(new TextBlock { Text = "State" }, "StateStatus");
        actions.Children.Insert(0, status);
        addButton("DetachState", () => actions.Children.Remove(status));
        // The grid attaches before it has populated its first view. Do not mark an empty snapshot ready.
        grid.LayoutUpdated += PublishInitialView;
        return Publish;

        void PublishInitialView(object? sender, EventArgs args)
        {
            if (grid.VisibleRowCount == 0) return;
            grid.LayoutUpdated -= PublishInitialView;
            Publish();
        }

        void Publish()
        {
            var snapshot = new UiStateSnapshot("StateScope", instanceId, ++revision, publication != "pending", ReadFacts().ToArray());
            AutomationProperties.SetItemStatus(root, snapshot.Stamp);
            if (publication != "stale") AutomationProperties.SetItemStatus(status, snapshot.ToAutomationValue());
        }

        List<UiStateFact> ReadFacts()
        {
            var facts = new List<UiStateFact>();
            void PublishVisibility(Control target, UiControlType type) =>
                facts.Add(UiStateFact.Visible(AutomationProperties.GetAutomationId(target)!,
                    target.IsEffectivelyVisible && !(target == input && publication == "conflict"), type));

            PublishVisibility(grid, UiControlType.Grid);
            PublishVisibility(other, UiControlType.Grid);
            PublishVisibility(save, UiControlType.Button);
            PublishVisibility(input, UiControlType.TextBox);
            PublishVisibility(panel, UiControlType.AutomationElement);
            PublishVisibility(distant, UiControlType.Button);
            foreach (var table in new[] { grid, other })
            foreach (var field in new[] { "Unit", "Volume" })
                facts.Add(UiStateFact.Column(AutomationProperties.GetAutomationId(table)!, field, table.Columns[field]?.IsVisible == true));

            // Only a few addresses are published, but each count covers the entire current view.
            foreach (var group in View().GroupBy(row => (row.Area, Code: objectKeys ? GridRowObjectKey.Get(row) : row.Code)))
            {
                if (group.Key.Area == "middle") continue;
                var key = objectKeys
                    ? GridRowSelector.ByCell("RowKey", group.Key.Code)
                    : GridRowSelector.ByCell("Area", group.Key.Area).AndCell("Code", group.Key.Code);
                foreach (var column in new[] { unit, volume }.Where(grid.Columns.Contains))
                    facts.Add(UiStateFact.Cell("PresentationGrid", key, column.FieldName!,
                        IsReadOnly(group.First(), column), group.Count()));
            }
            return facts;
        }

        static T Mark<T>(T control, string id) where T : Control
        {
            AutomationProperties.SetAutomationId(control, id);
            AutomationProperties.SetAccessibilityView(control, AccessibilityView.Control);
            return control;
        }
    }
}
