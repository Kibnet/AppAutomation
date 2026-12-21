using AppAutomation.FlaUI.Input;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation.GridAutomation;
using AppAutomation.FlaUI.Extensions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Input;
using Keyboard = AppAutomation.FlaUI.Input.ScopedKeyboard;
using FlaUI.Core.Patterns;
using FlaUI.Core.WindowsAPI;
using CultureInfo = System.Globalization.CultureInfo;
using DateTimeStyles = System.Globalization.DateTimeStyles;
using NumberStyles = System.Globalization.NumberStyles;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver
{
    internal static T ResolveVisibleGridEditorPart<T>(
        Func<T?> resolve,
        Func<T, bool> isVisible,
        Action<Func<bool>>? reveal,
        string missingMessage) where T : class
    {
        var target = resolve();
        if (target is not null && isVisible(target))
        {
            return target;
        }

        reveal?.Invoke(() => resolve() is { } current && isVisible(current));
        target = resolve();
        return target is not null && isVisible(target)
            ? target
            : throw new InvalidOperationException(missingMessage);
    }

    internal static bool IsEmptyNativeDateCellProjection(
        string? name,
        string? value,
        ControlType controlType,
        bool hasTextPattern,
        int descendantCount) =>
        NativeGridCellMatcher.IsEmptyDateProjection(name, value, controlType, hasTextPattern, descendantCount);

    internal static int SelectNativeCellBySourceField(
        string sourceFieldName,
        string? geometricallySelectedAutomationId,
        IReadOnlyList<string?> candidateAutomationIds,
        bool selectedIdBelongsToDifferentSourceField) =>
        NativeGridCellMatcher.SelectBySourceField(
            sourceFieldName,
            geometricallySelectedAutomationId,
            candidateAutomationIds,
            selectedIdBelongsToDifferentSourceField);

    internal static int? ResolveNativeGridRowIndex(int? rowIndex, int? firstCellIndex) =>
        NativeGridRowNormalizer.ResolveRowIndex(rowIndex, firstCellIndex);

    private sealed partial class FlaUiVisualGridControl :
        IGridUserActionControl,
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
        private readonly Window _searchRoot;
        private readonly IGridControl? _fallback;
        private readonly FlaUiPointerPreparation? _pointerPreparation = FlaUiPointerPreparation.Capture();
        private AutomationElement? _gridRoot;
        private NativeFlaUiRow[]? _prefetchedNativeRows;
        private int[] _nativeSignatureColumnIndexes = [];
        private GridRowAutomationProperty[] _nativeSignatureRowProperties = [];

        public FlaUiVisualGridControl(
            Window searchRoot,
            string automationId,
            IGridControl? fallback = null,
            AutomationElement? gridRoot = null)
        {
            _searchRoot = searchRoot ?? throw new ArgumentNullException(nameof(searchRoot));
            _fallback = fallback;
            _gridRoot = gridRoot;
            AutomationId = string.IsNullOrWhiteSpace(automationId)
                ? throw new ArgumentException("Automation id cannot be empty.", nameof(automationId))
                : automationId;
        }

        public string AutomationId { get; }

        private IDisposable EnterPointerPreparation() => FlaUiPointerPreparation.EnterCaptured(_pointerPreparation);

        public string Name => AutomationId;

        public bool IsEnabled => TryRead(() => FindGridRoot()?.IsEnabled)
            ?? _fallback?.IsEnabled
            ?? false;

        public IReadOnlyList<IGridRowControl> Rows =>
            ReadVisualRows();

        public IReadOnlyList<string> ColumnNames => ReadColumnNames();

        public IGridRowControl? GetRowByIndex(int index)
        {
            var row = ReadRows()
                .FirstOrDefault(candidate =>
                    ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row") == index);
            if (row is not null)
            {
                return new FlaUiVisualGridRowControl(row);
            }

            var cellRow = ReadCellRows()
                .FirstOrDefault(candidate => candidate.RowIndex == index);
            if (cellRow is not null && cellRow.Cells.Count > 0)
            {
                return new FlaUiVisualGridCellBackedRowControl(cellRow.Cells);
            }

            return _fallback?.GetRowByIndex(index);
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
            var stopwatch = Stopwatch.StartNew();
            if (!HasNativeDataRows(prefetchCells: false) && _fallback is IGridRowPositionIdentityControl availableFallback)
                return excludedIdentities.Count == 0
                    ? availableFallback.ReadFirstAvailableRowIdentity(identityColumns, rowPath, RemainingGridMilliseconds(stopwatch, timeoutMs))
                    : availableFallback.ReadFirstAvailableRowIdentity(identityColumns, rowPath, excludedIdentities, RemainingGridMilliseconds(stopwatch, timeoutMs));
            var indexes = identityColumns.Where(static column => column.RowIdentityAutomationProperty is null)
                .Select(ResolveRuntimeColumnIndex).Distinct().ToArray();
            var properties = identityColumns.Select(static column => column.RowIdentityAutomationProperty)
                .OfType<GridRowAutomationProperty>().Distinct().ToArray();
            var rows = indexes.Length == 0
                ? WaitForNativeDataRows(stopwatch, timeoutMs, includeCells: false)
                : WaitForNativeDataRows(stopwatch, timeoutMs, requiredCellIndexes: indexes);
            var snapshots = new List<NativeGridRowSnapshot>();
            var scroll = FindGridScrollState();
            AppendNativeRows(snapshots, rows, ReadGridScrollPosition(scroll), indexes, properties);
            var selected = snapshots.FirstOrDefault(IsAvailable);
            if (selected is null && excludedIdentities.Count > 0)
            {
                var startedAtTop = IsGridScrollAtBoundary(scroll, forward: false);
                _nativeSignatureColumnIndexes = indexes;
                _nativeSignatureRowProperties = properties;
                ScanAvailableRows();
                if (selected is null && !startedAtTop)
                {
                    MoveGridScrollToStart(scroll, stopwatch, timeoutMs);
                    scroll = FindGridScrollState();
                    ScanAvailableRows();
                }
            }
            if (selected is null) throw new InvalidOperationException($"Grid '{AutomationId}' has no other available data row.");
            return new GridRowPositionIdentity(ReadCapturedNativeIdentity(selected, identityColumns), IsUnique: false);

            bool IsAvailable(NativeGridRowSnapshot row)
            {
                var values = ReadCapturedNativeIdentity(row, identityColumns);
                return !excludedIdentities.Any(previous => previous.SequenceEqual(values, StringComparer.Ordinal));
            }

            void ScanAvailableRows() => NativeGridTraversal.Scan(
                () => ReadNativeDataRows(includeCells: indexes.Length > 0, requiredCellIndexes: indexes),
                observed =>
                {
                    var snapshot = AppendNativeRows(snapshots, observed, ReadGridScrollPosition(scroll), indexes, properties);
                    selected ??= snapshot.FirstOrDefault(IsAvailable);
                },
                CreateNativeRowSignature,
                (signature, observed) => selected is null && MoveGridScrollForward(
                    scroll, stopwatch, timeoutMs, signature, EstimateNativeScrollIncrement(observed)));
        }

        private IReadOnlyList<string?> ReadCapturedNativeIdentity(NativeGridRowSnapshot row,
            IReadOnlyList<GridRuntimeColumn> identityColumns) => identityColumns.Select(column =>
        {
            if (column.RowIdentityAutomationProperty is { } property)
                return row.RowAutomationValues.GetValueOrDefault(property);
            var index = ResolveRuntimeColumnIndex(column);
            return index < row.CellTexts.Count ? row.CellTexts[index] : null;
        }).ToArray();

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
            var stopwatch = Stopwatch.StartNew();
            if (FindGridRoot() is { } positionedGrid)
            {
                RevealInAncestorScrollViewport(positionedGrid, stopwatch, timeoutMs);
            }

            if (!HasNativeDataRows(prefetchCells: false)
                && _fallback is IGridRowPositionIdentityControl positionedFallback)
            {
                return positionedFallback.ReadRowIdentityAtPosition(
                    position, identityColumns, rowPath, timeoutMs);
            }

            var visibleIndexes = identityColumns
                .Where(static column => column.RowIdentityAutomationProperty is null)
                .Select(ResolveRuntimeColumnIndex)
                .Distinct()
                .ToArray();
            var rowProperties = identityColumns
                .Select(static column => column.RowIdentityAutomationProperty)
                .Where(static property => property.HasValue)
                .Select(static property => property!.Value)
                .Distinct()
                .ToArray();
            var visibleSnapshots = new List<NativeGridRowSnapshot>();
            var visibleRows = visibleIndexes.Length == 0
                ? WaitForNativeDataRows(stopwatch, timeoutMs, includeCells: false)
                : WaitForNativeDataRows(
                    stopwatch, timeoutMs, requiredCellIndexes: visibleIndexes);
            AppendNativeRows(
                visibleSnapshots,
                visibleRows,
                ReadGridScrollPosition(FindGridScrollState()),
                visibleIndexes,
                rowProperties);
            var visibleIndexed = visibleSnapshots.Where(row => row.RowIndex == position).ToArray();
            if (visibleIndexed.Length == 1)
            {
                return new GridRowPositionIdentity(ReadIdentity(visibleIndexed[0]), IsUnique: false);
            }

            if (visibleIndexed.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' exposes {visibleIndexed.Length} logical rows at view position {position}.");
            }

            var gridRoot = FindGridRoot();
            var gridPattern = gridRoot is null
                ? null
                : TryRead(() => gridRoot.Patterns.Grid.PatternOrDefault);
            var reportedRowCount = gridPattern is null
                ? null
                : TryRead(() => (int?)gridPattern.RowCount.Value);
            var completeVisibleRow = NativeGridRowNormalizer.AtCompleteVisiblePosition(
                visibleSnapshots, position, reportedRowCount);
            if (completeVisibleRow is not null)
            {
                return new GridRowPositionIdentity(ReadIdentity(completeVisibleRow), IsUnique: false);
            }

            var visibleScroll = FindGridScrollState();
            var visibleAtPosition = NativeGridRowNormalizer.AtVisibleStartPosition(
                visibleSnapshots,
                position,
                HasNoVerticalScrollControls(visibleScroll) || IsGridScrollAtBoundary(visibleScroll, forward: false));
            if (visibleAtPosition is not null)
            {
                return new GridRowPositionIdentity(ReadIdentity(visibleAtPosition), IsUnique: false);
            }

            var scan = ScanNativeRows(
                visibleIndexes,
                rowProperties,
                static _ => false,
                static _ => false,
                stopwatch,
                timeoutMs,
                hasDeclaredUniqueIdentity: false,
                provePositionOrder: true,
                requiredCellIndexes: visibleIndexes);
            var indexed = scan.Rows.Where(row => row.RowIndex == position).ToArray();
            if (indexed.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' exposes {indexed.Length} logical rows at view position {position}.");
            }

            var selected = indexed.SingleOrDefault()
                ?? NativeGridRowNormalizer.AtScannedPosition(
                    scan.Rows, position, scan.PositionOrderProven);
            if (selected is null)
            {
                var boundary = FindGridScrollState();
                var scrollPattern = boundary.ScrollPattern;
                var otherScrollPattern = FindGridHorizontalScrollPattern();
                var range = boundary.RangeValuePattern;
                var verticalScrollable = scrollPattern is null
                    ? null
                    : TryRead(() => (bool?)scrollPattern.VerticallyScrollable.Value);
                var verticalPercent = scrollPattern is null
                    ? null
                    : TryRead(() => (double?)scrollPattern.VerticalScrollPercent.Value);
                var rangeMinimum = range is null ? null : TryRead(() => (double?)range.Minimum.Value);
                var rangeMaximum = range is null ? null : TryRead(() => (double?)range.Maximum.Value);
                var rangeValue = range is null ? null : TryRead(() => (double?)range.Value.Value);
                var setPositions = visibleRows.Select(row =>
                    TryRead(() => (int?)row.Element.FrameworkAutomationElement.PositionInSet.Value)).ToArray();
                var setSizes = visibleRows.Select(row =>
                    TryRead(() => (int?)row.Element.FrameworkAutomationElement.SizeOfSet.Value)).ToArray();
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' cannot prove logical view position {position}: "
                    + "the scrollable grid exposes neither an absolute row index nor a contiguous "
                    + "traversal from its confirmed start. "
                    + $"Scanned logical rows: {scan.Rows.Count}; "
                    + $"UIA absolute row indexes: {scan.Rows.Count(static row => row.RowIndex.HasValue)}; "
                    + $"UIA grid row count: {(gridPattern is null ? "unknown" : TryRead(() => ((int?)gridPattern.RowCount.Value))?.ToString(CultureInfo.InvariantCulture) ?? "unknown")}; "
                    + $"UIA set positions: {string.Join(",", setPositions.Select(static value => value?.ToString(CultureInfo.InvariantCulture) ?? "?"))}; "
                    + $"UIA set sizes: {string.Join(",", setSizes.Select(static value => value?.ToString(CultureInfo.InvariantCulture) ?? "?"))}; "
                    + $"vertical scroll pattern: {(scrollPattern is null ? "absent" : "present")}; "
                    + $"vertical scrollable: {verticalScrollable?.ToString() ?? "unknown"}; "
                    + $"other scroll pattern vertical scrollable: {(otherScrollPattern is null ? "unknown" : TryRead(() => ((bool?)otherScrollPattern.VerticallyScrollable.Value))?.ToString() ?? "unknown")}; "
                    + $"other scroll pattern vertical view size: {(otherScrollPattern is null ? "unknown" : TryRead(() => ((double?)otherScrollPattern.VerticalViewSize.Value))?.ToString(CultureInfo.InvariantCulture) ?? "unknown")}; "
                    + $"vertical percent: {verticalPercent?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}; "
                    + $"vertical range: {(range is null ? "absent" : $"{rangeMinimum?.ToString(CultureInfo.InvariantCulture) ?? "?"}..{rangeMaximum?.ToString(CultureInfo.InvariantCulture) ?? "?"} at {rangeValue?.ToString(CultureInfo.InvariantCulture) ?? "?"}")}; "
                    + $"vertical scrollbar: {(boundary.ScrollBar is null ? "absent" : "present")}; "
                    + $"vertical scrollbar enabled: {(boundary.ScrollBar is null ? "unknown" : TryRead(() => ((bool?)boundary.ScrollBar.IsEnabled))?.ToString() ?? "unknown")}; "
                    + $"vertical scrollbar bounds: {(boundary.ScrollBar is null ? "unknown" : TryRead(() => boundary.ScrollBar.BoundingRectangle).ToString())}; "
                    + $"vertical buttons: {(boundary.BackwardButton is null ? "-" : "up")}/{(boundary.ForwardButton is null ? "-" : "down")}; "
                    + $"vertical button enabled: {(boundary.BackwardButton is null ? "?" : TryRead(() => ((bool?)boundary.BackwardButton.IsEnabled))?.ToString() ?? "?")}/{(boundary.ForwardButton is null ? "?" : TryRead(() => ((bool?)boundary.ForwardButton.IsEnabled))?.ToString() ?? "?")}; "
                    + $"vertical button bounds: {(boundary.BackwardButton is null ? "?" : TryRead(() => boundary.BackwardButton.BoundingRectangle).ToString())}/{(boundary.ForwardButton is null ? "?" : TryRead(() => boundary.ForwardButton.BoundingRectangle).ToString())}; "
                    + $"button parents: {(boundary.BackwardButton is null ? "?" : TryRead(() => boundary.BackwardButton.Parent?.ControlType).ToString())}/{(boundary.ForwardButton is null ? "?" : TryRead(() => boundary.ForwardButton.Parent?.ControlType).ToString())}; "
                    + $"vertical thumb: {(boundary.Thumb is null ? "absent" : "present")}; "
                    + $"start confirmed: {scan.PositionOrderProven}; end confirmed: {scan.CompletedAtEnd}.");
            }

            if (!scan.CompletedAtEnd)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' cannot prove the stable key at view position {position} is unique: "
                    + "the provider did not confirm that the row traversal reached the end.");
            }

            var selectedValues = ReadIdentity(selected);
            if (scan.Rows.Count(row => ReadIdentity(row).SequenceEqual(selectedValues, StringComparer.Ordinal)) != 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' row at current view position {position} has a non-unique runtime key.");
            }

            return new GridRowPositionIdentity(selectedValues, IsUnique: true);

            IReadOnlyList<string?> ReadIdentity(NativeGridRowSnapshot row) => ReadCapturedNativeIdentity(row, identityColumns);
        }

        public bool TryGetColumnIndex(string columnName, out int columnIndex)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
            var matches = ColumnNames
                .Select((name, index) => (name, index))
                .Where(candidate => string.Equals(
                    candidate.name,
                    columnName.Trim(),
                    StringComparison.Ordinal))
                .Select(static candidate => candidate.index)
                .Take(2)
                .ToArray();
            columnIndex = matches.Length == 1 ? matches[0] : -1;
            return matches.Length == 1;
        }

        public GridRowResolution ResolveRow(GridRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            if (!HasNativeDataRows())
            {
                return ResolveRow(MapRow(row), timeoutMs);
            }

            var scan = ScanNativeRows(row, Stopwatch.StartNew(), timeoutMs);
            var description = DescribeNativeResolution(row, scan.MatchingRows.Count, scan.Rows);
            return scan.MatchingRows.Count switch
            {
                0 => GridRowResolution.NotFound(description),
                1 => GridRowResolution.Unique(description),
                _ => GridRowResolution.Ambiguous(scan.MatchingRows.Count, description)
            };
        }

        public GridCellValueSnapshot ReadCell(GridCellAddress address, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(address);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var stopwatch = Stopwatch.StartNew();
            var headers = ReadNativeColumnHeaders();
            if (headers.Length > 0)
            {
                headers = RevealAddressColumn(address.ColumnName, headers, stopwatch, timeoutMs);
                var target = ResolveNativeAddressCell(address, headers, stopwatch, timeoutMs);
                var displayText = ReadVisualGridCellText(target.Cell);
                return new GridCellValueSnapshot(
                    displayText,
                    displayText,
                    GridCellValueKind.Text)
                { IsDisplayOnly = true };
            }

            return ReadCell(
                MapRow(address.Row),
                CreateRuntimeColumn(address.ColumnName),
                RemainingGridMilliseconds(stopwatch, timeoutMs));
        }

        private NativeGridColumnHeader[] RevealAddressColumn(string columnName, NativeGridColumnHeader[] headers,
            Stopwatch stopwatch, int timeoutMs)
        {
            if (headers.Any(header => string.Equals(header.Name, columnName, StringComparison.Ordinal)))
                return headers;

            EnsureNativeColumnVisible(columnName, stopwatch, timeoutMs);
            return ReadNativeColumnHeaders();
        }

        private NativeAddressCell ResolveNativeAddressCell(GridCellAddress address,
            NativeGridColumnHeader[] headers, Stopwatch stopwatch, int timeoutMs, NativeAddressLookupTrace? trace = null)
        {
            trace?.Mark("resolve-row");
            var row = ResolveNativeAddressRow(address.Row, headers, stopwatch, timeoutMs, out var searchedViewport);
            if (searchedViewport)
            {
                trace?.Mark("read-headers-after-scroll");
                headers = ReadNativeColumnHeaders();
            }
            trace?.Mark("map-column");
            var names = headers.Select(static header => header.Name ?? string.Empty).ToArray();
            var columnIndex = ResolveNamedColumnIndex(address.ColumnName, names);
            trace?.Mark("budget-before-resolve-cell");
            _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
            trace?.Mark("resolve-cell");
            var cell = ResolveNativeTargetCell(row, address.ColumnName, columnIndex, address.Row, headers);
            return new NativeAddressCell(row, cell, columnIndex, headers);
        }

        private bool IsCurrentNativeAddressCell(GridCellAddress address, NativeAddressCell target,
            NativeAddressLookupTrace? trace)
        {
            trace?.Check("declared-unique-identity");
            if (!address.Row.HasDeclaredUniqueIdentity) return false;

            try
            {
                var row = target.Row.Element;
                trace?.Check("grid-root");
                var grid = FindGridRoot();
                if (grid is null) return false;
                trace?.Check("row-available");
                if (!row.IsAvailable) return false;
                trace?.Check("row-onscreen");
                if (row.IsOffscreen) return false;
                trace?.Check("row-grid-ancestor");
                if (!BelongsToGrid(row, grid)) return false;

                trace?.Check("row-bounds");
                var rowBounds = row.BoundingRectangle;
                trace?.Check("grid-bounds");
                var gridBounds = grid.BoundingRectangle;
                trace?.Check("row-grid-bounds");
                if (System.Drawing.Rectangle.Intersect(rowBounds, gridBounds) is not { Width: > 0, Height: > 0 })
                    return false;
                trace?.Check("target-column-index");
                if (!MatchesColumn(target.Cell, target.Headers[target.ColumnIndex], address.ColumnName, "target")) return false;

                foreach (var condition in address.Row.Conditions)
                {
                    trace?.Check("key-cell-present");
                    var keyIndex = Array.FindIndex(target.Headers, header =>
                        string.Equals(header.Name, condition.ColumnName.Trim(), StringComparison.Ordinal));
                    if (!target.Row.HasCell(keyIndex)) return false;
                    var keyCell = target.Row.Cells[keyIndex];
                    if (!MatchesColumn(keyCell, target.Headers[keyIndex], condition.ColumnName, "key")) return false;

                    // NativeFlaUiRow caches captions for the initial scan. Recheck the live key.
                    trace?.Check("live-key-read");
                    var keyText = ReadGridCellText(keyCell);
                    trace?.Check("live-key-equals");
                    var liveKey = GridRuntimeResolver.ReadRowConditionText(AutomationId, address.Row, condition,
                        new GridCellValueSnapshot(keyText) { IsDisplayOnly = true });
                    if (!string.Equals(liveKey, condition.Value, StringComparison.Ordinal)) return false;
                }
                return true;

                bool MatchesColumn(AutomationElement cell, NativeGridColumnHeader header, string columnName, string subject)
                {
                    trace?.Check("source-field-metadata", subject);
                    var sourceFieldName = address.Row.FindColumnDefinition(columnName)?.SourceFieldName;
                    if (string.IsNullOrWhiteSpace(sourceFieldName)) return false;
                    trace?.Check("cell-available", subject);
                    if (!cell.IsAvailable) return false;
                    trace?.Check("cell-onscreen", subject);
                    if (cell.IsOffscreen) return false;
                    trace?.Check("cell-automation-id", subject);
                    if (!string.Equals(cell.AutomationId, sourceFieldName, StringComparison.Ordinal)) return false;
                    trace?.Check("cell-row-ancestor", subject);
                    if (!BelongsToResolvedRow(cell, subject)) return false;

                    var headerElement = header.Element;
                    trace?.Check("header-available", subject);
                    if (!headerElement.IsAvailable) return false;
                    trace?.Check("header-onscreen", subject);
                    if (headerElement.IsOffscreen) return false;
                    trace?.Check("header-caption-equals", subject);
                    if (!string.Equals(ReadNativeHeaderText(headerElement)?.Trim(), columnName.Trim(), StringComparison.Ordinal))
                        return false;
                    trace?.Check("header-grid-ancestor", subject);
                    if (!BelongsToGrid(headerElement, grid)) return false;

                    trace?.Check("cell-bounds", subject);
                    var cellBounds = cell.BoundingRectangle;
                    trace?.Check("header-bounds", subject);
                    var headerBounds = headerElement.BoundingRectangle;
                    trace?.Check("cell-row-bounds", subject);
                    if (System.Drawing.Rectangle.Intersect(cellBounds, rowBounds) is not { Width: > 0, Height: > 0 })
                        return false;
                    trace?.Check("cell-header-overlap", subject);
                    return NativeGridCellMatcher.OverlapWidth(cellBounds, headerBounds) > 0;
                }

                bool BelongsToResolvedRow(AutomationElement cell, string subject)
                {
                    foreach (var ancestor in EnumerateSelfAndParents(cell).Skip(1))
                    {
                        if (row.Equals(ancestor)) return true;
                        var type = ancestor.ControlType;
                        if (type == ControlType.DataItem)
                        {
                            trace?.Check("cell-owner-other-row", subject);
                            return false;
                        }
                        if (type is ControlType.DataGrid or ControlType.Table || grid.Equals(ancestor))
                        {
                            trace?.Check("cell-grid-before-row", subject);
                            return false;
                        }
                    }

                    trace?.Check("cell-owner-missing", subject);
                    return false;
                }
            }
            catch (Exception error) when (!DesktopPointer.IsTerminalFailure(error))
            {
                trace?.RecordObservationError(error);
                return false;
            }
        }

        private NativeFlaUiRow ResolveNativeAddressRow(GridRowSelector selector, NativeGridColumnHeader[] headers,
            Stopwatch stopwatch, int timeoutMs, out bool searchedViewport)
        {
            searchedViewport = false;
            if (selector.HasDeclaredUniqueIdentity)
            {
                var names = headers.Select(static header => header.Name ?? string.Empty).ToArray();
                var conditions = selector.Conditions.Select(condition =>
                    (Condition: condition, Index: ResolveNamedColumnIndex(condition.ColumnName, names))).ToArray();
                var keyIndexes = conditions.Select(static candidate => candidate.Index).Distinct().ToArray();
                var matches = ReadNativeDataRows(requiredCellIndexes: keyIndexes, knownHeaders: headers)
                    .Where(row => conditions.All(key => string.Equals(
                        GridRuntimeResolver.ReadRowConditionText(AutomationId, selector, key.Condition,
                            new GridCellValueSnapshot(row.GetCellText(key.Index)) { IsDisplayOnly = true }),
                        key.Condition.Value, StringComparison.Ordinal)))
                    .ToArray();

                if (matches.Length == 1) return matches[0];
                if (matches.Length > 1)
                {
                    var logicalRows = new List<NativeGridRowSnapshot>();
                    AppendNativeRows(logicalRows, matches, new GridScrollPosition(null, null), keyIndexes);
                    if (logicalRows.Count == 1 && matches.FirstOrDefault(static row => row.IsVisible) is { } visible)
                        return visible;
                    if (logicalRows.Count > 1)
                        throw new InvalidOperationException(
                            $"Grid '{AutomationId}' visible stable selector matched {logicalRows.Count} logical rows; expected exactly one.");
                }
            }

            _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
            searchedViewport = true;
            _prefetchedNativeRows = null;
            return ResolveUniqueNativeRow(selector, stopwatch, timeoutMs);
        }

        private AutomationElement ResolveNativeTargetCell(
            NativeFlaUiRow row,
            string runtimeColumnName,
            int columnIndex,
            GridRowSelector selector,
            NativeGridColumnHeader[]? headers = null) => ResolveNativeTargetCell(
                row,
                runtimeColumnName,
                columnIndex,
                selector.FindColumnDefinition(runtimeColumnName)?.SourceFieldName,
                headers,
                selector);

        private AutomationElement ResolveNativeTargetCell(
            NativeFlaUiRow row,
            string runtimeColumnName,
            int columnIndex,
            string? sourceFieldName,
            NativeGridColumnHeader[]? headers = null,
            GridRowSelector? selector = null)
        {
            headers ??= ReadNativeColumnHeaders();
            if (columnIndex < 0 || columnIndex >= headers.Length
                || !string.Equals(headers[columnIndex].Name, runtimeColumnName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' changed its visible column layout while reading "
                    + $"'{runtimeColumnName}'; the row and header projections must be reacquired.");
            }

            var headerBounds = headers[columnIndex].Bounds;
            var rowBounds = TryRead(() => row.Element.BoundingRectangle);
            if (!string.IsNullOrWhiteSpace(sourceFieldName))
            {
                var sourceMatches = (TryRead(() => row.Element.FindAllChildren(
                    row.Element.Automation.ConditionFactory.ByAutomationId(sourceFieldName))) ?? [])
                .Where(candidate => TryRead(() => candidate.BoundingRectangle) is { Width: > 0, Height: > 0 } bounds
                    && NativeGridCellMatcher.OverlapWidth(bounds, headerBounds) > 0
                    && System.Drawing.Rectangle.Intersect(bounds, rowBounds).Height > 0)
                .Take(2).ToArray();
                if (sourceMatches.Length == 1) return sourceMatches[0];
                if (sourceMatches.Length > 1)
                    throw new InvalidOperationException($"Grid '{AutomationId}' has ambiguous cells for source field '{sourceFieldName}'.");
            }
            if (!row.HasCell(columnIndex))
                row = new NativeFlaUiRow(row.Element,
                    ResolveNativeRowCells(row.Element, headers, [columnIndex]), hasSparseCells: true);
            if (!row.HasCell(columnIndex))
                throw new InvalidOperationException($"Grid '{AutomationId}' row did not materialize column '{runtimeColumnName}'.");
            var geometricCell = row.Cells[columnIndex];
            if (string.IsNullOrWhiteSpace(sourceFieldName)) return geometricCell;
            var geometricId = TryRead(() => geometricCell.AutomationId);
            var selectedIdBelongsToDifferentSourceField = selector?.IsDifferentKnownSourceField(runtimeColumnName, geometricId) == true
                || row.Cells.Where((_, index) => index != columnIndex).Any(cell => ReferenceEquals(cell, geometricCell));
            var candidates = (TryRead(() => row.Element.FindAllChildren())
                    ?? Array.Empty<AutomationElement>())
                .Select(candidate => new
                {
                    Element = candidate,
                    Bounds = TryRead(() => candidate.BoundingRectangle),
                    AutomationId = TryRead(() => candidate.AutomationId)
                })
                .Where(candidate =>
                    candidate.Bounds.Width > 0
                    && candidate.Bounds.Height > 0
                    && NativeGridCellMatcher.OverlapWidth(candidate.Bounds, headerBounds) > 0
                    && System.Drawing.Rectangle.Intersect(candidate.Bounds, rowBounds).Height > 0)
                .ToArray();
            try
            {
                var sourceIndex = SelectNativeCellBySourceField(
                    sourceFieldName,
                    geometricId,
                    candidates.Select(static candidate => candidate.AutomationId).ToArray(),
                    selectedIdBelongsToDifferentSourceField);
                return sourceIndex >= 0 ? candidates[sourceIndex].Element : geometricCell;
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' cannot read runtime column '{runtimeColumnName}' "
                    + $"from source field '{sourceFieldName}'. "
                    + $"Header bounds: {headerBounds}; geometric cell: {geometricId ?? "<none>"} "
                    + $"({TryRead(() => geometricCell.ControlType)}, "
                    + $"{TryRead(() => geometricCell.BoundingRectangle)}); "
                    + $"candidates: {string.Join(", ", candidates.Select(candidate =>
                        $"{candidate.AutomationId ?? "<none>"} ({TryRead(() => candidate.Element.ControlType)}, {candidate.Bounds})"))}. "
                    + exception.Message,
                    exception);
            }
        }

        public string CopyCell(GridCellAddress address, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(address);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            if (HasNativeDataRows())
            {
                var stopwatch = Stopwatch.StartNew();
                EnsureNativeColumnVisible(address.ColumnName, stopwatch, timeoutMs);
                var row = ResolveUniqueNativeRow(address.Row, stopwatch, timeoutMs);
                var columnIndex = ResolveNamedColumnIndex(address.ColumnName);
                var cell = ResolveNativeTargetCell(
                    row, address.ColumnName, columnIndex,
                    address.Row);
                if (TryRead(() => cell.Patterns.Value.IsSupported))
                {
                    var value = TryRead(() => cell.Patterns.Value.Pattern.Value);
                    if (value is not null)
                    {
                        return value;
                    }
                }

                return ReadVisualGridCellText(cell) ?? string.Empty;
            }

            return CopyCell(
                MapRow(address.Row),
                CreateRuntimeColumn(address.ColumnName),
                timeoutMs);
        }

        public void EditCell(
            GridCellAddress address,
            GridCellValueEditRequest request,
            int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(address);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var stopwatch = Stopwatch.StartNew();
            var trace = DesktopPointerController.IsFileTraceEnabled
                ? new NativeAddressLookupTrace(stopwatch, timeoutMs)
                : null;
            trace?.Mark("read-headers-initial");
            var headers = ReadNativeColumnHeaders();
            if (headers.Length > 0)
            {
                trace?.Mark("reveal-address-column");
                headers = RevealAddressColumn(address.ColumnName, headers, stopwatch, timeoutMs);
                var target = ResolveNativeAddressCell(address, headers, stopwatch, timeoutMs, trace);
                trace?.Mark("edit-resolved-cell");
                EditResolvedCell(
                    target.Cell,
                    _ => RefreshTarget(),
                    GridCellEditRequestValidation.CreateIndexedRequest(
                        0,
                        target.ColumnIndex,
                        request,
                        RemainingGridMilliseconds(stopwatch, timeoutMs)),
                    remaining => ResolveNativeAddressRow(address.Row, ReadNativeColumnHeaders(), stopwatch, timeoutMs, out _).Element,
                    profile: trace?.Profile, hasFreshIntent: true);
                return;

                AutomationElement RefreshTarget()
                {
                    trace?.Begin();
                    try
                    {
                        _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
                        trace?.Mark("fast-check");
                        var isCurrent = IsCurrentNativeAddressCell(address, target, trace);
                        trace?.CompleteCheck(isCurrent);
                        if (!isCurrent)
                        {
                            trace?.Mark("read-headers");
                            target = ResolveNativeAddressCell(address, ReadNativeColumnHeaders(), stopwatch, timeoutMs, trace);
                        }
                        trace?.Mark("budget-after-lookup");
                        _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
                        trace?.Mark("resolved");
                        return target.Cell;
                    }
                    catch (Exception error) when (trace is not null)
                    {
                        trace.Profile.Mark("refresh-target-failed", error.GetType().Name);
                        throw;
                    }
                }
            }

            var column = CreateRuntimeColumn(
                address.ColumnName,
                request.EditorKind,
                request.EditorParts);
            EditCell(MapRow(address.Row), column, request, RemainingGridMilliseconds(stopwatch, timeoutMs));
        }

        public void OpenRow(GridRowSelector row, int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var stopwatch = Stopwatch.StartNew();
            if (FindGridRoot() is { } gridRoot)
            {
                RevealInAncestorScrollViewport(gridRoot, stopwatch, timeoutMs);
            }
            if (HasNativeDataRows(prefetchCells: false))
            {
                var nativeRow = ResolveUniqueNativeRow(row, stopwatch, timeoutMs);
                OpenNativeRow(
                    nativeRow,
                    () => TryResolveVisibleNativeRow(row, forSelection: true)
                        ?? ResolveUniqueNativeRow(row, stopwatch, timeoutMs),
                    stopwatch, timeoutMs);
                return;
            }

            OpenRow(MapRow(row), timeoutMs);
        }

        public void SelectRow(GridRowSelector row, int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var stopwatch = Stopwatch.StartNew();
            if (HasNativeDataRows())
            {
                var target = ResolveNativeRowForSelection(row, stopwatch, timeoutMs).Element;
                SelectAndConfirmGridRow(
                    target,
                    FindGridRoot(),
                    RemainingGridMilliseconds(stopwatch, timeoutMs),
                    $"Grid '{AutomationId}' row '{GridRuntimeResolver.DescribeRowSelector(row)}'",
                    () => TryResolveVisibleNativeRow(row, forSelection: true)?.Element,
                    () => FindGridRoot());
                return;
            }

            SelectRow(MapRow(row), timeoutMs);
        }

        private NativeFlaUiRow ResolveNativeRowForSelection(
            GridRowSelector selector,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var selectorColumnIndexes = selector.Conditions
                .Select(condition => ResolveNamedColumnIndex(condition.ColumnName))
                .Distinct()
                .ToArray();
            var scroll = FindGridScrollState();

            NativeFlaUiRow? TryResolveCurrentViewport(IReadOnlyList<NativeFlaUiRow> visibleRows)
            {
                var snapshots = new List<NativeGridRowSnapshot>();
                AppendNativeRows(
                    snapshots,
                    visibleRows,
                    ReadGridScrollPosition(FindGridScrollState()),
                    selectorColumnIndexes,
                    Array.Empty<GridRowAutomationProperty>());
                if (!NativeGridVisibleResolution.TryResolve(
                        hasDeclaredUniqueIdentity: true,
                        snapshots,
                        visibleRows,
                        candidate => NativeRowMatches(candidate, selector),
                        candidate => NativeRowMatches(candidate, selector),
                        out var visibleMatches,
                        out var liveVisibleMatch))
                {
                    return null;
                }

                if (visibleMatches.Length != 1 || liveVisibleMatch is null)
                {
                    throw new InvalidOperationException(
                        $"Grid '{AutomationId}' visible stable selector matched {visibleMatches.Length} logical rows; expected exactly one.");
                }

                return liveVisibleMatch;
            }

            var currentRows = TakePrefetchedNativeRows();
            if (TryResolveCurrentViewport(currentRows) is { } currentMatch)
            {
                return currentMatch;
            }

            MoveGridScrollToStart(scroll, stopwatch, timeoutMs);
            scroll = FindGridScrollState();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                var visibleRows = TakePrefetchedNativeRows();
                if (TryResolveCurrentViewport(visibleRows) is { } match)
                {
                    return match;
                }

                var signature = CreateNativeRowSignature(visibleRows);
                if (!MoveGridScrollForward(
                        scroll,
                        stopwatch,
                        timeoutMs,
                        signature,
                        EstimateNativeScrollIncrement(visibleRows)))
                {
                    break;
                }
            }

            throw new InvalidOperationException(
                $"Grid '{AutomationId}' did not materialize stable row '{GridRuntimeResolver.DescribeRowSelector(selector)}' within the operation timeout.");
        }

        private bool HasNativeDataRows(bool prefetchCells = true)
        {
            if (ReadNativeColumnHeaders().Length == 0)
            {
                return false;
            }

            if (prefetchCells)
            {
                _prefetchedNativeRows ??= ReadNativeDataRows();
            }
            return true;
        }

        private bool TryResolveVisibleNativeRow(
            IReadOnlyList<int> selectorColumnIndexes,
            IReadOnlyList<GridRowAutomationProperty> selectorRowProperties,
            Func<NativeGridRowSnapshot, bool> snapshotMatches,
            Func<NativeFlaUiRow, bool> liveRowMatches,
            out NativeFlaUiRow? matchingRow,
            bool forSelection = false,
            GridIndexedRowSelector? metadataSelector = null)
        {
            matchingRow = null;
            var visibleRows = forSelection && selectorColumnIndexes.Count == 0
                ? ReadNativeDataRows(includeCells: false, metadataSelector: metadataSelector)
                : TakePrefetchedNativeRows();
            var snapshots = new List<NativeGridRowSnapshot>();
            AppendNativeRows(
                snapshots,
                visibleRows,
                forSelection
                    ? new GridScrollPosition(null, null)
                    : ReadGridScrollPosition(FindGridScrollState()),
                selectorColumnIndexes,
                selectorRowProperties);
            if (!NativeGridVisibleResolution.TryResolve(
                    hasDeclaredUniqueIdentity: true,
                    snapshots,
                    visibleRows,
                    snapshotMatches,
                    liveRowMatches,
                    out var visibleMatches,
                    out var liveVisibleMatch))
            {
                return false;
            }

            if (visibleMatches.Length != 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' visible stable selector matched {visibleMatches.Length} logical rows; "
                    + "expected exactly one before reading the edited cell.");
            }

            if (liveVisibleMatch is null)
            {
                return false;
            }

            matchingRow = liveVisibleMatch;
            return true;
        }

        private NativeFlaUiRow? TryResolveVisibleNativeRow(GridRowSelector selector, bool forSelection = false)
        {
            var selectorColumnIndexes = selector.Conditions
                .Select(condition => ResolveNamedColumnIndex(condition.ColumnName))
                .Distinct()
                .ToArray();
            return TryResolveVisibleNativeRow(
                selectorColumnIndexes,
                Array.Empty<GridRowAutomationProperty>(),
                candidate => NativeRowMatches(candidate, selector),
                candidate => NativeRowMatches(candidate, selector),
                out var matchingRow,
                forSelection)
                ? matchingRow
                : null;
        }

        private NativeFlaUiRow? TryResolveVisibleNativeRow(GridIndexedRowSelector selector, bool forSelection = false)
        {
            var selectorColumnIndexes = selector.Conditions
                .Where(static condition => condition.Column.RowIdentityAutomationProperty is null)
                .Select(condition => ResolveRuntimeColumnIndex(condition.Column))
                .Distinct()
                .ToArray();
            var selectorRowProperties = selector.Conditions
                .Select(static condition => condition.Column.RowIdentityAutomationProperty)
                .Where(static property => property is not null)
                .Select(static property => property!.Value)
                .Distinct()
                .ToArray();
            return TryResolveVisibleNativeRow(
                selectorColumnIndexes,
                selectorRowProperties,
                candidate => NativeRowMatches(candidate, selector),
                candidate => NativeRowMatches(candidate, selector),
                out var matchingRow,
                forSelection,
                metadataSelector: selector)
                ? matchingRow
                : null;
        }

        private NativeFlaUiRow ResolveUniqueNativeRow(
            GridRowSelector selector,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var scan = ScanNativeRows(selector, stopwatch, timeoutMs);
            if (scan.MatchingRows.Count != 1)
            {
                throw new InvalidOperationException(
                    $"Grid row selector matched {scan.MatchingRows.Count} rows in grid '{AutomationId}'; expected exactly one. "
                    + DescribeNativeResolution(selector, scan.MatchingRows.Count, scan.Rows));
            }

            if (scan.LiveMatchingRow is { } liveMatch
                && TryRead(() => liveMatch.Element.IsAvailable)
                && NativeRowMatches(liveMatch, selector))
            {
                return liveMatch;
            }

            var scroll = FindGridScrollState();
            if (TryRestoreGridScrollPosition(
                    scroll,
                    scan.MatchingRows[0].ScrollPosition,
                    stopwatch,
                    timeoutMs))
            {
                var restoredMatch = TakePrefetchedNativeRows()
                    .FirstOrDefault(row => row.IsVisible && NativeRowMatches(row, selector));
                if (restoredMatch is not null)
                {
                    return restoredMatch;
                }
            }

            MoveGridScrollToStart(scroll, stopwatch, timeoutMs);
            do
            {
                var visibleRows = TakePrefetchedNativeRows();
                var match = visibleRows.FirstOrDefault(row => NativeRowMatches(row, selector));
                if (match is not null)
                {
                    return match;
                }

                var previousSignature = CreateNativeRowSignature(visibleRows);
                if (!MoveGridScrollForward(
                        scroll,
                        stopwatch,
                        timeoutMs,
                        previousSignature,
                        EstimateNativeScrollIncrement(visibleRows)))
                {
                    var finalRows = ReadNativeDataRows();
                    if (!string.Equals(
                            previousSignature,
                            CreateNativeRowSignature(finalRows),
                            StringComparison.Ordinal))
                    {
                        match = finalRows.FirstOrDefault(row => NativeRowMatches(row, selector));
                        if (match is not null)
                        {
                            return match;
                        }
                    }

                    break;
                }
            }
            while (true);

            throw new InvalidOperationException(
                $"Grid '{AutomationId}' stable row disappeared during bounded traversal.");
        }

        private NativeFlaUiRow ResolveUniqueNativeRow(
            GridIndexedRowSelector selector,
            Stopwatch stopwatch,
            int timeoutMs,
            bool allowUserInput = true)
        {
            var scan = ScanNativeRows(selector, stopwatch, timeoutMs, allowUserInput);
            if (scan.MatchingRows.Count != 1)
            {
                throw new InvalidOperationException(
                    $"Grid row selector matched {scan.MatchingRows.Count} rows in grid '{AutomationId}'; expected exactly one. "
                    + DescribeIndexedNativeResolution(selector, scan.MatchingRows.Count, scan.Rows));
            }

            if (scan.LiveMatchingRow is { } liveMatch
                && TryRead(() => liveMatch.Element.IsAvailable)
                && NativeRowMatches(liveMatch, selector))
            {
                return liveMatch;
            }

            var target = scan.MatchingRows[0];
            var scroll = FindGridScrollState();
            if (TryRestoreGridScrollPosition(scroll, target.ScrollPosition, stopwatch, timeoutMs, allowUserInput))
            {
                var restoredMatch = TakePrefetchedNativeRows()
                    .FirstOrDefault(row => row.IsVisible && NativeRowMatches(row, selector));
                if (restoredMatch is not null)
                {
                    return restoredMatch;
                }
            }

            return LocateProvenUniqueNativeRow(selector, stopwatch, timeoutMs, allowUserInput);
        }

        private NativeFlaUiRow LocateProvenUniqueNativeRow(
            GridIndexedRowSelector selector,
            Stopwatch stopwatch,
            int timeoutMs,
            bool allowUserInput = true,
            bool metadataOnly = false)
        {
            var scroll = FindGridScrollState();
            MoveGridScrollToStart(scroll, stopwatch, timeoutMs, allowUserInput);
            do
            {
                var visibleRows = metadataOnly ? ReadNativeDataRows(includeCells: false) : TakePrefetchedNativeRows();
                var matches = visibleRows.Where(row => NativeRowMatches(row, selector))
                    .Take(metadataOnly ? 2 : 1).ToArray();
                if (matches.Length > 1)
                    throw new InvalidOperationException(
                        $"Grid '{AutomationId}' exposes multiple rows for the proved object key in the current viewport.");
                var match = matches.FirstOrDefault();
                if (match is not null)
                {
                    return match;
                }

                var previousSignature = CreateNativeRowSignature(visibleRows);
                if (!MoveGridScrollForward(
                        scroll,
                        stopwatch,
                        timeoutMs,
                        previousSignature,
                        EstimateNativeScrollIncrement(visibleRows),
                        allowUserInput))
                {
                    break;
                }
            }
            while (true);

            throw new InvalidOperationException(
                $"Grid '{AutomationId}' stable row disappeared during bounded traversal.");
        }

        private NativeFlaUiRow ResolveIndexedNativeRowForColumn(
            GridIndexedRowSelector selector,
            GridRuntimeColumn targetColumn,
            Stopwatch stopwatch,
            int timeoutMs,
            NativeGridColumnHeader[]? initialHeaders = null)
        {
            if (UsesObjectRowIdentity(selector))
            {
                RequireObjectRowInCurrentView(selector, stopwatch, timeoutMs);
                EnsureNativeColumnVisible(targetColumn, stopwatch, timeoutMs);
                return ResolveCurrentObjectRow(selector, stopwatch, timeoutMs);
            }

            var visibleSelectorColumns = selector.Conditions
                .Where(static condition => condition.Column.RowIdentityAutomationProperty is null)
                .Select(static condition => condition.Column)
                .ToArray();
            if (visibleSelectorColumns.Length > 1 && selector.HasDeclaredUniqueIdentity)
            {
                return ResolveCompositeNativeRowForColumn(selector, targetColumn, stopwatch, timeoutMs);
            }

            if (visibleSelectorColumns.Length != 1)
            {
                if (targetColumn.RuntimeColumnName is { } caption
                    && initialHeaders?.Any(header => string.Equals(header.Name, caption, StringComparison.Ordinal)) != true)
                    EnsureNativeColumnVisible(targetColumn, stopwatch, timeoutMs);
                if (visibleSelectorColumns.Length == 0 && selector.HasDeclaredUniqueIdentity
                    && TryResolveVisibleNativeRow(selector, forSelection: true) is { } visibleMatch)
                    return visibleMatch;
                return ResolveUniqueNativeRow(selector, stopwatch, timeoutMs);
            }

            EnsureNativeColumnVisible(visibleSelectorColumns[0], stopwatch, timeoutMs);
            var identifiedRow = ResolveUniqueNativeRow(selector, stopwatch, timeoutMs);
            var originalScroll = ReadGridScrollPosition(FindGridScrollState());
            var originalAnchor = CaptureNativeRowAnchor(identifiedRow);
            EnsureNativeColumnVisible(targetColumn, stopwatch, timeoutMs);
            return RebindNativeRowAfterHorizontalScroll(originalAnchor, originalScroll);
        }

        private NativeFlaUiRow ResolveCompositeNativeRowForColumn(
            GridIndexedRowSelector selector,
            GridRuntimeColumn targetColumn,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var visibleRows = WaitForNativeDataRows(stopwatch, timeoutMs);
            if (TryResolveCompositeVisibleRow(selector, targetColumn, visibleRows, stopwatch, timeoutMs)
                is { } visibleMatch)
            {
                return visibleMatch;
            }

            var scroll = FindGridScrollState();
            MoveGridScrollToStart(scroll, stopwatch, timeoutMs);
            do
            {
                visibleRows = TakePrefetchedNativeRows();
                if (TryResolveCompositeVisibleRow(selector, targetColumn, visibleRows, stopwatch, timeoutMs)
                    is { } match)
                {
                    return match;
                }

                visibleRows = ReadNativeDataRows();
                var signature = CreateNativeRowSignature(visibleRows);
                if (!MoveGridScrollForward(
                        scroll, stopwatch, timeoutMs, signature, EstimateNativeScrollIncrement(visibleRows)))
                {
                    break;
                }
            }
            while (true);

            throw new InvalidOperationException(
                $"Grid '{AutomationId}' did not expose a row matching its configured composite identity.");
        }

        private NativeFlaUiRow? TryResolveCompositeVisibleRow(
            GridIndexedRowSelector selector,
            GridRuntimeColumn targetColumn,
            IReadOnlyList<NativeFlaUiRow> visibleRows,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var originalScroll = ReadGridScrollPosition(FindGridScrollState());
            var candidates = visibleRows.Where(static row => row.IsVisible)
                .Select(row => (Row: row, Anchor: CaptureNativeRowAnchor(row)))
                .ToArray();
            if (candidates.Length == 0)
            {
                return null;
            }
            foreach (var condition in selector.Conditions)
            {
                if (condition.Column.RowIdentityAutomationProperty is { } rowProperty)
                {
                    candidates = candidates.Where(candidate => string.Equals(
                        FlaUiGridRowAutomationValueReader.Read(candidate.Row.Element, rowProperty),
                        condition.ExpectedText, StringComparison.Ordinal)).ToArray();
                    continue;
                }

                EnsureNativeColumnVisible(condition.Column, stopwatch, timeoutMs);
                var currentRows = ReadNativeDataRows();
                var currentScroll = ReadGridScrollPosition(FindGridScrollState());
                var columnIndex = ResolveRuntimeColumnIndex(condition.Column);
                candidates = candidates.Select(candidate => (
                        Row: RebindNativeRowAfterHorizontalScroll(
                            candidate.Anchor, originalScroll, currentRows, currentScroll),
                        candidate.Anchor))
                    .Where(candidate => string.Equals(candidate.Row.GetCellText(columnIndex),
                        condition.ExpectedText, StringComparison.Ordinal))
                    .ToArray();
                if (candidates.Length == 0)
                {
                    return null;
                }
            }

            if (candidates.Length == 0)
            {
                return null;
            }
            var logicalRows = new List<NativeGridRowSnapshot>();
            NativeGridRowNormalizer.Append(logicalRows, candidates.Select(candidate =>
                new NativeGridRowSnapshot([], candidate.Anchor.Index, candidate.Anchor.Bounds, originalScroll)
                {
                    StableValues = selector.Conditions.Select(static condition => (string?)condition.ExpectedText).ToArray(),
                    RuntimeId = candidate.Anchor.RuntimeId is { Length: > 0 } runtimeId
                        ? string.Join(',', runtimeId)
                        : null
                }).ToArray(), HasSameNativeRow);
            if (logicalRows.Count > 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' composite stable selector matched {logicalRows.Count} visible rows; "
                    + "expected exactly one.");
            }

            EnsureNativeColumnVisible(targetColumn, stopwatch, timeoutMs);
            return RebindNativeRowAfterHorizontalScroll(candidates[0].Anchor, originalScroll);
        }

        private static (System.Drawing.Rectangle Bounds, int? Index, int[]? RuntimeId) CaptureNativeRowAnchor(
            NativeFlaUiRow row) =>
            (TryRead(() => row.Element.BoundingRectangle),
                ReadNativeGridRowIndex(row),
                TryRead(() => row.Element.FrameworkAutomationElement.RuntimeId.ValueOrDefault));

        private NativeFlaUiRow RebindNativeRowAfterHorizontalScroll(
            (System.Drawing.Rectangle Bounds, int? Index, int[]? RuntimeId) originalAnchor,
            GridScrollPosition originalScroll,
            IReadOnlyList<NativeFlaUiRow>? observedRows = null,
            GridScrollPosition? observedScroll = null,
            bool requireUnique = false)
        {
            var visibleRows = observedRows ?? ReadNativeDataRows();
            var currentScroll = observedScroll ?? ReadGridScrollPosition(FindGridScrollState(includeNavigationControls: false));
            if ((originalScroll.ScrollPercent is { } originalPercent
                    && currentScroll.ScrollPercent is { } currentPercent
                    && Math.Abs(originalPercent - currentPercent) > 0.001)
                || (originalScroll.RangeValue is { } originalRange
                    && currentScroll.RangeValue is { } currentRange
                    && Math.Abs(originalRange - currentRange) > 0.001))
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' changed its vertical position while materializing the target column; "
                    + "the previously identified row cannot be reused safely.");
            }

            var (originalBounds, originalIndex, originalRuntimeId) = originalAnchor;
            if (originalRuntimeId is { Length: > 0 })
            {
                var sameRuntime = visibleRows.Where(candidate =>
                    originalRuntimeId.SequenceEqual(
                        TryRead(() => candidate.Element.FrameworkAutomationElement.RuntimeId.ValueOrDefault)
                        ?? [])
                    && (originalIndex is null
                        || ReadNativeGridRowIndex(candidate) is not { } candidateIndex
                        || originalIndex == candidateIndex));
                var runtimeMatch = requireUnique ? sameRuntime.SingleOrDefault() : sameRuntime.FirstOrDefault();
                if (runtimeMatch is not null)
                {
                    return runtimeMatch;
                }
            }

            var sameRowArea = visibleRows.Where(candidate =>
            {
                var bounds = TryRead(() => candidate.Element.BoundingRectangle);
                var candidateIndex = ReadNativeGridRowIndex(candidate);
                return originalBounds.Height > 0
                    && Math.Abs(bounds.Top - originalBounds.Top) <= 3
                    && Math.Abs(bounds.Bottom - originalBounds.Bottom) <= 3
                    && (originalIndex is null || candidateIndex is null || originalIndex == candidateIndex);
            }).ToArray();
            if (sameRowArea.Length == 0 || requireUnique && sameRowArea.Length != 1)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' could not rebind the identified row after horizontal column navigation.");
            }

            return sameRowArea[0];
        }

        private NativeGridScan ScanNativeRows(
            GridRowSelector selector,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var selectorColumnIndexes = selector.Conditions
                .Select(condition => ResolveNamedColumnIndex(condition.ColumnName))
                .Distinct()
                .ToArray();
            return ScanNativeRows(
                selectorColumnIndexes,
                Array.Empty<GridRowAutomationProperty>(),
                row => NativeRowMatches(row, selector),
                row => NativeRowMatches(row, selector),
                stopwatch,
                timeoutMs,
                selector.HasDeclaredUniqueIdentity);
        }

        private NativeGridScan ScanNativeRows(
            GridIndexedRowSelector selector,
            Stopwatch stopwatch,
            int timeoutMs,
            bool allowUserInput = true)
        {
            var selectorColumnIndexes = selector.Conditions
                .Where(static condition => condition.Column.RowIdentityAutomationProperty is null)
                .Select(condition => ResolveRuntimeColumnIndex(condition.Column))
                .Distinct()
                .ToArray();
            var selectorRowProperties = selector.Conditions
                .Select(static condition => condition.Column.RowIdentityAutomationProperty)
                .Where(static property => property is not null)
                .Select(static property => property!.Value)
                .Distinct()
                .ToArray();
            return ScanNativeRows(
                selectorColumnIndexes,
                selectorRowProperties,
                row => NativeRowMatches(row, selector),
                row => NativeRowMatches(row, selector),
                stopwatch,
                timeoutMs,
                selector.HasDeclaredUniqueIdentity,
                requiredCellIndexes: selectorColumnIndexes,
                allowUserInput: allowUserInput);
        }

        private NativeGridScan ScanNativeRows(
            IReadOnlyList<int> selectorColumnIndexes,
            IReadOnlyList<GridRowAutomationProperty> selectorRowProperties,
            Func<NativeGridRowSnapshot, bool> snapshotMatches,
            Func<NativeFlaUiRow, bool> liveRowMatches,
            Stopwatch stopwatch,
            int timeoutMs,
            bool hasDeclaredUniqueIdentity,
            bool provePositionOrder = false,
            IReadOnlyCollection<int>? requiredCellIndexes = null,
            bool allowUserInput = true)
        {
            if (requiredCellIndexes is not null) _prefetchedNativeRows = null;
            var rows = new List<NativeGridRowSnapshot>();
            var visibleRows = WaitForNativeDataRows(
                stopwatch,
                timeoutMs,
                includeCells: requiredCellIndexes is null || requiredCellIndexes.Count > 0,
                requiredCellIndexes: requiredCellIndexes);
            _nativeSignatureColumnIndexes = selectorColumnIndexes.Distinct().ToArray();
            _nativeSignatureRowProperties = selectorRowProperties.Distinct().ToArray();
            if (hasDeclaredUniqueIdentity)
            {
                AppendNativeRows(
                    rows,
                    visibleRows,
                    new GridScrollPosition(null, null),
                    selectorColumnIndexes,
                    selectorRowProperties);
                if (NativeGridVisibleResolution.TryResolve(
                        hasDeclaredUniqueIdentity,
                        rows,
                        visibleRows,
                        snapshotMatches,
                        liveRowMatches,
                        out var visibleMatches,
                        out var liveVisibleMatch))
                {
                    return new NativeGridScan(rows, visibleMatches, liveVisibleMatch);
                }

                rows.Clear();
            }

            var scroll = FindGridScrollState();

            if (visibleRows.Length == 0 && stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                return new NativeGridScan(rows, Array.Empty<NativeGridRowSnapshot>(), null);
            }

            MoveGridScrollToStart(scroll, stopwatch, timeoutMs, allowUserInput);
            scroll = FindGridScrollState();
            var startedAtBoundary = IsGridScrollAtBoundary(scroll, forward: false);
            var contiguousObservations = true;
            NativeGridRowSnapshot[]? previousObservation = null;
            var requiredCellCount = provePositionOrder ? ReadNativeColumnHeaders().Length : 0;
            IReadOnlyList<NativeFlaUiRow> CompleteRows(IReadOnlyList<NativeFlaUiRow> observed) =>
                provePositionOrder
                    ? observed.Where(row => requiredCellIndexes is null
                        ? row.Cells.Count == requiredCellCount
                        : requiredCellIndexes.All(row.HasCell)).ToArray()
                    : observed;
            Func<NativeFlaUiRow[]> readRows = provePositionOrder
                ? () => ReadNativeDataRows(
                    includeCells: requiredCellIndexes is null || requiredCellIndexes.Count > 0,
                    includeIncompleteRows: true,
                    requiredCellIndexes: requiredCellIndexes)
                : requiredCellIndexes is null
                    ? TakePrefetchedNativeRows
                    : () => ReadNativeDataRows(
                        includeCells: requiredCellIndexes.Count > 0,
                        requiredCellIndexes: requiredCellIndexes);
            visibleRows = NativeGridTraversal.Scan(
                readRows,
                observed =>
                {
                    var complete = CompleteRows(observed);
                    if (complete.Count != observed.Count)
                    {
                        contiguousObservations = false;
                    }

                    var observation = AppendNativeRows(
                        rows,
                        complete,
                        ReadGridScrollPosition(scroll),
                        selectorColumnIndexes,
                        selectorRowProperties);
                    if (!NativeGridRowNormalizer.HasContinuousObservation(
                            previousObservation, observation, HasSameNativeRow))
                    {
                        contiguousObservations = false;
                    }

                    previousObservation = observation;
                },
                observed => CreateNativeRowSignature(CompleteRows(observed)),
                (previousSignature, observed) => MoveGridScrollForward(
                    scroll,
                    stopwatch,
                    timeoutMs,
                    previousSignature,
                    EstimateNativeScrollIncrement(CompleteRows(observed)),
                    allowUserInput));

            var matchingRows = rows.Where(snapshotMatches).ToArray();
            return new NativeGridScan(
                rows,
                matchingRows,
                matchingRows.Length == 1
                    ? visibleRows.FirstOrDefault(row => row.IsVisible && liveRowMatches(row))
                    : null,
                PositionOrderProven: startedAtBoundary && contiguousObservations,
                CompletedAtEnd: IsGridScrollAtBoundary(FindGridScrollState(), forward: true));
        }

        private NativeGridRowSnapshot[] AppendNativeRows(
            List<NativeGridRowSnapshot> accumulated,
            IReadOnlyList<NativeFlaUiRow> visibleRows,
            GridScrollPosition scrollPosition,
            IReadOnlyList<int> valueColumnIndexes,
            IReadOnlyList<GridRowAutomationProperty>? rowAutomationProperties = null)
        {
            if (visibleRows.Count == 0)
            {
                return Array.Empty<NativeGridRowSnapshot>();
            }

            var observationIndex = accumulated.Count == 0 ? 0 : accumulated.Max(static row => row.ObservationIndex) + 1;
            var rawSnapshots = visibleRows.Where(static row => row.IsVisible).Select(row =>
            {
                if (valueColumnIndexes.Any(index => index < 0 || index >= row.Cells.Count))
                {
                    throw new InvalidOperationException($"Grid '{AutomationId}' row does not expose the selector's columns.");
                }
                var rowIndex = ReadNativeGridRowIndex(row);
                var snapshotColumnIndexes = rowIndex is null && !row.HasSparseCells
                    ? Enumerable.Range(0, row.Cells.Count)
                    : valueColumnIndexes;
                var cellTexts = Enumerable.Repeat(string.Empty, row.Cells.Count).ToArray();
                foreach (var index in snapshotColumnIndexes)
                {
                    cellTexts[index] = row.GetCellText(index);
                }
                var rowAutomationValues = (rowAutomationProperties ?? Array.Empty<GridRowAutomationProperty>())
                    .ToDictionary(
                        static property => property,
                        property => FlaUiGridRowAutomationValueReader.Read(row.Element, property));

                return new NativeGridRowSnapshot(
                    cellTexts,
                    rowIndex,
                    TryRead(() => row.Element.BoundingRectangle),
                    scrollPosition)
                {
                    RuntimeId = ReadNativeRowRuntimeId(row.Element),
                    ObservationIndex = observationIndex,
                    RowAutomationValues = rowAutomationValues,
                    StableValues = valueColumnIndexes
                        .Select(index => (string?)cellTexts[index])
                        .Concat((rowAutomationProperties ?? Array.Empty<GridRowAutomationProperty>())
                            .Select(property => rowAutomationValues[property]))
                        .ToArray()
                };
            }).ToArray();
            return AppendNativeObservation(accumulated, rawSnapshots);
        }

        private NativeGridRowSnapshot[] AppendNativeObservation(List<NativeGridRowSnapshot> accumulated,
            NativeGridRowSnapshot[] rawSnapshots)
        {
            var viewportSignature = CreateNativeSnapshotSignature(rawSnapshots);
            rawSnapshots = rawSnapshots
                .Select(snapshot => snapshot with { ViewportSignature = viewportSignature })
                .ToArray();
            var snapshots = new List<NativeGridRowSnapshot>();
            NativeGridRowNormalizer.Append(snapshots, rawSnapshots, HasSameNativeRow);
            NativeGridRowNormalizer.Append(accumulated, snapshots, HasSameNativeRow);
            return snapshots.ToArray();
        }

        private static string CreateNativeSnapshotSignature(
            IEnumerable<NativeGridRowSnapshot> rows)
        {
            return string.Join(
                "\u001e",
                rows.Select(static row => string.Join(
                    "\u001f",
                    row.RuntimeId,
                    row.RowIndex,
                    row.Bounds,
                    string.Join("\u001d", row.StableValues))));
        }

        private bool HasSameNativeRow(NativeGridRowSnapshot first, NativeGridRowSnapshot second)
        {
            try
            {
                return first.HasSameStableRow(second);
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' could not establish row identity: {exception.Message} " +
                    $"First={DescribeNativeRow(first)}; second={DescribeNativeRow(second)}.", exception);
            }
        }

        private static int? ReadNativeGridRowIndex(NativeFlaUiRow row)
        {
            var rowPattern = TryRead(() => row.Element.Patterns.GridItem.PatternOrDefault);
            var rowIndex = rowPattern is null
                ? null
                : TryRead(() => (int?)rowPattern.Row.Value);
            var firstCell = row.Cells.FirstOrDefault(static cell => cell is not null);
            var firstCellPattern = firstCell is not null
                ? TryRead(() => firstCell.Patterns.GridItem.PatternOrDefault)
                : null;
            var firstCellIndex = firstCellPattern is null
                ? null
                : TryRead(() => (int?)firstCellPattern.Row.Value);
            return ResolveNativeGridRowIndex(rowIndex, firstCellIndex);
        }

        private bool NativeRowMatches(NativeFlaUiRow row, GridRowSelector selector)
        {
            return selector.Conditions.All(condition =>
            {
                if (!TryGetColumnIndex(condition.ColumnName, out var columnIndex)
                    || columnIndex >= row.Cells.Count)
                {
                    return false;
                }

                return string.Equals(
                    GridRuntimeResolver.ReadRowConditionText(AutomationId, selector, condition,
                        new GridCellValueSnapshot(row.GetCellText(columnIndex)) { IsDisplayOnly = true }),
                    condition.Value,
                    StringComparison.Ordinal);
            });
        }

        private bool NativeRowMatches(NativeGridRowSnapshot row, GridRowSelector selector)
        {
            return selector.Conditions.All(condition =>
            {
                if (!TryGetColumnIndex(condition.ColumnName, out var columnIndex)
                    || columnIndex >= row.CellTexts.Count)
                {
                    return false;
                }

                return string.Equals(
                    GridRuntimeResolver.ReadRowConditionText(AutomationId, selector, condition,
                        new GridCellValueSnapshot(row.CellTexts[columnIndex]) { IsDisplayOnly = true }),
                    condition.Value,
                    StringComparison.Ordinal);
            });
        }

        private bool NativeRowMatches(NativeFlaUiRow row, GridIndexedRowSelector selector)
        {
            return selector.Conditions.All(condition =>
            {
                var actual = condition.Column.RowIdentityAutomationProperty is { } rowProperty
                    ? FlaUiGridRowAutomationValueReader.Read(row.Element, rowProperty)
                    : row.GetCellText(ResolveRuntimeColumnIndex(condition.Column));
                return string.Equals(actual, condition.ExpectedText, StringComparison.Ordinal);
            });
        }

        private bool NativeRowMatches(NativeGridRowSnapshot row, GridIndexedRowSelector selector)
        {
            return selector.Conditions.All(condition =>
            {
                if (condition.Column.RowIdentityAutomationProperty is { } rowProperty)
                {
                    return row.RowAutomationValues.TryGetValue(rowProperty, out var value)
                        && string.Equals(value, condition.ExpectedText, StringComparison.Ordinal);
                }

                var columnIndex = ResolveRuntimeColumnIndex(condition.Column);
                return columnIndex < row.CellTexts.Count
                    && string.Equals(row.CellTexts[columnIndex], condition.ExpectedText, StringComparison.Ordinal);
            });
        }

        private int ResolveRuntimeColumnIndex(GridRuntimeColumn column) => ResolveRuntimeColumnIndex(column, null);

        private int ResolveRuntimeColumnIndex(GridRuntimeColumn column, IReadOnlyList<string>? columnNames)
        {
            if (column.RuntimeColumnName is { } runtimeName)
            {
                return ResolveNamedColumnIndex(runtimeName, columnNames);
            }
            if (column.RuntimeColumnIndex is { } runtimeColumnIndex)
            {
                return runtimeColumnIndex;
            }

            throw new InvalidOperationException(
                $"Grid source field '{column.SourceFieldName}' is hidden in the current runtime layout. "
                + "A hidden target column cannot be read or edited through native UI Automation; "
                + "make it visible or expose a provider-neutral addressable grid implementation.");
        }

        private string DescribeNativeResolution(
            GridRowSelector selector,
            int matchCount,
            IReadOnlyList<NativeGridRowSnapshot> discoveredRows)
        {
            var root = FindGridRoot();
            var scroll = FindGridScrollState();
            var scrollDescription = scroll.ScrollPattern is not null
                ? $"ScrollPattern(percent={TryRead(() => scroll.ScrollPattern.VerticalScrollPercent.ValueOrDefault)})"
                : scroll.RangeValuePattern is not null
                    ? $"RangeValuePattern(min={TryRead(() => scroll.RangeValuePattern.Minimum.ValueOrDefault)},"
                      + $"value={TryRead(() => scroll.RangeValuePattern.Value.ValueOrDefault)},"
                      + $"max={TryRead(() => scroll.RangeValuePattern.Maximum.ValueOrDefault)},"
                      + $"small={TryRead(() => scroll.RangeValuePattern.SmallChange.ValueOrDefault)},"
                      + $"large={TryRead(() => scroll.RangeValuePattern.LargeChange.ValueOrDefault)})"
                    : $"buttons(back={DescribeScrollButton(scroll.BackwardButton)},forward={DescribeScrollButton(scroll.ForwardButton)})";
            var matchingRows = string.Join(
                " | ",
                discoveredRows.Where(row => NativeRowMatches(row, selector)).Select(DescribeNativeRow));
            return $"grid='{AutomationId}'; selector={GridRuntimeResolver.DescribeRowSelector(selector)}; "
                   + $"matches={matchCount}; scannedRows={discoveredRows.Count}; "
                   + $"firstRow={DescribeNativeRow(discoveredRows.Count == 0 ? null : discoveredRows[0])}; "
                   + $"lastRow={DescribeNativeRow(discoveredRows.Count == 0 ? null : discoveredRows[^1])}; "
                   + $"matchingRows={matchingRows}; "
                   + $"columns={string.Join(", ", ColumnNames)}; "
                   + $"patterns=(grid={TryRead(() => root?.Patterns.Grid.IsSupported) == true},"
                   + $"itemContainer={TryRead(() => root?.Patterns.ItemContainer.IsSupported) == true},"
                   + $"scroll={TryRead(() => root?.Patterns.Scroll.IsSupported) == true}); "
                   + $"scroll={scrollDescription}";
        }

        private string DescribeIndexedNativeResolution(
            GridIndexedRowSelector selector,
            int matchCount,
            IReadOnlyList<NativeGridRowSnapshot> discoveredRows)
        {
            var conditions = string.Join(
                ", ",
                selector.Conditions.Select(static condition =>
                    condition.Column.RowIdentityAutomationProperty is { } property
                        ? $"row.{property}='{condition.ExpectedText}'"
                        : $"column[{condition.Column.RuntimeColumnIndex?.ToString(CultureInfo.InvariantCulture) ?? "hidden"}]='{condition.ExpectedText}'"));
            return $"grid='{AutomationId}'; selector={conditions}; matches={matchCount}; "
                   + $"scannedRows={discoveredRows.Count}; columns={string.Join(", ", ColumnNames)}";
        }

        private static string DescribeNativeRow(NativeGridRowSnapshot? row)
        {
            return row is null
                ? "<none>"
                : $"[{string.Join(", ", row.CellTexts)}]"
                  + $"@index={row.RowIndex?.ToString(CultureInfo.InvariantCulture) ?? "<unknown>"}"
                  + $"/bounds={row.Bounds}"
                  + $"/runtimeId={row.RuntimeId ?? "<unknown>"}"
                  + $"/scroll={row.ScrollPosition}";
        }

        private static string DescribeScrollButton(AutomationElement? button)
        {
            return button is null
                ? "missing"
                : $"{TryRead(() => button.AutomationId)}/enabled={TryRead(() => button.IsEnabled)}/invoke={TryRead(() => button.Patterns.Invoke.IsSupported)}";
        }

        private GridIndexedRowSelector MapRow(GridRowSelector row)
        {
            ArgumentNullException.ThrowIfNull(row);
            var mapped = new GridIndexedRowSelector(
                row.Conditions.Select(condition => new GridIndexedCellCondition(
                    CreateRuntimeColumn(condition.ColumnName, configuration: row.FindColumnDefinition(condition.ColumnName)),
                    condition.Value)));

            return row.HasDeclaredUniqueIdentity
                ? mapped.WithDeclaredUniqueIdentity()
                : mapped;
        }

        private GridRuntimeColumn CreateRuntimeColumn(
            string columnName,
            GridCellEditorKind? editorKind = null,
            GridCellEditorParts? editorParts = null,
            GridColumnDefinition? configuration = null)
        {
            return new GridRuntimeColumn(
                ResolveNamedColumnIndex(columnName),
                columnName,
                displayValuePath: configuration?.DisplayValuePath,
                formatString: configuration?.FormatString,
                cultureName: configuration?.CultureName,
                configuration?.ValueKind ?? GridCellValueNormalizer.InferValueKind(configuration?.EditorKind),
                editorKind,
                editorParts);
        }

        private int ResolveNamedColumnIndex(string columnName, IReadOnlyList<string>? columnNames = null)
        {
            var names = columnNames ?? ColumnNames;
            var matches = names.Select((name, index) => (name, index))
                .Where(candidate => string.Equals(candidate.name, columnName?.Trim(), StringComparison.Ordinal))
                .Take(2).ToArray();
            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Grid column '{columnName}' is ambiguous in visual grid '{AutomationId}' ({matches.Length} matches).");
            }

            if (matches.Length == 1)
            {
                return matches[0].index;
            }

            throw new InvalidOperationException(
                $"Grid column '{columnName}' was not found in visual grid '{AutomationId}'. "
                + $"Available columns: {string.Join(", ", names)}.");
        }

        public GridRowResolution ResolveRow(GridIndexedRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            if (UsesObjectRowIdentity(row))
                return ReadObjectRowResolution(row, Stopwatch.StartNew(), timeoutMs);
            if (HasNativeDataRows(prefetchCells: false))
            {
                var scan = ScanNativeRows(row, Stopwatch.StartNew(), timeoutMs);
                var nativeDescription = DescribeIndexedNativeResolution(row, scan.MatchingRows.Count, scan.Rows);
                return scan.MatchingRows.Count switch
                {
                    0 => GridRowResolution.NotFound(nativeDescription),
                    1 => GridRowResolution.Unique(nativeDescription),
                    _ => GridRowResolution.Ambiguous(scan.MatchingRows.Count, nativeDescription)
                };
            }

            var matches = FindMatchingRowIndexes(row, timeoutMs);
            var description = DescribeIndexedResolution(row, matches.Length);
            return matches.Length switch
            {
                0 => GridRowResolution.NotFound(description),
                1 => GridRowResolution.Unique(description),
                _ => GridRowResolution.Ambiguous(matches.Length, description)
            };
        }

        public GridCellValueSnapshot ReadCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(column);
            var stopwatch = Stopwatch.StartNew();
            RequireObjectRowInCurrentView(row, stopwatch, timeoutMs);
            var headers = ReadNativeColumnHeaders();
            if (headers.Length > 0)
            {
                var nativeRow = ResolveIndexedNativeRowForColumn(row, column, stopwatch, timeoutMs, headers);
                headers = ReadNativeColumnHeaders();
                var nativeRuntimeColumnIndex = ResolveRuntimeColumnIndex(column,
                    headers.Select(static header => header.Name ?? string.Empty).ToArray());
                var nativeCell = ResolveNativeTargetCell(
                    nativeRow,
                    column.RuntimeColumnName ?? headers[nativeRuntimeColumnIndex].Name,
                    nativeRuntimeColumnIndex,
                    column.SourceFieldName,
                    headers);
                if (column.ReadsDisplayedText)
                    return ReadPublishedCellPresentation(nativeCell, column, AutomationId);
                var nativeDisplayText = ReadVisualGridCellText(nativeCell);
                if (column.ValueKind is GridCellValueKind.Date or GridCellValueKind.DateTime
                    && IsEmptyNativeDateCellProjection(
                        nativeDisplayText,
                        TryRead(() => nativeCell.Patterns.Value.PatternOrDefault?.Value.Value),
                        TryRead(() => nativeCell.ControlType),
                        TryRead(() => nativeCell.Patterns.Text.IsSupported),
                        FindAutomationDescendants(nativeCell).Length))
                {
                    nativeDisplayText = null;
                }
                return GridCellValueNormalizer.Normalize(AutomationId,
                    new GridCellValueSnapshot(nativeDisplayText, nativeDisplayText, column.ValueKind)
                    {
                        IsDisplayOnly = true
                    },
                    column);
            }

            RejectObjectIdentityCellFallback(row);
            var rowIndex = ResolveUniqueRowIndex(row, timeoutMs);
            var runtimeColumnIndex = column.RuntimeColumnIndex ?? column.ColumnIndex;
            var cell = FindVisualCellWithTraversal(
                    rowIndex,
                    runtimeColumnIndex,
                    RemainingGridMilliseconds(stopwatch, timeoutMs))
                ?? throw new InvalidOperationException(
                    $"Grid '{AutomationId}' row {rowIndex} no longer exposes column {runtimeColumnIndex}.");
            if (column.ReadsDisplayedText)
                return ReadPublishedCellPresentation(cell, column, AutomationId);
            var displayText = ReadVisualGridCellText(cell);
            return GridCellValueNormalizer.Normalize(AutomationId,
                new GridCellValueSnapshot(displayText, displayText, column.ValueKind) { IsDisplayOnly = true },
                column);
        }

        public string CopyCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(column);
            if (column.ReadsDisplayedText)
                return ReadCell(row, column, timeoutMs).DisplayText ?? string.Empty;
            var operation = Stopwatch.StartNew();
            RequireObjectRowInCurrentView(row, operation, timeoutMs);
            if (HasNativeDataRows())
            {
                var stopwatch = operation;
                var nativeRow = ResolveIndexedNativeRowForColumn(row, column, stopwatch, timeoutMs);
                var nativeRuntimeColumnIndex = ResolveRuntimeColumnIndex(column);
                var nativeCell = ResolveNativeTargetCell(
                    nativeRow,
                    column.RuntimeColumnName ?? ReadNativeColumnHeaders()[nativeRuntimeColumnIndex].Name,
                    nativeRuntimeColumnIndex,
                    column.SourceFieldName);
                if (TryRead(() => nativeCell.Patterns.Value.IsSupported))
                {
                    var value = TryRead(() => nativeCell.Patterns.Value.Pattern.Value);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value;
                    }
                }

                return ReadVisualGridCellText(nativeCell) ?? string.Empty;
            }

            RejectObjectIdentityCellFallback(row);
            var rowIndex = ResolveUniqueRowIndex(row, timeoutMs);
            var runtimeColumnIndex = column.RuntimeColumnIndex ?? column.ColumnIndex;
            var cell = FindVisualCellWithTraversal(rowIndex, runtimeColumnIndex, timeoutMs)
                ?? throw new InvalidOperationException(
                    $"Grid '{AutomationId}' row {rowIndex} no longer exposes column {runtimeColumnIndex}.");
            if (TryRead(() => cell.Patterns.Value.IsSupported))
            {
                var value = TryRead(() => cell.Patterns.Value.Pattern.Value);
                if (value is not null)
                {
                    return value;
                }
            }

            return ReadVisualGridCellText(cell) ?? string.Empty;
        }

        public void EditCell(
            GridIndexedRowSelector row,
            GridRuntimeColumn column,
            GridCellValueEditRequest request,
            int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(column);
            ArgumentNullException.ThrowIfNull(request);
            var stopwatch = Stopwatch.StartNew();
            RequireObjectRowInCurrentView(row, stopwatch, timeoutMs);
            var headers = ReadNativeColumnHeaders();
            if (headers.Length > 0)
            {
                var nativeRow = ResolveIndexedNativeRowForColumn(row, column, stopwatch, timeoutMs, headers);
                headers = ReadNativeColumnHeaders();
                var nativeRuntimeColumnIndex = ResolveRuntimeColumnIndex(column,
                    headers.Select(static header => header.Name ?? string.Empty).ToArray());
                var metadataIdentity = row.Conditions.All(static condition => condition.Column.RowIdentityAutomationProperty is not null);
                var runtimeColumnName = column.RuntimeColumnName
                    ?? headers[nativeRuntimeColumnIndex].Name
                    ?? throw new InvalidOperationException(
                        $"Grid '{AutomationId}' target column has no stable runtime name.");
                var initialCell = ResolveEditCell(nativeRow, headers);
                EditResolvedCell(
                    initialCell,
                    timeout => ResolveEditCell(UsesObjectRowIdentity(row)
                        ? ResolveCurrentObjectRow(row, stopwatch, timeoutMs)
                        : metadataIdentity
                        ? TryResolveVisibleNativeRow(row, forSelection: true)
                            ?? ResolveUniqueNativeRow(row, Stopwatch.StartNew(), timeout)
                        : ResolveIndexedNativeRowForColumn(row, column, stopwatch, timeoutMs)),
                    GridCellEditRequestValidation.CreateIndexedRequest(
                        0,
                        nativeRuntimeColumnIndex,
                        request,
                        RemainingGridMilliseconds(stopwatch, timeoutMs),
                        request.EditorParts ?? column.EditorParts),
                    timeout => (UsesObjectRowIdentity(row)
                        ? ResolveCurrentObjectRow(row, stopwatch, timeoutMs)
                        : TryResolveVisibleNativeRow(row, forSelection: true)
                            ?? ResolveUniqueNativeRow(row, Stopwatch.StartNew(), timeout)).Element,
                    hasFreshIntent: true);
                return;

                AutomationElement ResolveEditCell(NativeFlaUiRow currentRow, NativeGridColumnHeader[]? currentHeaders = null)
                {
                    currentHeaders ??= ReadNativeColumnHeaders();
                    var currentIndex = ResolveNamedColumnIndex(runtimeColumnName,
                        currentHeaders.Select(static header => header.Name ?? string.Empty).ToArray());
                    return ResolveNativeTargetCell(currentRow, runtimeColumnName, currentIndex,
                        column.SourceFieldName, currentHeaders);
                }
            }

            RejectObjectIdentityCellFallback(row);
            var rowIndex = ResolveUniqueRowIndex(row, timeoutMs);
            var runtimeColumnIndex = column.RuntimeColumnIndex ?? column.ColumnIndex;
            var cell = FindVisualCellWithTraversal(
                    rowIndex,
                    runtimeColumnIndex,
                    RemainingGridMilliseconds(stopwatch, timeoutMs))
                ?? throw new InvalidOperationException(
                    $"Grid '{AutomationId}' row {rowIndex} no longer exposes column {runtimeColumnIndex}.");
            var remaining = RemainingGridMilliseconds(stopwatch, timeoutMs);
            EditResolvedCell(
                cell,
                timeout => FindVisualCellWithTraversal(ResolveUniqueRowIndex(row, timeout),
                    ResolveRuntimeColumnIndex(column), RemainingGridMilliseconds(stopwatch, timeoutMs)),
                GridCellEditRequestValidation.CreateIndexedRequest(
                    rowIndex,
                    runtimeColumnIndex,
                    request,
                    remaining,
                    request.EditorParts ?? column.EditorParts), hasFreshIntent: true);
        }

        public void OpenRow(GridIndexedRowSelector row, int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            var stopwatch = Stopwatch.StartNew();
            RequireObjectRowInCurrentView(row, stopwatch, timeoutMs);
            if (FindGridRoot() is { } gridRoot)
            {
                RevealInAncestorScrollViewport(gridRoot, stopwatch, timeoutMs);
            }
            if (HasNativeDataRows(prefetchCells: false))
            {
                var nativeRow = UsesObjectRowIdentity(row)
                    ? ResolveCurrentObjectRow(row, stopwatch, timeoutMs)
                    : (row.HasDeclaredUniqueIdentity
                    ? TryResolveVisibleNativeRow(row, forSelection: true)
                    : null) ?? ResolveUniqueNativeRow(row, stopwatch, timeoutMs);
                OpenNativeRow(
                    nativeRow,
                    () => UsesObjectRowIdentity(row)
                        ? ResolveCurrentObjectRow(row, stopwatch, timeoutMs)
                        : TryResolveVisibleNativeRow(row, forSelection: true)
                            ?? ResolveUniqueNativeRow(row, stopwatch, timeoutMs),
                    stopwatch, timeoutMs);
                return;
            }

            RejectObjectIdentityCellFallback(row);
            var rowIndex = ResolveUniqueRowIndex(row, timeoutMs);
            var target = FindVisualCellWithTraversal(
                    rowIndex,
                    0,
                    RemainingGridMilliseconds(stopwatch, timeoutMs))
                ?? ReadRows().FirstOrDefault(candidate =>
                    ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row") == rowIndex);
            if (target is null)
            {
                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' stable row was resolved but is not visible after bounded traversal.");
            }

            if (TryDoubleClick(target, out var exception))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Grid '{AutomationId}' stable row could not be opened by double-click.",
                exception);
        }

        private void OpenNativeRow(NativeFlaUiRow initialRow, Func<NativeFlaUiRow> resolveRow, Stopwatch stopwatch, int timeoutMs)
        {
            string? columnName = null;
            var currentRow = initialRow;
            AutomationElement ResolveCell(NativeFlaUiRow? resolvedRow = null)
            {
                _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
                _prefetchedNativeRows = null;
                var row = resolvedRow ?? resolveRow();
                currentRow = row;
                var headers = ReadNativeColumnHeaders();
                for (var index = 0; index < headers.Length; index++)
                {
                    var header = headers[index];
                    if (string.IsNullOrWhiteSpace(header.Name)
                        || headers.Count(candidate => string.Equals(candidate.Name, header.Name, StringComparison.Ordinal)) != 1)
                        continue;
                    if (columnName is not null
                        && !string.Equals(columnName, header.Name, StringComparison.Ordinal))
                        continue;
                    var cells = ResolveNativeRowCells(row.Element, headers, [index]);
                    if (index >= cells.Count || cells[index] is not { } cell
                        || !HasVisibleBounds(cell) || HasInteractiveRowOpenContent(cell))
                        continue;
                    columnName ??= header.Name;
                    return cell;
                }

                throw new InvalidOperationException(
                    $"Grid '{AutomationId}' stable row has no visible, non-interactive cell"
                    + (columnName is null ? "." : $" in column '{columnName}'."));
            }

            var target = ResolveCell(initialRow);
            var prepared = false;
            DesktopPointer.ClickPrepared(() => prepared ? ResolveCell() : target, _ =>
            {
                // Acquiring desktop ownership/activation may have invalidated the initial cell.
                target = ResolveCell();
                // Selection/focus can scroll an outer viewport or replace the cell's template.
                // Finish that preparation before the first press, not between the two presses.
                var row = currentRow;
                if (TryRead(() => row.Element.Patterns.SelectionItem.PatternOrDefault) is { } selection
                    && !TryRead(() => selection.IsSelected.ValueOrDefault))
                {
                    BorrowedWindowScope.Send(row.Element, () => selection.Select());
                    target = ResolveCell();
                }
                TryFocus(target);
                var focused = TryRead(() => target.Automation.FocusedElement());
                var gridRoot = FindGridRoot();
                if (gridRoot is not null && (focused is null
                    || !EnumerateAncestorsAndSelf(focused).Any(ancestor => ancestor.Equals(gridRoot))))
                    TryFocus(gridRoot);
                TryScrollIntoView(target);
                RevealInAncestorScrollViewport(target, stopwatch, timeoutMs, fullyVisible: true);
                target = ResolveCell();
                (System.Drawing.Rectangle Bounds, System.Drawing.Point Point, string RuntimeId)? previous = null;
                UiWait.Until(() =>
                {
                    // Poll the prepared element's live geometry, not the complete grid. A final
                    // stable-address lookup below still rejects recycled/replaced row targets.
                    if (!TryRead(() => target.IsAvailable) || !HasVisibleBounds(target))
                        target = ResolveCell();
                    var cell = target;
                    var point = GetVisibleGridCellCenter(cell);
                    var current = (cell.BoundingRectangle, point,
                        string.Join(",", cell.FrameworkAutomationElement.RuntimeId.Value));
                    var focused = TryRead(() => cell.Automation.FocusedElement());
                    var focusIsWithinGrid = focused is not null && gridRoot is not null
                        && EnumerateAncestorsAndSelf(focused).Any(ancestor => ancestor.Equals(gridRoot));
                    var stable = focusIsWithinGrid && previous == current;
                    previous = current;
                    return stable;
                }, static stable => stable, new UiWaitOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs)),
                    PollInterval = TimeSpan.FromMilliseconds(25)
                }, $"Grid '{AutomationId}' row-open cell did not settle after focus and viewport preparation.");
                prepared = true;
            }, GetVisibleGridCellCenter, new PointerClickOptions
            {
                ClickCount = 2,
                Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs))
            }, reason: "open stable grid row through a non-interactive cell", hasFreshIntent: true);
        }

        private static bool HasInteractiveRowOpenContent(AutomationElement cell) =>
            new[] { cell }.Concat(FindAutomationDescendants(cell)).Where(HasVisibleBounds).Any(candidate =>
            {
                var type = TryRead(() => candidate.ControlType);
                return type is ControlType.Button or ControlType.ComboBox or ControlType.Spinner
                    or ControlType.CheckBox or ControlType.RadioButton or ControlType.Hyperlink
                    or ControlType.Slider
                    || type == ControlType.Edit
                        && TryRead(() => candidate.Patterns.Value.PatternOrDefault?.IsReadOnly.ValueOrDefault) != true;
            });


        public void SelectRow(GridIndexedRowSelector row, int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var stopwatch = Stopwatch.StartNew();
            RequireObjectRowInCurrentView(row, stopwatch, timeoutMs);
            AutomationElement target;
            Func<AutomationElement?> refreshTarget;
            Func<AutomationElement, bool>? isCurrentRowMatch = null;
            if (HasNativeDataRows(prefetchCells: false))
            {
                var visibleMatch = UsesObjectRowIdentity(row)
                    ? ResolveCurrentObjectRow(row, stopwatch, timeoutMs)
                    : row.HasDeclaredUniqueIdentity
                    ? TryResolveVisibleNativeRow(row, forSelection: true)
                    : null;
                if (visibleMatch is null && row.HasDeclaredUniqueIdentity
                    && HasNoVerticalScrollControls(FindGridScrollState()))
                {
                    // Перезагрузка может временно убрать строку и вертикальные controls; при их возврате снова доступен обход.
                    UiWait.Until(
                        () =>
                        {
                            visibleMatch = TryResolveVisibleNativeRow(row, forSelection: true);
                            return visibleMatch is not null || !HasNoVerticalScrollControls(FindGridScrollState());
                        },
                        static ready => ready,
                        new UiWaitOptions
                        {
                            Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs)),
                            PollInterval = TimeSpan.FromMilliseconds(25)
                        },
                        $"Grid '{AutomationId}' did not materialize the requested stable row within the operation timeout.");
                }
                target = visibleMatch?.Element ?? ResolveUniqueNativeRow(row, stopwatch, timeoutMs).Element;
                refreshTarget = () => UsesObjectRowIdentity(row)
                    ? ResolveCurrentObjectRow(row, stopwatch, timeoutMs).Element
                    : TryResolveVisibleNativeRow(row, forSelection: true)?.Element;
                if (row.Conditions.All(static condition => condition.Column.RowIdentityAutomationProperty is not null))
                {
                    isCurrentRowMatch = candidate =>
                    {
                        RequireObjectRowInCurrentView(row, stopwatch, timeoutMs);
                        return NativeRowMatches(new NativeFlaUiRow(candidate, Array.Empty<AutomationElement>()), row);
                    };
                }
            }
            else
            {
                RejectObjectIdentityCellFallback(row);
                var rowIndex = ResolveUniqueRowIndex(row, timeoutMs);
                target = FindVisualCellWithTraversal(
                        rowIndex,
                        0,
                        RemainingGridMilliseconds(stopwatch, timeoutMs))
                    ?? ReadRows().FirstOrDefault(candidate =>
                        ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row") == rowIndex)
                    ?? throw new InvalidOperationException(
                        $"Grid '{AutomationId}' stable row was resolved but is not visible after bounded traversal.");
                refreshTarget = () =>
                {
                    var currentIndex = ResolveUniqueRowIndex(row, RemainingGridMilliseconds(stopwatch, timeoutMs));
                    return ReadRows().FirstOrDefault(candidate =>
                        ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row") == currentIndex)
                        ?? FindVisualCellWithTraversal(currentIndex, 0, RemainingGridMilliseconds(stopwatch, timeoutMs));
                };
            }

            SelectAndConfirmGridRow(
                target,
                FindGridRoot(),
                RemainingGridMilliseconds(stopwatch, timeoutMs),
                $"Grid '{AutomationId}' stable row",
                refreshTarget,
                () => FindGridRoot(),
                isCurrentRowMatch);
        }

        public void EditCell(GridCellEditRequest request)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(request);
            if (request.TimeoutMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(request), "Grid edit timeout must be positive.");
            }

            var cell = FindVisualCellWithTraversal(request.RowIndex, request.ColumnIndex, request.TimeoutMs)
                ?? throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] was not found in grid '{AutomationId}'.");

            EditResolvedCell(
                cell,
                timeout => FindVisualCellWithTraversal(request.RowIndex, request.ColumnIndex, timeout),
                request);
        }

        private void EditResolvedCell(
            AutomationElement cell,
            Func<int, AutomationElement?> resolveCurrentCell,
            GridCellEditRequest request,
            Func<int, AutomationElement>? resolveCurrentRow = null,
            PointerPhaseTrace? profile = null,
            bool hasFreshIntent = false)
        {
            var stopwatch = Stopwatch.StartNew();
            var activeCell = cell;
            if (request.EditorKind == GridCellEditorKind.CheckBox
                && request.CommitMode == GridCellEditCommitMode.Cancel
                && ResolveEditorPart(cell, request.EditorParts?.CancelButton) is null)
                throw new System.NotSupportedException(
                    "Cancel for an immediate checkbox requires an explicit transactional CancelButton; the value was not changed.");
            AutomationElement? activeEditor = null;
            if (RequiresActivatedGridCell(request.EditorKind))
            {
                if (!TryActivateSelectedGridCell(
                        activeCell,
                        request.EditorKind,
                        out var activationException,
                        RefreshCellForActivation,
                        RemainingGridMilliseconds(stopwatch, request.TimeoutMs),
                        profile, hasFreshIntent))
                {
                    throw new InvalidOperationException(
                        $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' "
                        + $"could not be activated before resolving its '{request.EditorKind}' editor.",
                        activationException);
                }

                AutomationElement? RefreshCellForActivation()
                {
                    var remaining = request.TimeoutMs - (int)stopwatch.ElapsedMilliseconds;
                    profile?.Mark("activation-resolve-budget", $"remaining={remaining}ms");
                    if (remaining <= 0)
                        throw new TimeoutException("The grid edit timeout elapsed before resolving the cell for pointer activation.");
                    return resolveCurrentCell(remaining) is { } current ? activeCell = current : null;
                }
            }

            activeEditor = ResolveMaterializedCellEditor(activeCell, request);
            if (activeEditor is null)
            {
                if (!RequiresActivatedGridCell(request.EditorKind)
                    && !TryDoubleClick(activeCell, out var activationException))
                {
                    throw new InvalidOperationException(
                        $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' "
                        + $"could not be activated before resolving its '{request.EditorKind}' editor.",
                        activationException);
                }

                var materialized = WaitForMaterializedCellEditor(
                        activeCell,
                        resolveCurrentCell,
                        request,
                        stopwatch)
                    ?? throw CreateMissingCellEditorException(cell, request);
                activeCell = materialized.Cell;
                activeEditor = materialized.Editor;
            }

            var activeRequest = request with
            {
                TimeoutMs = RemainingGridMilliseconds(stopwatch, request.TimeoutMs)
            };
            activeEditor = EnsureMaterializedCellEditorVisible(
                activeCell,
                activeEditor,
                activeRequest,
                () => TryResolveCurrentCell(resolveCurrentCell, stopwatch, request.TimeoutMs));
            activeRequest = activeRequest with { TimeoutMs = RemainingGridMilliseconds(stopwatch, request.TimeoutMs) };
            if (activeRequest.EditorKind == GridCellEditorKind.SearchPicker)
            {
                EditSearchPickerCell(activeCell, activeEditor, activeRequest);
            }
            else if (activeRequest.EditorKind == GridCellEditorKind.Time)
            {
                EditTimeCell(activeCell, activeEditor, activeRequest);
            }
            else if (activeRequest.EditorKind == GridCellEditorKind.Date)
            {
                EditDateCell(activeCell, activeRequest);
            }
            else if (activeRequest.EditorKind == GridCellEditorKind.Color)
            {
                EditColorCell(activeCell, activeEditor, activeRequest);
            }
            else if (activeRequest.EditorKind == GridCellEditorKind.ComboBox)
            {
                EditComboBoxCell(activeCell, activeEditor, activeRequest);
            }
            else if (activeRequest.EditorKind == GridCellEditorKind.CheckBox)
            {
                EditCheckBoxCell(activeCell, activeEditor, activeRequest);
            }
            else if (activeRequest.EditorKind is GridCellEditorKind.Text or GridCellEditorKind.Number)
            {
                EditTextOrNumberCell(activeCell, activeEditor, activeRequest);
            }
            else if (_fallback is IEditableGridControl editableFallback)
            {
                editableFallback.EditCell(request);
                return;
            }
            else
            {
                throw new System.NotSupportedException(
                    $"Visual grid '{AutomationId}' does not support '{request.EditorKind}' cell editing in the FlaUI adapter.");
            }

            if (!RequiresGridEditCompletion(activeRequest))
            {
                // The addressed action verifies the resulting cell value. Immediate editors have no
                // additional commit gesture to perform against a re-resolved cell.
                _ = RemainingGridMilliseconds(stopwatch, request.TimeoutMs);
                return;
            }

            var confirmationCell = TryResolveCurrentCell(
                    resolveCurrentCell,
                    stopwatch,
                    request.TimeoutMs)
                ?? activeCell;
            var confirmationRequest = activeRequest with
            {
                TimeoutMs = RemainingGridMilliseconds(stopwatch, request.TimeoutMs)
            };
            if (confirmationRequest.CommitMode == GridCellEditCommitMode.Cancel)
            {
                CancelCellEdit(confirmationCell, confirmationRequest);
                return;
            }

            ConfirmCellEdit(confirmationCell, confirmationRequest, resolveCurrentRow);
        }

        private static bool RequiresGridEditCompletion(GridCellEditRequest request) =>
            request.CommitMode == GridCellEditCommitMode.Cancel
            || request.EditorParts is { ConfirmButton: not null } or { CommitTarget: not null }
            || request.EditorKind is GridCellEditorKind.Number or GridCellEditorKind.Text or GridCellEditorKind.Color
            || request.EditorKind == GridCellEditorKind.ComboBox && request.EditorParts?.Results is not null;

        private static bool RequiresActivatedGridCell(GridCellEditorKind editorKind) =>
            editorKind is GridCellEditorKind.Text
                or GridCellEditorKind.Number
                or GridCellEditorKind.ComboBox
                or GridCellEditorKind.SearchPicker
                or GridCellEditorKind.Date
                or GridCellEditorKind.Time
                or GridCellEditorKind.Color;

        private AutomationElement EnsureMaterializedCellEditorVisible(
            AutomationElement cell,
            AutomationElement editor,
            GridCellEditRequest request,
            Func<AutomationElement?> refreshCell)
        {
            if (HasVisibleBounds(editor))
            {
                return editor;
            }

            var editorBudget = request.EditorKind is GridCellEditorKind.Number or GridCellEditorKind.ComboBox
                ? Stopwatch.StartNew()
                : null;
            if (request.EditorKind is GridCellEditorKind.Number or GridCellEditorKind.SearchPicker)
            {
                TryActivateSelectedGridCell(
                    cell,
                    request.EditorKind,
                    out _,
                    refreshCell,
                    request.EditorKind == GridCellEditorKind.Number ? request.TimeoutMs : 5000);
            }
            else
            {
                TryDoubleClick(cell, out _, request.EditorKind == GridCellEditorKind.ComboBox ? request.TimeoutMs : null);
            }
            var stopwatch = editorBudget ?? Stopwatch.StartNew();
            do
            {
                var refreshed = ResolveMaterializedCellEditor(cell, request);
                if (refreshed is not null)
                {
                    return refreshed;
                }

                var remaining = request.TimeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining > 0)
                {
                    Thread.Sleep(Math.Min(50, remaining));
                }
            }
            while (stopwatch.ElapsedMilliseconds < request.TimeoutMs);

            throw CreateMissingCellEditorException(cell, request);
        }

        private MaterializedCellEditor? WaitForMaterializedCellEditor(
            AutomationElement initialCell,
            Func<int, AutomationElement?> resolveCurrentCell,
            GridCellEditRequest request,
            Stopwatch stopwatch)
        {
            var nextActivationAttemptAt = stopwatch.ElapsedMilliseconds + 250;
            var nextCellResolutionAt = stopwatch.ElapsedMilliseconds + 100;
            var selectedCellActivationAttempted = false;
            var nativeCellActivationAttempted = false;
            var current = initialCell;
            do
            {
                var editor = ResolveMaterializedCellEditor(current, request);
                if (editor is not null)
                {
                    return new MaterializedCellEditor(current, editor);
                }

                if ((!TryRead(() => current.IsAvailable)
                        || stopwatch.ElapsedMilliseconds >= nextCellResolutionAt)
                    && TryResolveCurrentCell(
                        resolveCurrentCell,
                        stopwatch,
                        request.TimeoutMs) is { } refreshedCell)
                {
                    current = refreshedCell;
                    nextCellResolutionAt = stopwatch.ElapsedMilliseconds + 100;
                }

                if (stopwatch.ElapsedMilliseconds >= nextActivationAttemptAt)
                {
                    if (request.EditorKind is GridCellEditorKind.Number or GridCellEditorKind.SearchPicker)
                    {
                        TryActivateSelectedGridCell(
                            current,
                            request.EditorKind,
                            out _,
                            () => TryResolveCurrentCell(resolveCurrentCell, stopwatch, request.TimeoutMs),
                            request.EditorKind == GridCellEditorKind.Number
                                ? RemainingGridMilliseconds(stopwatch, request.TimeoutMs)
                                : 5000);
                    }
                    else if (!selectedCellActivationAttempted)
                    {
                        TryActivateSelectedGridCell(
                            current,
                            request.EditorKind,
                            out _,
                            () => TryResolveCurrentCell(resolveCurrentCell, stopwatch, request.TimeoutMs),
                            request.EditorKind == GridCellEditorKind.ComboBox
                                ? RemainingGridMilliseconds(stopwatch, request.TimeoutMs)
                                : 5000);
                        selectedCellActivationAttempted = true;
                    }
                    else if (!nativeCellActivationAttempted)
                    {
                        PrepareForPhysicalGridInput(current);
                        _ = TrySendDoubleClickToContainingWindow(
                            current,
                            useBoundsCenter: true);
                        nativeCellActivationAttempted = true;
                    }
                    else
                    {
                        TryDoubleClick(current, out _, request.EditorKind == GridCellEditorKind.ComboBox
                            ? RemainingGridMilliseconds(stopwatch, request.TimeoutMs)
                            : null);
                    }

                    nextActivationAttemptAt = stopwatch.ElapsedMilliseconds + 500;
                }

                var remaining = request.TimeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining > 0)
                {
                    Thread.Sleep(Math.Min(50, remaining));
                }
            }
            while (stopwatch.ElapsedMilliseconds < request.TimeoutMs);

            return null;
        }

        private bool TryActivateSelectedGridCell(
            AutomationElement cell,
            GridCellEditorKind editorKind,
            out Exception? exception,
            Func<AutomationElement?>? refreshCell = null,
            int timeoutMs = 5000,
            PointerPhaseTrace? profile = null,
            bool hasFreshIntent = false)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                profile?.Mark("activation-find-selectable-row");
                var row = EnumerateSelfAndParents(cell)
                    .FirstOrDefault(candidate =>
                        TryRead(() => candidate.ControlType) == ControlType.DataItem
                        && TryRead(() => candidate.Patterns.SelectionItem.IsSupported));
                AutomationElement ResolveCurrentCell() => refreshCell?.Invoke()
                    ?? throw new InvalidOperationException(
                        $"Grid '{AutomationId}' cell disappeared before pointer activation.");

                Action<AutomationElement> prepare = target =>
                {
                    row = EnumerateSelfAndParents(target).FirstOrDefault(candidate =>
                        TryRead(() => candidate.ControlType) == ControlType.DataItem
                        && TryRead(() => candidate.Patterns.SelectionItem.IsSupported));
                    profile?.Mark("activation-select-row");
                    if (row is not null && !TryRead(() => row.Patterns.SelectionItem.Pattern.IsSelected.Value))
                    {
                        _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
                        TryRead(() =>
                        {
                            BorrowedWindowScope.Send(row, () => row.Patterns.SelectionItem.Pattern.Select());
                            return true;
                        });
                    }
                    if (profile is null) PrepareForPhysicalGridInput(target);
                    else PrepareForPhysicalInput(target, _searchRoot, profile);
                };
                DesktopPointer.ClickPrepared(
                    refreshCell is null ? () => cell : ResolveCurrentCell,
                    prepare,
                    GetVisibleGridCellCenter,
                    new PointerClickOptions { Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs)) },
                    initialTarget: _searchRoot,
                    profile: profile, hasFreshIntent: hasFreshIntent);
                if (row is not null)
                {
                    var selectionWait = Stopwatch.StartNew();
                    while (selectionWait.ElapsedMilliseconds < 250
                           && stopwatch.ElapsedMilliseconds < timeoutMs
                           && !TryRead(() => row.Patterns.SelectionItem.Pattern.IsSelected.Value))
                    {
                        Thread.Sleep(10);
                    }
                }

                if (editorKind is GridCellEditorKind.Number
                    or GridCellEditorKind.SearchPicker
                    or GridCellEditorKind.ComboBox)
                {
                    exception = null;
                    return true;
                }

                DesktopPointer.ClickPrepared(
                    refreshCell is null ? () => cell : ResolveCurrentCell,
                    prepare,
                    GetVisibleGridCellCenter,
                    new PointerClickOptions { Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs)) },
                    initialTarget: _searchRoot,
                    profile: profile, hasFreshIntent: false);
                exception = null;
                return true;
            }
            catch (Exception activationException) when (!DesktopPointer.IsTerminalFailure(activationException))
            {
                exception = activationException;
                return false;
            }
        }

        private static AutomationElement? TryResolveCurrentCell(
            Func<int, AutomationElement?> resolveCurrentCell,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
            return remaining <= 0 ? null : resolveCurrentCell(remaining);
        }

        private AutomationElement? ResolveMaterializedCellEditor(
            AutomationElement cell,
            GridCellEditRequest request)
        {
            if (request.EditorParts?.Input is { } configuredInput)
            {
                var configuredEditor = ResolveEditorPart(cell, configuredInput);
                return configuredEditor is not null && HasVisibleBounds(configuredEditor)
                    ? configuredEditor
                    : null;
            }

            var candidates = new[] { cell }
                .Concat(FindAutomationDescendants(cell))
                .Where(HasVisibleBounds)
                .ToArray();
            return request.EditorKind switch
            {
                GridCellEditorKind.SearchPicker => candidates.FirstOrDefault(candidate =>
                    TryRead(() => candidate.ControlType) == ControlType.Edit),
                GridCellEditorKind.Text or GridCellEditorKind.Color => candidates.FirstOrDefault(candidate =>
                    TryRead(() => candidate.ControlType) == ControlType.Edit),
                GridCellEditorKind.Number => candidates.FirstOrDefault(candidate =>
                        TryRead(() => candidate.ControlType) == ControlType.Spinner)
                    ?? candidates.FirstOrDefault(candidate =>
                        TryRead(() => candidate.ControlType) == ControlType.Edit),
                GridCellEditorKind.ComboBox => candidates.FirstOrDefault(candidate =>
                    TryRead(() => candidate.ControlType) == ControlType.ComboBox),
                GridCellEditorKind.CheckBox => candidates.FirstOrDefault(candidate =>
                    TryRead(() => candidate.ControlType) == ControlType.CheckBox),
                GridCellEditorKind.Date => candidates.FirstOrDefault(candidate =>
                    TryRead(() => candidate.ControlType) is ControlType.Edit or ControlType.Calendar),
                GridCellEditorKind.Time => candidates.FirstOrDefault(candidate =>
                    TryRead(() => candidate.ControlType) == ControlType.Edit),
                _ => null
            };
        }

        private InvalidOperationException CreateMissingCellEditorException(
            AutomationElement originalCell,
            GridCellEditRequest request)
        {
            var configuredParts = request.EditorParts is null
                ? "none"
                : string.Join(
                    ", ",
                    new[]
                    {
                        DescribeGridEditorPart("input", request.EditorParts.Input),
                        DescribeGridEditorPart("results", request.EditorParts.Results),
                        DescribeGridEditorPart("open", request.EditorParts.OpenButton),
                        DescribeGridEditorPart("confirm", request.EditorParts.ConfirmButton),
                        DescribeGridEditorPart("cancel", request.EditorParts.CancelButton),
                        DescribeGridEditorPart("commit target", request.EditorParts.CommitTarget),
                        request.EditorParts.UseKeyboardInput ? "input=keyboard" : null
                    }.Where(static part => part is not null));
            var observedTypes = new[] { originalCell }
                .Concat(FindAutomationDescendants(originalCell))
                .Select(candidate => $"{TryRead(() => candidate.ControlType)}:{TryRead(() => candidate.AutomationId)}")
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var cellContext = string.Join(
                " -> ",
                EnumerateSelfAndParents(originalCell)
                    .Take(5)
                    .Select(candidate =>
                        $"{TryRead(() => candidate.ControlType)}"
                        + $"[id='{TryRead(() => candidate.AutomationId)}',"
                        + $"name='{TryRead(() => candidate.Name)}',"
                        + $"bounds={TryRead(() => candidate.BoundingRectangle)}]"));
            var configuredInputObservations = request.EditorParts?.Input is
            { LocatorKind: UiLocatorKind.AutomationId } input
                && FindGridRoot() is { } gridRoot
                    ? FindAutomationDescendants(gridRoot)
                        .Where(candidate => string.Equals(
                            TryRead(() => candidate.AutomationId),
                            input.LocatorValue,
                            StringComparison.Ordinal))
                        .Take(3)
                        .Select(candidate => DescribeGridComboElement("configured input", candidate))
                        .ToArray()
                    : Array.Empty<string>();
            return new InvalidOperationException(
                $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' "
                + $"did not materialize its '{request.EditorKind}' editor after activation. "
                + $"Configured parts: {configuredParts}. Observed controls: "
                + (observedTypes.Length == 0 ? "none" : string.Join(", ", observedTypes)) + ". "
                + $"Cell context: {cellContext}. Configured input observations: "
                + (configuredInputObservations.Length == 0
                    ? "none"
                    : string.Join(", ", configuredInputObservations)) + ".");
        }

        private static IEnumerable<AutomationElement> EnumerateSelfAndParents(AutomationElement element)
        {
            for (var current = element; current is not null; current = TryRead(() => current.Parent))
            {
                yield return current;
            }
        }

        private static string? DescribeGridEditorPart(string name, GridRelativeLocator? locator) =>
            locator is null
                ? null
                : $"{name}={locator.Scope}:{locator.LocatorKind}:{locator.LocatorValue}";

        public void OpenRow(int rowIndex)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);

            var candidates = FindOpenRowTargets(rowIndex);
            Exception? lastException = null;
            foreach (var candidate in candidates)
            {
                if (TryDoubleClick(candidate, out lastException))
                {
                    return;
                }
            }

            if (_fallback is IGridUserActionControl actionFallback)
            {
                actionFallback.OpenRow(rowIndex);
                return;
            }

            var detail = lastException is null
                ? $"Visual grid row {rowIndex} was not found in grid '{AutomationId}'."
                : $"Visual grid row {rowIndex} in grid '{AutomationId}' could not be opened by double-click.";
            throw new InvalidOperationException(detail, lastException);
        }

        private AutomationElement? FindVisualCell(int rowIndex, int columnIndex)
        {
            var expectedAutomationId = $"{AutomationId}_Row{rowIndex}_Cell{columnIndex}";
            return FindAutomationDescendants(_searchRoot)
                .FirstOrDefault(candidate =>
                    string.Equals(
                        TryRead(() => candidate.AutomationId),
                        expectedAutomationId,
                        StringComparison.Ordinal));
        }

        private AutomationElement? FindVisualCellWithTraversal(int rowIndex, int columnIndex, int timeoutMs)
        {
            var current = FindVisualCell(rowIndex, columnIndex);
            if (current is not null)
            {
                return current;
            }

            var stopwatch = Stopwatch.StartNew();
            var scroll = FindGridScrollPattern();
            if (scroll is null)
            {
                return null;
            }

            MoveGridScrollToStart(scroll, stopwatch, timeoutMs);
            do
            {
                current = FindVisualCell(rowIndex, columnIndex);
                if (current is not null)
                {
                    return current;
                }
            }
            while (stopwatch.ElapsedMilliseconds < timeoutMs && ScrollGridForward(scroll));

            return FindVisualCell(rowIndex, columnIndex);
        }

        private void EditSearchPickerCell(
            AutomationElement cell,
            AutomationElement materializedEditor,
            GridCellEditRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.SearchText))
            {
                throw new ArgumentException(
                    "Search text cannot be empty for a search-picker grid edit.",
                    nameof(request));
            }

            var editorElements = new[] { cell }
                .Concat(FindAutomationDescendants(cell))
                .ToArray();
            var searchInput = materializedEditor
                ?? ResolveEditorPart(cell, request.EditorParts?.Input)
                ?? editorElements
                .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.Edit);
            if (searchInput is null)
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose a ServerSearchComboBox input.");
            }

            var configuredResults = request.EditorParts?.Results;
            var inputAutomationId = TryRead(() => searchInput.AutomationId);
            var editorAutomationId = TryGetEditorAutomationId(inputAutomationId);
            var resultsAutomationId = configuredResults?.LocatorKind == UiLocatorKind.AutomationId
                ? configuredResults.LocatorValue
                : editorAutomationId is null
                    ? null
                    : $"{editorAutomationId}_Results";
            ExecuteFlaUiSearchPickerSelection(
                searchInput,
                wait => configuredResults is
                {
                    Scope: GridRelativeLocatorScope.DetachedPopup,
                    LocatorKind: UiLocatorKind.AutomationId
                }
                        ? WaitForProcessElementByAutomationId(configuredResults.LocatorValue, wait)
                        : configuredResults is null
                            ? resultsAutomationId is null
                                ? null
                                : WaitForProcessElementByAutomationId(resultsAutomationId, wait)
                            : WaitForEditorPart(cell, configuredResults, wait),
                () => ResolveEditorPart(cell, request.EditorParts?.OpenButton)
                    ?? (editorAutomationId is null
                        ? null
                        : FindProcessElementByAutomationId($"{editorAutomationId}_OpenButton")),
                request.SearchText,
                request.Value,
                request.TimeoutMs,
                $"visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}'");
        }

        private void SelectGridSearchPickerListItem(
            ListBox results,
            string itemText,
            TimeSpan timeout)
        {
            IReadOnlyList<AutomationElement> ReadCandidates()
            {
                var directChildren = TryRead(results.FindAllChildren)
                    ?? Array.Empty<AutomationElement>();
                if (directChildren.Length > 0)
                {
                    return directChildren
                        .Where(HasVisibleBounds)
                        .ToArray();
                }

                var items = TryRead(() => results.Items.Cast<AutomationElement>().ToArray())
                    ?? Array.Empty<AutomationElement>();
                if (items.Length > 0)
                {
                    return items
                        .Where(HasVisibleBounds)
                        .ToArray();
                }

                return FindAutomationDescendants(results)
                    .Where(HasVisibleBounds)
                    .ToArray();
            }

            VirtualizedExactItemSelector.Select(
                itemText,
                timeout,
                ReadCandidates,
                ReadAutomationElementText,
                ResolveComboItemProjection,
                ReadAutomationElementText,
                GetVisibleGridPopupItemIdentity,
                candidate =>
                {
                    if (!HasVisibleBounds(candidate))
                    {
                        TryScrollIntoView(candidate);
                    }
                },
                candidate =>
                {
                    if (!TryRead(() => candidate.Patterns.SelectionItem.IsSupported))
                    {
                        return false;
                    }

                    return TryRead(() =>
                    {
                        BorrowedWindowScope.Send(candidate, () => candidate.Patterns.SelectionItem.Pattern.Select());
                        return true;
                    });
                },
                candidate =>
                {
                    _ = TryRead(() =>
                    {
                        if (BorrowedWindowScope.Current is null) _searchRoot.SetForeground();
                        return true;
                    });
                    DesktopPointer.ClickFallback(candidate, "grid popup candidate fallback");
                });
        }

        private static string GetVisibleGridPopupItemIdentity(AutomationElement candidate)
        {
            return string.Join(
                '|',
                TryRead(() => candidate.ControlType),
                TryRead(() => candidate.AutomationId),
                TryRead(() => candidate.BoundingRectangle));
        }

        private void EditTextOrNumberCell(
            AutomationElement cell,
            AutomationElement materializedEditor,
            GridCellEditRequest request)
        {
            var stopwatch = Stopwatch.StartNew();
            var explicitInput = ResolveEditorPart(cell, request.EditorParts?.Input)
                ?? (TryRead(() => materializedEditor.ControlType) == ControlType.Edit
                    ? materializedEditor
                    : null);
            if (request.EditorKind == GridCellEditorKind.Number
                && request.NumericInput is null
                && request.EditorParts?.UseKeyboardInput != true)
            {
                var spinner = TryRead(() => materializedEditor.ControlType) == ControlType.Spinner
                    ? materializedEditor
                    : new[] { cell }.Concat(FindAutomationDescendants(cell))
                        .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.Spinner);
                if (spinner is not null
                    && double.TryParse(request.Value, System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    if (explicitInput is not null)
                        FocusGridTextInputForCommit(explicitInput, stopwatch, request.TimeoutMs);
                    try
                    {
                        _ = RemainingGridMilliseconds(stopwatch, request.TimeoutMs);
                        BorrowedWindowScope.Send(spinner, () => spinner.AsSpinner().Value = number);
                        if (explicitInput is null
                            || GridEditorTextMatchesRequest(TryRead(() => explicitInput.AsTextBox().Text), request))
                            return;
                    }
                    catch (ArgumentException)
                    {
                        // Use the actual grid input below, not the standalone spinner's Enter fallback.
                    }
                }
            }

            var input = explicitInput
                ?? new[] { cell }.Concat(FindAutomationDescendants(cell))
                    .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.Edit);
            if (input is null || TryRead(() => input.ControlType) != ControlType.Edit)
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose a writable text editor.");
            }

            if (request.EditorKind == GridCellEditorKind.Number
                || request.NumericInput is not null
                || request.EditorParts?.UseKeyboardInput == true)
            {
                EnterGridTextWithKeyboard(input, request with
                {
                    TimeoutMs = RemainingGridMilliseconds(stopwatch, request.TimeoutMs)
                });
                return;
            }

            _ = RemainingGridMilliseconds(stopwatch, request.TimeoutMs);
            new FlaUiTextBoxControl(input.AsTextBox()).Enter(request.Value);
            TryFocus(input);
        }

        private void EnterGridTextWithKeyboard(
            AutomationElement input,
            GridCellEditRequest request)
        {
            var stopwatch = Stopwatch.StartNew();
            _ = TryRead(() =>
            {
                DesktopPointer.ClickPrepared(
                    () => input,
                    PrepareForPhysicalGridInput,
                    options: new PointerClickOptions
                    {
                        Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, request.TimeoutMs))
                    });
                return true;
            });
            _ = UiWait.Until(
                () => TryRead(() => input.Properties.HasKeyboardFocus.Value) == true,
                static hasFocus => hasFocus,
                new UiWaitOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, request.TimeoutMs)),
                    PollInterval = TimeSpan.FromMilliseconds(25)
                },
                $"Grid editor input '{TryRead(() => input.AutomationId)}' did not receive keyboard focus before entering its value.");
            _ = RemainingGridMilliseconds(stopwatch, request.TimeoutMs);
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            var inputText = request.EditorKind == GridCellEditorKind.Number
                ? request.NumericInput?.Text ?? request.Value
                : request.Value;
            Keyboard.Type(inputText);

            string? lastActual = null;
            do
            {
                lastActual = TryRead(() => input.AsTextBox().Text)
                    ?? ReadAutomationElementVisibleText(input);
                if (GridEditorTextMatchesRequest(lastActual, request))
                {
                    return;
                }

                var remaining = request.TimeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining > 0)
                {
                    Thread.Sleep(Math.Min(25, remaining));
                }
            }
            while (stopwatch.ElapsedMilliseconds < request.TimeoutMs);

            throw new InvalidOperationException(
                $"Grid editor input '{TryRead(() => input.AutomationId)}' did not receive keyboard value '{inputText}'. "
                + $"Last observed text: '{lastActual ?? "<unavailable>"}'.");
        }

        private static bool GridEditorTextMatchesRequest(
            string? actual,
            GridCellEditRequest request)
        {
            if (string.Equals(actual, request.Value, StringComparison.Ordinal))
            {
                return true;
            }

            if (request.EditorKind != GridCellEditorKind.Number || actual is null)
            {
                return false;
            }

            return GridNumericText.TryParse(
                    actual,
                    request.NumericInput?.CultureName,
                    out var actualNumber,
                    out _)
                && GridNumericText.TryParse(request.Value, CultureInfo.InvariantCulture, out var expectedNumber)
                && actualNumber.Equals(expectedNumber);
        }

        private void EditDateCell(AutomationElement cell, GridCellEditRequest request)
        {
            var date = ParseGridDate(request.Value);
            var calendar = ResolveEditorPart(cell, request.EditorParts?.Results)
                ?? new[] { cell }.Concat(FindAutomationDescendants(cell))
                    .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.Calendar);
            if (calendar is null)
            {
                if (ResolveEditorPart(cell, request.EditorParts?.OpenButton) is { } openButton)
                {
                    new FlaUiButtonControl(openButton.AsButton()).Invoke();
                }
                calendar = request.EditorParts?.Results is { } results
                    ? WaitForEditorPart(cell, results, TimeSpan.FromMilliseconds(request.TimeoutMs))
                    : null;
            }

            if (calendar is null || TryRead(() => calendar.ControlType) != ControlType.Calendar)
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose a calendar editor.");
            }

            new FlaUiCalendarControl(calendar.AsCalendar()).SelectDate(date);
        }

        private void EditTimeCell(
            AutomationElement cell,
            AutomationElement materializedEditor,
            GridCellEditRequest request)
        {
            var time = ParseGridTime(request.Value);
            var input = materializedEditor
                ?? ResolveEditorPart(cell, request.EditorParts?.Input);
            if (input is not null && TryRead(() => input.ControlType) == ControlType.Edit)
            {
                new FlaUiTextBoxControl(input.AsTextBox()).Enter(time.ToString("c", CultureInfo.InvariantCulture));
                Keyboard.Type(VirtualKeyShort.RETURN);
                return;
            }

            new FlaUiTimePickerControl(materializedEditor ?? cell).SelectedTime = time;
        }

        private void EditColorCell(
            AutomationElement cell,
            AutomationElement materializedEditor,
            GridCellEditRequest request)
        {
            var expected = ColorValue.Normalize(request.Value);
            var editor = materializedEditor
                ?? new[] { cell }
                .Concat(FindAutomationDescendants(cell))
                .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.Edit);
            if (editor is null)
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose an editable color-value surface.");
            }

            new FlaUiTextBoxControl(editor.AsTextBox()).Enter(expected);
        }

        private void EditComboBoxCell(
            AutomationElement cell,
            AutomationElement materializedEditor,
            GridCellEditRequest request)
        {
            var editor = materializedEditor
                ?? ResolveEditorPart(cell, request.EditorParts?.Input)
                ?? new[] { cell }
                .Concat(FindAutomationDescendants(cell))
                .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.ComboBox);
            if (editor is null)
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose a ComboBox editor.");
            }

            var stopwatch = Stopwatch.StartNew();
            if (request.EditorParts?.Results is null
                && TryRead(() => editor.ControlType) == ControlType.ComboBox)
            {
                new FlaUiComboBoxControl(editor.AsComboBox()).SelectItem(
                    request.Value, TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, request.TimeoutMs)));
                return;
            }

            SelectLocalComboBox($"grid '{AutomationId}'", request.Value,
                request.CommitMode == GridCellEditCommitMode.Commit,
                UiOperationTimeoutBudget.Start(RemainingGridMilliseconds(stopwatch, request.TimeoutMs), "grid ComboBox selection"),
                static () => null,
                () =>
                {
                    var open = ResolveEditorPart(cell, request.EditorParts?.OpenButton)
                        ?? throw new InvalidOperationException(
                            $"Combo-box editor in grid '{AutomationId}' requires a visible configured Results surface "
                            + $"or OpenButton. Input type: {TryRead(() => editor.ControlType)}; parts: {request.EditorParts}.");
                    new FlaUiButtonControl(open.AsButton()).Invoke();
                },
                () => ResolveEditorPart(cell, request.EditorParts?.Results) is { } results ? new(results) : null);
        }

        private static string DescribeGridComboElement(string role, AutomationElement element) =>
            $"{role}: {TryRead(() => element.ControlType)} id='{TryRead(() => element.AutomationId)}' "
            + $"name='{TryRead(() => element.Name)}' bounds={TryRead(() => element.BoundingRectangle)} "
            + $"offscreen={TryRead(() => element.IsOffscreen)}";

        private void ConfirmCellEdit(
            AutomationElement cell, GridCellEditRequest request, Func<int, AutomationElement>? resolveCurrentRow)
        {
            var confirm = ResolveEditorPart(cell, request.EditorParts?.ConfirmButton);
            if (confirm is not null)
            {
                new FlaUiButtonControl(confirm.AsButton()).Invoke();
                return;
            }

            if (request.EditorParts?.CommitTarget is { } commitTargetLocator)
            {
                var activeInput = request.EditorKind == GridCellEditorKind.Text
                    ? ResolveGridTextInput(cell, request)
                    : ResolveEditorPart(cell, request.EditorParts.Input);
                var inputHadFocus = activeInput is not null
                    && TryRead(() => activeInput.Properties.HasKeyboardFocus.Value);
                var targetStopwatch = Stopwatch.StartNew();
                Func<AutomationElement?> resolveTarget = () => ResolveEditorPart(cell, commitTargetLocator);
                Action<Func<bool>>? revealTarget = null;
                if (commitTargetLocator.Scope == GridRelativeLocatorScope.Row
                    && EnumerateSelfAndParents(cell).FirstOrDefault(candidate =>
                        TryRead(() => candidate.ControlType) == ControlType.DataItem) is { } row)
                {
                    var anchor = CaptureNativeRowAnchor(new NativeFlaUiRow(row, []));
                    var scrollPosition = ReadGridScrollPosition(FindGridScrollState(includeNavigationControls: false));
                    resolveTarget = () =>
                    {
                        var currentRow = resolveCurrentRow is not null
                            ? resolveCurrentRow(RemainingGridMilliseconds(targetStopwatch, request.TimeoutMs))
                            : RebindNativeRowAfterHorizontalScroll(anchor, scrollPosition,
                                observedRows: ReadNativeDataRows(includeCells: false)).Element;
                        return ResolveEditorPart(currentRow, commitTargetLocator, includeOffscreen: true);
                    };
                    revealTarget = isVisible =>
                    {
                        for (var part = resolveTarget(); part is not null
                             && TryRead(() => part.ControlType) != ControlType.DataItem;
                             part = TryRead(() => part.Parent))
                        {
                            if (TryRead(() => part.Patterns.ScrollItem.IsSupported))
                            {
                                TryScrollIntoView(part);
                                break;
                            }
                        }
                        if (!isVisible())
                        {
                            EnsureNativeColumnVisible(
                                $"commit target {commitTargetLocator.LocatorKind}:{commitTargetLocator.LocatorValue}",
                                targetStopwatch,
                                request.TimeoutMs,
                                targetIsVisible: isVisible,
                                targetBounds: () => resolveTarget() is { } target
                                    ? TryRead(() => target.BoundingRectangle)
                                    : System.Drawing.Rectangle.Empty);
                        }
                    };
                }

                if (request.EditorKind == GridCellEditorKind.Text && activeInput is not null)
                {
                    FocusGridTextInputForCommit(activeInput, targetStopwatch, request.TimeoutMs);
                    inputHadFocus = true;
                    Keyboard.Type(VirtualKeyShort.TAB);
                }

                var commitTarget = ResolveVisibleGridEditorPart(
                    resolveTarget,
                    target => HasVisibleBounds(target)
                        && FindGridRoot() is { } root
                        && System.Drawing.Rectangle.Intersect(
                            target.BoundingRectangle, root.BoundingRectangle) is { Width: > 0, Height: > 0 },
                    revealTarget,
                        $"Grid editor commit target '{commitTargetLocator.LocatorKind}:{commitTargetLocator.LocatorValue}' "
                        + $"was not found within scope '{commitTargetLocator.Scope}' of the active row in grid '{AutomationId}'.");
                if (activeInput is not null)
                {
                    TryFocus(commitTarget);
                    var focusStopwatch = Stopwatch.StartNew();
                    var maximumFocusWait = Math.Min(500,
                        RemainingGridMilliseconds(targetStopwatch, request.TimeoutMs));
                    do
                    {
                        if (!TryRead(() => activeInput.IsAvailable)
                            || !HasVisibleBounds(activeInput)
                            || inputHadFocus && activeInput.Properties.HasKeyboardFocus.TryGetValue(out var inputFocused)
                                && !inputFocused)
                        {
                            return;
                        }

                        var remainingFocusWait = maximumFocusWait - (int)focusStopwatch.ElapsedMilliseconds;
                        if (remainingFocusWait > 0)
                        {
                            Thread.Sleep(Math.Min(25, remainingFocusWait));
                        }
                    }
                    while (focusStopwatch.ElapsedMilliseconds < maximumFocusWait);
                }

                DesktopPointer.ClickPrepared(
                    () => resolveTarget() ?? throw new InvalidOperationException(
                        "The grid editor commit target disappeared before focus transfer."),
                    PrepareForPhysicalGridInput,
                    GetVisibleGridCellCenter,
                    options: new PointerClickOptions
                    {
                        Timeout = TimeSpan.FromMilliseconds(
                            RemainingGridMilliseconds(targetStopwatch, request.TimeoutMs))
                    });
                return;
            }

            if (request.EditorKind == GridCellEditorKind.Number
                || request.EditorKind == GridCellEditorKind.ComboBox && request.EditorParts?.Results is not null)
            {
                FinishFocusedGridEditor(cell, request);
                return;
            }

            if (request.EditorKind == GridCellEditorKind.Text)
            {
                var focusStopwatch = Stopwatch.StartNew();
                var input = ResolveGridTextInput(cell, request);
                if (input is null)
                {
                    // A provider may already have retired its editor when accepting ValuePattern.
                    // Do not send Tab to a display cell or to the surrounding tab navigation.
                    return;
                }
                FocusGridTextInputForCommit(input, focusStopwatch, request.TimeoutMs);
                Keyboard.Type(VirtualKeyShort.TAB);
                return;
            }

            if (request.EditorKind == GridCellEditorKind.Color)
            {
                TryFocus(ResolveEditorPart(cell, request.EditorParts?.Input) ?? cell);
                Keyboard.Type(VirtualKeyShort.RETURN);
            }
        }

        private void FinishFocusedGridEditor(AutomationElement cell, GridCellEditRequest request)
        {
            var stopwatch = Stopwatch.StartNew();
            var input = ResolveEditorPart(cell, request.EditorParts?.Input)
                ?? ResolveMaterializedCellEditor(cell, request);
            var focused = TryRead(() => _searchRoot.Automation.FocusedElement());
            if (focused is null) return;
            var editor = input is null ? null : EnumerateAncestorsAndSelf(input).FirstOrDefault(candidate =>
                TryRead(() => candidate.ControlType) is ControlType.ComboBox or ControlType.Spinner) ?? input;
            var results = ResolveEditorPart(cell, request.EditorParts?.Results);
            var editorIsVisible = editor is not null && HasVisibleBounds(editor)
                && TryRead(() => editor.IsEnabled)
                && System.Drawing.Rectangle.Intersect(TryRead(() => cell.BoundingRectangle),
                    TryRead(() => editor.BoundingRectangle)) is { Width: > 0, Height: > 0 };
            var resultsAreVisible = results is not null && HasVisibleBounds(results) && TryRead(() => results.IsEnabled);
            if (EnumerateAncestorsAndSelf(focused).Any(candidate =>
                    editorIsVisible && candidate.Equals(editor)
                    || resultsAreVisible && candidate.Equals(results)))
            {
                // A visible/focused editor need not consume Enter; the parent grid may open a card.
                _ = RemainingGridMilliseconds(stopwatch, request.TimeoutMs);
                Keyboard.Type(VirtualKeyShort.TAB);
            }
        }

        private AutomationElement? ResolveGridTextInput(AutomationElement cell, GridCellEditRequest request) =>
            ResolveEditorPart(cell, request.EditorParts?.Input)
            ?? new[] { cell }.Concat(FindAutomationDescendants(cell))
                .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.Edit);

        private void FocusGridTextInputForCommit(AutomationElement input, Stopwatch stopwatch, int timeoutMs)
        {
            TryFocus(input);
            if (!TryRead(() => input.Properties.HasKeyboardFocus.Value))
            {
                DesktopPointer.ClickPrepared(() => input, PrepareForPhysicalGridInput,
                    GetVisibleGridCellCenter, options: new PointerClickOptions
                    {
                        Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs))
                    });
            }
            _ = UiWait.Until(() => TryRead(() => input.Properties.HasKeyboardFocus.Value),
                static focused => focused, new UiWaitOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs)),
                    PollInterval = TimeSpan.FromMilliseconds(25)
                }, "The active grid text editor did not receive keyboard focus for commit.");
        }

        private void CancelCellEdit(AutomationElement cell, GridCellEditRequest request)
        {
            var cancel = ResolveEditorPart(cell, request.EditorParts?.CancelButton);
            if (cancel is not null)
            {
                new FlaUiButtonControl(cancel.AsButton()).Invoke();
                return;
            }

            TryFocus(cell);
            Keyboard.Type(VirtualKeyShort.ESCAPE);
        }

        private void EditCheckBoxCell(
            AutomationElement cell,
            AutomationElement materializedEditor,
            GridCellEditRequest request)
        {
            var stopwatch = Stopwatch.StartNew();
            if (!bool.TryParse(request.Value, out var expected))
            {
                throw new InvalidOperationException(
                    $"Grid check-box value '{request.Value}' is not a Boolean value.");
            }

            var editor = materializedEditor
                ?? ResolveEditorPart(cell, request.EditorParts?.Input)
                ?? new[] { cell }
                    .Concat(FindAutomationDescendants(cell))
                    .FirstOrDefault(candidate => TryRead(() => candidate.ControlType) == ControlType.CheckBox);
            if (editor is null || TryRead(() => editor.ControlType) != ControlType.CheckBox)
            {
                throw new InvalidOperationException(
                    $"Visual grid cell [{request.RowIndex},{request.ColumnIndex}] in grid '{AutomationId}' does not expose a CheckBox editor.");
            }

            var checkBox = new FlaUiCheckBoxControl(editor.AsCheckBox());
            if (checkBox.IsChecked != expected)
            {
                TryScrollIntoView(editor);
                TryFocus(editor);
                DesktopPointer.ClickFallback(editor, "grid editor activation fallback", new PointerClickOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, request.TimeoutMs))
                });
            }
        }

        private AutomationElement? ResolveEditorPart(
            AutomationElement cell, GridRelativeLocator? locator, bool includeOffscreen = false)
        {
            return ResolveGridEditorPart(
                _searchRoot,
                cell,
                FindGridRoot(),
                locator,
                CreateAmbiguousEditorPartException,
                includeOffscreen);
        }

        private InvalidOperationException CreateAmbiguousEditorPartException(
            GridRelativeLocator locator)
        {
            return new InvalidOperationException(
                $"Grid editor part '{locator.LocatorKind}:{locator.LocatorValue}' is ambiguous "
                + $"within scope '{locator.Scope}' of the active cell in grid '{AutomationId}'.");
        }

        private AutomationElement? WaitForEditorPart(
            AutomationElement cell,
            GridRelativeLocator locator,
            TimeSpan timeout)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                var result = ResolveEditorPart(cell, locator);
                if (result is not null
                    && TryRead(() => result.IsAvailable)
                    && (HasVisibleBounds(result)
                        || (locator.Scope == GridRelativeLocatorScope.DetachedPopup
                            && HasUsableGridPopupSurface(result))))
                {
                    return result;
                }

                Thread.Sleep(50);
            }
            while (stopwatch.Elapsed < timeout);

            return null;
        }

        private static DateTime ParseGridDate(string value)
        {
            if (DateTime.TryParseExact(
                    value,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var exact))
            {
                return exact.Date;
            }

            throw new InvalidOperationException(
                $"Grid date value '{value}' is not a valid invariant date.");
        }

        private static TimeSpan ParseGridTime(string value)
        {
            if (TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var time)
                && time >= TimeSpan.Zero
                && time < TimeSpan.FromDays(1))
            {
                return time;
            }

            throw new InvalidOperationException($"Grid time value '{value}' is not a valid invariant time of day.");
        }

        private AutomationElement? WaitForProcessElementByAutomationId(string automationId, TimeSpan timeout)
        {
            var stopwatch = Stopwatch.StartNew();
            do
            {
                var element = FindProcessElementByAutomationId(automationId);
                if (element is not null && TryRead(() => element.IsAvailable))
                {
                    return element;
                }

                Thread.Sleep(50);
            }
            while (stopwatch.Elapsed < timeout);

            return null;
        }

        private AutomationElement? FindProcessElementByAutomationId(string automationId)
        {
            var condition = _searchRoot.Automation.ConditionFactory.ByAutomationId(automationId);
            var local = TryRead(() => _searchRoot.FindFirstDescendant(condition));
            if (local is not null && TryRead(() => local.IsAvailable))
            {
                return local;
            }

            var processId = TryRead(() => _searchRoot.FrameworkAutomationElement.ProcessId.ValueOrDefault);
            var desktop = TryRead(() => _searchRoot.Automation.GetDesktop());
            if (processId <= 0 || desktop is null)
            {
                return null;
            }

            var processRoots = TryRead(() => desktop.FindAllChildren(factory => factory.ByProcessId(processId)))
                ?? Array.Empty<AutomationElement>();
            foreach (var root in BorrowedWindowScope.Roots(processRoots))
            {
                if (root is null || !TryRead(() => root.IsAvailable))
                {
                    continue;
                }

                var match = TryRead(() => root.FindFirstDescendant(condition));
                if (match is not null && TryRead(() => match.IsAvailable))
                {
                    return match;
                }
            }

            return null;
        }

        private static string? TryGetEditorAutomationId(string? inputAutomationId)
        {
            const string inputSuffix = "_Input";
            return !string.IsNullOrWhiteSpace(inputAutomationId)
                   && inputAutomationId.EndsWith(inputSuffix, StringComparison.Ordinal)
                ? inputAutomationId[..^inputSuffix.Length]
                : null;
        }

        public void SortByColumn(string columnName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(columnName);

            if (_fallback is IGridUserActionControl actionFallback)
            {
                actionFallback.SortByColumn(columnName);
                return;
            }

            ThrowUnsupportedUserAction(nameof(SortByColumn));
        }

        public void ScrollToEnd()
        {
            if (_fallback is IGridUserActionControl actionFallback)
            {
                actionFallback.ScrollToEnd();
                return;
            }

            ThrowUnsupportedUserAction(nameof(ScrollToEnd));
        }

        public string CopyCell(int rowIndex, int columnIndex)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);
            ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);

            if (_fallback is IGridUserActionControl actionFallback)
            {
                return actionFallback.CopyCell(rowIndex, columnIndex);
            }

            ThrowUnsupportedUserAction(nameof(CopyCell));
            return string.Empty;
        }

        public void Export()
        {
            if (_fallback is IGridUserActionControl actionFallback)
            {
                actionFallback.Export();
                return;
            }

            ThrowUnsupportedUserAction(nameof(Export));
        }

        private AutomationElement[] FindOpenRowTargets(int rowIndex)
        {
            var targets = new List<AutomationElement>();
            var row = ReadRows()
                .FirstOrDefault(candidate =>
                    ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row") == rowIndex);
            if (row is not null)
            {
                targets.Add(row);
            }

            var cellRow = ReadCellRows()
                .FirstOrDefault(candidate => candidate.RowIndex == rowIndex);
            if (cellRow is not null)
            {
                targets.AddRange(cellRow.Cells);
            }

            return targets.ToArray();
        }

        private void ThrowUnsupportedUserAction(string actionName)
        {
            throw new System.NotSupportedException(
                $"Visual grid '{AutomationId}' does not support user action '{actionName}' in the FlaUI adapter.");
        }

        private int ResolveUniqueRowIndex(GridIndexedRowSelector row, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var matches = FindMatchingRowIndexes(row, timeoutMs);
            if (matches.Length != 1)
            {
                throw new InvalidOperationException(
                    $"Grid row selector matched {matches.Length} rows in grid '{AutomationId}'; expected exactly one. "
                    + DescribeIndexedResolution(row, matches.Length));
            }

            return matches[0];
        }

        private int[] FindMatchingRowIndexes(GridIndexedRowSelector selector, int timeoutMs)
        {
            var matches = new HashSet<int>();
            var stopwatch = Stopwatch.StartNew();
            var horizontalScroll = FindGridHorizontalScrollPattern();
            if (horizontalScroll is not null)
            {
                MoveGridHorizontalScrollToStart(horizontalScroll, stopwatch, timeoutMs);
            }

            var scroll = FindGridScrollPattern();
            if (scroll is not null)
            {
                MoveGridScrollToStart(scroll, stopwatch, timeoutMs);
            }

            do
            {
                foreach (var row in ReadCurrentIndexedRows())
                {
                    if (selector.Conditions.All(condition =>
                            condition.ColumnIndex < row.Cells.Count
                            && string.Equals(
                                GridCellValueNormalizer.Normalize(AutomationId,
                                    new GridCellValueSnapshot(ReadVisualGridCellText(row.Cells[condition.ColumnIndex]))
                                    { IsDisplayOnly = true }, condition.Column).DisplayText,
                                condition.ExpectedText,
                                StringComparison.Ordinal)))
                    {
                        matches.Add(row.RowIndex);
                    }
                }
            }
            while (scroll is not null
                   && stopwatch.ElapsedMilliseconds < timeoutMs
                   && ScrollGridForward(scroll));

            return matches.OrderBy(static index => index).ToArray();
        }

        private IndexedFlaUiRow[] ReadCurrentIndexedRows()
        {
            var gridItemRows = ReadGridItemRows();
            if (gridItemRows.Length > 0)
            {
                return gridItemRows;
            }

            var cellRows = ReadCellRows();
            if (cellRows.Length > 0)
            {
                return cellRows
                    .Select(static row => new IndexedFlaUiRow(row.RowIndex, row.Cells))
                    .ToArray();
            }

            return ReadRows()
                .Select(row => new IndexedFlaUiRow(
                    ParseVisualGridIndex(TryRead(() => row.AutomationId), "_Row"),
                    new FlaUiVisualGridRowControl(row)
                        .ReadAutomationCells()))
                .Where(static row => row.RowIndex != int.MaxValue && row.Cells.Count > 0)
                .ToArray();
        }

        private IReadOnlyList<string> ReadColumnNames()
        {
            var headers = ReadNativeColumnHeaders();
            if (headers.Length > 0)
            {
                return headers.Select(static candidate => candidate.Name!).ToArray();
            }
            if (_fallback is IGridColumnMetadataControl metadata
                && metadata.ColumnNames.Count > 0)
            {
                return metadata.ColumnNames;
            }

            return Array.Empty<string>();
        }

        private NativeGridColumnHeader[] ReadNativeColumnHeaders()
        {
            var root = FindGridRoot();
            if (root is null)
            {
                return Array.Empty<NativeGridColumnHeader>();
            }

            var headerCondition = root.Automation.ConditionFactory.ByControlType(ControlType.HeaderItem);
            var rootBounds = TryRead(() => root.BoundingRectangle);
            return (TryRead(() => root.FindAllDescendants(headerCondition))
                    ?? Array.Empty<AutomationElement>())
                .Select(candidate => new NativeGridColumnHeader(
                    ReadNativeHeaderText(candidate),
                    TryRead(() => candidate.BoundingRectangle),
                    candidate))
                .Where(static candidate =>
                    !string.IsNullOrWhiteSpace(candidate.Name)
                    && candidate.Bounds.Width > 0)
                .Where(candidate => System.Drawing.Rectangle.Intersect(candidate.Bounds, rootBounds).Width > 0)
                .OrderBy(static candidate => candidate.Bounds.Left)
                .Select(static candidate => candidate with { Name = candidate.Name!.Trim() })
                .ToArray();
        }

        private static string? ReadNativeHeaderText(AutomationElement header)
        {
            var name = TryRead(() => header.Name);
            return IsUsefulAutomationText(name) ? name : ReadVisualGridCellText(header);
        }

        private void EnsureNativeColumnVisible(GridRuntimeColumn column, Stopwatch stopwatch, int timeoutMs,
            bool allowUserInput = true)
        {
            if (column.RuntimeColumnName is { } caption)
            {
                var declaredIndexes = column.DeclaredRuntimeColumnNames
                    .Select((name, index) => (name, index))
                    .Where(candidate => string.Equals(candidate.name, caption, StringComparison.Ordinal))
                    .Take(2)
                    .ToArray();
                EnsureNativeColumnVisible(
                    caption,
                    stopwatch,
                    timeoutMs,
                    declaredIndexes.Length == 1 ? declaredIndexes[0].index : null,
                    column.DeclaredRuntimeColumnNames,
                    allowUserInput: allowUserInput);
            }
        }

        private AutomationElement? FindHorizontalScrollBar()
        {
            var root = FindGridRoot();
            return root is null ? null : (TryRead(() => root.FindAllDescendants(
                    root.Automation.ConditionFactory.ByControlType(ControlType.ScrollBar))) ?? [])
                .FirstOrDefault(candidate => HasVisibleBounds(candidate)
                    && candidate.BoundingRectangle is var bounds && bounds.Width > bounds.Height);
        }

        private void EnsureNativeColumnVisible(
            string caption,
            Stopwatch stopwatch,
            int timeoutMs,
            int? configuredColumnIndex = null,
            IReadOnlyList<string>? declaredRuntimeColumnNames = null,
            Func<bool>? targetIsVisible = null,
            Func<System.Drawing.Rectangle>? targetBounds = null,
            bool allowUserInput = true)
        {
            bool ContainsTargetHeader(IEnumerable<NativeGridColumnHeader> headers) => headers.Any(header =>
                string.Equals(header.Name, caption, StringComparison.Ordinal));
            bool IsVisible() => targetIsVisible?.Invoke() ?? ContainsTargetHeader(ReadNativeColumnHeaders());
            bool WaitForTargetOrMovement(string previousSignature, double? previousPosition, int maximumWaitMilliseconds)
            {
                var deadline = Math.Min(
                    timeoutMs,
                    stopwatch.ElapsedMilliseconds + maximumWaitMilliseconds);
                var positionMoved = false;
                do
                {
                    if (targetIsVisible?.Invoke() == true) return true;
                    var headers = ReadNativeColumnHeaders();
                    if ((targetIsVisible is null && ContainsTargetHeader(headers))
                        || !string.Equals(previousSignature, Signature(headers), StringComparison.Ordinal))
                        return true;

                    // The scrollbar may move before the provider publishes the new headers.
                    positionMoved |= HasHorizontalPositionChanged(previousPosition, Position());
                    var remaining = deadline - stopwatch.ElapsedMilliseconds;
                    if (remaining <= 0)
                    {
                        break;
                    }

                    Thread.Sleep((int)Math.Min(25, remaining));
                }
                while (stopwatch.ElapsedMilliseconds < deadline);

                return positionMoved;
            }
            if (IsVisible())
            {
                return;
            }

            // Keep the row snapshot captured by HasNativeDataRows when the target column is already
            // visible. Re-reading that row while a composite editor is rebuilding its template can
            // replace a usable snapshot with a transient projection. A real horizontal move still
            // invalidates the snapshot before resolving the row again.
            _prefetchedNativeRows = null;

            var root = FindGridRoot();
            var namedHeader = root is null || targetBounds is not null ? null
                : (TryRead(() => root.FindAllDescendants(root.Automation.ConditionFactory.ByControlType(ControlType.HeaderItem))) ?? [])
                    .FirstOrDefault(header => string.Equals(ReadNativeHeaderText(header)?.Trim(), caption, StringComparison.Ordinal));
            var scroll = FindGridHorizontalScrollPattern();
            AutomationElement? FindCurrentHorizontalScrollBar()
                => FindHorizontalScrollBar();
            IRangeValuePattern? FindCurrentHorizontalRange()
            {
                var currentScrollBar = FindCurrentHorizontalScrollBar();
                return currentScrollBar is null
                    ? null
                    : TryRead(() => currentScrollBar.Patterns.RangeValue.PatternOrDefault);
            }

            static string Signature(IEnumerable<NativeGridColumnHeader> headers) =>
                string.Join("|", headers.Select(header => $"{header.Name}@{header.Bounds}"));
            HorizontalGridViewport ObserveViewport(bool includeBoundaries = true)
            {
                if (scroll is not null && TryRead(() => scroll.HorizontallyScrollable.Value))
                {
                    var percent = TryRead(() => (double?)scroll.HorizontalScrollPercent.Value);
                    if (percent is >= 0 and <= 100)
                    {
                        return new HorizontalGridViewport(percent, 0, 100);
                    }
                }

                var currentRange = FindCurrentHorizontalRange();
                return currentRange is null ? default : new HorizontalGridViewport(
                    TryRead(() => (double?)currentRange.Value.Value),
                    includeBoundaries ? TryRead(() => (double?)currentRange.Minimum.Value) : null,
                    includeBoundaries ? TryRead(() => (double?)currentRange.Maximum.Value) : null);
            }
            double? Position() => ObserveViewport(includeBoundaries: false).Position;
            bool MoveWithScrollPattern(bool forward) => TryRead(() =>
            {
                if (scroll?.HorizontallyScrollable.ValueOrDefault != true)
                {
                    return false;
                }

                BorrowedWindowScope.Send(_searchRoot, () => scroll.Scroll(
                    forward ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement,
                    ScrollAmount.NoAmount));
                return true;
            });
            bool MoveWithScrollBarButton(bool forward) => TryRead(() =>
            {
                var scrollBar = FindCurrentHorizontalScrollBar();
                if (scrollBar is null)
                {
                    return false;
                }

                var buttons = FindAutomationDescendants(scrollBar)
                    .Where(candidate => TryRead(() => candidate.ControlType) == ControlType.Button
                        && HasVisibleBounds(candidate))
                    .OrderBy(candidate => TryRead(() => candidate.BoundingRectangle).Left)
                    .ToArray();
                if (buttons.Length == 0)
                {
                    return false;
                }

                var button = forward ? buttons[^1] : buttons[0];
                if (allowUserInput)
                    new FlaUiButtonControl(button.AsButton()).Invoke();
                else if (button.Patterns.Invoke.PatternOrDefault is { } invoke)
                    BorrowedWindowScope.Send(button, () => invoke.Invoke());
                else
                    return false;
                return true;
            });
            bool PageScrollBar(bool forward) => TryRead(() =>
            {
                var scrollBar = FindCurrentHorizontalScrollBar();
                if (scrollBar is null)
                {
                    return false;
                }

                var thumb = FindAutomationDescendants(scrollBar)
                    .FirstOrDefault(candidate =>
                        TryRead(() => candidate.ControlType) == ControlType.Thumb
                        && HasVisibleBounds(candidate));
                if (thumb is null)
                {
                    return false;
                }

                var scrollBounds = TryRead(() => scrollBar.BoundingRectangle);
                var thumbBounds = TryRead(() => thumb.BoundingRectangle);
                var trackStart = scrollBounds.Left + scrollBounds.Height + 1;
                var trackEnd = scrollBounds.Right - scrollBounds.Height - 1;
                var pagePoint = forward
                    ? Math.Min(trackEnd, thumbBounds.Right + Math.Max(2, thumbBounds.Width / 2))
                    : Math.Max(trackStart, thumbBounds.Left - Math.Max(2, thumbBounds.Width / 2));
                if (forward ? pagePoint <= thumbBounds.Right : pagePoint >= thumbBounds.Left)
                {
                    return false;
                }

                var point = new System.Drawing.Point(pagePoint, scrollBounds.Top + scrollBounds.Height / 2);
                var pageButtons = (TryRead(() => scrollBar.FindAllDescendants(
                        scrollBar.Automation.ConditionFactory.ByControlType(ControlType.Button))) ?? [])
                    .Where(candidate => HasVisibleBounds(candidate)
                        && TryRead(() => candidate.IsEnabled)
                        && TryRead(() => candidate.BoundingRectangle).Contains(point)
                        && TryRead(() => candidate.Patterns.Invoke.IsSupported))
                    .Take(2)
                    .ToArray();
                if (pageButtons.Length == 1)
                {
                    BorrowedWindowScope.Send(pageButtons[0], () => pageButtons[0].Patterns.Invoke.Pattern.Invoke());
                    return true;
                }

                if (!allowUserInput) return false;
                DesktopPointer.ClickPrepared(
                    () => FindCurrentHorizontalScrollBar() ?? scrollBar,
                    element => PrepareForPhysicalGridInput(element),
                    element => new System.Drawing.Point(
                        pagePoint,
                        TryRead(() => element.BoundingRectangle).Top + scrollBounds.Height / 2),
                    options: new PointerClickOptions
                    {
                        Timeout = TimeSpan.FromMilliseconds(RemainingGridMilliseconds(stopwatch, timeoutMs))
                    });
                return true;
            });
            if (namedHeader is not null)
            {
                var previousSignature = Signature(ReadNativeColumnHeaders());
                var previousPosition = Position();
                TryScrollIntoView(namedHeader);
                if (WaitForTargetOrMovement(previousSignature, previousPosition, 300)
                    && IsVisible())
                {
                    return;
                }
            }

            bool? ResolveConfiguredDirection()
            {
                if (configuredColumnIndex is not { } targetIndex
                    || declaredRuntimeColumnNames is not { Count: > 0 })
                {
                    return null;
                }

                var configuredIndexesByName = declaredRuntimeColumnNames
                    .Select((name, index) => (name, index))
                    .GroupBy(static candidate => candidate.name, StringComparer.Ordinal)
                    .Where(static group => group.Count() == 1)
                    .ToDictionary(static group => group.Key, static group => group.Single().index, StringComparer.Ordinal);
                var visibleIndexes = ReadNativeColumnHeaders()
                    .Where(header => header.Name is not null && configuredIndexesByName.ContainsKey(header.Name))
                    .Select(header => configuredIndexesByName[header.Name!]);
                return NativeGridHorizontalReveal.DirectionFromCatalog(targetIndex, visibleIndexes);
            }

            bool? ResolveGeometryDirection()
            {
                if (root is not null)
                {
                    var rootBounds = TryRead(() => root.BoundingRectangle);
                    var bounds = targetBounds?.Invoke()
                        ?? (namedHeader is not null ? TryRead(() => namedHeader.BoundingRectangle) : System.Drawing.Rectangle.Empty);
                    if (GridCellClickGeometry.HorizontalRevealDirection(bounds, rootBounds) is { } direction)
                    {
                        return direction;
                    }
                }

                return null;
            }

            bool TryMove(bool forward)
            {
                _prefetchedNativeRows = null;
                return TryMoveWith(MoveWithScrollPattern)
                    || TryMoveWith(PageScrollBar)
                    || TryMoveWith(MoveWithScrollBarButton);

                bool TryMoveWith(Func<bool, bool> move)
                {
                    if (stopwatch.ElapsedMilliseconds >= timeoutMs) return false;
                    var before = Signature(ReadNativeColumnHeaders());
                    var beforePosition = Position();
                    return stopwatch.ElapsedMilliseconds < timeoutMs && move(forward)
                        && WaitForTargetOrMovement(before, beforePosition, 300);
                }
            }

            if (NativeGridHorizontalReveal.TryReveal(
                    () => ObserveViewport(),
                    () => ResolveGeometryDirection() ?? ResolveConfiguredDirection(),
                    IsVisible,
                    TryMove,
                    () => stopwatch.ElapsedMilliseconds < timeoutMs))
            {
                return;
            }

            var finalRange = FindCurrentHorizontalRange();
            throw new InvalidOperationException(
                $"Grid '{AutomationId}' did not expose runtime column '{caption}' after horizontal materialization. "
                + $"The column may be hidden or unavailable through UI Automation. Current headers: {string.Join(", ", ColumnNames)}. "
                + $"Horizontal scroll: available={scroll?.HorizontallyScrollable.ValueOrDefault}, percent={scroll?.HorizontalScrollPercent.ValueOrDefault}; "
                + $"range={finalRange?.Value.ValueOrDefault}/{finalRange?.Maximum.ValueOrDefault}; "
                + $"scrollbars={string.Join("; ", root is null ? [] : FindAutomationDescendants(root).Where(item => TryRead(() => item.ControlType) == ControlType.ScrollBar).Select(item => DescribeGridComboElement("scrollbar", item)))}.");
        }

        private static bool HasHorizontalPositionChanged(double? previous, double? current)
        {
            return previous.HasValue
                && current.HasValue
                && Math.Abs(previous.Value - current.Value) >= 0.001;
        }

        private NativeFlaUiRow[] ReadNativeDataRows(
            bool includeCells = true,
            bool includeIncompleteRows = false,
            IReadOnlyCollection<int>? requiredCellIndexes = null,
            GridIndexedRowSelector? metadataSelector = null,
            NativeGridColumnHeader[]? knownHeaders = null)
        {
            var root = FindGridRoot();
            var headers = includeCells ? knownHeaders ?? ReadNativeColumnHeaders() : [];
            if (root is null || includeCells && headers.Length == 0)
            {
                return Array.Empty<NativeFlaUiRow>();
            }

            var rootBounds = TryRead(() => root.BoundingRectangle);
            var rowElements = TryRead(() => root.FindAllDescendants(CreateNativeRowCondition(root, metadataSelector)))
                ?? Array.Empty<AutomationElement>();
            return rowElements
                .Select(candidate => new
                {
                    Element = candidate,
                    Bounds = TryRead(() => candidate.BoundingRectangle),
                    IsOffscreen = TryRead(() => candidate.IsOffscreen)
                })
                .Where(static candidate =>
                    candidate.Bounds.Width > 0
                    && candidate.Bounds.Height > 0
                    && !candidate.IsOffscreen)
                .Where(candidate =>
                {
                    var intersection = System.Drawing.Rectangle.Intersect(candidate.Bounds, rootBounds);
                    return intersection.Width > 0 && intersection.Height > 0
                        && BelongsToGrid(candidate.Element, root);
                })
                .OrderBy(static candidate => candidate.Bounds.Top)
                .Select(row => new NativeFlaUiRow(
                    row.Element,
                    includeCells
                        ? ResolveNativeRowCells(row.Element, headers, requiredCellIndexes)
                        : Array.Empty<AutomationElement>(),
                    hasSparseCells: requiredCellIndexes is not null))
                .Where(row => !includeCells
                    || includeIncompleteRows
                    || (requiredCellIndexes is null
                        ? row.Cells.Count == headers.Length
                        : requiredCellIndexes.All(row.HasCell)))
                .ToArray();
        }

        private static ConditionBase CreateNativeRowCondition(AutomationElement root, GridIndexedRowSelector? selector)
        {
            var condition = root.Automation.ConditionFactory.ByControlType(ControlType.DataItem);
            if (selector is null) return condition;

            ConditionBase result = condition;
            var properties = root.Automation.PropertyLibrary.Element;
            foreach (var part in selector.Conditions)
            {
                if (part.Column.RowIdentityAutomationProperty is not { } property) continue;
                var propertyId = property switch
                {
                    GridRowAutomationProperty.AutomationId => properties.AutomationId,
                    GridRowAutomationProperty.Name => properties.Name,
                    GridRowAutomationProperty.HelpText => properties.HelpText,
                    GridRowAutomationProperty.ItemStatus => properties.ItemStatus,
                    _ => throw new InvalidOperationException($"Unsupported grid row automation property '{property}'.")
                };
                result = result.And(new PropertyCondition(propertyId, part.ExpectedText));
            }
            return result;
        }

        private static IReadOnlyList<AutomationElement> ResolveNativeRowCells(
            AutomationElement row,
            IReadOnlyList<NativeGridColumnHeader> headers,
            IReadOnlyCollection<int>? requiredCellIndexes = null)
        {
            var children = TryRead(() => row.FindAllChildren()) ?? Array.Empty<AutomationElement>();
            var rowBounds = TryRead(() => row.BoundingRectangle);
            var candidates = children
                .Select(candidate => new
                {
                    Element = candidate,
                    Bounds = TryRead(() => candidate.BoundingRectangle),
                    IsOffscreen = TryRead(() => candidate.IsOffscreen)
                })
                .Where(static candidate =>
                    candidate.Bounds.Width > 0
                    && candidate.Bounds.Height > 0
                    && !candidate.IsOffscreen)
                .ToArray();
            var matches = NativeGridCellMatcher.Match(
                headers.Select(static header => header.Bounds).ToArray(),
                candidates.Select(candidate => new NativeGridCellCandidate(
                    candidate.Bounds,
                    TryRead(() => candidate.Element.ControlType) == ControlType.Text)).ToArray(),
                rowBounds,
                requiredCellIndexes);
            return matches is null
                ? Array.Empty<AutomationElement>()
                : matches.Select(index => index is { } matched
                    ? candidates[matched].Element
                    : null!).ToArray();
        }

        private static bool HasVisibleBounds(AutomationElement element)
        {
            var bounds = TryRead(() => element.BoundingRectangle);
            return bounds.Width > 0
                && bounds.Height > 0
                && !TryRead(() => element.IsOffscreen);
        }

        private IndexedFlaUiRow[] ReadGridItemRows()
        {
            var root = FindGridRoot();
            if (root is null)
            {
                return Array.Empty<IndexedFlaUiRow>();
            }

            return FindAutomationDescendants(root)
                .Select(candidate => new
                {
                    Element = candidate,
                    Pattern = TryRead(() => candidate.Patterns.GridItem.PatternOrDefault)
                })
                .Where(static candidate =>
                    candidate.Pattern is not null
                    && candidate.Pattern.Row.ValueOrDefault >= 0
                    && candidate.Pattern.Column.ValueOrDefault >= 0)
                .GroupBy(static candidate => candidate.Pattern!.Row.ValueOrDefault)
                .OrderBy(static group => group.Key)
                .Select(static group => new IndexedFlaUiRow(
                    group.Key,
                    group
                        .OrderBy(static candidate => candidate.Pattern!.Column.ValueOrDefault)
                        .Select(static candidate => candidate.Element)
                        .ToArray()))
                .Where(static row => row.Cells.Count > 0)
                .ToArray();
        }

        private AutomationElement? FindGridRoot(UiOperationTimeoutBudget? budget = null)
        {
            if (_gridRoot is not null && TryRead(() => _gridRoot.IsAvailable))
            {
                return _gridRoot;
            }

            _gridRoot = string.Equals(TryRead(() => _searchRoot.AutomationId), AutomationId, StringComparison.Ordinal)
                ? _searchRoot
                : ReadTransientUiaLookup(() => _searchRoot.FindFirstDescendant(
                    _searchRoot.Automation.ConditionFactory.ByAutomationId(AutomationId)),
                    budget is null ? null : () => budget.Remaining);
            return _gridRoot;
        }

        private IScrollPattern? FindGridScrollPattern()
        {
            var root = FindGridRoot();
            if (root is null)
            {
                return null;
            }

            var pattern = TryReadVerticalScrollPattern(root);
            if (pattern is not null)
            {
                return pattern;
            }

            foreach (var descendant in FindAutomationDescendants(root))
            {
                pattern = TryReadVerticalScrollPattern(descendant);
                if (pattern is not null)
                {
                    return pattern;
                }
            }

            return null;
        }

        private static IScrollPattern? TryReadVerticalScrollPattern(AutomationElement candidate)
        {
            var pattern = TryRead(() => candidate.Patterns.Scroll.PatternOrDefault);
            // Ancestor scrolling only reveals the whole grid in a page viewport. It does not
            // establish the first or last logical row inside the grid.
            return pattern?.VerticallyScrollable.ValueOrDefault == true ? pattern : null;
        }

        private IScrollPattern? FindGridHorizontalScrollPattern()
        {
            var root = FindGridRoot();
            if (root is null)
            {
                return null;
            }

            var directPatterns = new[] { root }
                .Concat(TryRead(() => root.FindAllDescendants(new PropertyCondition(
                    root.Automation.PropertyLibrary.PatternAvailability.IsScrollPatternAvailable, true))) ?? [])
                .Select(static candidate => TryRead(() => candidate.Patterns.Scroll.PatternOrDefault))
                .Where(static pattern => pattern is not null)
                .ToArray();
            var direct = directPatterns.FirstOrDefault(static pattern => pattern!.HorizontallyScrollable.ValueOrDefault);
            if (direct is not null)
            {
                return direct;
            }

            var rootBounds = TryRead(() => root.BoundingRectangle);
            for (var ancestor = TryRead(() => root.Parent);
                 ancestor is not null && TryRead(() => ancestor.ControlType) != ControlType.Window;
                 ancestor = TryRead(() => ancestor.Parent))
            {
                var ancestorBounds = TryRead(() => ancestor.BoundingRectangle);
                if (rootBounds.Width <= 0
                    || rootBounds.Height <= 0
                    || ancestorBounds.Width <= 0
                    || ancestorBounds.Height <= 0
                    || System.Drawing.Rectangle.Intersect(rootBounds, ancestorBounds) is not { Width: > 0, Height: > 0 })
                {
                    break;
                }

                var pattern = TryRead(() => ancestor.Patterns.Scroll.PatternOrDefault);
                if (pattern?.HorizontallyScrollable.ValueOrDefault == true)
                {
                    return pattern;
                }
            }

            return directPatterns.FirstOrDefault();
        }

        private GridScrollState FindGridScrollState(bool includeNavigationControls = true) =>
            ReadGridScrollState(FindGridRoot(), includeNavigationControls);

        private GridScrollState ReadGridScrollState(AutomationElement? root, bool includeNavigationControls,
            bool requireViewportEvidence = false)
        {
            // Reuse one descendant list within this read, but never across viewport changes.
            AutomationElement[] descendants = [];
            if (root is not null)
            {
                ConditionBase condition = includeNavigationControls
                    ? new OrCondition(
                        new PropertyCondition(root.Automation.PropertyLibrary.PatternAvailability.IsScrollPatternAvailable, true),
                        root.Automation.ConditionFactory.ByControlType(ControlType.ScrollBar),
                        root.Automation.ConditionFactory.ByControlType(ControlType.Button))
                    : new OrCondition(
                        new PropertyCondition(root.Automation.PropertyLibrary.PatternAvailability.IsScrollPatternAvailable, true),
                        root.Automation.ConditionFactory.ByControlType(ControlType.ScrollBar));
                descendants = requireViewportEvidence ? root.FindAllDescendants(condition)
                    : TryRead(() => root.FindAllDescendants(condition)) ?? [];
            }
            var scrollPattern = root is null ? null : TryReadVerticalScrollPattern(root);
            AutomationElement? scrollBar = null;
            IRangeValuePattern? range = null;
            AutomationElement? pageUpButton = null;
            AutomationElement? lineUpButton = null;
            AutomationElement? pageDownButton = null;
            AutomationElement? lineDownButton = null;

            foreach (var candidate in descendants)
            {
                if (requireViewportEvidence && !BelongsToGrid(candidate, root!, excludeRowContents: true)) continue;
                scrollPattern ??= TryReadVerticalScrollPattern(candidate);
                var controlType = TryRead(() => candidate.ControlType);
                if (controlType == ControlType.ScrollBar)
                {
                    var bounds = TryRead(() => candidate.BoundingRectangle);
                    if (bounds.Height > bounds.Width)
                    {
                        if (scrollBar is null && bounds.Width > 0)
                        {
                            scrollBar = candidate;
                        }

                        if (range is null)
                        {
                            var candidateRange = TryRead(() => candidate.Patterns.RangeValue.PatternOrDefault);
                            if (candidateRange is not null
                                && candidateRange.IsReadOnly.ValueOrDefault == false
                                && candidateRange.Maximum.ValueOrDefault >= candidateRange.Minimum.ValueOrDefault)
                            {
                                range = candidateRange;
                            }
                        }
                    }

                    continue;
                }

                if (controlType != ControlType.Button)
                {
                    continue;
                }

                var automationId = TryRead(() => candidate.AutomationId);
                switch (automationId)
                {
                    case "PART_PageUpButton" when pageUpButton is null && HasVisibleBounds(candidate):
                        pageUpButton = candidate;
                        break;
                    case "PART_LineUpButton" when lineUpButton is null && HasVisibleBounds(candidate):
                        lineUpButton = candidate;
                        break;
                    case "PART_PageDownButton" when pageDownButton is null && HasVisibleBounds(candidate):
                        pageDownButton = candidate;
                        break;
                    case "PART_LineDownButton" when lineDownButton is null && HasVisibleBounds(candidate):
                        lineDownButton = candidate;
                        break;
                }
            }

            return new GridScrollState(
                scrollPattern,
                range,
                pageUpButton ?? lineUpButton,
                pageDownButton ?? lineDownButton,
                root,
                scrollBar,
                scrollBar is null || !includeNavigationControls
                    ? null
                    : FindAutomationDescendants(scrollBar)
                        .FirstOrDefault(static candidate =>
                            TryRead(() => candidate.ControlType) == ControlType.Thumb
                            && HasVisibleBounds(candidate)));
        }

        private void MoveGridScrollToStart(
            GridScrollState scroll,
            Stopwatch stopwatch,
            int timeoutMs,
            bool allowUserInput = true)
        {
            if (IsGridScrollAtBoundary(scroll, forward: false))
            {
                return;
            }

            _prefetchedNativeRows = null;
            var reachedStartWithoutVisibleRowChange = false;
            if (scroll.ScrollPattern is not null)
            {
                var previousRows = ReadVisibleNativeRowSignature();
                var previousPosition = ReadGridScrollPosition(scroll);
                MoveGridScrollToStart(scroll.ScrollPattern, stopwatch, timeoutMs);
                _ = WaitForGridScrollProgress(
                    previousPosition,
                    previousRows,
                    stopwatch,
                    timeoutMs,
                    forward: false,
                    requireBoundary: true,
                    maximumWaitMilliseconds: 300);
                if (_prefetchedNativeRows is not null)
                {
                    return;
                }

                reachedStartWithoutVisibleRowChange = IsGridScrollAtBoundary(
                    FindGridScrollState(),
                    forward: false);
            }

            if (!reachedStartWithoutVisibleRowChange && scroll.RangeValuePattern is not null)
            {
                var previous = ReadVisibleNativeRowSignature();
                var previousPosition = ReadGridScrollPosition(scroll);
                var minimum = TryRead(() => scroll.RangeValuePattern.Minimum.ValueOrDefault);
                var moved = TryRead(() =>
                {
                    BorrowedWindowScope.Send(scroll.Root!, () => scroll.RangeValuePattern.SetValue(minimum));
                    return true;
                });
                if (moved
                    && WaitForGridScrollProgress(
                        previousPosition,
                        previous,
                        stopwatch,
                        timeoutMs,
                        forward: false,
                        requireBoundary: true,
                        maximumWaitMilliseconds: 300))
                {
                    if (_prefetchedNativeRows is not null)
                    {
                        return;
                    }

                    reachedStartWithoutVisibleRowChange = IsGridScrollAtBoundary(
                        FindGridScrollState(),
                        forward: false);
                }

                if (!reachedStartWithoutVisibleRowChange)
                {
                    var refreshedScroll = FindGridScrollState();
                    var refreshedRange = refreshedScroll.RangeValuePattern;
                    previousPosition = ReadGridScrollPosition(refreshedScroll);
                    if (refreshedRange is not null
                        && TryRead(() =>
                        {
                            var minimum = TryRead(() => refreshedRange.Minimum.ValueOrDefault);
                            BorrowedWindowScope.Send(refreshedScroll.Root!, () => refreshedRange.SetValue(minimum));
                            return true;
                        })
                        && WaitForGridScrollProgress(
                            previousPosition,
                            previous,
                            stopwatch,
                            timeoutMs,
                            forward: false,
                            requireBoundary: true,
                            maximumWaitMilliseconds: 300))
                    {
                        if (_prefetchedNativeRows is not null)
                        {
                            return;
                        }

                        reachedStartWithoutVisibleRowChange = IsGridScrollAtBoundary(
                            FindGridScrollState(),
                            forward: false);
                    }
                }
            }

            if (!allowUserInput) return;

            var beforeKeyboardReset = ReadVisibleNativeRowSignature();
            var beforeKeyboardPosition = ReadGridScrollPosition(FindGridScrollState());
            if (TryMoveNativeGridWithKeyboard(forward: false)
                && WaitForGridScrollProgress(
                    beforeKeyboardPosition,
                    beforeKeyboardReset,
                    stopwatch,
                    timeoutMs,
                    forward: false,
                    requireBoundary: true,
                    maximumWaitMilliseconds: 1000))
            {
                return;
            }

            if (reachedStartWithoutVisibleRowChange)
            {
                return;
            }

            var beforeThumbReset = ReadVisibleNativeRowSignature();
            var beforeThumbPosition = ReadGridScrollPosition(FindGridScrollState());
            if (TryDragGridThumbToStart(scroll)
                && WaitForGridScrollProgress(
                    beforeThumbPosition,
                    beforeThumbReset,
                    stopwatch,
                    timeoutMs,
                    forward: false,
                    requireBoundary: true,
                    maximumWaitMilliseconds: 1000))
            {
                return;
            }

            while (scroll.BackwardButton is not null || scroll.Root is not null)
            {
                scroll = FindGridScrollState();
                if (IsGridScrollAtBoundary(scroll, forward: false))
                {
                    return;
                }
                _ = RemainingGridMilliseconds(stopwatch, timeoutMs);
                var previous = ReadVisibleNativeRowSignature();
                var previousPosition = ReadGridScrollPosition(scroll);
                var changed = scroll.BackwardButton is not null
                    && TryClickGridScrollButton(scroll.BackwardButton)
                    && WaitForGridScrollProgress(
                        previousPosition,
                        previous,
                        stopwatch,
                        timeoutMs,
                        forward: false);
                if (!changed
                    && scroll.Root is not null
                    && TryScrollGridWithWheel(scroll.Root, 3))
                {
                    changed = WaitForGridScrollProgress(
                        previousPosition,
                        previous,
                        stopwatch,
                        timeoutMs,
                        forward: false);
                }
                if (!changed
                    && scroll.Root is not null
                    && TrySendGridMouseWheel(scroll.Root, 3))
                {
                    changed = WaitForGridScrollProgress(
                        previousPosition,
                        previous,
                        stopwatch,
                        timeoutMs,
                        forward: false);
                }

                if (!changed
                    && TryPageGridScrollBar(scroll, forward: false))
                {
                    changed = WaitForGridScrollProgress(
                        previousPosition,
                        previous,
                        stopwatch,
                        timeoutMs,
                        forward: false);
                }

                if (!changed && scroll.RangeValuePattern is not null)
                {
                    var minimum = TryRead(() => scroll.RangeValuePattern.Minimum.ValueOrDefault);
                    var current = TryRead(() => scroll.RangeValuePattern.Value.ValueOrDefault);
                    changed = current > minimum
                        && TryRead(() =>
                        {
                            BorrowedWindowScope.Send(scroll.Root!, () => scroll.RangeValuePattern.SetValue(minimum));
                            return true;
                        })
                        && WaitForGridScrollProgress(
                            previousPosition,
                            previous,
                            stopwatch,
                            timeoutMs,
                            forward: false);
                }

                if (!changed)
                {
                    return;
                }
            }
        }

        private bool WaitForGridScrollProgress(
            GridScrollPosition previousPosition,
            string previousVisibleRows,
            Stopwatch stopwatch,
            int timeoutMs,
            bool forward,
            bool requireBoundary = false,
            int maximumWaitMilliseconds = 300)
        {
            var waitDeadline = Math.Min(
                timeoutMs,
                stopwatch.ElapsedMilliseconds + maximumWaitMilliseconds);
            long? boundaryReachedAt = null;
            while (stopwatch.ElapsedMilliseconds < waitDeadline)
            {
                var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining <= 0)
                {
                    return false;
                }

                Thread.Sleep(Math.Min(25, remaining));
                var currentScroll = FindGridScrollState();
                var currentPosition = ReadGridScrollPosition(currentScroll);
                var isAtBoundary = IsGridScrollAtBoundary(currentScroll, forward);
                if (isAtBoundary)
                {
                    boundaryReachedAt ??= stopwatch.ElapsedMilliseconds;
                }
                else if (!requireBoundary && currentPosition.HasMovedFrom(previousPosition, forward))
                {
                    return true;
                }

                var rows = ReadNativeDataRows();
                if (!string.Equals(
                        previousVisibleRows,
                        CreateNativeRowSignature(rows),
                        StringComparison.Ordinal))
                {
                    _prefetchedNativeRows = rows;
                    if (isAtBoundary
                        || !requireBoundary
                        || !currentPosition.CanCompareWith(previousPosition))
                    {
                        return true;
                    }
                }

                if (boundaryReachedAt is { } reachedAt
                    && stopwatch.ElapsedMilliseconds - reachedAt >= maximumWaitMilliseconds)
                {
                    return true;
                }
            }

            return boundaryReachedAt is not null;
        }

        private bool MoveGridScrollForward(
            GridScrollState scroll,
            Stopwatch stopwatch,
            int timeoutMs,
            string? previousSignature = null,
            double? rangeIncrement = null,
            bool allowUserInput = true)
        {
            if (stopwatch.ElapsedMilliseconds >= timeoutMs || IsGridScrollAtBoundary(scroll, forward: true))
            {
                return false;
            }

            if (scroll.ScrollPattern is not null)
            {
                return ScrollGridForward(scroll.ScrollPattern);
            }

            var previous = previousSignature ?? ReadVisibleNativeRowSignature();
            if (scroll.RangeValuePattern is not null
                && TryMoveGridRangeForward(
                    scroll.RangeValuePattern,
                    rangeIncrement,
                    previous,
                    stopwatch,
                    timeoutMs))
            {
                return true;
            }

            if (!allowUserInput) return false;

            if (scroll.ForwardButton is not null
                && TryClickGridScrollButton(scroll.ForwardButton)
                && WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs))
            {
                return true;
            }

            if (TryMoveNativeGridWithKeyboard(forward: true)
                && WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs))
            {
                return true;
            }

            if (TryPageGridScrollBar(scroll, forward: true)
                && WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs))
            {
                return true;
            }

            if (TryDragGridThumbForward(scroll)
                && WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs))
            {
                return true;
            }

            if (scroll.Root is not null
                && TryScrollGridWithWheel(scroll.Root, -3)
                && WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs))
            {
                return true;
            }

            if (scroll.Root is not null
                && TrySendGridMouseWheel(scroll.Root, -3)
                && WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs))
            {
                return true;
            }

            return false;
        }

        private static bool HasNoVerticalScrollControls(GridScrollState scroll)
        {
            var buttonsAreHorizontal = scroll.BackwardButton is not null
                && scroll.ForwardButton is not null
                && GridScrollBoundary.AreHorizontalScrollButtons(
                    TryRead(() => scroll.BackwardButton.BoundingRectangle),
                    TryRead(() => scroll.ForwardButton.BoundingRectangle));
            return scroll.ScrollPattern is null && scroll.RangeValuePattern is null && scroll.ScrollBar is null
                && (buttonsAreHorizontal || scroll.BackwardButton is null && scroll.ForwardButton is null);
        }

        private static bool IsGridScrollAtBoundary(GridScrollState scroll, bool forward)
        {
            var pattern = scroll.ScrollPattern;
            var range = scroll.RangeValuePattern;
            return GridScrollBoundary.IsReached(
                pattern is null
                    ? null
                    : TryRead(() => (bool?)pattern.VerticallyScrollable.Value),
                pattern is null
                    ? null
                    : TryRead(() => (double?)pattern.VerticalScrollPercent.Value),
                range is null ? null : TryRead(() => (double?)range.Minimum.Value),
                range is null ? null : TryRead(() => (double?)range.Maximum.Value),
                range is null ? null : TryRead(() => (double?)range.Value.Value),
                forward);
        }

        private bool TryMoveGridRangeForward(
            IRangeValuePattern rangeValue,
            double? requestedIncrement,
            string previousSignature,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            var current = TryRead(() => rangeValue.Value.ValueOrDefault);
            var minimum = TryRead(() => rangeValue.Minimum.ValueOrDefault);
            var maximum = TryRead(() => rangeValue.Maximum.ValueOrDefault);
            var range = maximum - minimum;
            var tolerance = Math.Max(0.001, range / 10_000);
            if (current >= maximum - tolerance)
            {
                return false;
            }

            var largeChange = TryRead(() => rangeValue.LargeChange.ValueOrDefault);
            var smallChange = TryRead(() => rangeValue.SmallChange.ValueOrDefault);
            var increment = Math.Max(
                1,
                requestedIncrement ?? Math.Max(largeChange, Math.Max(smallChange, range / 10)));
            var next = Math.Min(maximum, current + increment);
            var moved = TryRead(() =>
            {
                BorrowedWindowScope.Send(_searchRoot, () => rangeValue.SetValue(next));
                return true;
            });
            if (!moved)
            {
                return false;
            }

            return WaitForVisibleNativeRowsToChange(
                previousSignature,
                stopwatch,
                timeoutMs,
                maximumWaitMilliseconds: 500);
        }

        private static double? EstimateNativeScrollIncrement(IReadOnlyList<NativeFlaUiRow> rows)
        {
            var bounds = rows
                .Where(static row => row.IsVisible)
                .Select(static row => TryRead(() => row.Element.BoundingRectangle))
                .Where(static bounds => bounds.Height > 0)
                .OrderBy(static bounds => bounds.Top)
                .ToArray();
            if (bounds.Length == 0)
            {
                return null;
            }

            var visibleExtent = bounds[^1].Bottom - bounds[0].Top;
            var overlap = bounds.Min(static bounds => bounds.Height);
            return Math.Max(1, visibleExtent - overlap);
        }

        private static GridScrollPosition ReadGridScrollPosition(GridScrollState scroll)
        {
            return new GridScrollPosition(
                scroll.ScrollPattern is null
                    ? null
                    : TryRead(() => scroll.ScrollPattern.VerticalScrollPercent.ValueOrDefault),
                scroll.RangeValuePattern is null
                    ? null
                    : TryRead(() => scroll.RangeValuePattern.Value.ValueOrDefault));
        }

        private bool TryRestoreGridScrollPosition(
            GridScrollState scroll,
            GridScrollPosition position,
            Stopwatch stopwatch,
            int timeoutMs,
            bool allowUserInput = true,
            IReadOnlyList<GridRowAutomationProperty>? rowSignatureProperties = null)
        {
            if (stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                return false;
            }

            if (rowSignatureProperties is not null) _prefetchedNativeRows = null;
            var previous = ReadVisibleNativeRowSignature(rowSignatureProperties);
            if (allowUserInput && position.RangeValue is { } targetRange
                && scroll.RangeValuePattern is not null)
            {
                var minimum = TryRead(() => scroll.RangeValuePattern.Minimum.ValueOrDefault);
                if (Math.Abs(targetRange - minimum) <= 0.001
                    && TryMoveNativeGridWithKeyboard(forward: false)
                    && WaitForVisibleNativeRowsToChange(
                        previous,
                        stopwatch,
                        timeoutMs,
                        maximumWaitMilliseconds: 1000,
                        rowSignatureProperties: rowSignatureProperties))
                {
                    return true;
                }
            }

            var restored = false;
            if (scroll.ScrollPattern is not null && position.ScrollPercent is { } scrollPercent)
            {
                restored = TryRead(() =>
                {
                    BorrowedWindowScope.Send(scroll.Root!, () => scroll.ScrollPattern.SetScrollPercent(-1, scrollPercent));
                    return true;
                });
            }
            else if (scroll.RangeValuePattern is not null && position.RangeValue is { } rangeValue)
            {
                restored = TryRead(() =>
                {
                    BorrowedWindowScope.Send(scroll.Root!, () => scroll.RangeValuePattern.SetValue(rangeValue));
                    return true;
                });
            }

            if (!restored)
            {
                return false;
            }

            return WaitForVisibleNativeRowsToChange(previous, stopwatch, timeoutMs,
                rowSignatureProperties: rowSignatureProperties);
        }

        private bool TryDragGridThumbToStart(GridScrollState scroll)
        {
            if (scroll.ScrollBar is null || scroll.Thumb is null)
            {
                return false;
            }

            var scrollBounds = TryRead(() => scroll.ScrollBar.BoundingRectangle);
            var thumbBounds = TryRead(() => scroll.Thumb.BoundingRectangle);
            var targetCenterY = scrollBounds.Top + scrollBounds.Width + thumbBounds.Height / 2;
            if (thumbBounds.Top <= scrollBounds.Top + scrollBounds.Width + 1)
            {
                return false;
            }

            return TryDragGridThumb(scroll.Thumb, targetCenterY);
        }

        private bool TryDragGridThumbForward(GridScrollState scroll)
        {
            if (scroll.ScrollBar is null || scroll.Thumb is null)
            {
                return false;
            }

            var scrollBounds = TryRead(() => scroll.ScrollBar.BoundingRectangle);
            var thumbBounds = TryRead(() => scroll.Thumb.BoundingRectangle);
            var maximumTop = scrollBounds.Bottom - scrollBounds.Width - thumbBounds.Height;
            if (thumbBounds.Top >= maximumTop - 1)
            {
                return false;
            }

            var delta = Math.Max(1, Math.Min(3, thumbBounds.Height / 4));
            return TryDragGridThumb(
                scroll.Thumb,
                Math.Min(maximumTop + thumbBounds.Height / 2, thumbBounds.Top + thumbBounds.Height / 2 + delta));
        }

        private bool TryDragGridThumb(AutomationElement thumb, int targetCenterY)
        {
            if (!TryRead(() => thumb.IsAvailable) || !HasVisibleBounds(thumb))
            {
                return false;
            }

            return TryRead(() =>
            {
                var bounds = TryRead(() => thumb.BoundingRectangle);
                var start = new System.Drawing.Point(
                    bounds.Left + bounds.Width / 2,
                    bounds.Top + bounds.Height / 2);
                DesktopPointer.Drag(thumb, start, new System.Drawing.Point(start.X, targetCenterY),
                    prepare: () => PrepareForPhysicalGridInput(thumb));
                return true;
            });
        }

        private bool TryPageGridScrollBar(GridScrollState scroll, bool forward)
        {
            if (scroll.ScrollBar is null || scroll.Thumb is null)
            {
                return false;
            }

            var scrollBounds = TryRead(() => scroll.ScrollBar.BoundingRectangle);
            var thumbBounds = TryRead(() => scroll.Thumb.BoundingRectangle);
            var trackStart = scrollBounds.Top + scrollBounds.Width;
            var trackEnd = scrollBounds.Bottom - scrollBounds.Width;
            var availableStart = forward ? thumbBounds.Bottom + 2 : trackStart + 1;
            var availableEnd = forward ? trackEnd - 1 : thumbBounds.Top - 2;
            if (availableStart > availableEnd)
            {
                return false;
            }

            return TryRead(() =>
            {
                DesktopPointer.ClickAt(scroll.ScrollBar, new System.Drawing.Point(
                    scrollBounds.Left + scrollBounds.Width / 2,
                    availableStart + (availableEnd - availableStart) / 2),
                    prepare: () => PrepareForPhysicalGridInput(scroll.ScrollBar));
                return true;
            });
        }

        private string ReadVisibleNativeRowSignature(IReadOnlyList<GridRowAutomationProperty>? rowSignatureProperties = null)
        {
            return CreateNativeRowSignature(ReadNativeDataRows(includeCells: rowSignatureProperties is null), rowSignatureProperties);
        }

        private string CreateNativeRowSignature(IEnumerable<NativeFlaUiRow> rows) =>
            CreateNativeRowSignature(rows, null);

        private string CreateNativeRowSignature(IEnumerable<NativeFlaUiRow> rows,
            IReadOnlyList<GridRowAutomationProperty>? rowSignatureProperties)
        {
            var properties = rowSignatureProperties ?? _nativeSignatureRowProperties;
            return string.Join(
                "\u001e",
                rows.Where(static row => row.IsVisible).Select(row =>
                {
                    var rowIndex = ReadNativeGridRowIndex(row);
                    var signatureColumnIndexes = rowIndex is null && !row.HasSparseCells
                        ? Enumerable.Range(0, row.Cells.Count)
                        : _nativeSignatureColumnIndexes;
                    return string.Join("\u001f",
                        ReadNativeRowRuntimeId(row.Element),
                        rowIndex,
                        TryRead(() => row.Element.BoundingRectangle),
                        string.Join(
                            "\u001d",
                            properties.Select(property =>
                                FlaUiGridRowAutomationValueReader.Read(row.Element, property))),
                        string.Join(
                            "\u001d",
                            signatureColumnIndexes
                                .Where(index => index >= 0 && index < row.Cells.Count)
                                .Select(row.GetCellText)));
                }));
        }

        private static string? ReadNativeRowRuntimeId(AutomationElement element)
        {
            var runtimeId = TryRead(() => element.FrameworkAutomationElement.RuntimeId.ValueOrDefault);
            return runtimeId is { Length: > 0 } ? string.Join(',', runtimeId) : null;
        }

        private NativeFlaUiRow[] TakePrefetchedNativeRows()
        {
            var rows = _prefetchedNativeRows;
            _prefetchedNativeRows = null;
            return rows ?? ReadNativeDataRows();
        }

        private NativeFlaUiRow[] WaitForNativeDataRows(
            Stopwatch stopwatch,
            int timeoutMs,
            bool includeCells = true,
            IReadOnlyCollection<int>? requiredCellIndexes = null)
        {
            var firstRead = true;
            return NativeGridTraversal.WaitForRows(
                () =>
                {
                    if (firstRead)
                    {
                        firstRead = false;
                        return includeCells && requiredCellIndexes is null
                            ? TakePrefetchedNativeRows()
                            : ReadNativeDataRows(
                                includeCells: includeCells,
                                requiredCellIndexes: requiredCellIndexes);
                    }

                    return ReadNativeDataRows(
                        includeCells: includeCells,
                        requiredCellIndexes: requiredCellIndexes);
                },
                () => stopwatch.ElapsedMilliseconds < timeoutMs,
                () =>
                {
                    var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
                    if (remaining > 0)
                    {
                        Thread.Sleep(Math.Min(25, remaining));
                    }
                });
        }

        private bool WaitForVisibleNativeRowsToChange(
            string previous,
            Stopwatch stopwatch,
            int timeoutMs,
            int maximumWaitMilliseconds = 300,
            IReadOnlyList<GridRowAutomationProperty>? rowSignatureProperties = null)
        {
            var waitDeadline = Math.Min(
                timeoutMs,
                stopwatch.ElapsedMilliseconds + maximumWaitMilliseconds);
            while (stopwatch.ElapsedMilliseconds < waitDeadline)
            {
                var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining <= 0)
                {
                    return false;
                }

                Thread.Sleep(Math.Min(25, remaining));
                var rows = ReadNativeDataRows(includeCells: rowSignatureProperties is null);
                if (!string.Equals(previous, CreateNativeRowSignature(rows, rowSignatureProperties), StringComparison.Ordinal))
                {
                    // This cache is read by callers that expect the cells to be available.
                    if (rowSignatureProperties is null) _prefetchedNativeRows = rows;
                    return true;
                }
            }

            return false;
        }

        private static bool TryClickGridScrollButton(AutomationElement button)
        {
            if (!TryRead(() => button.IsAvailable)
                || !TryRead(() => button.IsEnabled))
            {
                return false;
            }

            var typedButton = button.AsButton();
            if (typedButton.Patterns.Invoke.IsSupported)
            {
                // An Invoke failure may follow delivery. Do not replay it as wheel/keyboard input.
                BorrowedWindowScope.Send(typedButton, () => typedButton.Invoke());
            }
            else
            {
                DesktopPointer.ClickFallback(typedButton, "grid scroll button lacks Invoke");
            }

            return true;
        }

        private bool TryScrollGridWithWheel(AutomationElement root, double lines)
        {
            if (!TryRead(() => root.IsAvailable) || !HasVisibleBounds(root))
            {
                return false;
            }

            return TryRead(() =>
            {
                DesktopPointer.Scroll(root, GetVisibleGridScrollPoint, lines,
                    prepare: () => PrepareForPhysicalGridInput(root));
                return true;
            });
        }

        private static System.Drawing.Point GetVisibleGridScrollPoint(AutomationElement root)
        {
            var visible = root.BoundingRectangle;
            for (var ancestor = TryRead(() => root.Parent);
                 ancestor is not null;
                 ancestor = TryRead(() => ancestor.Parent))
            {
                if (TryRead(() => ancestor.Patterns.Scroll.PatternOrDefault)?.VerticallyScrollable.ValueOrDefault
                    != true)
                {
                    continue;
                }

                visible = System.Drawing.Rectangle.Intersect(visible, TryRead(() => ancestor.BoundingRectangle));
                if (visible.Width <= 0 || visible.Height <= 0)
                {
                    throw new InvalidOperationException(
                        "The grid has no visible area inside its ancestor scroll viewport.");
                }
            }

            return new System.Drawing.Point(
                visible.Left + visible.Width / 2,
                visible.Top + visible.Height / 2);
        }

        private static bool TrySendGridMouseWheel(AutomationElement root, int wheelNotches)
        {
            if (!TryRead(() => root.IsAvailable) || !HasVisibleBounds(root) || wheelNotches == 0)
            {
                return false;
            }

            var windowHandle = FindNativeWindowHandle(root);
            if (windowHandle == IntPtr.Zero)
            {
                return false;
            }

            return TryRead(() =>
            {
                var bounds = TryRead(() => root.BoundingRectangle);
                var screenPoint = new System.Drawing.Point(
                    bounds.Left + bounds.Width / 2,
                    bounds.Top + bounds.Height * 3 / 4);
                var packedPoint = new IntPtr(
                    (screenPoint.X & 0xFFFF) | ((screenPoint.Y & 0xFFFF) << 16));
                var wheelDelta = wheelNotches * 120;
                BorrowedWindowScope.Send(() => SendMessage(windowHandle, WindowMessageMouseWheel,
                    new IntPtr(wheelDelta << 16), packedPoint), windowHandle);
                return true;
            });
        }

        private bool TryMoveNativeGridWithKeyboard(bool forward)
        {
            var rows = ReadNativeDataRows();
            var target = forward ? rows.LastOrDefault() : rows.FirstOrDefault();
            if (target is null)
            {
                return false;
            }

            return TryRead(() =>
            {
                if (target.Element.Patterns.SelectionItem.IsSupported)
                {
                    BorrowedWindowScope.Send(target.Element, () => target.Element.Patterns.SelectionItem.Pattern.Select());
                }

                DesktopPointer.ClickPrepared(() => target.Element, PrepareForPhysicalGridInput);
                if (forward)
                {
                    Keyboard.Type(VirtualKeyShort.NEXT);
                }
                else
                {
                    Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
                }

                return true;
            });
        }

        private void PrepareForPhysicalGridInput(AutomationElement target) => PrepareForPhysicalInput(target, _searchRoot);

        private static int RemainingGridMilliseconds(Stopwatch stopwatch, int timeoutMs)
        {
            var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                throw new TimeoutException(
                    "The grid operation exceeded its timeout while resolving a stable row.");
            }

            return remaining;
        }

        private static bool TryMoveGridScrollTowardStart(IScrollPattern scroll)
        {
            var position = TryRead(() => scroll.VerticalScrollPercent.ValueOrDefault);
            if (position <= 0)
            {
                return false;
            }

            return TryRead(() =>
            {
                BorrowedWindowScope.Send(() => scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeDecrement));
                return true;
            });
        }

        private static void MoveGridScrollToStart(
            IScrollPattern scroll,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            const int maximumWaitMilliseconds = 300;
            var deadline = Math.Min(
                timeoutMs,
                stopwatch.ElapsedMilliseconds + maximumWaitMilliseconds);
            var previous = TryRead(() => scroll.VerticalScrollPercent.ValueOrDefault);
            var absoluteResetRequested = previous > 0 && TryRead(() =>
            {
                BorrowedWindowScope.Send(() => scroll.SetScrollPercent(-1, 0));
                return true;
            });
            while (previous > 0 && stopwatch.ElapsedMilliseconds < deadline)
            {
                if (!absoluteResetRequested && !TryMoveGridScrollTowardStart(scroll))
                {
                    return;
                }

                var remaining = (int)Math.Min(
                    timeoutMs - stopwatch.ElapsedMilliseconds,
                    deadline - stopwatch.ElapsedMilliseconds);
                if (remaining <= 0)
                {
                    return;
                }

                Thread.Sleep(Math.Min(25, remaining));
                var current = TryRead(() => scroll.VerticalScrollPercent.ValueOrDefault);
                if (current <= 0 || current >= previous)
                {
                    return;
                }

                previous = current;
            }
        }

        private static void MoveGridHorizontalScrollToStart(
            IScrollPattern scroll,
            Stopwatch stopwatch,
            int timeoutMs)
        {
            const int maximumWaitMilliseconds = 300;
            var deadline = Math.Min(
                timeoutMs,
                stopwatch.ElapsedMilliseconds + maximumWaitMilliseconds);
            var previous = TryRead(() => scroll.HorizontalScrollPercent.ValueOrDefault);
            var absoluteResetRequested = previous > 0 && TryRead(() =>
            {
                BorrowedWindowScope.Send(() => scroll.SetScrollPercent(0, -1));
                return true;
            });
            while (previous > 0 && stopwatch.ElapsedMilliseconds < deadline)
            {
                if (!absoluteResetRequested)
                {
                    var moved = TryRead(() =>
                    {
                        BorrowedWindowScope.Send(() => scroll.Scroll(ScrollAmount.LargeDecrement, ScrollAmount.NoAmount));
                        return true;
                    });
                    if (!moved)
                    {
                        return;
                    }
                }

                var remaining = (int)Math.Min(
                    timeoutMs - stopwatch.ElapsedMilliseconds,
                    deadline - stopwatch.ElapsedMilliseconds);
                if (remaining <= 0)
                {
                    return;
                }

                Thread.Sleep(Math.Min(25, remaining));
                var current = TryRead(() => scroll.HorizontalScrollPercent.ValueOrDefault);
                if (current <= 0 || current >= previous)
                {
                    return;
                }

                previous = current;
            }
        }

        private static bool ScrollGridForward(IScrollPattern scroll)
        {
            var previous = TryRead(() => scroll.VerticalScrollPercent.ValueOrDefault);
            if (previous < 0 || previous >= 100)
            {
                return false;
            }

            var scrolled = TryRead(() =>
            {
                BorrowedWindowScope.Send(() => scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement));
                return true;
            });
            if (!scrolled)
            {
                return false;
            }

            Thread.Sleep(25);
            return TryRead(() => scroll.VerticalScrollPercent.ValueOrDefault) > previous;
        }

        private string DescribeIndexedResolution(GridIndexedRowSelector selector, int matchCount)
        {
            var conditions = string.Join(", ", selector.Conditions.Select(static condition =>
                $"column[{condition.ColumnIndex}]='{condition.ExpectedText}'"));
            return $"grid='{AutomationId}'; selector={conditions}; matches={matchCount}";
        }


        private IReadOnlyList<IGridRowControl> ReadVisualRows()
        {
            var rows = ReadRows()
                .Select(row => (IGridRowControl)new FlaUiVisualGridRowControl(row))
                .ToArray();
            if (rows.Length > 0)
            {
                return rows;
            }

            var cellRows = ReadCellRows()
                .Select(row => (IGridRowControl)new FlaUiVisualGridCellBackedRowControl(row.Cells))
                .ToArray();
            if (cellRows.Length > 0)
            {
                return cellRows;
            }

            return _fallback?.Rows ?? Array.Empty<IGridRowControl>();
        }

        private AutomationElement[] ReadRows()
        {
            var rowPrefix = $"{AutomationId}_Row";
            return FindAutomationDescendants(_searchRoot)
                .Where(candidate => IsVisualGridRow(candidate, rowPrefix))
                .OrderBy(candidate => ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row"))
                .ToArray();
        }

        private VisualGridCellRow[] ReadCellRows()
        {
            var cellPrefix = $"{AutomationId}_Row";
            return FindAutomationDescendants(_searchRoot)
                .Select(static candidate => new VisualGridCellCandidate(
                    candidate,
                    TryRead(() => candidate.AutomationId),
                    RowIndex: ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Row"),
                    ColumnIndex: ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Cell")))
                .Where(candidate =>
                    candidate.AutomationId?.StartsWith(cellPrefix, StringComparison.Ordinal) == true
                    && candidate.RowIndex != int.MaxValue
                    && candidate.ColumnIndex != int.MaxValue
                    && HasExactVisualGridIndexSuffix(candidate.AutomationId, "_Cell"))
                .GroupBy(static candidate => candidate.RowIndex)
                .OrderBy(static group => group.Key)
                .Select(static group => new VisualGridCellRow(
                    group.Key,
                    group
                        .OrderBy(static candidate => candidate.ColumnIndex)
                        .Select(static candidate => candidate.Element)
                        .ToArray()))
                .ToArray();
        }

        private sealed record NativeGridColumnHeader(
            string? Name,
            System.Drawing.Rectangle Bounds,
            AutomationElement Element);

        // Timestamps share the grid deadline and are flushed with the corresponding pointer operation.
        private sealed class NativeAddressLookupTrace(Stopwatch stopwatch, int timeoutMs)
        {
            private string? _predicate;
            internal PointerPhaseTrace Profile { get; } = new(stopwatch);

            internal void Begin() => Profile.Mark("refresh-target", $"gridBudget={timeoutMs}ms, remaining={timeoutMs - stopwatch.ElapsedMilliseconds}ms");

            internal void Mark(string stage) => Profile.Mark(stage);

            internal void Check(string predicate, string? subject = null)
            {
                _predicate = subject is null ? predicate : $"{subject}.{predicate}";
                Profile.Mark("predicate", _predicate);
            }

            internal void RecordObservationError(Exception error) =>
                Profile.Mark("observation-error", $"{error.GetType().Name}/0x{error.HResult:X8}");

            internal void CompleteCheck(bool current) =>
                Profile.Mark(current ? "fast-check-pass" : "fast-check-false", current ? null : _predicate);
        }

        private sealed record NativeAddressCell(NativeFlaUiRow Row, AutomationElement Cell, int ColumnIndex,
            NativeGridColumnHeader[] Headers);

        private sealed class NativeFlaUiRow
        {
            private readonly string?[] _cellTexts;
            private readonly bool[] _readCells;

            public NativeFlaUiRow(
                AutomationElement element,
                IReadOnlyList<AutomationElement> cells,
                bool hasSparseCells = false)
            {
                Element = element;
                Cells = cells;
                HasSparseCells = hasSparseCells;
                _cellTexts = new string?[cells.Count];
                _readCells = new bool[cells.Count];
            }

            public AutomationElement Element { get; }

            public IReadOnlyList<AutomationElement> Cells { get; }

            public bool HasSparseCells { get; }

            public bool HasCell(int columnIndex) =>
                columnIndex >= 0 && columnIndex < Cells.Count && Cells[columnIndex] is not null;

            public bool IsVisible => HasVisibleBounds(Element);

            public string GetCellText(int columnIndex)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);
                if (!HasCell(columnIndex))
                {
                    return string.Empty;
                }

                if (!_readCells[columnIndex])
                {
                    _cellTexts[columnIndex] = ReadGridCellText(Cells[columnIndex]) ?? string.Empty;
                    _readCells[columnIndex] = true;
                }

                return _cellTexts[columnIndex] ?? string.Empty;
            }
        }

        private sealed record NativeGridScan(
            IReadOnlyList<NativeGridRowSnapshot> Rows,
            IReadOnlyList<NativeGridRowSnapshot> MatchingRows,
            NativeFlaUiRow? LiveMatchingRow,
            bool PositionOrderProven = false,
            bool CompletedAtEnd = false);

        private sealed record GridScrollState(
            IScrollPattern? ScrollPattern,
            IRangeValuePattern? RangeValuePattern,
            AutomationElement? BackwardButton,
            AutomationElement? ForwardButton,
            AutomationElement? Root,
            AutomationElement? ScrollBar,
            AutomationElement? Thumb);

        private sealed record MaterializedCellEditor(
            AutomationElement Cell,
            AutomationElement Editor);

        private sealed record IndexedFlaUiRow(int RowIndex, IReadOnlyList<AutomationElement> Cells);
    }

    private sealed record VisualGridCellCandidate(
        AutomationElement Element,
        string? AutomationId,
        int RowIndex,
        int ColumnIndex);

    private sealed record VisualGridCellRow(
        int RowIndex,
        IReadOnlyList<AutomationElement> Cells);

    private static void ExecuteFlaUiSearchPickerSelection(
        AutomationElement input,
        Func<TimeSpan, AutomationElement?> resolveResults,
        Func<AutomationElement?> resolveOpenButton,
        string searchText,
        string itemText,
        int timeoutMs,
        string targetDescription)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(resolveResults);
        ArgumentNullException.ThrowIfNull(resolveOpenButton);
        ArgumentException.ThrowIfNullOrWhiteSpace(searchText);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);

        var stopwatch = Stopwatch.StartNew();
        TimeSpan Remaining()
        {
            var remaining = TimeSpan.FromMilliseconds(timeoutMs) - stopwatch.Elapsed;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        TimeSpan BoundedPopupWait(TimeSpan maximum)
        {
            var remaining = Remaining();
            if (remaining <= TimeSpan.Zero || maximum <= TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            var reserve = TimeSpan.FromMilliseconds(Math.Min(300, remaining.TotalMilliseconds / 3));
            var available = remaining - reserve;
            return available <= TimeSpan.Zero
                ? TimeSpan.FromMilliseconds(Math.Max(1, remaining.TotalMilliseconds / 2))
                : available < maximum ? available : maximum;
        }

        new FlaUiTextBoxControl(input.AsTextBox()).Enter(searchText);
        var inputEnteredAt = stopwatch.Elapsed;

        var initialWait = BoundedPopupWait(TimeSpan.FromMilliseconds(500));

        var results = resolveResults(initialWait);
        var initialResultsResolvedAt = stopwatch.Elapsed;
        TimeSpan? openInvokedAt = null;
        if (results is null && Remaining() > TimeSpan.Zero)
        {
            var openButton = resolveOpenButton();
            if (openButton is not null)
            {
                new FlaUiButtonControl(openButton.AsButton()).Invoke();
                openInvokedAt = stopwatch.Elapsed;
            }

            results = resolveResults(BoundedPopupWait(TimeSpan.FromSeconds(1)));
        }
        var resultsResolvedAt = stopwatch.Elapsed;

        if (results is null)
        {
            throw new InvalidOperationException(
                $"Search picker in {targetDescription} does not expose configured results.");
        }

        var selectionTimeout = Remaining();
        if (selectionTimeout <= TimeSpan.Zero)
        {
            throw new TimeoutException(
                $"Search picker in {targetDescription} exhausted its timeout before selecting '{itemText}'. "
                + $"Stages: input={inputEnteredAt.TotalMilliseconds:0}ms; "
                + $"initial-results={initialResultsResolvedAt.TotalMilliseconds:0}ms; "
                + $"open={(openInvokedAt?.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) ?? "not-invoked")}ms; "
                + $"results={resultsResolvedAt.TotalMilliseconds:0}ms; timeout={timeoutMs}ms.");
        }

        if (TryRead(() => results.ControlType) == ControlType.List)
        {
            new FlaUiListBoxControl(results.AsListBox(), () => resolveResults(TimeSpan.Zero))
                .SelectItem(itemText, selectionTimeout);
            return;
        }

        if (TryRead(() => results.ControlType) == ControlType.ComboBox)
        {
            new FlaUiComboBoxControl(results.AsComboBox()).SelectItem(itemText, selectionTimeout);
            return;
        }

        throw new InvalidOperationException(
            $"Search picker results in {targetDescription} are neither a ListBox nor a ComboBox.");
    }

    private static bool TryDoubleClick(AutomationElement element, out Exception? exception, int? timeoutMs = null)
    {
        try
        {
            var options = new PointerClickOptions { ClickCount = 2 };
            if (timeoutMs is { } remaining)
                options = options with { Timeout = TimeSpan.FromMilliseconds(remaining) };
            DesktopPointer.ClickPrepared(() => element, target =>
            {
                TryScrollIntoView(target);
                TryFocus(target);
            }, options: options);
            exception = null;
            return true;
        }
        catch (Exception mouseException) when (!DesktopPointer.IsTerminalFailure(mouseException))
        {
            try
            {
                if (TrySendDoubleClickToContainingWindow(element))
                {
                    exception = null;
                    return true;
                }
            }
            catch (Exception nativeException) when (!DesktopPointer.IsTerminalFailure(nativeException))
            {
                exception = new AggregateException(
                    "The standard and native double-click paths both failed.",
                    mouseException,
                    nativeException);
                return false;
            }

            exception = mouseException;
            return false;
        }
    }

    internal static void SelectAndConfirmGridRow(
        AutomationElement target,
        AutomationElement? selectionContainer,
        int timeoutMs,
        string description,
        Func<AutomationElement?> refreshTarget,
        Func<AutomationElement?>? refreshSelectionContainer = null,
        Func<AutomationElement, bool>? isCurrentRowMatch = null) =>
        GridRowSelection.SelectAndConfirm(
            target,
            selectionContainer,
            timeoutMs,
            description,
            refreshTarget,
            refreshSelectionContainer,
            isCurrentRowMatch);

    private static System.Drawing.Point GetVisibleGridCellCenter(AutomationElement element)
    {
        var clipBounds = new List<System.Drawing.Rectangle>();
        var owningWindowFound = false;
        for (var ancestor = TryRead(() => element.Parent);
             ancestor is not null;
             ancestor = TryRead(() => ancestor.Parent))
        {
            var bounds = TryRead(() => ancestor.BoundingRectangle);
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                clipBounds.Add(bounds);
            }

            if (TryRead(() => ancestor.ControlType) == ControlType.Window)
            {
                owningWindowFound = true;
                break;
            }
        }

        if (!owningWindowFound)
        {
            throw new InvalidOperationException(
                "The grid cell has no owning window for visible pointer input.");
        }

        return GridCellClickGeometry.CenterOfVisibleIntersection(
            element.BoundingRectangle,
            clipBounds);
    }

    private static System.Drawing.Point GetBoundsCenter(AutomationElement element)
    {
        var bounds = element.BoundingRectangle;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new InvalidOperationException(
                "The automation element does not expose visible bounds for mouse input.");
        }

        return new System.Drawing.Point(
            bounds.Left + bounds.Width / 2,
            bounds.Top + bounds.Height / 2);
    }

    private static void TryScrollIntoView(AutomationElement element)
    {
        try
        {
            if (element.Patterns.ScrollItem.IsSupported)
            {
                BorrowedWindowScope.Send(element, () => element.Patterns.ScrollItem.Pattern.ScrollIntoView());
            }
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
            // Some visual bridge elements expose no scroll pattern; double-click can still work.
        }
    }

    private static bool RevealInAncestorScrollViewport(
        AutomationElement element,
        Stopwatch stopwatch,
        int timeoutMs,
        bool fullyVisible = false)
    {
        var bounds = TryRead(() => element.BoundingRectangle);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        var moved = false;
        for (var ancestor = TryRead(() => element.Parent);
             ancestor is not null && TryRead(() => ancestor.ControlType) != ControlType.Window;
             ancestor = TryRead(() => ancestor.Parent))
        {
            var scroll = TryRead(() => ancestor.Patterns.Scroll.PatternOrDefault);
            if (scroll?.VerticallyScrollable.ValueOrDefault != true)
            {
                continue;
            }

            var viewport = TryRead(() => ancestor.BoundingRectangle);
            bool IsWithinViewport() => bounds.Top >= viewport.Top && bounds.Top < viewport.Bottom
                && (!fullyVisible || bounds.Bottom <= viewport.Bottom || bounds.Height > viewport.Height);
            if (viewport.Width <= 0 || viewport.Height <= 0
                || IsWithinViewport())
            {
                continue;
            }

            TryScrollIntoView(element);
            bounds = TryRead(() => element.BoundingRectangle);
            if (IsWithinViewport())
            {
                moved = true;
                continue;
            }

            var previous = TryRead(() => scroll.VerticalScrollPercent.ValueOrDefault);
            var viewSize = TryRead(() => scroll.VerticalViewSize.ValueOrDefault);
            var scrollableHeight = viewSize is > 0 and < 100
                ? viewport.Height * (100 / viewSize - 1)
                : 0;
            var distance = fullyVisible && bounds.Top >= viewport.Top && bounds.Height <= viewport.Height
                ? bounds.Bottom - viewport.Bottom
                : bounds.Top - viewport.Top;
            var requested = scrollableHeight > 0 && previous >= 0
                ? Math.Clamp(previous + distance * 100 / scrollableHeight, 0, 100)
                : double.NaN;
            var issued = !double.IsNaN(requested) && Math.Abs(requested - previous) > 0.01
                ? TryRead(() =>
                {
                    BorrowedWindowScope.Send(ancestor, () => scroll.SetScrollPercent(-1, requested));
                    return true;
                })
                : TryRead(() =>
                {
                    BorrowedWindowScope.Send(ancestor, () => scroll.Scroll(
                        ScrollAmount.NoAmount,
                        bounds.Top >= viewport.Bottom || fullyVisible && bounds.Bottom > viewport.Bottom
                            ? ScrollAmount.LargeIncrement
                            : ScrollAmount.LargeDecrement));
                    return true;
                });
            if (!issued)
            {
                continue;
            }

            var deadline = Math.Min(timeoutMs, stopwatch.ElapsedMilliseconds + 300);
            do
            {
                bounds = TryRead(() => element.BoundingRectangle);
                if (IsWithinViewport())
                {
                    moved = true;
                    break;
                }

                var remaining = (int)(deadline - stopwatch.ElapsedMilliseconds);
                if (remaining <= 0)
                {
                    break;
                }

                Thread.Sleep(Math.Min(20, remaining));
            }
            while (true);
        }

        return moved;
    }

    private static void PrepareForPhysicalInput(AutomationElement target, AutomationElement? fallbackWindow,
        PointerPhaseTrace? profile = null)
    {
        profile?.Mark("prepare-find-window");
        var window = EnumerateAncestorsAndSelf(target)
            .FirstOrDefault(static candidate => TryRead(() => candidate.ControlType) == ControlType.Window);
        profile?.Mark("prepare-set-foreground");
        _ = TryRead(() =>
        {
            if (BorrowedWindowScope.Current is null) (window ?? fallbackWindow ?? target).SetForeground();
            return true;
        });
        if (window is not null)
        {
            profile?.Mark("prepare-focus-window");
            TryFocus(window);
        }
        profile?.Mark("prepare-focus-target");
        TryFocus(target);
    }

    private static IEnumerable<AutomationElement> EnumerateAncestorsAndSelf(AutomationElement element)
    {
        for (var current = element; current is not null; current = TryRead(() => current.Parent))
            yield return current;
    }

    private static void TryFocus(AutomationElement element)
    {
        try
        {
            BorrowedWindowScope.Send(element, () => element.Focus());
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
            // Focus is best-effort before the mouse gesture.
        }
    }

    private sealed class FlaUiVisualGridRowControl : IGridRowControl
    {
        private readonly AutomationElement _inner;

        public FlaUiVisualGridRowControl(AutomationElement inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public IReadOnlyList<IGridCellControl> Cells =>
            ReadCells().Select(cell => (IGridCellControl)new FlaUiVisualGridCellControl(cell)).ToArray();

        internal AutomationElement[] ReadAutomationCells() => ReadCells();

        private AutomationElement[] ReadCells()
        {
            var rowAutomationId = TryRead(() => _inner.AutomationId);
            if (string.IsNullOrWhiteSpace(rowAutomationId))
            {
                return Array.Empty<AutomationElement>();
            }

            var cellPrefix = $"{rowAutomationId}_Cell";
            return FindAutomationDescendants(_inner)
                .Where(candidate => IsVisualGridCell(candidate, cellPrefix))
                .OrderBy(candidate => ParseVisualGridIndex(TryRead(() => candidate.AutomationId), "_Cell"))
                .ToArray();
        }
    }

    private sealed class FlaUiVisualGridCellBackedRowControl : IGridRowControl
    {
        private readonly IReadOnlyList<AutomationElement> _cells;

        public FlaUiVisualGridCellBackedRowControl(IReadOnlyList<AutomationElement> cells)
        {
            _cells = cells ?? throw new ArgumentNullException(nameof(cells));
        }

        public IReadOnlyList<IGridCellControl> Cells =>
            _cells.Select(cell => (IGridCellControl)new FlaUiVisualGridCellControl(cell)).ToArray();
    }

    private sealed class FlaUiVisualGridCellControl : IGridCellValueControl
    {
        private readonly AutomationElement _inner;

        public FlaUiVisualGridCellControl(AutomationElement inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public string Value => ReadVisualGridCellText(_inner) ?? string.Empty;

        public GridCellValueSnapshot ValueSnapshot => new(Value, Value) { IsDisplayOnly = true };
    }
}
