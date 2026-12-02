using System.Collections;
using System.Reflection;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel;
using Control = global::Avalonia.Controls.Control;
using ListBox = global::Avalonia.Controls.ListBox;
using SelectionMode = global::Avalonia.Controls.SelectionMode;

namespace AppAutomation.Avalonia.Headless.Automation;

internal sealed class HeadlessMultiSelectPopupSnapshot
{
    private readonly ListBoxCaptionSnapshot _captions;

    private HeadlessMultiSelectPopupSnapshot(ListBoxCaptionSnapshot captions, HashSet<int> checkedIndexes)
    {
        _captions = captions;
        Captions = captions.Captions.Select(static caption => caption.Trim()).ToArray();
        CheckedIndexes = checkedIndexes;
    }

    internal string[] Captions { get; }
    internal HashSet<int> CheckedIndexes { get; }

    internal static HeadlessMultiSelectPopupSnapshot? TryRead(ListBox list,
        ListItemCaptionReader.Snapshot read, Func<Control, bool?> readVisibleCheck)
    {
        // The native popup owns a separate selection model until its footer confirms it.
        // Keep this an optional capability; unknown templates still read their live controls.
        if ((list.SelectionMode & SelectionMode.Multiple) == 0
            || ListBoxCaptionSnapshot.TryRead(list, read.Check, compareTrimmed: true) is not { Popup: { } popup } captions)
            return null;

        var checkedIndexes = list.Selection.SelectedIndexes.ToHashSet();
        if (!MatchesPendingSelection(popup, captions.Items, checkedIndexes)) return null;

        foreach (var container in list.GetRealizedContainers())
        {
            read.Check();
            var index = list.IndexFromContainer(container);
            if ((uint)index >= (uint)captions.Items.Length || !captions.OwnsLiveRow(index, container)
                || readVisibleCheck(container) != checkedIndexes.Contains(index))
                return null;
        }

        read.Check();
        return new HeadlessMultiSelectPopupSnapshot(captions, checkedIndexes);
    }

    internal void RequireSameRow(int index, Control container)
    {
        if (!_captions.OwnsLiveRow(index, container))
            throw new InvalidOperationException("The multi-select popup changed while resolving a checkbox row.");
    }

    private static bool MatchesPendingSelection(Control popup, object?[] items, HashSet<int> checkedIndexes)
    {
        var expected = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var index in checkedIndexes)
        {
            if ((uint)index >= (uint)items.Length || items[index] is not { } item || !expected.Add(item)) return false;
        }

        try
        {
            if (popup.GetType().GetMethod("GetSelectedItems", Type.EmptyTypes)?.Invoke(popup, null) is not IEnumerable pending)
                return false;

            foreach (var item in pending)
            {
                if (item is null || !expected.Remove(item)) return false;
            }
            return expected.Count == 0;
        }
        catch (TargetInvocationException)
        {
            return false;
        }
    }
}
