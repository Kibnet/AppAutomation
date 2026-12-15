using System.Collections;
using System.Reflection;

namespace AppAutomation.Abstractions;

// Accesses the control's public selection surface, never its DataContext or binding source.
internal static class NativeGridSelectionAccess
{
    private const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

    internal static bool SupportsMultiple(object control) =>
        GridPropertyValueReader.TryReadProperty(control, "SelectionMode", out var mode)
        && mode?.ToString() is "Multiple" or "Extended";

    internal static IEnumerable? ReadItems(object control) =>
        GridPropertyValueReader.TryReadProperty(control, "SelectedItems", out var items)
            && items is IEnumerable selection and not string ? selection : null;

    internal static bool TryReadCurrentView(object control, out object?[] items) =>
        TryReadCurrentView(control, dataRowsOnly: false, out items);

    internal static bool TryReadCurrentDataView(object control, out object?[] items) =>
        TryReadCurrentView(control, dataRowsOnly: true, out items);

    private static bool TryReadCurrentView(object control, bool dataRowsOnly, out object?[] items)
    {
        foreach (var property in new[] { "CollectionView", "ItemsView" })
        {
            if (GridPropertyValueReader.TryReadProperty(control, property, out var view)
                && view is IEnumerable sequence and not string)
            {
                items = sequence.Cast<object?>().ToArray();
                return true;
            }
        }

        if (GridPropertyValueReader.TryReadProperty(control, "VisibleRowCount", out var countValue)
            && countValue is int count && count >= 0
            && control.GetType().GetMethod("GetSourceItemByVisibleRowIndex", PublicInstance,
                binder: null, types: [typeof(int)], modifiers: null) is { } getItem)
        {
            // Group slots can return the first data item of their group. Use the native
            // data-row mapping to exclude them, not reference deduplication (real duplicates are ambiguous).
            var getDataRowIndex = dataRowsOnly ? control.GetType().GetMethod("GetRowIndexByVisibleRowIndex",
                PublicInstance, binder: null, types: [typeof(int)], modifiers: null) : null;
            items = Enumerable.Range(0, count)
                .Where(index => getDataRowIndex is null || getDataRowIndex.Invoke(control, [index]) is int and >= 0)
                .Select(index => getItem.Invoke(control, [index]))
                .Where(static item => item is not null).ToArray();
            return true;
        }

        items = [];
        return false;
    }
}
