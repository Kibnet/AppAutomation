using System;
using System.Collections.Generic;
using System.Linq;
using AppAutomation.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace DotnetDebug.Avalonia;

public static class GridSortFixture
{
    public const string EnvironmentVariable = "APPAUTOMATION_GRID_SORT_FIXTURE";
    private const string SortStatusId = "SortStatus";

    public static GridAutomationCatalog CreateCatalog(bool captureByName = false) => new GridAutomationCatalog().Add(
        GridAutomationDefinition.ByLocators("SortGrid", captureByName ? SortStatusId : "SortGrid",
                captureByName ? UiLocatorKind.Name : UiLocatorKind.AutomationId, "SortGrid", UiLocatorKind.AutomationId)
            .WithColumns(GridColumnDefinition.Auto("UpdatedAt").AtRuntime("Last update"),
                GridColumnDefinition.Auto("Label").AtRuntime("Caption"),
                GridColumnDefinition.Auto("Id").AtRuntime("Key"))
            .IdentifyRowsBy("Id")
            .WithSorting("SortPane", SortStatusId, "UpdatedAt", "Label"));

    internal static TabItem CreateTab(string initial) => new()
    {
        Header = "Paged sort",
        Content = new SortPane(initial)
    };

    private sealed record Product(string Id, string Label, int UpdatedAt, bool InFilter);

    // A normal page-sized grid. The service works on the full data set, not on the grid's ItemsSource.
    private sealed class SortPane : StackPanel
    {
        private const int PageSize = 2;
        private const string Search = "lab";
        private readonly Product[] _source =
        [
            new("older-1", "lab A", 1, true), new("older-2", "lab B", 2, true),
            new("older-3", "lab C", 3, true), new("updated", "lab D", 10, true),
            new("excluded", "lab E", 100, false), new("outside-search", "home", 101, true)
        ];
        private readonly TextBlock _status = Mark(new TextBlock(), SortStatusId);
        private readonly TextBlock _rows = Mark(new TextBlock(), "SortRows");
        private readonly TextBlock _criteria = Mark(new TextBlock { Text = "Active | lab" }, "SortCriteria");
        private readonly TextBlock _requests = Mark(new TextBlock(), "SortRequests");
        private readonly TextBlock _writes = Mark(new TextBlock { Text = "0" }, "SortLayoutWrites");
        private readonly StackPanel _slot = new();
        private readonly HashSet<DataGridColumnHeader> _observed = new();
        private readonly bool _holdSortRequest;
        private DataGrid _grid = null!;
        private GridSortStatus _current = new(0, 0, 0, 0, GridSortPageState.Ready);
        private (string? Column, GridSortDirection? Direction) _layout;
        private Product[] _displayed = [];
        private int _headerActions;
        private int _layoutWrites;
        private int _requestCount;
        private Action? _completeHeldPage;

        internal SortPane(string initial)
        {
            Mark(this, "SortPane");
            Margin = new Thickness(12);
            Spacing = 8;
            _holdSortRequest = initial == "Held";
            _layout = initial switch
            {
                "Ascending" or "Held" => ("UpdatedAt", GridSortDirection.Ascending),
                "Descending" => ("UpdatedAt", GridSortDirection.Descending),
                "Other" => ("Label", GridSortDirection.Ascending),
                _ => (null, null)
            };
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            AddButton("SortNextPage", "Next page", AppendNextPage);
            AddButton("SortReopen", "Reopen list", OpenList);
            if (_holdSortRequest) AddButton("SortReleaseReply", "Deliver reply", () => _completeHeldPage?.Invoke());
            Children.Add(toolbar);
            Children.Add(_criteria);
            Children.Add(_slot);
            Children.Add(_status);
            Children.Add(_rows);
            Children.Add(_requests);
            Children.Add(_writes);
            OpenList();

            void AddButton(string id, string caption, Action action)
            {
                var button = Mark(new Button { Content = caption }, id);
                button.Click += (_, _) => action();
                toolbar.Children.Add(button);
            }
        }

        private void OpenList()
        {
            if (_grid is not null) _grid.LayoutUpdated -= PublishHeaders;
            foreach (var header in _observed) header.LeftClick -= OnHeaderClick;
            _observed.Clear();
            _grid = Mark(new DataGrid
            {
                // The grid's control name and the separate status ID deliberately share text.
                Name = SortStatusId,
                AutoGenerateColumns = false, CanUserSortColumns = false, CanUserReorderColumns = true,
                IsReadOnly = true, Width = 430, Height = 155, HorizontalAlignment = HorizontalAlignment.Left
            }, "SortGrid");
            // Deliberately display a different order than the catalog.
            _grid.Columns.Add(Column("Key", nameof(Product.Id), 110));
            _grid.Columns.Add(Column("Caption", nameof(Product.Label), 130));
            _grid.Columns.Add(Column("Last update", nameof(Product.UpdatedAt), 140));
            _grid.LayoutUpdated += PublishHeaders;
            _slot.Children.Clear();
            _slot.Children.Add(_grid);
            var query = BeginPage(_layout.Column, _layout.Direction, activatedColumn: null);
            ApplyPage(query);
        }

