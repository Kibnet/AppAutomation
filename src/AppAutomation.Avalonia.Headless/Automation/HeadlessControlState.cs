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
        request => HeadlessRuntime.Dispatch(() => request.Observe<Control>(definition, _window.Native,
            FindStateElement, AutomationProperties.GetItemStatus, control => StateVisibility(control, definition),
            HeadlessGridRuntimeAccess.ReadColumnVisibility,
            (parent, locator, kind) => StateElements(parent, locator, kind).FirstOrDefault()));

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

    private IEnumerable<Control> StateElements(Control parent, string locator, UiLocatorKind kind)
    {
        // Unlike interaction lookups, include hidden visuals but not detached template or popup content.
        var condition = CreateCondition(locator, kind);
        return parent.GetVisualDescendants().OfType<Control>().Prepend(parent).Where(condition.Match);
    }

    private Control? FindStateElement(Control parent, string locator, UiLocatorKind kind)
    {
        var matches = StateElements(parent, locator, kind).Take(2).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException($"Ambiguous state target '{locator}' in the current scope.");
        return matches.SingleOrDefault();
    }
}
