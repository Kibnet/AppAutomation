using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation.GridAutomation;
using AppAutomation.Avalonia.Headless.Session;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace AppAutomation.Avalonia.Headless.Automation;

public sealed partial class HeadlessControlResolver
{
    private UiStateProbe CreateStateProbe(UiControlDefinition definition) =>
        request => HeadlessRuntime.Dispatch(() =>
        {
            var window = _window.Native;
            void VerifyWindow()
            {
                if ((request.IsExistence || definition.StateSource is { OnElement: true })
                    && (!window.IsVisible || !window.IsAttachedToVisualTree()))
                    throw new InvalidOperationException("The search window is not available.");
            }

            VerifyWindow();
            var result = request.Observe<Control>(definition, window,
                request.IsExistence ? FindAttached : FindStateElement,
                AutomationProperties.GetItemStatus, control => StateVisibility(control, definition),
                HeadlessGridRuntimeAccess.ReadColumnVisibility,
                (parent, locator, kind, _) => StateElements(parent, locator, kind).FirstOrDefault());
            VerifyWindow();
            return result;

            Control? FindAttached(Control parent, string locator, UiLocatorKind kind, bool includeName)
            {
                var normalized = locator.Trim();
                var scoped = definition.Scope is not null;
                var address = new UiControlScope(normalized, kind, includeName);
                var byName = kind == UiLocatorKind.Name && definition.LocatorKind == UiLocatorKind.Name;
                var condition = CreateCondition(locator, kind);
                bool Matches(Control c) => scoped ? MatchesLocator(c, address) : condition.Match(c)
                    || byName && string.Equals(AutomationProperties.GetName(c) ?? c.Name, normalized, StringComparison.OrdinalIgnoreCase)
                    || normalized != locator && MatchesLocator(c, address);
                // Open popup children can be attached to a different visual root. Ignore detached
                // controls retained by templates and items; neither visibility nor enabled is a filter.
                var matches = Internal.AutomationModel.ControlTree.EnumerateDescendants(parent).Prepend(parent)
                    .Where(c => c.IsAttachedToVisualTree() && Matches(c)).Take(2).ToArray();
                if (matches.Length > 1 && !(definition.ExistenceTargetType == typeof(INotificationControl)
                    && locator == definition.LocatorValue && locator != definition.Scope?.LocatorValue))
                    throw new InvalidOperationException($"Ambiguous control '{locator}' in the current scope.");
                return matches.FirstOrDefault();
            }
        });

    private static bool StateVisibility(Control control, UiControlDefinition definition)
    {
        var matches = definition.ControlType switch
        {
            UiControlType.Button => control is Button and not (CheckBox or RadioButton),
            UiControlType.TextBox => control is TextBox,
            UiControlType.Label => control is TextBlock or Label,
            UiControlType.CheckBox => control is CheckBox,
            UiControlType.RadioButton => control is RadioButton,
            UiControlType.ToggleButton => control is global::Avalonia.Controls.Primitives.ToggleButton,
            UiControlType.Slider => control is Slider,
            UiControlType.ProgressBar => control is ProgressBar,
            UiControlType.Calendar => control is Calendar,
            UiControlType.DateTimePicker => control is DatePicker,
            UiControlType.TimePicker => control is TimePicker,
            UiControlType.Spinner => control is NumericUpDown or TextBox,
            UiControlType.Expander => control is Expander,
            UiControlType.Tab => control is TabControl,
            UiControlType.TabItem => control is TabItem,
            UiControlType.Tree => control is TreeView,
            UiControlType.TreeItem => control is TreeViewItem,
            UiControlType.Menu => control is MenuBase,
            UiControlType.MenuItem => control is MenuItem,
            UiControlType.ListBox => control is ListBox,
            UiControlType.ComboBox => control is ComboBox,
            UiControlType.Grid or UiControlType.DataGridView =>
                GridPropertyValueReader.TryReadProperty(control, "Columns", out var columns) && columns is System.Collections.IEnumerable
                || HasVisualGridRows(control),
            _ => true // Generic elements and custom composite roots have no single native type.
        };
        if (!matches)
            throw new InvalidOperationException($"Expected {definition.ControlType} at '{definition.LocatorValue}', found {control.GetType().Name}.");
        return control.IsEffectivelyVisible;
    }

    private static bool HasVisualGridRows(Control root) =>
        AutomationProperties.GetAutomationId(root) is { Length: > 0 } id
        && root.GetVisualDescendants().OfType<Control>().Any(row =>
            IsVisualGridRow(AutomationProperties.GetAutomationId(row), id + "_Row"));

    private IEnumerable<Control> StateElements(Control parent, string locator, UiLocatorKind kind, bool includeName = false)
    {
        // Unlike interaction lookups, include hidden visuals but not detached template or popup content.
        var condition = CreateCondition(locator, kind);
        var name = includeName && kind != UiLocatorKind.Name ? _conditionFactory.ByName(locator) : null;
        return parent.GetVisualDescendants().OfType<Control>().Prepend(parent)
            .Where(control => condition.Match(control) || name?.Match(control) == true);
    }

    private Control? FindStateElement(Control parent, string locator, UiLocatorKind kind, bool includeName)
    {
        var matches = StateElements(parent, locator, kind, includeName).Take(2).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException($"Ambiguous state target '{locator}' in the current scope.");
        return matches.SingleOrDefault();
    }
}