        private void PublishHeaders(object? sender, EventArgs e)
        {
            foreach (var header in _grid.GetVisualDescendants().OfType<DataGridColumnHeader>())
            {
                var key = header.Content switch { "Last update" => "UpdatedAt", "Caption" => "Label", _ => null };
                if (key is null) continue;
                AutomationProperties.SetItemStatus(header, GridHeaderSelector.Column(key).ToAutomationValue());
                AutomationProperties.SetControlTypeOverride(header, global::Avalonia.Automation.Peers.AutomationControlType.HeaderItem);
                AutomationProperties.SetAccessibilityView(header, AccessibilityView.Control);
                if (_observed.Add(header)) header.LeftClick += OnHeaderClick;
            }
        }

        private void OnHeaderClick(object? sender, KeyModifiers modifiers)
        {
            if (modifiers != KeyModifiers.None || sender is not DataGridColumnHeader header
                || GridHeaderSelector.FromAutomationValue(AutomationProperties.GetItemStatus(header)) is not { } address)
                return;
            var key = address.Path[0].Name;
            var direction = _current.ColumnKey == key && _current.Direction == GridSortDirection.Ascending
                ? GridSortDirection.Descending : GridSortDirection.Ascending;
            _headerActions++;
            _layout = (key, direction);
            _writes.Text = (++_layoutWrites).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var query = BeginPage(key, direction, key);
            if (_holdSortRequest)
                _completeHeldPage = () => ApplyPage(query);
            else
                Dispatcher.UIThread.Post(() => ApplyPage(query), DispatcherPriority.Background);
        }

        private GridSortStatus BeginPage(string? key, GridSortDirection? direction, string? activatedColumn)
        {
            _current = new(_current.SortVersion + 1, _current.CriteriaVersion, _current.RequestVersion + 1,
                _current.AppliedRequestVersion, GridSortPageState.Pending, key, direction, activatedColumn);
            PublishStatus();
            return _current;
        }

        private void ApplyPage(GridSortStatus query)
        {
            _completeHeldPage = null;
            if (query != _current) return;
            _displayed = ReadFromSource(query, 0);
            ShowPage();
            _current = query with { PageState = GridSortPageState.Ready, AppliedRequestVersion = query.RequestVersion };
            PublishStatus();
        }

        private void AppendNextPage()
        {
            if (_current.PageState != GridSortPageState.Ready || _current.AppliedRequestVersion != _current.RequestVersion)
                return;

            _displayed = _displayed.Concat(ReadFromSource(_current, _displayed.Length)).ToArray();
            ShowPage();
        }

        private Product[] ReadFromSource(GridSortStatus query, int offset)
        {
            var rows = _source.Where(row => row.InFilter && row.Label.Contains(Search, StringComparison.Ordinal));
            rows = (query.ColumnKey, query.Direction) switch
            {
                ("UpdatedAt", GridSortDirection.Descending) => rows.OrderByDescending(row => row.UpdatedAt),
                ("UpdatedAt", GridSortDirection.Ascending) => rows.OrderBy(row => row.UpdatedAt),
                ("Label", GridSortDirection.Descending) => rows.OrderByDescending(row => row.Label, StringComparer.Ordinal),
                ("Label", GridSortDirection.Ascending) => rows.OrderBy(row => row.Label, StringComparer.Ordinal),
                _ => rows
            };
            _requests.Text = $"requests={++_requestCount}; headers={_headerActions}; offset={offset}; "
                + $"{query.ColumnKey ?? "None"}/{query.Direction}; {_criteria.Text}";
            return rows.Skip(offset).Take(PageSize).ToArray();
        }

        private void ShowPage()
        {
            _grid.ItemsSource = _displayed;
            _grid.UpdateLayout();
            _rows.Text = string.Join(",", _displayed.Select(row => row.Id));
        }

        private void PublishStatus()
        {
            AutomationProperties.SetItemStatus(_status, _current.ToAutomationValue());
            _status.Text = _current.PageState.ToString();
        }

        private static DataGridTextColumn Column(string caption, string field, double width) => new()
        {
            Header = caption, Binding = new Binding(field), SortMemberPath = field, Width = new DataGridLength(width)
        };

        private static T Mark<T>(T control, string id) where T : Control
        {
            AutomationProperties.SetAutomationId(control, id);
            AutomationProperties.SetAccessibilityView(control, AccessibilityView.Control);
            return control;
        }
    }
}
