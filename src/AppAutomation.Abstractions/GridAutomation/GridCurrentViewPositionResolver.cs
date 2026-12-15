namespace AppAutomation.Abstractions;

internal static class GridCurrentViewPositionResolver
{
    internal static IReadOnlyDictionary<object, double> ReadVisiblePositions(
        IReadOnlyList<object?> rows,
        IEnumerable<(object Context, double Y, double Height)> visibleContexts,
        string rowPath)
    {
        var knownRows = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var positions = new Dictionary<object, double>(ReferenceEqualityComparer.Instance);
        foreach (var row in rows)
        {
            if (row is null || !knownRows.Add(row)) return positions;
        }

        var rowBounds = new Dictionary<object, (double Top, double Bottom)>(ReferenceEqualityComparer.Instance);
        var cellContexts = new List<(object Row, double Top)>();
        foreach (var (context, y, height) in visibleContexts)
        {
            if (knownRows.Contains(context))
            {
                rowBounds[context] = rowBounds.TryGetValue(context, out var current)
                    ? (Math.Min(y, current.Top), Math.Max(y + height, current.Bottom))
                    : (y, y + height);
            }
            else if (GridPropertyValueReader.TryReadPath(context, rowPath, out var item)
                && item is not null && knownRows.Contains(item))
                cellContexts.Add((item, y));
        }

        foreach (var (row, bounds) in rowBounds) positions.Add(row, bounds.Top);
        foreach (var (row, top) in cellContexts)
        {
            // Recycled containers can show a current row while cached cell contexts still point
            // at a previous row. Use cell metadata only in slots without direct row evidence.
            if (!rowBounds.ContainsKey(row) && !rowBounds.Values.Any(bounds => top >= bounds.Top && top < bounds.Bottom)
                && (!positions.TryGetValue(row, out var currentY) || top < currentY))
                positions[row] = top;
        }
        return positions;
    }

    public static int? FindPosition(
        IReadOnlyList<object?> viewItems,
        IReadOnlyDictionary<object, double> visiblePositions,
        object selectedItem,
        bool hasAuthoritativeView)
    {
        if (!TryValidate(viewItems, visiblePositions, hasAuthoritativeView, out var indexes, out _)
            || !visiblePositions.ContainsKey(selectedItem))
        {
            return null;
        }

        return indexes.TryGetValue(selectedItem, out var index) ? index : null;
    }

    public static (object? Item, bool IsVisible) FindItemAtPosition(
        IReadOnlyList<object?> viewItems,
        IReadOnlyDictionary<object, double> visiblePositions,
        int position,
        bool hasAuthoritativeView)
    {
        return position >= 0
            && TryValidate(viewItems, visiblePositions, hasAuthoritativeView, out _, out var provenCount)
            && position < provenCount
            && viewItems[position] is { } item
                ? (item, visiblePositions.ContainsKey(item))
                : default;
    }

    private static bool TryValidate(
        IReadOnlyList<object?> viewItems,
        IReadOnlyDictionary<object, double> visiblePositions,
        bool hasAuthoritativeView,
        out Dictionary<object, int> indexes,
        out int provenCount)
    {
        indexes = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        provenCount = 0;
        for (var index = 0; index < viewItems.Count; index++)
        {
            if (viewItems[index] is not { } item || !indexes.TryAdd(item, index))
            {
                return false;
            }
        }

        if (visiblePositions.Count == 0)
        {
            return false;
        }

        var orderedVisible = visiblePositions.OrderBy(static pair => pair.Value).ToArray();
        var firstIndex = -1;
        for (var index = 0; index < orderedVisible.Length; index++)
        {
            var visible = orderedVisible[index];
            if (!double.IsFinite(visible.Value)
                || !indexes.TryGetValue(visible.Key, out var viewIndex)
                || index > 0 && (visible.Value - orderedVisible[index - 1].Value < 1
                    || viewIndex != firstIndex + index))
            {
                return false;
            }

            if (index == 0)
            {
                firstIndex = viewIndex;
            }
        }

        if (!hasAuthoritativeView && firstIndex != 0)
        {
            return false;
        }

        provenCount = hasAuthoritativeView ? viewItems.Count : orderedVisible.Length;
        return true;
    }
}
