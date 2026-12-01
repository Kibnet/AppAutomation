using System.Collections;
using System.Reflection;
using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Data;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Control = global::Avalonia.Controls.Control;
using ListBox = global::Avalonia.Controls.ListBox;
using SelectionMode = global::Avalonia.Controls.SelectionMode;
using TextBlock = global::Avalonia.Controls.TextBlock;

namespace AppAutomation.Avalonia.Headless.Automation;

internal sealed class HeadlessMultiSelectPopupSnapshot
{
    private const string NativePopup = "Eremex.AvaloniaUI.Controls.Editors.Visuals.ComboBoxPopupControl";
    private const string NativeDisplayTemplate = "Eremex.AvaloniaUI.Controls.Editors.DisplayValueDefaultTemplate";

    private readonly ListBox _list;
    private readonly Control _popup;
    private readonly object? _source;
    private readonly object _template;
    private readonly object?[] _items;

    private HeadlessMultiSelectPopupSnapshot(ListBox list, Control popup, object template, object?[] items,
        string[] captions, HashSet<int> checkedIndexes)
    {
        _list = list;
        _popup = popup;
        _source = list.ItemsSource;
        _template = template;
        _items = items;
        Captions = captions;
        CheckedIndexes = checkedIndexes;
    }

    internal string[] Captions { get; }
    internal HashSet<int> CheckedIndexes { get; }

    internal static HeadlessMultiSelectPopupSnapshot? TryRead(ListBox list,
        ListItemCaptionReader.Snapshot read, Func<Control, bool?> readVisibleCheck)
    {
        if (list.Name != "PART_ItemsSelector" || (list.SelectionMode & SelectionMode.Multiple) == 0
            || list.DisplayMemberBinding is not null || !list.IsAttachedToVisualTree()
            || list.ItemTemplate is not { } template || template.GetType().FullName != NativeDisplayTemplate)
            return null;

        var containers = list.GetRealizedContainers().ToArray();
        if (containers.Length == 0 || containers.Length >= list.Items.Count)
            return null;

        // The native popup owns a separate selection model until its footer confirms it.
        // Keep this an optional capability; unknown templates still read their live controls.
        var popup = list.GetVisualAncestors().OfType<Control>()
            .FirstOrDefault(candidate => candidate.GetType().FullName == NativePopup);
        if (popup is null || popup.GetType().Assembly != template.GetType().Assembly
            || !ReferenceEquals(popup.GetType().GetProperty("ItemTemplate")?.GetValue(popup), template)
            || ReadNameBindingPaths(list) is not { } namePaths)
            return null;

        read.Check();
        var items = list.Items.Cast<object?>().ToArray();
        var checkedIndexes = list.Selection.SelectedIndexes.ToHashSet();
        if (!MatchesPendingSelection(popup, items, checkedIndexes)) return null;

        var captions = new string[items.Length];
        for (var index = 0; index < items.Length; index++)
        {
            read.Check();
            if (items[index] is not { } item || item is Control
                || !template.Match(item) || template.Build(item) is not TextBlock text
                || string.IsNullOrWhiteSpace(text.Text))
                return null;

            var caption = text.Text.Trim();
            foreach (var path in namePaths)
            {
                if (!GridPropertyValueReader.TryReadPath(item, path, out var value)
                    || value is not string name || !string.Equals(name.Trim(), caption, StringComparison.Ordinal))
                    return null;
            }
            captions[index] = caption;
        }

        foreach (var container in containers)
        {
            read.Check();
            var index = list.IndexFromContainer(container);
            if ((uint)index >= (uint)items.Length || !container.IsAttachedToVisualTree()
                || readVisibleCheck(container) != checkedIndexes.Contains(index)
                || !string.Equals(ListItemCaptionReader.ReadVisualCaption(container)?.Trim(), captions[index], StringComparison.Ordinal))
                return null;
        }

        read.Check();
        return new HeadlessMultiSelectPopupSnapshot(list, popup, template, items, captions, checkedIndexes);
    }

    internal void RequireSameRow(int index, Control container)
    {
        if (!ReferenceEquals(_list.ItemsSource, _source) || _list.Items.Count != _items.Length
            || !ReferenceEquals(_list.ItemTemplate, _template) || !_list.GetVisualAncestors().Contains(_popup)
            || _list.IndexFromContainer(container) != index || !ReferenceEquals(_list.Items[index], _items[index]))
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

    private static List<string>? ReadNameBindingPaths(ListBox list)
    {
        var result = new List<string>();
        foreach (var declaration in list.Styles)
        {
            if (declaration is not Style { Children.Count: 0 } style) return null;
            foreach (var entry in style.Setters)
            {
                // A direct item-name binding is supported only if it agrees with the real
                // display template for every row, including those outside the viewport.
                if (entry is not Setter { Value: Binding binding } setter || setter.Property != AutomationProperties.NameProperty
                    || string.IsNullOrWhiteSpace(binding.Path) || binding.Converter is not null || binding.RelativeSource is not null
                    || !string.IsNullOrEmpty(binding.ElementName) || !string.IsNullOrEmpty(binding.StringFormat)
                    || binding.Source is not null && !ReferenceEquals(binding.Source, AvaloniaProperty.UnsetValue))
                    return null;

                result.Add(binding.Path);
            }
        }
        return result;
    }
}
