using System.Reflection;
using AppAutomation.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.VisualTree;
using NativeListBox = global::Avalonia.Controls.ListBox;
using NativeListBoxItem = global::Avalonia.Controls.ListBoxItem;
using NativeTextBlock = global::Avalonia.Controls.TextBlock;

namespace AppAutomation.Avalonia.Headless.Internal.AutomationModel;

/// <summary>Short-lived captions proven against the current list, without realizing its offscreen rows.</summary>
internal sealed class ListBoxCaptionSnapshot
{
    private const string NativeComboPopup = "Eremex.AvaloniaUI.Controls.Editors.Visuals.ComboBoxPopupControl";
    private const string NativeDisplayTemplate = "Eremex.AvaloniaUI.Controls.Editors.DisplayValueDefaultTemplate";
    private static readonly PropertyInfo? SelectorTargetType = typeof(Selector).GetProperty("TargetType",
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly Type? TypeNameSelector = typeof(Selector).Assembly.GetType("Avalonia.Styling.TypeNameAndClassSelector");
    private static readonly PropertyInfo? SelectorIsConcreteType = TypeNameSelector?.GetProperty("IsConcreteType");
    private static readonly PropertyInfo? SelectorName = TypeNameSelector?.GetProperty("Name");

    private readonly NativeListBox _list;
    private readonly object? _source;
    private readonly IDataTemplate? _template;
    private readonly BindingBase? _binding;

    private ListBoxCaptionSnapshot(NativeListBox list, Control? popup, object?[] items, string[] captions)
    {
        _list = list;
        _source = list.ItemsSource;
        _template = list.ItemTemplate;
        _binding = list.DisplayMemberBinding;
        Popup = popup;
        Items = items;
        Captions = captions;
    }

    internal Control? Popup { get; }
    internal object?[] Items { get; }
    internal string[] Captions { get; }

    internal static ListBoxCaptionSnapshot? TryRead(NativeListBox list, Action check, bool compareTrimmed = false)
    {
        if (!list.IsAttachedToVisualTree() || !list.IsEffectivelyVisible || list.Items.Count == 0)
            return null;

        var template = list.ItemTemplate;
        var popup = FindDefaultPopup(list, template);
        var binding = popup is null ? list.DisplayMemberBinding as ReflectionBinding : null;
        if (popup is null && (template is not null || list.GetType() != typeof(NativeListBox)
            || list.ItemContainerTheme is not null || !IsDirectBinding(binding)))
            return null;

        var realized = list.GetRealizedContainers().ToArray();
        if (realized.Length == 0 || realized.Length >= list.Items.Count
            || popup is null && realized.Any(container => container.GetType() != typeof(NativeListBoxItem) || container.Theme is not null)
            || ReadNameBindingPaths(list.Styles) is not { } namePaths
            || HasInheritedCaptionOverride(list, realized))
            return null;

        check();
        var items = list.Items.Cast<object?>().ToArray();
        var captions = new string[items.Length];
        for (var index = 0; index < items.Length; index++)
        {
            check();
            if (items[index] is not { } item || item is Control) return null;
            var caption = binding is not null ? ReadBoundText(binding, item)
                : template!.Match(item) && template.Build(item) is NativeTextBlock block ? block.Text : null;
            if (string.IsNullOrWhiteSpace(caption)) return null;

            foreach (var path in namePaths)
            {
                if (!GridPropertyValueReader.TryReadPath(item, path, out var value)
                    || value is not string name || !CaptionEquals(name, caption))
                    return null;
            }
            captions[index] = caption;
        }

        foreach (var container in realized)
        {
            check();
            var index = list.IndexFromContainer(container);
            if ((uint)index >= (uint)items.Length || !container.IsAttachedToVisualTree()
                || !CaptionEquals(ListItemCaptionReader.ReadVisualCaption(container), captions[index]))
                return null;
        }

        check();
        return new ListBoxCaptionSnapshot(list, popup, items, captions);

        bool CaptionEquals(string? left, string right) => compareTrimmed
            ? string.Equals(left?.Trim(), right.Trim(), StringComparison.Ordinal)
            : string.Equals(left, right, StringComparison.Ordinal);
    }

    internal bool OwnsLiveRow(int index, Control container) =>
        _list.IsAttachedToVisualTree() && ReferenceEquals(_list.ItemsSource, _source) && _list.Items.Count == Items.Length
        && ReferenceEquals(_list.ItemTemplate, _template) && ReferenceEquals(_list.DisplayMemberBinding, _binding)
        && (Popup is null || _list.GetVisualAncestors().Contains(Popup))
        && _list.IndexFromContainer(container) == index && ReferenceEquals(_list.Items[index], Items[index]);

    private static Control? FindDefaultPopup(NativeListBox list, IDataTemplate? template)
    {
        if (list.Name != "PART_ItemsSelector" || list.DisplayMemberBinding is not null
            || template?.GetType().FullName != NativeDisplayTemplate)
            return null;

        var popup = list.GetVisualAncestors().OfType<Control>()
            .FirstOrDefault(candidate => candidate.GetType().FullName == NativeComboPopup);
        return popup is not null && popup.GetType().Assembly == template.GetType().Assembly
            && ReferenceEquals(popup.GetType().GetProperty("ItemTemplate")?.GetValue(popup), template) ? popup : null;
    }

    private static string? ReadBoundText(ReflectionBinding binding, object item)
    {
        var text = new NativeTextBlock { DataContext = item };
        using var subscription = text.Bind(NativeTextBlock.TextProperty, binding);
        return text.Text;
    }

    private static bool IsDirectBinding(ReflectionBinding? binding) =>
        binding is not null && (binding.GetType() == typeof(Binding) || binding.GetType() == typeof(ReflectionBinding))
        && binding.Mode is BindingMode.Default or BindingMode.OneWay && binding.Delay == 0 && binding.Converter is null
        && binding.RelativeSource is null && string.IsNullOrEmpty(binding.ElementName) && string.IsNullOrEmpty(binding.StringFormat)
        && (binding.Source is null || ReferenceEquals(binding.Source, AvaloniaProperty.UnsetValue))
        && !string.IsNullOrEmpty(binding.Path)
        && binding.Path.Split('.').All(part => part.Length > 0 && part.All(ch => char.IsLetterOrDigit(ch) || ch == '_'));

    private static List<string>? ReadNameBindingPaths(Styles styles)
    {
        var result = new List<string>();
        foreach (var declaration in styles)
        {
            if (declaration is not Style { Children.Count: 0 } style) return null;
            foreach (var entry in style.Setters)
            {
                // A local name binding is harmless only if it agrees for every row, not just for the viewport.
                if (entry is not Setter { Value: ReflectionBinding binding } setter || setter.Property != AutomationProperties.NameProperty
                    || !IsDirectBinding(binding))
                    return null;

                result.Add(binding.Path);
            }
        }
        return result;
    }

    private static bool HasInheritedCaptionOverride(NativeListBox list, Control[] realized)
    {
        // A style on an ancestor can override the caption even for only one unrealized item.
        // Ignore an override only when the framework can prove its target type is unrelated.
        var targets = realized.SelectMany(row => row.GetVisualDescendants().Prepend(row))
            .Select(element => (Type: element.StyleKey ?? element.GetType(), element.Name))
            .Append((Type: typeof(NativeTextBlock), Name: (string?)null)).Distinct().ToArray();
        var scopes = list.GetLogicalAncestors().OfType<StyledElement>()
            .Concat(list.GetVisualAncestors().OfType<StyledElement>()).Distinct();
        return scopes.Any(scope => OverridesCaption(scope.Styles))
            || Application.Current is { } app && OverridesCaption(app.Styles);

        bool OverridesCaption(IStyle style)
        {
            if (style is Style rule && rule.Setters.OfType<Setter>().Any(AffectsCaption))
            {
                if (rule.Selector is not { } selector || SelectorTargetType?.GetValue(selector) is not Type target)
                    return true;
                // A fixed template has the same part names in every row. Do not mistake unrelated
                // styles for other named parts (such as an editor watermark) for caption overrides.
                var known = TypeNameSelector?.IsInstanceOfType(selector) == true;
                var exact = known && SelectorIsConcreteType?.GetValue(selector) is true;
                var name = known ? SelectorName?.GetValue(selector) as string : null;
                if (targets.Any(key => (exact ? key.Type == target : target.IsAssignableFrom(key.Type))
                    && (name is null || key.Name == name))) return true;
            }
            return style.Children.Any(OverridesCaption);
        }

        static bool AffectsCaption(Setter setter) => setter.Property == AutomationProperties.NameProperty
            || setter.Property == NativeTextBlock.TextProperty || setter.Property == ContentControl.ContentProperty
            || setter.Property == ContentControl.ContentTemplateProperty || setter.Property == ContentPresenter.ContentTemplateProperty
            || setter.Property == StyledElement.DataContextProperty || setter.Property == StyledElement.ThemeProperty
            || setter.Property == TemplatedControl.TemplateProperty || setter.Property == Visual.IsVisibleProperty;
    }
}
