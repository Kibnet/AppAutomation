using AppAutomation.Abstractions;
using AppAutomation.Avalonia;
using AppAutomation.Avalonia.Headless.Automation.GridAutomation;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace AppAutomation.Avalonia.Headless.Automation;

public sealed partial class HeadlessControlResolver
{
    private sealed partial class HeadlessVisualGridControl :
        HeadlessControlBase<AutomationElement>,
        IEditableGridControl,
        IIndexedAddressableGridControl,
        IAddressableGridControl,
        IGridRowSelectionControl,
        IIndexedGridRowSelectionControl,
        IGridRowSetRuntime,
        IGridColumnMetadataControl,
        IGridRowPositionIdentityControl,
        IGridHeaderValueControl
    {
        private readonly AutomationElement _searchRoot;
        private readonly string _gridDescription;

        public HeadlessVisualGridControl(AutomationElement searchRoot, AutomationElement inner) : base(inner)
        {
            _searchRoot = searchRoot ?? throw new ArgumentNullException(nameof(searchRoot));
            _gridDescription = inner.AutomationId;
        }

        public IReadOnlyList<IGridRowControl> Rows => ReadRows();

        public IReadOnlyList<string> ColumnNames =>
            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                HeadlessGridRuntimeAccess.ReadColumnNames(Inner.Control));

        public IGridRowControl? GetRowByIndex(int index)
        {
            var rows = Rows;
            return index >= 0 && index < rows.Count
                ? rows[index]
                : null;
        }

