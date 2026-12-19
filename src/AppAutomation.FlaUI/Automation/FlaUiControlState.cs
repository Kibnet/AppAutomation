using AppAutomation.Abstractions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver
{
    private UiStateProbe CreateStateProbe(UiControlDefinition definition) =>
        request => request.Observe<AutomationElement>(definition, _window, FindStateElement,
            element => element.Properties.ItemStatus.ValueOrDefault,
            element => StateVisibility(element, definition),
            first: (parent, locator, kind) => parent.FindFirst(TreeScope.Subtree, CreateCondition(locator, kind)));

    private static bool? StateVisibility(AutomationElement element, UiControlDefinition definition)
    {
        var actual = element.ControlType;
        var matches = definition.ControlType switch
        {
            UiControlType.Button or UiControlType.ToggleButton => actual == ControlType.Button,
            UiControlType.TextBox => actual == ControlType.Edit,
            UiControlType.Label => actual == ControlType.Text,
            UiControlType.CheckBox => actual == ControlType.CheckBox,
            UiControlType.RadioButton => actual == ControlType.RadioButton,
            UiControlType.Slider => actual == ControlType.Slider,
            UiControlType.ProgressBar => actual == ControlType.ProgressBar,
            UiControlType.Calendar => actual == ControlType.Calendar,
            UiControlType.Spinner => actual is ControlType.Spinner or ControlType.Edit,
            UiControlType.DateTimePicker or UiControlType.TimePicker =>
                actual is ControlType.ComboBox or ControlType.Group or ControlType.Custom,
            UiControlType.Expander => actual is ControlType.Group or ControlType.Button,
            UiControlType.Tab => actual == ControlType.Tab,
            UiControlType.TabItem => actual == ControlType.TabItem,
            UiControlType.Tree => actual == ControlType.Tree,
            UiControlType.TreeItem => actual == ControlType.TreeItem,
            UiControlType.Menu => actual is ControlType.Menu or ControlType.MenuBar,
            UiControlType.MenuItem => actual == ControlType.MenuItem,
            UiControlType.ListBox => actual == ControlType.List,
            UiControlType.ComboBox => actual == ControlType.ComboBox,
            UiControlType.Grid or UiControlType.DataGridView => actual is ControlType.DataGrid or ControlType.Table
                || element.AutomationId is { Length: > 0 } id
                    && element.FindAllDescendants().Any(row => IsVisualGridRow(row, id + "_Row")),
            _ => true
        };
        if (!matches)
            throw new InvalidOperationException($"Expected {definition.ControlType} at '{definition.LocatorValue}', found {actual}.");
        return element.Properties.IsOffscreen.TryGetValue(out var offscreen) && !offscreen ? true : null;
    }

    private AutomationElement? FindStateElement(AutomationElement parent, string locator, UiLocatorKind kind)
    {
        var matches = parent.FindAll(TreeScope.Subtree, CreateCondition(locator, kind));
        if (matches.Length > 1)
            throw new InvalidOperationException($"Ambiguous state target '{locator}' in the current scope.");
        return matches.SingleOrDefault();
    }
}
