using System.Collections.Specialized;
using AppAutomation.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using NativeListBox = global::Avalonia.Controls.ListBox;

namespace AppAutomation.Avalonia.Headless.Internal.AutomationModel;

internal static class ListItemCaptionReader
{
    public static T ReadSnapshot<T>(ItemsControl itemsControl, Func<Func<int, string?>, T> read,
        int timeoutMs = 5000) =>
        ReadCaptionSnapshot(itemsControl, snapshot => read(snapshot.ReadCaption), timeoutMs);

    private static T ReadCaptionSnapshot<T>(ItemsControl itemsControl, Func<Snapshot, T> read, int timeoutMs) =>
        ReadSnapshotCore(itemsControl, read, UiOperationTimeoutBudget.Start(timeoutMs, "list snapshot read"), selectionSnapshot: false);

    internal static T ReadListSnapshot<T>(NativeListBox list, Func<Snapshot, T> read,
        int timeoutMs = 5000, bool compareTrimmed = false) =>
        ReadCaptionSnapshot(list, snapshot =>
        {
            if (ListBoxCaptionSnapshot.TryRead(list, snapshot.Check, compareTrimmed) is not { } projection)
                return read(snapshot);
            return read(snapshot with
            {
                Projection = projection,
                ReadCaption = index =>
                {
                    snapshot.Check();
                    return projection.Captions[index];
                }
            });
        }, timeoutMs);

    internal static T ReadSelectionSnapshot<T>(ItemsControl itemsControl, Func<Snapshot, T> read,
        int timeoutMs = 10_000) => ReadSnapshotCore(itemsControl, read,
            UiOperationTimeoutBudget.Start(timeoutMs, "list snapshot read"), selectionSnapshot: true);

    internal static bool ContainsCaption(NativeListBox list, string expectedText, UiOperationTimeoutBudget budget) =>
        ReadSnapshotCore(list, snapshot =>
        {
            var checkedRows = new HashSet<int>();
            UiControlResolutionException? unreadable = null;
            bool MatchesCaption(string? caption) => (caption ?? string.Empty).Contains(expectedText, StringComparison.Ordinal);
            bool Matches(int index)
            {
                try
                {
                    return MatchesCaption(snapshot.ReadCaption(index));
                }
                catch (UiControlResolutionException exception) when (exception.IsTransient)
                {
                    unreadable = exception;
                    return false;
                }
            }

            // A visible match does not require resolving any offscreen captions.
            foreach (var container in list.GetRealizedContainers().ToArray())
            {
                snapshot.Check();
                var index = list.IndexFromContainer(container);
                if (index >= 0 && container.IsAttachedToVisualTree() && checkedRows.Add(index) && Matches(index))
                    return true;
            }

            if (ListBoxCaptionSnapshot.TryRead(list, snapshot.Check) is { } projection)
                return projection.Captions.Any(MatchesCaption);

            for (var index = 0; index < list.Items.Count; index++)
            {
                snapshot.Check();
                if (!checkedRows.Contains(index) && Matches(index))
                    return true;
            }

            if (unreadable is not null) throw unreadable;
            return false;
        }, budget, selectionSnapshot: false);

    internal sealed record Snapshot(Func<int, string?> ReadCaption, Func<int, Control> RequireContainer,
        Action Check, Action BeginMutation, ListBoxCaptionSnapshot? Projection = null);

    private static T ReadSnapshotCore<T>(ItemsControl itemsControl, Func<Snapshot, T> read,
        UiOperationTimeoutBudget budget, bool selectionSnapshot)
    {
        var changed = false;
        var mutationStarted = false;
        void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => changed = true;
        void Check()
        {
            if (changed)
                throw new ItemsChangedDuringReadException();
            _ = budget.Remaining;
        }
        void BeginMutation()
        {
            Check();
            mutationStarted = true;
        }
        string? ReadAt(int index)
        {
            Check();
            var caption = itemsControl is global::Avalonia.Controls.ComboBox combo
                ? ReadComboBoxCaption(combo, index)
                : ReadListBoxCaption(itemsControl, index, Check, selectionSnapshot ? RequireContainer : null);
            Check();
            return caption;
        }
        Control RequireContainer(int index)
        {
            Check();
            if (FindContainer() is { } existing) return existing;

            // Settle deferred item updates before accepting a revealed row. Selection
            // auto-scroll can displace it, so reveal once more after those jobs settle.
            if (Reveal() is { } realized) return realized;
            if (Reveal() is { } retried) return retried;

            throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                $"List '{AutomationProperties.GetAutomationId(itemsControl)}' item at index {index} did not realize a live container.");

            Control? FindContainer() => itemsControl.ContainerFromIndex(index) is { } container
                && container.IsAttachedToVisualTree() && itemsControl.IndexFromContainer(container) == index
                    ? container : null;

            Control? Reveal()
            {
                RevealItem(itemsControl, index, Check);
                return FindContainer();
            }
        }

