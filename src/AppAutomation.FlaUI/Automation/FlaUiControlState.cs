using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Input;
using AppAutomation.Windows.Media;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver
{
    private UiStateProbe CreateStateProbe(UiControlDefinition definition) =>
        request => request.IsExistence || definition.StateSource is { OnElement: true } || definition.VirtualizedSearch is not null
            ? ObserveVerifiedState(request, definition)
            : request.Observe<AutomationElement>(definition, _window, FindStateElement,
                element => element.Properties.ItemStatus.ValueOrDefault,
                element => StateVisibility(element, definition),
                first: (parent, locator, kind, _) => parent.FindFirst(TreeScope.Subtree, CreateCondition(locator, kind)));

    private UiStateObservation ObserveVerifiedState(UiStateRequest request, UiControlDefinition definition)
    {
        var borrowed = BorrowedWindowScope.Current;
        borrowed?.Verify();
        var handle = _window.Properties.NativeWindowHandle.Value;
        var process = _window.Properties.ProcessId.Value;
        var original = Identity(_window);
        VerifyWindow();
        try
        {
            if (!request.IsExistence)
                return request.Observe<AutomationElement>(definition, _window, FindStateElement,
                    element => element.Properties.ItemStatus.ValueOrDefault,
                    element => StateVisibility(element, definition), identity: Identity);

            var roots = OwnedRoots();
            var result = request.Observe<AutomationElement>(definition, _window, Find,
                element => element.Properties.ItemStatus.Value,
                element => StateVisibility(element, definition), identity: Identity);
            if (result.Value == false && definition.StateSource is null)
                throw new NotSupportedException("UI Automation may omit hidden controls. Confirm absence with WithStateSource and UiStateFact.Absent.");
            if (result.Value == false && !roots.Keys.ToHashSet().SetEquals(OwnedRoots().Keys))
                return new(null, "The set of owned windows changed during observation.");
            return result;

            AutomationElement? Find(AutomationElement parent, string locator, UiLocatorKind kind, bool includeName)
            {
                var condition = CreateLocatorCondition(_conditionFactory, locator, kind, includeName);
                IEnumerable<AutomationElement> search = ReferenceEquals(parent, _window) ? roots.Values : [parent];
                // Never use the interaction path's TryRead/IsOffscreen filters for a negative assertion.
                var matches = search.SelectMany(root => root.FindAll(TreeScope.Subtree, condition))
                    .DistinctBy(Identity).Take(2).ToArray();
                if (matches.Length > 1 && !(definition.ExistenceTargetType == typeof(INotificationControl)
                    && locator == definition.LocatorValue && locator != definition.Scope?.LocatorValue))
                    throw new InvalidOperationException($"Ambiguous control '{locator}' in the current scope.");
                return matches.FirstOrDefault();
            }
        }
        finally
        {
            VerifyWindow();
        }

        static string Identity(AutomationElement element) =>
            element.Properties.RuntimeId.Value is { Length: > 0 } id
                ? string.Join(".", id) : throw new InvalidOperationException("The UIA element has no runtime identity.");

        void VerifyWindow()
        {
            borrowed?.Verify(handle);
            if (!ReferenceEquals(borrowed, BorrowedWindowScope.Current)
                || handle == 0 || process <= 0 || WindowsPointerBackend.WindowProcess(handle) != process
                || _window.Properties.NativeWindowHandle.Value != handle || Identity(_window) != original)
                throw new InvalidOperationException("The original search window is not available.");
        }

        Dictionary<nint, AutomationElement> OwnedRoots()
        {
            var roots = new Dictionary<nint, AutomationElement>();
            // Filter HWNDs before entering UIA. Even a process-filtered UIA query on the
            // desktop can block on unrelated applications and exhaust the wait's budget.
            var windows = new List<nint>();
            if (!DesktopWindowOrder.TryRead(windows))
                throw new InvalidOperationException("Cannot enumerate the current desktop.");
            foreach (var hwnd in windows)
            {
                if (WindowsPointerBackend.WindowProcess(hwnd) != process
                    || !BorrowedWindowScope.BelongsTo(hwnd, handle, process, borrowed))
                    continue;
                var root = hwnd == handle ? _window : _window.Automation.FromHandle(hwnd);
                if (root.Properties.NativeWindowHandle.Value != hwnd || root.Properties.ProcessId.Value != process)
                    throw new InvalidOperationException("Cannot verify ownership of a UIA window.");
                roots.Add(hwnd, root);
            }
            if (!roots.ContainsKey(handle))
                throw new InvalidOperationException("The search window is no longer on the desktop.");
            return roots;
        }
    }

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

    private AutomationElement? FindStateElement(AutomationElement parent, string locator, UiLocatorKind kind, bool includeName)
    {
        var matches = parent.FindAll(TreeScope.Subtree, CreateLocatorCondition(_conditionFactory, locator, kind, includeName));
        if (matches.Length > 1)
            throw new InvalidOperationException($"Ambiguous state target '{locator}' in the current scope.");
        return matches.SingleOrDefault();
    }
}