        public string ReadHeaderText(GridHeaderSelector selector, int timeoutMs = 5000, GridHeaderContextDefinition? context = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            ArgumentNullException.ThrowIfNull(selector);
            return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                GridHeaderMetadataReader.ResolveText(ReadHeaderMetadata(context), selector, _gridDescription));
        }

        public GridHeaderSelector CaptureFirstGroup(IReadOnlyList<string> fields, int timeoutMs = 5000,
            GridHeaderContextDefinition? context = null) => CaptureGroup(fields, timeoutMs, context,
                headers => GridHeaderMetadataReader.FirstGroup(headers, fields, _gridDescription), "an available group");

        public GridHeaderSelector CaptureGroupAt(IReadOnlyList<string> fields, int position, int expectedCount,
            int timeoutMs = 5000, GridHeaderContextDefinition? context = null) => CaptureGroup(fields, timeoutMs, context,
                headers =>
                {
                    var groups = headers.Where(static header => header.Selector?.Kind == GridHeaderKind.Group)
                        .Select(static header => (Control)header.Source);
                    GridHeaderMetadataReader.RequireLeadingViewport(GridHeaderViewport.IsAtStart(Inner.Control, groups), _gridDescription);
                    return GridHeaderMetadataReader.GroupAt(headers, fields, position, expectedCount, _gridDescription);
                },
                $"group {position + 1} of {expectedCount} available groups");

        private GridHeaderSelector CaptureGroup(IReadOnlyList<string> fields, int timeoutMs, GridHeaderContextDefinition? context,
            Func<IReadOnlyList<GridHeaderMetadata>, GridHeaderSelector?> find, string expected) => UiWait.Until(
                () => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                    find(ReadHeaderMetadata(context, availableOnly: true))),
                static address => address is not null,
                new UiWaitOptions { Timeout = TimeSpan.FromMilliseconds(timeoutMs), PollInterval = TimeSpan.FromMilliseconds(25) },
                $"Grid '{_gridDescription}' did not expose {expected} for '{string.Join(" / ", fields)}'.")!;

        private IReadOnlyList<GridHeaderMetadata> ReadHeaderMetadata(GridHeaderContextDefinition? context, bool availableOnly = false)
        {
            var metadata = context ?? new GridHeaderContextDefinition();
            var grid = Inner.Control;
            var nodes = grid.GetVisualDescendants().OfType<Control>()
                .Where(c => c.IsEffectivelyVisible && GridHeaderMetadataReader.IsHeader(c, metadata))
                .Where(c => !c.GetVisualAncestors().OfType<Control>().TakeWhile(a => !ReferenceEquals(a, grid))
                    .Any(a => GridPropertyValueReader.TryReadProperty(a, "ItemsSource", out _)
                        && GridPropertyValueReader.TryReadProperty(a, "Columns", out _)))
                .Select(c =>
                {
                    var parts = c.GetVisualDescendants().OfType<TextBlock>()
                        .Where(static t => t.IsEffectivelyVisible && t.Name != "PART_ItemCountElement")
                        .Select(static t => t.Text).Where(static text => text is not null).ToArray();
                    return new GridHeaderNode(c, c.TranslatePoint(default, grid)?.Y ?? double.NaN,
                        c is ContentControl { Content: string text } ? text
                            : parts.Length > 0 ? string.Join(" ", parts) : null,
                        metadata.RuntimeAddressProperty switch
                        {
                            GridRowAutomationProperty.AutomationId => AutomationProperties.GetAutomationId(c),
                            GridRowAutomationProperty.ItemStatus => AutomationProperties.GetItemStatus(c),
                            GridRowAutomationProperty.HelpText => AutomationProperties.GetHelpText(c),
                            _ => null
                        }, AutomationProperties.GetName(c));
                })
                .ToArray();
            var headers = GridHeaderMetadataReader.Read(nodes, metadata, grid);
            return availableOnly ? headers.Where(header => header.Source is Control control
                && control.Bounds.Height > 0 && control.TranslatePoint(default, grid) is { } point
                && point.Y + control.Bounds.Height > 0 && point.Y < grid.Bounds.Height).ToArray() : headers;
        }

        public GridRowPositionIdentity ReadFirstAvailableRowIdentity(
            IReadOnlyList<GridRuntimeColumn> identityColumns, string rowPath, int timeoutMs) =>
            ReadFirstAvailableRowIdentity(identityColumns, rowPath, [], timeoutMs);

        public GridRowPositionIdentity ReadFirstAvailableRowIdentity(
            IReadOnlyList<GridRuntimeColumn> identityColumns, string rowPath,
            IReadOnlyList<IReadOnlyList<string?>> excludedIdentities, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(identityColumns);
            ArgumentNullException.ThrowIfNull(excludedIdentities);
            ArgumentException.ThrowIfNullOrWhiteSpace(rowPath);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            return UiWait.Until(() =>
            {
                var objectIdentity = identityColumns.Any(static column => column.IsObjectKey);
                var rows = ReadIndexedRows(objectIdentity);
                var selected = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    var grid = Inner.Control;
                    var view = HeadlessGridRuntimeAccess.ReadCurrentViewItems(grid);
                    var currentItems = view.IsAuthoritative
                        ? view.Items.ToHashSet(ReferenceEqualityComparer.Instance) : null;
                    var visual = rows.FirstOrDefault(row => row.VisualRow?.Control is { IsEffectivelyVisible: true } control
                        && control.Bounds.Width > 0 && control.Bounds.Height > 0 && IsAvailable(row));
                    if (visual is not null) return visual;
                    // Native providers enumerate items separately from genuine visual row containers.
                    var visibleItems = grid.GetVisualDescendants().OfType<Control>()
                        .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0
                            && c.TranslatePoint(default, grid) is { Y: >= 0 } point && point.Y < grid.Bounds.Height)
                        .Select(c => c.DataContext is { } data
                            && GridPropertyValueReader.TryReadPath(data, rowPath, out var item) ? item : c.DataContext)
                        .Where(static item => item is not null)
                        .ToHashSet(ReferenceEqualityComparer.Instance);
                    return rows.FirstOrDefault(row => row.Item is not null && visibleItems.Contains(row.Item) && IsAvailable(row))
                        ?? (excludedIdentities.Count > 0 && view.IsAuthoritative ? rows.FirstOrDefault(IsAvailable) : null);

                    bool IsAvailable(IndexedHeadlessRow row)
                    {
                        if (currentItems is not null && row.Item is not null && !currentItems.Contains(row.Item)) return false;
                        if (excludedIdentities.Count == 0) return true;
                        var values = identityColumns.Select(column => ReadCellSnapshot(row, column).DisplayText).ToArray();
                        return !excludedIdentities.Any(previous => previous.SequenceEqual(values, StringComparer.Ordinal));
                    }
                });
                if (selected is null) return null;
                if (selected.Item is null) return CaptureIdentity();
                return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    var current = objectIdentity
                        ? ReadObjectIdentityView()
                        : HeadlessGridRuntimeAccess.ReadSourceItems(Inner.Control);
                    if (!current.SequenceEqual(rows.Select(static row => row.Item), ReferenceEqualityComparer.Instance)) return null;
                    var view = HeadlessGridRuntimeAccess.ReadCurrentViewItems(Inner.Control);
                    if (view.IsAuthoritative && !view.Items.Any(item => ReferenceEquals(item, selected.Item))) return null;
                    return CaptureIdentity();
                });

                GridRowPositionIdentity CaptureIdentity()
                {
                    if (objectIdentity) VerifyObjectRowPublication(selected, identityColumns);
                    var values = identityColumns.Select(column => ReadCellSnapshot(selected, column).DisplayText).ToArray();
                    if (rows.Count(row => identityColumns.Select(column => ReadCellSnapshot(row, column).DisplayText)
                            .SequenceEqual(values, StringComparer.Ordinal)) != 1)
                        throw new InvalidOperationException($"Grid '{_gridDescription}' available row has a non-unique runtime key.");
                    return new GridRowPositionIdentity(values, IsUnique: true);
                }
            }, static identity => identity is not null,
                new UiWaitOptions { Timeout = TimeSpan.FromMilliseconds(timeoutMs), PollInterval = TimeSpan.FromMilliseconds(25) },
                excludedIdentities.Count == 0
                    ? $"Grid '{_gridDescription}' did not materialize an available data row."
                    : $"Grid '{_gridDescription}' did not materialize a data row different from the {excludedIdentities.Count} previously captured rows.")!;
        }

        public GridRowPositionIdentity ReadRowIdentityAtPosition(
            int position,
            IReadOnlyList<GridRuntimeColumn> identityColumns,
            string rowPath,
            int timeoutMs)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(position);
            ArgumentNullException.ThrowIfNull(identityColumns);
            ArgumentException.ThrowIfNullOrWhiteSpace(rowPath);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var objectIdentity = identityColumns.Any(static column => column.IsObjectKey);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "capture grid row key");
            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                BringIntoOuterViewport(Inner.Control));
            var rows = UiWait.Until(() => ReadIndexedRows(objectIdentity),
                available => available.Length > position,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(25)
                }, $"Grid '{_gridDescription}' did not materialize a row at current view position {position} within the operation timeout.");
            if (rows.Length > 0 && rows[0].Item is not null)
            {
                var identity = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch<GridRowPositionIdentity?>(() =>
                {
                    _ = budget.Remaining;
                    var grid = Inner.Control;
                    var currentRows = IndexModelRows(ReadModelRows(objectIdentity));
                    var current = ReadDisplayedItemAtPosition(grid, currentRows, rowPath, position);
                    if (current.Item is null) return null;
                    if (current.IsVisible) return CaptureUniqueIdentity(currentRows,
                        currentRows.Single(row => ReferenceEquals(row.Item, current.Item)));

                    _ = budget.Remaining;
                    if (!HeadlessGridRuntimeAccess.RevealRow(grid, current.Item)) return null;
                    grid.Dispatcher.RunJobs();
                    grid.UpdateLayout();
                    var refreshed = IndexModelRows(ReadModelRows(objectIdentity));
                    var revealed = ReadDisplayedItemAtPosition(grid, refreshed, rowPath, position);
                    return revealed.IsVisible && ReferenceEquals(revealed.Item, current.Item)
                        ? CaptureUniqueIdentity(refreshed, refreshed.Single(row => ReferenceEquals(row.Item, current.Item)))
                        : null;
                });
                return identity ?? throw new InvalidOperationException(
                    $"Grid '{AutomationId}' cannot prove the displayed position {position}: "
                    + "the visible rows do not establish their position in the current view.");
            }

            var row = rows[position];
            return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                CaptureUniqueIdentity(rows, row));

            GridRowPositionIdentity CaptureUniqueIdentity(IndexedHeadlessRow[] candidates, IndexedHeadlessRow selected)
            {
                var identities = candidates.Select(candidate => identityColumns
                    .Select(column => ReadCellSnapshot(candidate, column).DisplayText)
                    .ToArray()).ToArray();
                var selectedIndex = Array.IndexOf(candidates, selected);
                var selectedValues = identities[selectedIndex];
                if (identities.Count(values => values.SequenceEqual(selectedValues, StringComparer.Ordinal)) != 1)
                {
                    throw new InvalidOperationException(
                        $"Grid '{_gridDescription}' row at current view position {position} has a non-unique runtime key.");
                }

                if (objectIdentity) VerifyObjectRowPublication(selected, identityColumns);
                _ = budget.Remaining;
                return new GridRowPositionIdentity(selectedValues, IsUnique: true);
            }
        }

        private static (object? Item, bool IsVisible) ReadDisplayedItemAtPosition(
            Control grid,
            IReadOnlyList<IndexedHeadlessRow> rows,
            string rowPath,
            int position)
        {
            var items = rows.Select(static row => row.Item).ToArray();
            var visibleContexts = grid.GetVisualDescendants().OfType<Control>()
                .Where(candidate => candidate.IsEffectivelyVisible && candidate.Opacity > 0.01
                    && candidate.Bounds.Width > 0 && candidate.Bounds.Height > 0 && candidate.DataContext is not null)
                .Select(candidate => (Context: candidate.DataContext!, Point: candidate.TranslatePoint(default, grid), candidate.Bounds.Height))
                .Where(candidate => candidate.Point is { } point && point.Y >= 0 && point.Y < grid.Bounds.Height)
                .Select(candidate => (candidate.Context, candidate.Point!.Value.Y, candidate.Height));
            var positions = GridCurrentViewPositionResolver.ReadVisiblePositions(items, visibleContexts, rowPath);
            var hasAuthoritativeView = NativeGridSelectionAccess.TryReadCurrentDataView(grid, out var viewItems);
            return GridCurrentViewPositionResolver.FindItemAtPosition(
                hasAuthoritativeView ? viewItems : items, positions, position, hasAuthoritativeView);
        }

        public bool TryGetColumnIndex(string columnName, out int columnIndex)
        {
            if (string.IsNullOrWhiteSpace(columnName))
            {
                columnIndex = -1;
                return false;
            }

            var metadata = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                HeadlessGridRuntimeAccess.ReadColumnMetadata(Inner.Control));
            var matches = metadata.Names
                .Select(static (name, index) => (Name: name, Index: index))
                .Where(candidate => string.Equals(candidate.Name, columnName.Trim(), StringComparison.Ordinal)
                    || candidate.Index < metadata.Fields.Length
                        && string.Equals(metadata.Fields[candidate.Index], columnName.Trim(), StringComparison.Ordinal))
                .Take(2)
                .ToArray();
            columnIndex = matches.Length == 1 ? matches[0].Index : -1;
            return matches.Length == 1;
        }

        public GridRowResolution ResolveRow(GridRowSelector row, int timeoutMs) =>
            ResolveRow(MapRow(row), timeoutMs);

        public GridCellValueSnapshot ReadCell(GridCellAddress address, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(address);
            return ReadCell(MapRow(address.Row),
                ResolveRuntimeColumn(address.ColumnName, address.Row.FindColumnDefinition(address.ColumnName)), timeoutMs);
        }

        public string CopyCell(GridCellAddress address, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(address);
            return CopyCell(MapRow(address.Row),
                ResolveRuntimeColumn(address.ColumnName, address.Row.FindColumnDefinition(address.ColumnName)), timeoutMs);
        }

        public void EditCell(
            GridCellAddress address,
            GridCellValueEditRequest request,
            int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(address);
            ArgumentNullException.ThrowIfNull(request);
            EditCell(MapRow(address.Row),
                ResolveRuntimeColumn(address.ColumnName, address.Row.FindColumnDefinition(address.ColumnName)), request, timeoutMs);
        }

        public void OpenRow(GridRowSelector row, int timeoutMs) =>
            OpenRow(MapRow(row), timeoutMs);

        public void SelectRow(GridRowSelector row, int timeoutMs) =>
            SelectRow(MapRow(row), timeoutMs);

        public GridRowResolution ResolveRow(GridIndexedRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);

            var matches = FindMatchingRows(row, out var rowCount);
            var description = DescribeResolution(row, matches.Count, rowCount);
            return matches.Count switch
            {
                0 => GridRowResolution.NotFound(description),
                1 => GridRowResolution.Unique(description),
                _ => GridRowResolution.Ambiguous(matches.Count, description)
            };
        }

        public GridCellValueSnapshot ReadCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(column);
            var operation = System.Diagnostics.Stopwatch.StartNew();
            var match = ResolveUniqueRow(row, timeoutMs);
            column = WithRowIdentity(column, row);
            if (column.ReadsDisplayedText)
                return ReadPublishedCell(row, match, column, operation, timeoutMs);
            return column.UsesObjectRowIdentity
                ? AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    RequireCurrentObjectRow(match, required: true);
                    return ReadCellSnapshot(match, column);
                })
                : ReadCellSnapshot(match, column);
        }

        public string CopyCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            return ReadCell(row, column, timeoutMs).DisplayText ?? string.Empty;
        }

        public void EditCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            GridCellValueEditRequest request,
            int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(column);
            ArgumentNullException.ThrowIfNull(request);
            column = WithRowIdentity(column, row);
            var operation = System.Diagnostics.Stopwatch.StartNew();
            var match = ResolveUniqueRow(row, timeoutMs);
            if (match.Item is not null && column.UsesObjectRowIdentity)
            {
                var remaining = timeoutMs - (int)operation.ElapsedMilliseconds;
                if (remaining <= 0) throw new TimeoutException("The grid edit budget expired before materializing its target.");
                var targetCell = FindCatalogVisualCell(match, column, remaining);
                ValidateObjectEditBudget();
                _ = targetCell
                    ?? throw new InvalidOperationException(
                        $"Grid '{_gridDescription}' could not materialize the requested object row and column before editing.");
            }
            else if (match.Item is not null)
            {
                _ = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    RequireCurrentObjectRow(match, column.UsesObjectRowIdentity);
                    return HeadlessGridRuntimeAccess.ScrollIntoView(
                        Inner.Control,
                        match.Item,
                        match.RowIndex,
                        column);
                });
            }

            var activation = match.Item is null
                ? new HeadlessGridEditorActivation(false, null, "The resolved row has no source item.")
                : AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    ValidateObjectEditBudget();
                    RequireCurrentObjectRow(match, column.UsesObjectRowIdentity);
                    return HeadlessGridRuntimeAccess.ActivateEditor(
                        Inner.Control,
                        match.Item,
                        match.RowIndex,
                        column);
                });
            var transactionCompleted = false;
            try
            {
                ValidateObjectEditBudget();
                var editRequest = GridCellEditRequestValidation.CreateIndexedRequest(
                    match.RowIndex,
                    column.RuntimeColumnIndex ?? column.ColumnIndex,
                    request,
                    column.UsesObjectRowIdentity ? timeoutMs - (int)operation.ElapsedMilliseconds : timeoutMs,
                    request.EditorParts ?? column.EditorParts);
                var activeEditor = activation.ActiveEditor;
                AutomationElement? cell = null;
                if (activeEditor is null)
                {
                    activeEditor = WaitForActivatedEditor(activation);
                }

                if (activeEditor is not null
                    && request.EditorKind == GridCellEditorKind.ComboBox)
                {
                    cell = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                    {
                        var visualCell = activeEditor.GetVisualAncestors()
                            .OfType<global::Avalonia.Controls.DataGridCell>()
                            .FirstOrDefault()
                            ?? HeadlessGridRuntimeAccess.FindCell(
                                Inner.Control, match.Item!, column, _gridDescription);
                        return visualCell is null
                            ? null
                            : AutomationElement.WrapControl(visualCell);
                    });
                }
                else if (activeEditor is null)
                {
                    var remaining = timeoutMs - (int)operation.ElapsedMilliseconds;
                    cell = remaining > 0
                        ? FindCatalogVisualCell(match, column, remaining)
                        : null;
                }

                var editorRoot = request.EditorKind == GridCellEditorKind.ComboBox
                    ? cell?.Control ?? activeEditor
                    : activeEditor ?? cell?.Control;
                if (editorRoot is null)
                {
                    throw new InvalidOperationException(
                        $"Visual grid '{AutomationId}' did not expose a writable active editor or materialize a visible cell "
                        + $"for source field '{column.SourceFieldName}' and row "
                        + $"'{match.Item?.GetType().FullName ?? match.RowIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}'. "
                        + $"Editor activation details: {activation.FailureReason ?? "<none>"}.");
                }

                if (!TryWriteCellValue(editorRoot, editRequest, activeEditor,
                        () => { ValidateObjectEditBudget(); RequireObjectEditTarget(match, column, editorRoot); }))
                {
                    var observedControls = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                        ReadCellControls(editorRoot)
                            .Select(static control => control.GetType().FullName ?? control.GetType().Name)
                            .Distinct(StringComparer.Ordinal)
                            .ToArray());
                    throw new InvalidOperationException(
                        $"Visual grid cell for source field '{column.SourceFieldName}' in grid '{AutomationId}' "
                        + $"does not expose a writable '{request.EditorKind}' editor. "
                        + $"Editor activation started: {activation.Started}; "
                        + $"activation details: {activation.FailureReason ?? "<none>"}; "
                        + $"active editor: {activeEditor?.GetType().FullName ?? "<none>"}; "
                        + $"cell controls: {string.Join(", ", observedControls)}.");
                }

                ValidateObjectEditBudget();
                var invoked = InvokeEditorButton(
                    editorRoot,
                    request.CommitMode == GridCellEditCommitMode.Cancel
                        ? editRequest.EditorParts?.CancelButton
                        : editRequest.EditorParts?.ConfirmButton);
                if (!invoked)
                {
                    var completed = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                        HeadlessGridRuntimeAccess.FinishEditing(Inner.Control, request.CommitMode));
                    if (!completed
                        && (activeEditor is not null
                            || activation.Started
                            || request.CommitMode == GridCellEditCommitMode.Cancel))
                    {
                        throw new NotSupportedException(
                            $"Visual grid '{AutomationId}' does not expose a provider-neutral "
                            + $"'{request.CommitMode}' editor completion action.");
                    }

                    transactionCompleted = completed;
                }
                else
                {
                    transactionCompleted = true;
                }
            }
            finally
            {
                if (activation.Started && !transactionCompleted)
                {
                    _ = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                        HeadlessGridRuntimeAccess.FinishEditing(
                            Inner.Control,
                            GridCellEditCommitMode.Cancel));
                }
            }

            void ValidateObjectEditBudget()
            {
                if (column.UsesObjectRowIdentity && operation.ElapsedMilliseconds >= timeoutMs)
                    throw new TimeoutException("The grid edit budget expired before acting on the object row.");
            }

            global::Avalonia.Controls.Control? WaitForActivatedEditor(
                HeadlessGridEditorActivation candidate)
            {
                var editor = candidate.ActiveEditor;
                if (!candidate.InvocationAttempted || editor is not null)
                {
                    return editor;
                }

                var waitDeadline = Math.Min(
                    timeoutMs,
                    operation.ElapsedMilliseconds + 500);
                while (editor is null && operation.ElapsedMilliseconds < waitDeadline)
                {
                    var remaining = timeoutMs - (int)operation.ElapsedMilliseconds;
                    if (remaining <= 0)
                    {
                        break;
                    }

                    Thread.Sleep(Math.Min(20, remaining));
                    editor = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                        HeadlessGridRuntimeAccess.ReadActiveEditor(Inner.Control));
                }

                return editor;
            }
        }

        public void OpenRow(GridIndexedRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            var operation = System.Diagnostics.Stopwatch.StartNew();
            var active = this;
            var intent = Inner.PointerIntent;
            var preparation = new HeadlessPointerPreparation(intent, () => TimeSpan.FromMilliseconds(Remaining()));
            var originalDownAttempted = false;
            var rowPaths = row.Conditions
                .Select(static condition => condition.Column.CellContext.RowPath)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                BringIntoOuterViewport(Inner.Control));

            object? revealedItem = null;
            Control? broughtTarget = null;
            var focusPrepared = false;
            while (true)
            {
                // Resolve the key again after navigation or layout, which can replace row containers and items.
                var match = active.ResolveUniqueRow(row, Remaining());
                var objectIdentity = UsesObjectIdentity(row);
                OpenRowAttempt result;
                try
                {
                    result = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                    {
                        _ = Remaining();
                        if (!focusPrepared)
                        {
                            focusPrepared = true;
                            if (!active.Inner.Control.IsKeyboardFocusWithin)
                            {
                                active.Inner.Control.Focus();
                                RefreshLayout();
                                return OpenRowAttempt.ResolveAgain;
                            }
                        }

                        var target = active.FindOpenRowTarget(match, rowPaths, objectIdentity);
                        if (target is not null && !ReferenceEquals(broughtTarget, target) && BringIntoOuterViewport(target))
                        {
                            broughtTarget = target;
                            return OpenRowAttempt.ResolveAgain;
                        }

                        var topLevel = target is not null ? TopLevel.GetTopLevel(target) : null;
                        var visible = target is not null && topLevel is not null
                            ? GetVisibleRowBounds(target, topLevel) : default;
                        if ((visible.Width <= 0 || visible.Height <= 0) && match.Item is { } item)
                        {
                            if (ReferenceEquals(revealedItem, item))
                                return OpenRowAttempt.AwaitContainer;

                            _ = Remaining();
                            if (HeadlessGridRuntimeAccess.RevealRow(active.Inner.Control, item, objectIdentity))
                            {
                                revealedItem = item;
                                RefreshLayout();
                                return OpenRowAttempt.ResolveAgain;
                            }
                        }

                        if (target is null)
                            throw new NotSupportedException(
                                $"Visual grid '{_gridDescription}' does not expose a visible row target for opening the stable row.");
                        if (topLevel is null)
                            throw new InvalidOperationException(
                                $"Visual grid '{_gridDescription}' row target has no owning top-level window.");

                        var point = GetVisibleRowPoint(target, topLevel, visible, preparation);
                        active.RequireCurrentObjectRow(match, objectIdentity);
                        if (objectIdentity && !ReferenceEquals(target.DataContext, match.Item)
                            && !(target.DataContext is { } context && rowPaths.Any(path =>
                                GridPropertyValueReader.TryReadPath(context, path, out var current)
                                && ReferenceEquals(current, match.Item))))
                            throw new InvalidOperationException($"Grid '{_gridDescription}' row target was recycled before the double click.");
                        _ = Remaining();
                        // A handler may perform its action and then throw. Never recover/replay after this boundary.
                        originalDownAttempted = true;
                        try { topLevel.MouseDown(point, MouseButton.Left); }
                        finally { topLevel.MouseUp(point, MouseButton.Left); }
                        preparation.RequireOriginalHit(target, topLevel, point);
                        _ = Remaining();
                        try { topLevel.MouseDown(point, MouseButton.Left); }
                        finally { topLevel.MouseUp(point, MouseButton.Left); }
                        active.Inner.Control.Dispatcher.RunJobs();
                        return OpenRowAttempt.Opened;
                    });
                }
                catch (HeadlessPointerOcclusion occlusion) when (!originalDownAttempted)
                {
                    preparation.Recover(occlusion, () =>
                    {
                        var probe = new HeadlessVisualGridControl(_searchRoot, intent!.Resolve());
                        var current = probe.ResolveUniqueRow(row, Remaining());
                        return Session.HeadlessRuntime.Dispatch(() => probe.FindOpenRowTarget(current, rowPaths, objectIdentity)
                            ?? throw new InvalidOperationException("The original stable row no longer has a pointer target."));
                    }, static (target, owner) => HeadlessPointerPreparation.VisibleBounds(target, owner).Center);
                    // Dismiss handlers may replace the entire grid, not just a row container.
                    var refreshed = intent!.Resolve();
                    refreshed.PointerIntent = intent;
                    active = new HeadlessVisualGridControl(_searchRoot, refreshed);
                    revealedItem = null;
                    broughtTarget = null;
                    focusPrepared = false;
                    continue;
                }

                if (result == OpenRowAttempt.Opened) return;
                if (result == OpenRowAttempt.AwaitContainer) Thread.Sleep(Math.Min(20, Remaining()));
            }

            void RefreshLayout()
            {
                active.Inner.Control.Dispatcher.RunJobs();
                TopLevel.GetTopLevel(active.Inner.Control)?.UpdateLayout();
            }

            int Remaining()
            {
                var remaining = timeoutMs - (int)operation.ElapsedMilliseconds;
                return remaining > 0
                    ? remaining
                    : throw new TimeoutException($"Grid '{_gridDescription}' row opening exceeded its timeout.");
            }
        }

        private enum OpenRowAttempt { ResolveAgain, AwaitContainer, Opened }

        private Point GetVisibleRowPoint(Control target, TopLevel topLevel, Rect visible, HeadlessPointerPreparation preparation)
        {
            if (target.IsEffectivelyVisible && visible.Width > 0 && visible.Height > 0)
            {
                var point = visible.Center;
                topLevel.MouseMove(point);
                preparation.RequireOriginalHit(target, topLevel, point);
                return point;
            }

            throw new InvalidOperationException(
                $"Visual grid '{_gridDescription}' stable row is occluded or outside its clipped viewport ({visible}).");
        }

        private static Rect GetVisibleRowBounds(Control target, TopLevel topLevel) =>
            HeadlessPointerPreparation.VisibleBounds(target, topLevel);

        private static bool BringIntoOuterViewport(Control target)
        {
            var clipped = target.GetVisualAncestors()
                .OfType<ScrollViewer>()
                .Any(scroll => target.TranslatePoint(
                        new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), scroll)
                    is not { } center
                    || center.Y < 0
                    || center.Y >= scroll.Bounds.Height);
            if (!clipped)
            {
                return false;
            }

            target.BringIntoView();
            target.Dispatcher.RunJobs();
            TopLevel.GetTopLevel(target)?.UpdateLayout();
            return true;
        }

        private Control? FindOpenRowTarget(
            IndexedHeadlessRow row,
            IReadOnlyList<string> rowPaths,
            bool referenceOnly = false)
        {
            if (row.VisualRow is not null)
            {
                return row.VisualRow.Control;
            }

            if (row.Item is null)
            {
                return null;
            }

            if (Inner.Control.Bounds.Width <= 0 || Inner.Control.Bounds.Height <= 0)
            {
                return null;
            }

            var candidates = Inner.Control.GetVisualDescendants()
                .OfType<Control>()
                .Where(candidate => candidate.IsEffectivelyVisible
                    && candidate.Bounds.Width > 0
                    && candidate.Bounds.Height > 0
                    && candidate.DataContext is { } context
                    && (ReferenceEquals(context, row.Item)
                        || rowPaths.Any(path => GridPropertyValueReader.TryReadPath(
                            context,
                            path,
                            out var candidateRow)
                        && (ReferenceEquals(candidateRow, row.Item)
                            || !referenceOnly && Equals(candidateRow, row.Item)))))
                .ToArray();
            var rowContainers = candidates
                .Where(candidate => ReferenceEquals(candidate.DataContext, row.Item)
                    && !candidate.GetVisualAncestors().OfType<Control>()
                        .TakeWhile(ancestor => !ReferenceEquals(ancestor, Inner.Control))
                        .Any(ancestor => ReferenceEquals(ancestor.DataContext, row.Item)));
            var targets = rowContainers.Concat(candidates).Distinct().ToArray();
            return targets.FirstOrDefault(candidate => TopLevel.GetTopLevel(candidate) is { } topLevel
                    && GetVisibleRowBounds(candidate, topLevel) is { Width: > 0, Height: > 0 })
                ?? targets.FirstOrDefault();
        }

        public void SelectRow(GridIndexedRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "select grid row");
            var match = ResolveUniqueRow(row, budget.RemainingMilliseconds);
            EnsureVisualRow(match);
            if (match.Item is null)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' resolved the stable row without its source item; selection cannot be confirmed.");
            }

            var selected = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                RequireCurrentObjectRow(match, UsesObjectIdentity(row));
                return HeadlessGridRuntimeAccess.SelectRow(Inner.Control, match.Item, UsesObjectIdentity(row));
            });
            while (selected)
            {
                if (AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                        HeadlessGridRuntimeAccess.IsRowSelected(Inner.Control, match.Item, UsesObjectIdentity(row))))
                {
                    return;
                }

                Thread.Sleep(Math.Min(20, budget.RemainingMilliseconds));
            }

            throw new InvalidOperationException(
                $"Grid '{AutomationId}' did not confirm selection of the stable row within {timeoutMs} ms.");
        }

        public void EditCell(GridCellEditRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            var cell = FindVisualCell(request.RowIndex, request.ColumnIndex)
                ?? throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] was not found in grid '{AutomationId}'.");

            // Preserve the legacy index-based contract: before declarative editor parts existed,
            // Cancel was a no-op and therefore could not mutate the underlying value. Catalog-backed
            // editors that declare a real cancel part still exercise the full edit/cancel lifecycle.
            if (request.CommitMode == GridCellEditCommitMode.Cancel
                && request.EditorParts?.CancelButton is null)
            {
                return;
            }

            if (!TryWriteCellValue(cell.Control, request))
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose a writable '{request.EditorKind}' editor.");
            }

            var invoked = InvokeEditorButton(
                cell.Control,
                request.CommitMode == GridCellEditCommitMode.Cancel
                    ? request.EditorParts?.CancelButton
                    : request.EditorParts?.ConfirmButton);
            if (request.CommitMode == GridCellEditCommitMode.Cancel && !invoked)
            {
                throw new NotSupportedException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' requires a configured cancel button for Headless replay.");
            }
        }

        private AutomationElement? FindVisualCell(int rowIndex, int columnIndex)
        {
            if (string.IsNullOrWhiteSpace(AutomationId))
            {
                return null;
            }

            var expectedAutomationId = $"{AutomationId}_Row{rowIndex}_Cell{columnIndex}";
            return Inner.FindAllDescendants()
                .FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.AutomationId,
                        expectedAutomationId,
                        StringComparison.Ordinal));
        }

        private bool TryWriteCellValue(
            global::Avalonia.Controls.Control cell,
            GridCellEditRequest request,
            global::Avalonia.Controls.Control? activeEditor = null,
            Action? validateTarget = null)
        {
            if (request.EditorKind == GridCellEditorKind.SearchPicker)
            {
                return TryWriteSearchPicker(cell, request, activeEditor, validateTarget);
            }

            if (request.EditorKind == GridCellEditorKind.ComboBox)
            {
                return TryWriteComboBox(cell, request, activeEditor, validateTarget);
            }

            return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                validateTarget?.Invoke();
                var controls = ReadCellControls(cell);
                if (activeEditor is not null && !controls.Contains(activeEditor))
                {
                    controls.Insert(0, activeEditor);
                    foreach (var descendant in ControlTree.EnumerateDescendants(activeEditor).Reverse())
                    {
                        if (!controls.Contains(descendant))
                        {
                            controls.Insert(1, descendant);
                        }
                    }
                }

                var configuredInput = ResolveEditorPart(
                    cell,
                    request.EditorParts?.Input,
                    activeEditor);
                var preserveTypedEditorLifecycle = request.EditorKind == GridCellEditorKind.Number
                    && request.EditorParts?.UseKeyboardInput == true
                    && activeEditor is not null;
                if (configuredInput is not null && !preserveTypedEditorLifecycle)
                {
                    controls.Remove(configuredInput);
                    controls.Insert(0, configuredInput);
                }

                foreach (var candidate in controls)
                {
                    if (TryWriteTypedEditor(candidate, request))
                    {
                        return true;
                    }
                }

                return false;
            });
        }

        private static List<global::Avalonia.Controls.Control> ReadCellControls(
            global::Avalonia.Controls.Control cell)
        {
            return new[] { cell }
                .Concat(ControlTree.EnumerateDescendants(cell))
                .ToList();
        }

        private bool TryWriteComboBox(
            global::Avalonia.Controls.Control cell,
            GridCellEditRequest request,
            global::Avalonia.Controls.Control? activeEditor,
            Action? validateTarget = null)
        {
            var nativeCombos = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                validateTarget?.Invoke();
                var configured = ResolveEditorPart(cell, request.EditorParts?.Input, activeEditor);
                return configured is global::Avalonia.Controls.ComboBox combo
                    ? new[] { combo }
                    : ReadSearchPickerControls(cell, activeEditor)
                        .OfType<global::Avalonia.Controls.ComboBox>()
                        .Take(2)
                        .ToArray();
            });
            if (nativeCombos.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' active cell exposes multiple ComboBox editors.");
            }

            if (nativeCombos.Length == 1)
            {
                return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    validateTarget?.Invoke();
                    return TrySelectComboBoxItem(nativeCombos[0], request.Value);
                });
            }

            if (request.EditorParts?.Results is null)
            {
                return false;
            }

            var parts = request.EditorParts;
            HeadlessLocalComboBox.Select(
                $"grid '{AutomationId}'",
                activeEditor,
                request.Value,
                request.CommitMode == GridCellEditCommitMode.Commit,
                UiOperationTimeoutBudget.Start(request.TimeoutMs, "grid ComboBox selection"),
                () => Session.HeadlessRuntime.Dispatch(() => { validateTarget?.Invoke(); return ResolveEditorPart(cell, parts.Input, activeEditor); }),
                () => Session.HeadlessRuntime.Dispatch(() => { validateTarget?.Invoke(); return ResolveEditorPart(cell, parts.Results, activeEditor); }) is { } results
                    ? new(results)
                    : null,
                () =>
                {
                    if (!InvokeEditorButton(cell, parts.OpenButton))
                    {
                        throw new InvalidOperationException(
                            $"Grid '{AutomationId}' ComboBox open button was not found in the active cell.");
                    }
                }, ownerIntent: Inner.PointerIntent);
            return true;
        }

        private static List<global::Avalonia.Controls.Control> MaterializeSearchPickerControls(
            global::Avalonia.Controls.Control cell,
            List<global::Avalonia.Controls.Control> controls)
        {
            if (controls.OfType<global::Avalonia.Controls.TextBox>().Any()
                && controls.OfType<global::Avalonia.Controls.ListBox>().Any())
            {
                return controls;
            }

            foreach (var editor in controls
                         .OfType<global::Avalonia.Controls.Primitives.TemplatedControl>()
                         .ToArray())
            {
                editor.ApplyTemplate();
                controls = ReadCellControls(cell);
                if (controls.OfType<global::Avalonia.Controls.TextBox>().Any()
                    && controls.OfType<global::Avalonia.Controls.ListBox>().Any())
                {
                    break;
                }
            }

            return controls;
        }

        private bool TryWriteSearchPicker(
            global::Avalonia.Controls.Control cell,
            GridCellEditRequest request,
            global::Avalonia.Controls.Control? activeEditor,
            Action? validateTarget = null)
        {
            if (string.IsNullOrWhiteSpace(request.SearchText))
            {
                return false;
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var searchInputControl = WaitForSearchPickerInput(
                cell,
                request,
                activeEditor,
                stopwatch,
                validateTarget);
            if (searchInputControl is null)
            {
                throw CreateSearchPickerPartException(cell, request, "input", "was not found");
            }
            if (searchInputControl is not global::Avalonia.Controls.TextBox searchInput)
            {
                throw CreateSearchPickerPartException(
                    cell,
                    request,
                    "input",
                    $"expected TextBox but found '{searchInputControl.GetType().FullName}'");
            }

            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() => validateTarget?.Invoke());
            AutomationElement.WrapControl(searchInput).AsTextBox().Enter(request.SearchText);

            var openButton = request.EditorParts?.OpenButton;
            var remaining = RemainingMilliseconds(stopwatch, request.TimeoutMs);
            var initialWait = openButton is null
                ? remaining
                : Math.Max(1, remaining / 2);
            var selection = WaitForSearchPickerSelection(
                cell,
                request,
                activeEditor,
                stopwatch,
                initialWait,
                validateTarget);
            if (selection.Selected)
            {
                return true;
            }

            if (!selection.ResultsObserved && openButton is not null)
            {
                _ = RemainingMilliseconds(stopwatch, request.TimeoutMs);
                if (!InvokeEditorButton(cell, openButton, request))
                {
                    throw CreateSearchPickerPartException(cell, request, "open button", "was not found");
                }
            }

            remaining = request.TimeoutMs - (int)stopwatch.ElapsedMilliseconds;
            if (remaining > 0 && openButton is not null)
            {
                var finalSelection = WaitForSearchPickerSelection(
                    cell,
                    request,
                    activeEditor,
                    stopwatch,
                    remaining,
                    validateTarget);
                if (finalSelection.Selected)
                {
                    return true;
                }

                selection = (
                    false,
                    selection.ResultsObserved || finalSelection.ResultsObserved,
                    finalSelection.AvailableItems.Length > 0
                        ? finalSelection.AvailableItems
                        : selection.AvailableItems);
            }

            if (!selection.ResultsObserved)
            {
                throw CreateSearchPickerPartException(
                    cell,
                    request,
                    "results",
                    $"did not appear within {request.TimeoutMs}ms after entering search text");
            }

            var availableItems = selection.AvailableItems.Length == 0
                ? "<empty>"
                : string.Join(", ", selection.AvailableItems.Select(static item => $"'{item}'"));
            throw CreateSearchPickerPartException(
                cell,
                request,
                "results",
                $"did not expose exact item '{request.Value}' within {request.TimeoutMs}ms; available items: {availableItems}");
        }

        private global::Avalonia.Controls.Control? WaitForSearchPickerInput(
            global::Avalonia.Controls.Control cell,
            GridCellEditRequest request,
            global::Avalonia.Controls.Control? activeEditor,
            System.Diagnostics.Stopwatch stopwatch,
            Action? validateTarget = null)
        {
            do
            {
                var input = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    validateTarget?.Invoke();
                    var controls = ReadSearchPickerControls(cell, activeEditor);
                    var configured = ResolveEditorPart(
                        cell,
                        request.EditorParts?.Input,
                        activeEditor);
                    return configured is null
                        ? RequireUniqueSearchPickerControl<global::Avalonia.Controls.TextBox>(
                            controls,
                            "input",
                            request.EditorParts?.Input)
                        : configured;
                });
                if (input is not null)
                {
                    return input;
                }

                var remaining = request.TimeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining <= 0)
                {
                    return null;
                }

                Thread.Sleep(Math.Min(20, remaining));
            }
            while (true);
        }

        private List<global::Avalonia.Controls.Control> ReadSearchPickerControls(
            global::Avalonia.Controls.Control cell,
            global::Avalonia.Controls.Control? activeEditor)
        {
            var controls = ReadCellControls(cell);
            var currentEditor = activeEditor ?? HeadlessGridRuntimeAccess.ReadActiveEditor(Inner.Control);
            if (currentEditor is not null && !controls.Contains(currentEditor))
            {
                controls.Insert(0, currentEditor);
                foreach (var descendant in ControlTree.EnumerateDescendants(currentEditor).Reverse())
                {
                    if (!controls.Contains(descendant))
                    {
                        controls.Insert(1, descendant);
                    }
                }
            }

            return MaterializeSearchPickerControls(cell, controls);
        }

        private (bool Selected, bool ResultsObserved, string[] AvailableItems) WaitForSearchPickerSelection(
            global::Avalonia.Controls.Control cell,
            GridCellEditRequest request,
            global::Avalonia.Controls.Control? activeEditor,
            System.Diagnostics.Stopwatch stopwatch,
            int maximumWaitMilliseconds,
            Action? validateTarget = null)
        {
            var deadline = Math.Min(
                request.TimeoutMs,
                stopwatch.ElapsedMilliseconds + maximumWaitMilliseconds);
            var resultsObserved = false;
            var availableItems = Array.Empty<string>();
            do
            {
                var resultsControl = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    validateTarget?.Invoke();
                    var controls = ReadSearchPickerControls(cell, activeEditor);
                    var configured = ResolveEditorPart(
                        cell,
                        request.EditorParts?.Results,
                        activeEditor);
                    return configured is null
                        ? RequireUniqueSearchPickerControl<global::Avalonia.Controls.ListBox>(
                            controls,
                            "results",
                            request.EditorParts?.Results)
                        : configured;
                });
                if (resultsControl is global::Avalonia.Controls.ListBox results)
                {
                    resultsObserved = true;
                    var list = AutomationElement.WrapControl(results).AsListBox();
                    availableItems = list.Items
                        .Select(static item => item.Text ?? string.Empty)
                        .ToArray();
                    var matchingItems = availableItems
                        .Where(item => GridSelectionText.Equals(item, request.Value))
                        .ToArray();
                    if (matchingItems.Length > 1)
                    {
                        throw CreateSearchPickerPartException(
                            cell,
                            request,
                            "results",
                            $"contains {matchingItems.Length} items with exact caption '{request.Value}'");
                    }
                    if (matchingItems.Length == 1)
                    {
                        list.SelectItemExact(matchingItems[0]);
                        return (true, true, availableItems);
                    }
                }
                else if (resultsControl is not null)
                {
                    throw CreateSearchPickerPartException(
                        cell,
                        request,
                        "results",
                        $"expected ListBox but found '{resultsControl.GetType().FullName}'");
                }

                if (stopwatch.ElapsedMilliseconds >= deadline)
                {
                    return (false, resultsObserved, availableItems);
                }

                Thread.Sleep(Math.Min(20, Math.Max(1, (int)(deadline - stopwatch.ElapsedMilliseconds))));
            }
            while (true);
        }

        private static TControl? RequireUniqueSearchPickerControl<TControl>(
            IReadOnlyList<global::Avalonia.Controls.Control> controls,
            string partName,
            GridRelativeLocator? locator)
            where TControl : global::Avalonia.Controls.Control
        {
            if (locator is not null)
            {
                return null;
            }

            var matches = controls.OfType<TControl>().Take(2).ToArray();
            return matches.Length switch
            {
                0 => null,
                1 => matches[0],
                _ => throw new InvalidOperationException(
                    $"Grid SearchPicker {partName} is ambiguous: found multiple '{typeof(TControl).FullName}' controls.")
            };
        }

        private static int RemainingMilliseconds(System.Diagnostics.Stopwatch stopwatch, int timeoutMs)
        {
            var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                throw new TimeoutException("The Headless grid SearchPicker operation exceeded its timeout.");
            }

            return remaining;
        }

        private static bool TryWriteTypedEditor(global::Avalonia.Controls.Control control, GridCellEditRequest request)
        {
            if (request.EditorKind == GridCellEditorKind.Number
                && request.NumericInput is null
                && HeadlessGridRuntimeAccess.TrySetNumericEditorValue(control, request.Value))
            {
                return true;
            }

            switch (control)
            {
                case global::Avalonia.Controls.DatePicker datePicker
                    when request.EditorKind == GridCellEditorKind.Date:
                    datePicker.SelectedDate = ParseDate(request.Value);
                    return true;
                case global::Avalonia.Controls.TimePicker timePicker
                    when request.EditorKind == GridCellEditorKind.Time:
                    timePicker.SelectedTime = ParseTime(request.Value);
                    return true;
                case global::Avalonia.Controls.ComboBox comboBox
                    when request.EditorKind == GridCellEditorKind.ComboBox:
                    return TrySelectComboBoxItem(comboBox, request.Value);
                case global::Avalonia.Controls.CheckBox checkBox
                    when request.EditorKind == GridCellEditorKind.CheckBox
                         && bool.TryParse(request.Value, out var isChecked):
                    checkBox.IsChecked = isChecked;
                    return true;
                case global::Avalonia.Controls.TextBox textBox
                    when request.EditorKind is GridCellEditorKind.Text
                        or GridCellEditorKind.Number
                        or GridCellEditorKind.Date
                        or GridCellEditorKind.Time
                        or GridCellEditorKind.Color:
                    textBox.Text = request.EditorKind switch
                    {
                        GridCellEditorKind.Color => ColorValue.Normalize(request.Value),
                        GridCellEditorKind.Number => request.NumericInput?.Text ?? request.Value,
                        _ => request.Value
                    };
                    return true;
                default:
                    return false;
            }
        }

        private bool InvokeEditorButton(
            global::Avalonia.Controls.Control cell,
            GridRelativeLocator? locator,
            GridCellEditRequest? request = null)
        {
            if (locator is null)
            {
                return false;
            }

            var control = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                ResolveEditorPart(cell, locator));
            if (control is null)
            {
                return false;
            }

            try
            {
                AutomationElement.WrapControl(control).Click();
                return true;
            }
            catch (InvalidOperationException exception) when (request is not null)
            {
                throw CreateSearchPickerPartException(
                    cell,
                    request,
                    "open button",
                    $"control '{control.GetType().FullName}' is not semantically invokable: {exception.Message}");
            }
        }

        private InvalidOperationException CreateSearchPickerPartException(
            global::Avalonia.Controls.Control cell,
            GridCellEditRequest request,
            string partName,
            string reason)
        {
            var parts = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                DescribeSearchPickerParts(cell, request.EditorParts));
            return new InvalidOperationException(
                $"Grid '{AutomationId}' SearchPicker {partName} {reason}. Configured parts: {parts}");
        }

        private string DescribeSearchPickerParts(
            global::Avalonia.Controls.Control cell,
            GridCellEditorParts? parts)
        {
            var configuredParts = string.Join(
                "; ",
                new[]
                {
                    DescribeSearchPickerPart(cell, "Input", parts?.Input),
                    DescribeSearchPickerPart(cell, "Results", parts?.Results),
                    DescribeSearchPickerPart(cell, "OpenButton", parts?.OpenButton),
                    DescribeSearchPickerPart(cell, "ConfirmButton", parts?.ConfirmButton)
                });
            var relevantCandidates = ReadSearchPickerControls(cell, null)
                .Where(static candidate =>
                    !string.IsNullOrWhiteSpace(AutomationProperties.GetAutomationId(candidate))
                    || candidate is global::Avalonia.Controls.TextBox
                    or global::Avalonia.Controls.ListBox
                    or global::Avalonia.Controls.Button
                    or global::Avalonia.Controls.Primitives.ToggleButton
                    or global::Avalonia.Controls.MenuItem)
                .ToArray();
            var candidates = relevantCandidates
                .Take(20)
                .Select(static candidate =>
                    $"{candidate.GetType().FullName}"
                    + $"[AutomationId='{AutomationProperties.GetAutomationId(candidate)}', "
                    + $"attached={candidate.IsAttachedToVisualTree()}, "
                    + $"visible={candidate.IsEffectivelyVisible}, "
                    + $"focusable={candidate.Focusable}]")
                .ToArray();
            var omitted = relevantCandidates.Length - candidates.Length;

            return configuredParts
                + "; discovered cell/editor controls: "
                + (candidates.Length == 0 ? "<none>" : string.Join(", ", candidates))
                + (omitted > 0 ? $", ... ({omitted} more)" : string.Empty);
        }

        private string DescribeSearchPickerPart(
            global::Avalonia.Controls.Control cell,
            string name,
            GridRelativeLocator? locator)
        {
            if (locator is null)
            {
                return $"{name}=not configured";
            }

            try
            {
                var match = ResolveEditorPart(cell, locator);
                return match is null
                    ? $"{name}={locator.Scope}/{locator.LocatorKind}:{locator.LocatorValue} -> missing"
                    : $"{name}={locator.Scope}/{locator.LocatorKind}:{locator.LocatorValue} -> {match.GetType().FullName}";
            }
            catch (InvalidOperationException exception)
            {
                return $"{name}={locator.Scope}/{locator.LocatorKind}:{locator.LocatorValue} -> {exception.Message}";
            }
        }

        private global::Avalonia.Controls.Control? ResolveEditorPart(
            global::Avalonia.Controls.Control cell,
            GridRelativeLocator? locator,
            global::Avalonia.Controls.Control? activeEditor = null)
        {
            if (locator is null)
            {
                return null;
            }

            if (locator.Scope == GridRelativeLocatorScope.EditorRoot)
            {
                var currentEditor = activeEditor ?? HeadlessGridRuntimeAccess.ReadActiveEditor(Inner.Control);
                if (currentEditor is not null
                    && currentEditor.IsEffectivelyVisible)
                {
                    var activeMatches = FindEditorPartMatches(
                        currentEditor,
                        locator,
                        requireVisualAttachment: false);
                    if (activeMatches.Length > 0)
                    {
                        return RequireUniqueEditorPart(activeMatches, locator);
                    }
                }

                var matchingRoots = cell.GetVisualChildren()
                    .OfType<global::Avalonia.Controls.Control>()
                    .Where(static root => root.IsEffectivelyVisible)
                    .Select(root => new
                    {
                        Root = root,
                        Matches = FindEditorPartMatches(
                            root,
                            locator,
                            requireVisualAttachment: false)
                    })
                    .Where(static candidate => candidate.Matches.Length > 0)
                    .Take(2)
                    .ToArray();
                if (matchingRoots.Length > 1)
                {
                    throw CreateAmbiguousEditorPartException(locator);
                }

                if (matchingRoots.Length == 1)
                {
                    return RequireUniqueEditorPart(matchingRoots[0].Matches, locator);
                }

                return null;
            }

            var scopeRoot = locator.Scope switch
            {
                GridRelativeLocatorScope.Cell => cell,
                GridRelativeLocatorScope.Row => cell
                    .GetVisualAncestors()
                    .OfType<global::Avalonia.Controls.Control>()
                    .TakeWhile(candidate => !ReferenceEquals(candidate, Inner.Control))
                    .Where(candidate => ReferenceEquals(candidate.DataContext, cell.DataContext))
                    .LastOrDefault() ?? cell,
                GridRelativeLocatorScope.GridRoot => Inner.Control,
                GridRelativeLocatorScope.DetachedPopup => _searchRoot.Control,
                _ => cell
            };
            var scopedMatches = FindEditorPartMatches(scopeRoot, locator);
            if (scopedMatches.Length > 0 || locator.Scope != GridRelativeLocatorScope.DetachedPopup)
            {
                return RequireUniqueEditorPart(scopedMatches, locator);
            }

            if (!HasOpenPopupOwner(cell) && !HasOpenPopupOwner(Inner.Control))
            {
                return null;
            }

            return RequireUniqueEditorPart(
                FindEditorPartMatches(_searchRoot.Control, locator, requireVisualAttachment: false),
                locator);
        }

        private static bool HasOpenPopupOwner(global::Avalonia.Controls.Control cell)
        {
            return new[] { cell }
                .Concat(ControlTree.EnumerateDescendants(cell))
                .Any(static candidate =>
                    candidate is global::Avalonia.Controls.Primitives.Popup { IsOpen: true }
                    || GridPropertyValueReader.TryReadProperty(candidate, "IsPopupOpen", out var value)
                        && value is true);
        }

        private static global::Avalonia.Controls.Control[] FindEditorPartMatches(
            global::Avalonia.Controls.Control scopeRoot,
            GridRelativeLocator locator,
            bool requireVisualAttachment = true)
        {
            return new[] { scopeRoot }
                .Concat(ControlTree.EnumerateDescendants(scopeRoot))
                .Where(candidate =>
                    (!requireVisualAttachment || candidate.IsAttachedToVisualTree())
                    && candidate.IsEffectivelyVisible)
                .Where(candidate => locator.LocatorKind switch
                {
                    UiLocatorKind.AutomationId => string.Equals(
                        AutomationProperties.GetAutomationId(candidate),
                        locator.LocatorValue,
                        StringComparison.Ordinal),
                    UiLocatorKind.Name => string.Equals(
                        AutomationElement.ReadControlName(candidate),
                        locator.LocatorValue,
                        StringComparison.Ordinal),
                    _ => false
                })
                .Take(2)
                .ToArray();
        }

        private global::Avalonia.Controls.Control? RequireUniqueEditorPart(
            global::Avalonia.Controls.Control[] matches,
            GridRelativeLocator locator)
        {
            if (matches.Length > 1)
            {
                throw CreateAmbiguousEditorPartException(locator);
            }

            return matches.Length == 1 ? matches[0] : null;
        }

        private InvalidOperationException CreateAmbiguousEditorPartException(GridRelativeLocator locator)
        {
            return new InvalidOperationException(
                $"Grid editor part '{locator.LocatorKind}:{locator.LocatorValue}' is ambiguous "
                + $"within scope '{locator.Scope}' of the active cell in grid '{_gridDescription}'.");
        }

        private static bool TrySelectComboBoxItem(global::Avalonia.Controls.ComboBox comboBox, string itemText)
        {
            var items = comboBox.Items?.Cast<object?>().ToArray() ?? Array.Empty<object?>();
            var normalizedTarget = NormalizeLookupText(itemText);
            for (var index = 0; index < items.Length; index++)
            {
                var item = items[index];
                if (!string.Equals(NormalizeLookupText(ReadComboBoxItemText(item)), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                comboBox.SelectedIndex = index;
                comboBox.SelectedItem = item;
                return true;
            }

            return false;
        }

        private static string? ReadComboBoxItemText(object? item)
        {
            return item switch
            {
                null => null,
                global::Avalonia.Controls.ComboBoxItem comboBoxItem => comboBoxItem.Content?.ToString(),
                global::Avalonia.Controls.ContentControl contentControl => contentControl.Content?.ToString(),
                _ => item.ToString()
            };
        }

        private static DateTimeOffset? ParseDate(string value)
        {
            if (DateTimeOffset.TryParseExact(
                    value,
                    "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out var exactDate))
            {
                return exactDate.Date;
            }

            if (DateTimeOffset.TryParse(
                    value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out var invariantDate))
            {
                return invariantDate.Date;
            }

            if (DateTimeOffset.TryParse(
                    value,
                    System.Globalization.CultureInfo.CurrentCulture,
                    System.Globalization.DateTimeStyles.None,
                    out var currentCultureDate))
            {
                return currentCultureDate.Date;
            }

            throw new InvalidOperationException($"Grid cell date value '{value}' could not be parsed.");
        }

        private static TimeSpan ParseTime(string value)
        {
            if (TimeSpan.TryParseExact(value, "c", System.Globalization.CultureInfo.InvariantCulture, out var time)
                && time >= TimeSpan.Zero
                && time < TimeSpan.FromDays(1))
            {
                return time;
            }

            throw new InvalidOperationException($"Grid time value '{value}' is not a valid invariant time of day.");
        }

        private static string NormalizeLookupText(string? value)
        {
            return value?.Trim() ?? string.Empty;
        }

        private IGridRowControl[] ReadRows()
        {
            if (string.IsNullOrWhiteSpace(AutomationId))
            {
                return Array.Empty<IGridRowControl>();
            }

            var visualRows = ReadVisualRows()
                .Select(row => (IGridRowControl)new HeadlessVisualGridRowControl(row))
                .ToArray();
            if (visualRows.Length > 0)
            {
                return visualRows;
            }

            return ReadDataRows()
                .Select(values => (IGridRowControl)new HeadlessVisualGridDataRowControl(values))
                .ToArray();
        }

        private GridIndexedRowSelector MapRow(GridRowSelector row)
        {
            ArgumentNullException.ThrowIfNull(row);
            var mapped = new GridIndexedRowSelector(row.Conditions.Select(condition =>
                new GridIndexedCellCondition(
                    ResolveRuntimeColumn(condition.ColumnName, row.FindColumnDefinition(condition.ColumnName)),
                    condition.Value)));
            return row.HasDeclaredUniqueIdentity ? mapped.WithDeclaredUniqueIdentity() : mapped;
        }

        private GridRuntimeColumn ResolveRuntimeColumn(string columnName, GridColumnDefinition? configuration)
        {
            if (!TryGetColumnIndex(columnName, out var columnIndex) && configuration?.IsObjectKey != true)
            {
                throw new InvalidOperationException(
                    $"Grid column '{columnName}' was not found in grid '{AutomationId}'. "
                    + $"Available columns: {string.Join(", ", ColumnNames)}.");
            }

            if (columnIndex < 0) columnIndex = 0;

            return new GridRuntimeColumn(
                columnIndex,
                configuration?.SourceFieldName ?? columnName.Trim(),
                configuration?.DisplayValuePath,
                configuration?.FormatString,
                configuration?.CultureName,
                configuration?.ValueKind ?? GridCellValueNormalizer.InferValueKind(configuration?.EditorKind),
                configuration?.EditorKind,
                configuration?.EditorParts)
            {
                RuntimeColumnIndex = columnIndex,
                RuntimeColumnName = configuration?.RuntimeColumnName ?? columnName.Trim(),
                RowIdentityAutomationProperty = configuration?.RowIdentityAutomationProperty,
                IsObjectKey = configuration?.IsObjectKey == true,
                ReadsDisplayedText = configuration?.ReadsDisplayedText == true,
                BooleanTrueDisplayText = configuration?.BooleanTrueDisplayText,
                BooleanFalseDisplayText = configuration?.BooleanFalseDisplayText
            };
        }

        private IndexedHeadlessRow ResolveUniqueRow(GridIndexedRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            List<IndexedHeadlessRow> matches;
            int rowCount;
            do
            {
                matches = FindMatchingRows(row, out rowCount);
                if (matches.Count == 1)
                {
                    if (UsesObjectIdentity(row))
                        AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                            VerifyObjectRowPublication(matches[0], row.Conditions.Select(static condition => condition.Column).ToArray()));
                    return matches[0];
                }

                if (matches.Count > 1 || stopwatch.ElapsedMilliseconds >= timeoutMs)
                {
                    break;
                }

                Thread.Sleep(Math.Min(20, Math.Max(1, timeoutMs - (int)stopwatch.ElapsedMilliseconds)));
            }
            while (true);

            throw new InvalidOperationException(
                $"Grid row selector matched {matches.Count} rows in grid '{AutomationId}'; expected exactly one. "
                + DescribeResolution(row, matches.Count, rowCount));
        }

        private List<IndexedHeadlessRow> FindMatchingRows(
            GridIndexedRowSelector selector,
            out int rowCount)
        {
            var rows = ReadIndexedRows(UsesObjectIdentity(selector));
            rowCount = rows.Length;
            return rows
                .Where(row => selector.Conditions.All(condition =>
                    string.Equals(
                        ReadCellSnapshot(row, condition.Column).DisplayText,
                        condition.ExpectedText,
                        StringComparison.Ordinal)))
                .ToList();
        }

        private IndexedHeadlessRow[] ReadIndexedRows(bool objectIdentity = false)
        {
            var sourceItems = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() => ReadModelRows(objectIdentity));
            if (sourceItems.Length > 0 || objectIdentity)
            {
                return IndexModelRows(sourceItems);
            }

            return ReadVisualRows()
                .Select(row => new IndexedHeadlessRow(
                    ParseVisualGridIndex(row.AutomationId, "_Row"),
                    null,
                    row))
                .Where(static row => row.RowIndex != int.MaxValue)
                .ToArray();
        }

        private object?[] ReadModelRows(bool objectIdentity) => objectIdentity
            ? ReadObjectIdentityView() : HeadlessGridRuntimeAccess.ReadSourceItems(Inner.Control);

        private static IndexedHeadlessRow[] IndexModelRows(object?[] items) =>
            items.Select(static (item, index) => new IndexedHeadlessRow(index, item, null)).ToArray();

        private AutomationElement? FindCatalogVisualCell(
            IndexedHeadlessRow row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            if (row.Item is null)
            {
                return FindVisualCell(row.RowIndex, column.RuntimeColumnIndex ?? column.ColumnIndex);
            }

            var gridDescription = AutomationId;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var structuralCell = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                var candidate = HeadlessGridRuntimeAccess.FindCell(
                    Inner.Control,
                    row.Item,
                    column,
                    gridDescription);
                if (candidate is not null)
                {
                    return candidate;
                }

                var scrolled = HeadlessGridRuntimeAccess.ScrollIntoView(
                    Inner.Control,
                    row.Item,
                    row.RowIndex,
                    column);
                if (!scrolled && column.UsesObjectRowIdentity)
                    _ = HeadlessGridRuntimeAccess.RevealRow(Inner.Control, row.Item, referenceOnly: true);
                RefreshGridLayout();

                return HeadlessGridRuntimeAccess.FindCell(
                    Inner.Control,
                    row.Item,
                    column,
                    gridDescription);
            });
            if (structuralCell is not null)
            {
                return new AutomationElement(structuralCell);
            }

            var indexedCell = column.UsesObjectRowIdentity ? null
                : FindVisualCell(row.RowIndex, column.RuntimeColumnIndex ?? column.ColumnIndex);
            while (indexedCell is null && stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
                Thread.Sleep(Math.Min(20, Math.Max(1, remaining)));
                structuralCell = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    RefreshGridLayout();
                    return HeadlessGridRuntimeAccess.FindCell(
                        Inner.Control,
                        row.Item,
                        column,
                        gridDescription);
                });
                if (structuralCell is not null)
                {
                    return new AutomationElement(structuralCell);
                }

                if (!column.UsesObjectRowIdentity)
                    indexedCell = FindVisualCell(row.RowIndex, column.RuntimeColumnIndex ?? column.ColumnIndex);
            }

            return indexedCell;

            void RefreshGridLayout()
            {
                Inner.Control.Dispatcher.RunJobs();
                if (Inner.Control is global::Avalonia.Controls.Primitives.TemplatedControl templatedGrid)
                {
                    templatedGrid.ApplyTemplate();
                }

                Inner.Control.UpdateLayout();
            }
        }

        private GridCellValueSnapshot ReadCellSnapshot(
            IndexedHeadlessRow row,
            GridRuntimeColumn column)
        {
            if (row.Item is not null)
            {
                if (column.IsObjectKey)
                    return new GridCellValueSnapshot(GridRowObjectKey.Get(row.Item), GridRowObjectKey.Get(row.Item));
                var rawValue = ReadPropertyPath(row.Item, column.SourceFieldName);
                return GridCellValueNormalizer.Normalize(_gridDescription, new GridCellValueSnapshot(
                    GridCellDisplayFormatter.Format(rawValue, cultureName: column.CultureName),
                    rawValue,
                    column.ValueKind)
                {
                    ValueSource = row.Item
                }, column);
            }

            if (row.VisualRow is null)
            {
                return new GridCellValueSnapshot(null, null, column.ValueKind);
            }

            var cells = new HeadlessVisualGridRowControl(row.VisualRow).Cells;
            var runtimeColumnIndex = column.RuntimeColumnIndex ?? column.ColumnIndex;
            var displayText = runtimeColumnIndex < cells.Count
                ? cells[runtimeColumnIndex].Value
                : null;
            return GridCellValueNormalizer.Normalize(_gridDescription,
                new GridCellValueSnapshot(displayText, displayText, column.ValueKind) { IsDisplayOnly = true },
                column);
        }

        private void EnsureVisualRow(IndexedHeadlessRow row)
        {
            if (FindVisualCell(row.RowIndex, 0) is not null || row.Item is null)
            {
                return;
            }

            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                var methods = Inner.Control.GetType()
                    .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                    .Where(static method => string.Equals(method.Name, "ScrollIntoView", StringComparison.Ordinal))
                    .OrderBy(static method => method.GetParameters().Length)
                    .ToArray();
                foreach (var method in methods)
                {
                    var parameters = method.GetParameters();
                    if (parameters.Length == 0 || !parameters[0].ParameterType.IsInstanceOfType(row.Item))
                    {
                        continue;
                    }

                    var arguments = new object?[parameters.Length];
                    arguments[0] = row.Item;
                    for (var index = 1; index < arguments.Length; index++)
                    {
                        arguments[index] = parameters[index].HasDefaultValue
                            ? parameters[index].DefaultValue
                            : null;
                    }

                    method.Invoke(Inner.Control, arguments);
                    break;
                }

                return true;
            });
        }

        private string DescribeResolution(
            GridIndexedRowSelector selector,
            int matchCount,
            int rowCount)
        {
            var conditions = string.Join(", ", selector.Conditions.Select(static condition =>
                $"column[{condition.ColumnIndex}]='{condition.ExpectedText}'"));
            return $"grid='{AutomationId}'; selector={conditions}; matches={matchCount}; rows={rowCount}";
        }

        private static object? ReadPropertyPath(object source, string? path)
        {
            return GridPropertyValueReader.TryReadPath(source, path, out var value)
                ? value
                : null;
        }


        private sealed record IndexedHeadlessRow(int RowIndex, object? Item, AutomationElement? VisualRow);

        private AutomationElement[] ReadVisualRows()
        {
            var rowPrefix = $"{AutomationId}_Row";
            return Inner.FindAllDescendants()
                .Where(candidate => IsVisualGridRow(candidate, rowPrefix))
                .OrderBy(candidate => ParseVisualGridIndex(candidate.AutomationId, "_Row"))
                .ToArray();
        }

        private IReadOnlyList<string>[] ReadDataRows()
        {
            var automationId = AutomationId;
            return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                return HeadlessGridRuntimeAccess.ReadSourceItems(Inner.Control)
                    .Select(item => ReadDisplayValues(item, automationId))
                    .Where(static values => values.Count > 0)
                    .ToArray();
            });
        }
    }

    private sealed class HeadlessVisualGridRowControl : IGridRowControl
    {
        private readonly AutomationElement _inner;

        public HeadlessVisualGridRowControl(AutomationElement inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public IReadOnlyList<IGridCellControl> Cells =>
            ReadCells().Select(cell => (IGridCellControl)new HeadlessVisualGridCellControl(cell)).ToArray();

        private AutomationElement[] ReadCells()
        {
            if (string.IsNullOrWhiteSpace(_inner.AutomationId))
            {
                return Array.Empty<AutomationElement>();
            }

            var cellPrefix = $"{_inner.AutomationId}_Cell";
            return _inner.FindAllDescendants()
                .Where(candidate => IsVisualGridCell(candidate, cellPrefix))
                .OrderBy(candidate => ParseVisualGridIndex(candidate.AutomationId, "_Cell"))
                .ToArray();
        }
    }

    private sealed class HeadlessVisualGridCellControl : IGridCellControl
    {
        private readonly AutomationElement _inner;

        public HeadlessVisualGridCellControl(AutomationElement inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public string Value => ReadVisualGridCellText(_inner) ?? string.Empty;
    }

    private sealed class HeadlessVisualGridDataRowControl : IGridRowControl
    {
        private readonly IReadOnlyList<string> _values;

        public HeadlessVisualGridDataRowControl(IReadOnlyList<string> values)
        {
            _values = values ?? throw new ArgumentNullException(nameof(values));
        }

        public IReadOnlyList<IGridCellControl> Cells =>
            _values.Select(value => (IGridCellControl)new HeadlessVisualGridDataCellControl(value)).ToArray();
    }

    private sealed record HeadlessVisualGridDataCellControl(string Value) : IGridCellControl;

    private sealed class HeadlessGridRowControl : IGridRowControl
    {
        private readonly GridRow _inner;

        public HeadlessGridRowControl(GridRow inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public IReadOnlyList<IGridCellControl> Cells =>
            _inner.Cells.Select(cell => (IGridCellControl)new HeadlessGridCellControl(cell)).ToArray();
    }

    private sealed class HeadlessGridCellControl : IGridCellValueControl
    {
        private readonly GridCell _inner;

        public HeadlessGridCellControl(GridCell inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public string Value => _inner.Value ?? string.Empty;

        public GridCellValueSnapshot ValueSnapshot => _inner.ValueSnapshot;
    }
}