        var snapshot = new Snapshot(ReadAt, RequireContainer, Check, BeginMutation);
        itemsControl.Items.CollectionChanged += OnItemsChanged;
        try
        {
            while (true)
            {
                itemsControl.Dispatcher.RunJobs();
                changed = false;

                try
                {
                    Check();
                    var result = read(snapshot);
                    Check();
                    return result;
                }
                catch (ItemsChangedDuringReadException) when (!mutationStarted)
                {
                    // Retry only a proven collection change, never an unreadable caption.
                    _ = budget.Remaining;
                }
                catch (ItemsChangedDuringReadException error)
                {
                    throw new InvalidOperationException("The list changed after selection started.", error);
                }
            }
        }
        finally
        {
            itemsControl.Items.CollectionChanged -= OnItemsChanged;
        }
    }

    private static string? ReadListBoxCaption(ItemsControl list, int index, Action check,
        Func<int, Control>? requireContainer)
    {
        var item = list.Items[index];
        if (item is null)
        {
            return null;
        }

        var requiresContainer = list.ItemTemplate is not null || list.DisplayMemberBinding is not null || item is Control;
        var container = requireContainer is not null && requiresContainer
            ? requireContainer(index) : list.ContainerFromIndex(index);
        if (container is null && requiresContainer)
        {
            RevealItem(list, index, check);
            container = list.ContainerFromIndex(index);
        }

        check();
        return ReadRealizedListBoxCaption(list, index, container) ?? throw UnreadableCaption(list, index);
    }

    private static void RevealItem(ItemsControl list, int index, Action check)
    {
        check();
        list.ScrollIntoView(index);
        list.UpdateLayout();
        list.Dispatcher.RunJobs();
        list.UpdateLayout();
        check();
    }

    internal static string? ReadRealizedListBoxCaption(ItemsControl list, int index, Control? container)
    {
        if (list.Items[index] is not { } item) return null;
        return list.DisplayMemberBinding is not null && item is not Control
            ? container is null ? null : ReadVisualCaption(container)
            : ReadItemCaption(item, list.ItemTemplate, container: container);
    }

    private static string? ReadComboBoxCaption(global::Avalonia.Controls.ComboBox combo, int index)
    {
        if (combo.Items[index] is not { } item) return null;
        var binding = item is Control ? null : combo.DisplayMemberBinding;
        var template = binding is null && item is not Control ? combo.FindDataTemplate(item, combo.ItemTemplate) : null;
        return ReadItemCaption(item, template, container: combo.ContainerFromIndex(index), display: binding is null ? null : ReadBinding)
            ?? throw UnreadableCaption(combo, index);

        string? ReadBinding(object value) => new global::Avalonia.Controls.TextBlock
        {
            DataContext = value,
            [!global::Avalonia.Controls.TextBlock.TextProperty] = binding!
        }.Text;
    }

    internal static string? ReadItemCaption(object item, IDataTemplate? template = null, string? displayMember = null,
        Control? container = null, Func<object, string?>? display = null)
    {
        var contentHost = item as ContentControl;
        var content = contentHost is null ? item : contentHost.Content;
        var ignoredText = content is not null && !HasDisplayString(content) ? content.GetType().FullName : null;
        if ((container ?? item as Control) is { } root && ReadVisualCaption(root, ignoredText) is { } visible)
            return visible;
        if (content is null) return null;
        if (content is Control visual) return ReadVisualCaption(visual);

        // A self-container may not have been templated yet. Render its content template in a
        // detached presenter instead of opening the popup or reparenting an existing control.
        var effectiveTemplate = contentHost?.ContentTemplate ?? (item is Control ? null : template);
        if (effectiveTemplate is not null) return ReadTemplatedCaption(content, effectiveTemplate, ignoredText);
        if (display is not null) return display(content);
        if (!string.IsNullOrWhiteSpace(displayMember) && contentHost is null)
            return GridPropertyValueReader.TryReadPath(item, displayMember, out var value) ? ReadScalarCaption(value) : null;
        return ReadScalarCaption(content);
    }

    private static string? ReadScalarCaption(object? value) => value is not null && HasDisplayString(value) ? value.ToString() : null;

    private static string? ReadTemplatedCaption(object item, IDataTemplate template, string? ignoredText)
    {
        var presenter = new ContentPresenter { Content = item, ContentTemplate = template };
        presenter.UpdateChild();
        return ReadVisualCaption(presenter, ignoredText);
    }

    internal static string? ReadVisualCaption(Control root, string? ignoredText = null)
    {
        var controls = EnumerateShown(root).OfType<Control>().ToArray();
        var accessibleName = controls.Select(AutomationProperties.GetName)
            .FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name));
        if (accessibleName is not null) return accessibleName;

        var text = controls.OfType<global::Avalonia.Controls.TextBlock>().Select(static block => block.Text).ToArray();
        if (text.Length == 0) return null;
        var caption = string.Join(" ", text.Where(static value => !string.IsNullOrWhiteSpace(value)));
        return caption == ignoredText ? null : caption;
    }

    private static IEnumerable<Visual> EnumerateShown(Visual visual)
    {
        if (!visual.IsVisible) yield break;
        yield return visual;
        foreach (var child in visual.GetVisualChildren())
        foreach (var descendant in EnumerateShown(child))
            yield return descendant;
    }

    private static UiControlResolutionException UnreadableCaption(ItemsControl items, int index) =>
        new(UiControlResolutionFailure.Detached,
            $"List '{AutomationProperties.GetAutomationId(items)}' item at index {index} does not expose a readable UI caption. " +
            "Expose the item template text or AutomationProperties.Name on its real container.");

    private sealed class ItemsChangedDuringReadException : Exception;

    private static bool HasDisplayString(object item)
    {
        var declaringType = item.GetType().GetMethod(nameof(ToString), Type.EmptyTypes)?.DeclaringType;
        return declaringType is not null && declaringType != typeof(object) && declaringType != typeof(ValueType);
    }
}
