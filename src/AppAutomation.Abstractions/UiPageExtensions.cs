using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace AppAutomation.Abstractions;

/// <summary>
/// Provides fluent extension methods for interacting with UI controls on page objects.
/// </summary>
/// <remarks>
/// <para>
/// All methods in this class follow a fluent pattern, returning the page instance
/// to enable method chaining. Each method waits for the control to be enabled
/// before performing the action, and validates the result afterward.
/// </para>
/// <para>
/// If an operation fails or times out, a <see cref="UiOperationException"/> is thrown
/// containing detailed diagnostic information including expected/actual values and failure artifacts.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// page.EnterText(p => p.UserName, "testuser")
///     .EnterText(p => p.Password, "secret")
///     .ClickButton(p => p.LoginButton)
///     .WaitUntilNameContains(p => p.StatusLabel, "Welcome");
/// </code>
/// </example>
public static partial class UiPageExtensions
{
    /// <summary>
    /// Enters text into a text box control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the text box control.</param>
    /// <param name="value">The text to enter.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the text box is not enabled or the text was not entered successfully.</exception>
    public static TSelf EnterText<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITextBoxControl>> selector,
        string value,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "text entry");
        var search = new VirtualizedLookup.Command(timeoutMs, budget: budget);
        var textBox = Resolve(selector, page, search, out var current);
        WaitUntil(
            page,
            selector,
            () => string.Equals(current().Text, value, StringComparison.Ordinal),
            timeoutMs,
            $"TextBox '{textBox.AutomationId}' did not reach expected value.",
            expectedValue: value,
            lastObservedValueFactory: () => textBox.Text,
            beforeWait: () =>
            {
                var target = search.InputTarget(current);
                if (target is IBudgetedTextEntry entry)
                    entry.Enter(value, budget);
                else
                    target.Enter(value);
                return budget.Remaining;
            });
        return page;
    }

    /// <summary>
    /// Clicks a button control after waiting for it to be enabled.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the button control.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the button to be enabled.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the button is not enabled within the timeout.</exception>
    public static TSelf ClickButton<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IButtonControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        var button = WaitForInputTarget(page, selector, "Button", timeoutMs, search);
        button.Invoke();
        return page;
    }

    /// <summary>
    /// Sets the checked state of a check box control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the check box control.</param>
    /// <param name="isChecked">The desired checked state.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the check box is not enabled or the state was not changed successfully.</exception>
    public static TSelf SetChecked<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ICheckBoxControl>> selector,
        bool isChecked,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        var checkBox = WaitForInputTarget(page, selector, "CheckBox", timeoutMs, search);
        checkBox.IsChecked = isChecked;
        WaitForCheckedState(page, selector, isChecked, timeoutMs, search);
        return page;
    }

    /// <summary>
    /// Sets the checked state of a radio button control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the radio button control.</param>
    /// <param name="isChecked">The desired checked state.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the radio button is not enabled or the state was not changed successfully.</exception>
    public static TSelf SetChecked<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IRadioButtonControl>> selector,
        bool isChecked,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var radioButton = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => radioButton.IsEnabled,
            timeoutMs,
            $"RadioButton '{radioButton.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={radioButton.IsEnabled}");
        radioButton.IsChecked = isChecked;
        WaitUntil(
            page,
            selector,
            () => radioButton.IsChecked == isChecked,
            timeoutMs,
            $"RadioButton '{radioButton.AutomationId}' did not reach expected checked state.",
            expectedValue: $"IsChecked={isChecked}",
            lastObservedValueFactory: () => $"IsChecked={radioButton.IsChecked}");
        return page;
    }

    /// <summary>
    /// Sets the toggled state of a toggle button control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the toggle button control.</param>
    /// <param name="isToggled">The desired toggled state.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the toggle button is not enabled or the state was not changed successfully.</exception>
    public static TSelf SetToggled<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IToggleButtonControl>> selector,
        bool isToggled,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var toggle = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => toggle.IsEnabled,
            timeoutMs,
            $"Toggle '{toggle.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={toggle.IsEnabled}");
        if (toggle.IsToggled != isToggled)
        {
            toggle.Toggle();
        }

        WaitUntil(
            page,
            selector,
            () => toggle.IsToggled == isToggled,
            timeoutMs,
            $"Toggle '{toggle.AutomationId}' did not reach expected toggled state.",
            expectedValue: $"IsToggled={isToggled}",
            lastObservedValueFactory: () => $"IsToggled={toggle.IsToggled}");
        return page;
    }

    /// <summary>
    /// Idempotently sets the expanded state of an expander.
    /// </summary>
    public static TSelf SetExpanded<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IExpanderControl>> selector,
        bool isExpanded,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "expander");
        var expander = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => expander.IsEnabled,
            budget.RemainingMilliseconds,
            $"Expander '{expander.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={expander.IsEnabled}");

        if (expander.IsExpanded != isExpanded)
        {
            if (isExpanded)
            {
                expander.Expand();
            }
            else
            {
                expander.Collapse();
            }
        }

        WaitUntil(
            page,
            selector,
            () => expander.IsExpanded == isExpanded,
            budget.RemainingMilliseconds,
            $"Expander '{expander.AutomationId}' did not reach the expected expanded state.",
            expectedValue: $"IsExpanded={isExpanded}",
            lastObservedValueFactory: () => $"IsExpanded={expander.IsExpanded}");
        return page;
    }

    /// <summary>
    /// Waits until an expander reaches the requested state.
    /// </summary>
    public static TSelf WaitUntilIsExpanded<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IExpanderControl>> selector,
        bool isExpanded,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var expander = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => expander.IsExpanded == isExpanded,
            timeoutMs,
            $"Expander '{expander.AutomationId}' did not reach the expected expanded state.",
            expectedValue: $"IsExpanded={isExpanded}",
            lastObservedValueFactory: () => $"IsExpanded={expander.IsExpanded}");
        return page;
    }

    /// <summary>
    /// Sets a color picker to a canonical provider-neutral color value.
    /// </summary>
    public static TSelf SetColor<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IColorPickerControl>> selector,
        string color,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var expected = ColorValue.Normalize(color);
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "color-picker");
        var picker = Resolve(selector, page);

        if (picker is IColorPickerOperationControl operationControl)
        {
            operationControl.SetColor(expected, budget.RemainingMilliseconds);
        }
        else
        {
            WaitUntil(
                page,
                selector,
                () => picker.IsEnabled,
                budget.RemainingMilliseconds,
                $"Color picker '{picker.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={picker.IsEnabled}");
            picker.Color = expected;
        }

        if (ColorValue.TryNormalize(picker.Color, out var appliedColor)
            && string.Equals(appliedColor, expected, StringComparison.Ordinal))
        {
            return page;
        }

        WaitUntil(
            page,
            selector,
            () => ColorValue.TryNormalize(picker.Color, out var actual)
                && string.Equals(actual, expected, StringComparison.Ordinal),
            budget.RemainingMilliseconds,
            $"Color picker '{picker.AutomationId}' did not reach the expected color.",
            expectedValue: expected,
            lastObservedValueFactory: () => picker.Color);
        return page;
    }

    /// <summary>
    /// Waits until a color picker exposes the expected canonical color.
    /// </summary>
    public static TSelf WaitUntilColorEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IColorPickerControl>> selector,
        string expected,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var canonical = ColorValue.Normalize(expected);
        var picker = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => ColorValue.TryNormalize(picker.Color, out var actual)
                && string.Equals(actual, canonical, StringComparison.Ordinal),
            timeoutMs,
            $"Color picker '{picker.AutomationId}' did not reach the expected color.",
            expectedValue: canonical,
            lastObservedValueFactory: () => picker.Color);
        return page;
    }

    /// <summary>
    /// Invokes a stable, directly addressable menu item.
    /// </summary>
    public static TSelf InvokeMenuItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IMenuItemControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
        var item = Resolve(selector, page);
        item.Invoke(timeoutMs);
        return page;
    }

    /// <summary>
    /// Opens a control's context menu and invokes one exact root-to-leaf item path.
    /// </summary>
    public static TSelf InvokeContextMenuItem<TSelf, TControl>(
        this TSelf page,
        Expression<Func<TSelf, TControl>> selector,
        IReadOnlyList<string> path,
        int timeoutMs = 5000)
        where TSelf : UiPage
        where TControl : class, IUiControl
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
        var exactPath = MenuPathValue.Normalize(path);
        var owner = Resolve(selector, page);
        if (owner is not IContextMenuOwnerControl contextMenuOwner)
        {
            throw new NotSupportedException(
                $"Runtime '{page.Capabilities.AdapterId}' does not expose context-menu invocation for " +
                $"control '{owner.AutomationId}'.");
        }

        contextMenuOwner.InvokeContextMenuItem(exactPath, timeoutMs);
        return page;
    }

    /// <summary>
    /// Invokes one leaf item through an exact root-to-leaf menu path.
    /// </summary>
    public static TSelf InvokeMenuItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IMenuControl>> selector,
        IReadOnlyList<string> path,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
        var exactPath = MenuPathValue.Normalize(path);
        var menu = Resolve(selector, page);
        menu.InvokeItem(exactPath, timeoutMs);
        return page;
    }

    /// <summary>
    /// Selects an item in a combo box by its display text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the combo box control.</param>
    /// <param name="itemText">The text of the item to select (matched case-insensitively).</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="itemText"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the specified item is not found in the combo box.</exception>
    /// <exception cref="UiOperationException">Thrown when the combo box is not enabled or the item was not selected successfully.</exception>
    public static TSelf SelectComboItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IComboBoxControl>> selector,
        string itemText,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "combo-box selection");

        var comboBox = Resolve(selector, page);
        if (comboBox is ISingleSelectOperationControl operationControl)
        {
            operationControl.SelectLocalItem(itemText, budget);
            return page;
        }

        WaitUntil(
            page,
            selector,
            () => comboBox.IsEnabled,
            budget.RemainingMilliseconds,
            $"ComboBox '{comboBox.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={comboBox.IsEnabled}");
        comboBox.Expand();

        var target = NormalizeLookupText(itemText);
        var index = comboBox.Items
            .Select((item, candidateIndex) => (Item: item, Index: candidateIndex))
            .Where(candidate =>
                string.Equals(NormalizeLookupText(candidate.Item.Text), target, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeLookupText(candidate.Item.Name), target, StringComparison.OrdinalIgnoreCase))
            .Select(static candidate => (int?)candidate.Index)
            .FirstOrDefault();

        if (index is null)
        {
            throw new InvalidOperationException($"ComboBox '{comboBox.AutomationId}' item '{itemText}' was not found. Available items: [{string.Join(", ", comboBox.Items.Select(i => i.Text ?? i.Name))}].");
        }

        SelectComboBoxIndex(comboBox, index.Value, budget);
        WaitUntil(
            page,
            selector,
            () => comboBox.SelectedIndex == index.Value
                || string.Equals(NormalizeLookupText(comboBox.SelectedItem?.Text), target, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeLookupText(comboBox.SelectedItem?.Name), target, StringComparison.OrdinalIgnoreCase),
            budget.RemainingMilliseconds,
            $"ComboBox '{comboBox.AutomationId}' failed to select item.",
            expectedValue: itemText,
            lastObservedValueFactory: () => comboBox.SelectedItem?.Text ?? comboBox.SelectedItem?.Name ?? $"SelectedIndex={comboBox.SelectedIndex}");
        return page;
    }

    internal static void SelectComboBoxIndex(IComboBoxControl comboBox, int index, UiOperationTimeoutBudget budget)
    {
        _ = budget.Remaining;
        if (comboBox is IComboBoxIndexOperationControl timed)
            timed.SelectByIndex(index, budget);
        else
            comboBox.SelectByIndex(index);
    }

    private static void SetSpinnerControlValue(ISpinnerControl spinner, double value, UiOperationTimeoutBudget budget)
    {
        _ = budget.Remaining;
        if (spinner is ISpinnerValueOperationControl timed)
            timed.SetValue(value, budget);
        else
            spinner.Value = value;
    }

    /// <summary>
    /// Sets the value of a slider control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the slider control.</param>
    /// <param name="value">The value to set.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the slider is not enabled or the value was not set successfully.</exception>
    public static TSelf SetSliderValue<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ISliderControl>> selector,
        double value,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var slider = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => slider.IsEnabled,
            timeoutMs,
            $"Slider '{slider.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={slider.IsEnabled}");
        slider.Value = value;
        WaitUntil(
            page,
            selector,
            () => Math.Abs(slider.Value - value) < 0.001,
            timeoutMs,
            $"Slider '{slider.AutomationId}' did not reach expected value.",
            expectedValue: value.ToString(CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => slider.Value.ToString(CultureInfo.InvariantCulture));
        return page;
    }

    /// <summary>
    /// Sets a numeric value in a spinner-like text box control by entering the value as text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the text box control used as a spinner.</param>
    /// <param name="value">The numeric value to set.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control is not enabled or the value was not set successfully.</exception>
    public static TSelf SetSpinnerValue<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ISpinnerControl>> selector,
        double value,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage => SetSpinnerValueCore(page, selector, value, timeoutMs, exact: false);

    /// <summary>Sets a decimal in a spinner, rejecting lossy conversion and verifying the exact reported value.</summary>
    public static TSelf SetSpinnerValueExact<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ISpinnerControl>> selector,
        decimal value,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage => SetSpinnerValueCore(page, selector, RecordedValueGenerator.ToExactDouble(value),
            timeoutMs, exact: true);

    private static TSelf SetSpinnerValueCore<TSelf>(TSelf page, Expression<Func<TSelf, ISpinnerControl>> selector,
        double value, int timeoutMs, bool exact)
        where TSelf : UiPage
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Spinner value must be finite.");
        }

        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "spinner");
        var spinner = Resolve(selector, page);
        double? ReadValue() => exact ? NumericDisplayValueReader.TryReadSpinner(spinner) : spinner.Value;
        WaitUntil(
            page,
            selector,
            () => spinner.IsEnabled,
            budget.RemainingMilliseconds,
            $"Spinner '{spinner.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={spinner.IsEnabled}");
        SetSpinnerControlValue(spinner, value, budget);
        WaitUntil(
            page,
            selector,
            () => ReadValue() is { } actual && (exact ? actual == value : SpinnerValuesEqual(actual, value)),
            budget.RemainingMilliseconds,
            $"Spinner '{spinner.AutomationId}' did not reach expected value.",
            expectedValue: value.ToString(CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => ReadValue()?.ToString(CultureInfo.InvariantCulture) ?? "<unavailable>");
        return page;
    }

    /// <summary>
    /// Sets a numeric value in a legacy spinner-like text box control.
    /// </summary>
    public static TSelf SetSpinnerValue<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITextBoxControl>> selector,
        double value,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "spinner");
        var search = new VirtualizedLookup.Command(timeoutMs, budget: budget);
        var textBox = Resolve(selector, page, search, out var current);
        var expected = value.ToString(CultureInfo.InvariantCulture);
        var target = search.InputTarget(current);
        if (search.Lookup is not null && target is IBudgetedTextEntry entry)
            entry.Enter(expected, budget);
        else
            target.Enter(expected);
        WaitUntil(
            page,
            selector,
            () => string.Equals(current().Text?.Trim(), expected, StringComparison.Ordinal),
            budget.RemainingMilliseconds,
            $"Spinner-like text box '{textBox.AutomationId}' did not reach expected value.",
            expectedValue: expected,
            lastObservedValueFactory: () => textBox.Text);
        return page;
    }

    /// <summary>
    /// Waits until a spinner reaches the expected numeric value.
    /// </summary>
    public static TSelf WaitUntilValueEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ISpinnerControl>> selector,
        double expected,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        if (!double.IsFinite(expected))
        {
            throw new ArgumentOutOfRangeException(nameof(expected), expected, "Spinner value must be finite.");
        }

        var spinner = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => SpinnerValuesEqual(spinner.Value, expected),
            timeoutMs,
            $"Spinner '{spinner.AutomationId}' did not reach expected value.",
            expectedValue: expected.ToString(CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => spinner.Value.ToString(CultureInfo.InvariantCulture));
        return page;
    }

    /// <summary>
    /// Selects a tab item within a tab control by its display text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the tab control.</param>
    /// <param name="itemText">The text of the tab to select.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="itemText"/> is null or whitespace.</exception>
    /// <exception cref="UiOperationException">Thrown when the tab control is not enabled or the tab was not selected successfully.</exception>
    public static TSelf SelectTabItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITabControl>> selector,
        string itemText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

        var tab = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => tab.IsEnabled,
            timeoutMs,
            $"Tab '{tab.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={tab.IsEnabled}");
        tab.SelectTabItem(itemText);

        WaitUntil(
            page,
            selector,
            () => tab.Items.Any(item =>
                item.IsSelected &&
                TextMatches(item.Name, itemText)),
            timeoutMs,
            $"Tab '{tab.AutomationId}' failed to select tab item.",
            expectedValue: itemText,
            lastObservedValueFactory: () => tab.Items.FirstOrDefault(static item => item.IsSelected)?.Name ?? "<none selected>");
        return page;
    }

    /// <summary>
    /// Searches for and selects an item in a search picker control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the search picker control.</param>
    /// <param name="searchText">The text to enter in the search field.</param>
    /// <param name="itemText">The text of the item to select from the results.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="searchText"/> or <paramref name="itemText"/> is null or whitespace.</exception>
    /// <exception cref="UiOperationException">Thrown when the control is not enabled or the search/selection failed.</exception>
    public static TSelf SearchAndSelect<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ISearchPickerControl>> selector,
        string searchText,
        string itemText,
        int timeoutMs = 20000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(searchText);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

        var budget = UiOperationTimeoutBudget.Start(timeoutMs, nameof(SearchAndSelect));
        var searchPicker = Resolve(selector, page);
        var executionPhases = searchPicker as ISearchPickerExecutionPhases;
        WaitUntil(
            page,
            selector,
            () => executionPhases?.IsSearchInputEnabled ?? searchPicker.IsEnabled,
            budget.RemainingMilliseconds,
            $"Search picker '{searchPicker.AutomationId}' input is not enabled.",
            expectedValue: "SearchInputEnabled=true",
            lastObservedValueFactory: () => $"SearchInputEnabled={executionPhases?.IsSearchInputEnabled ?? searchPicker.IsEnabled}");

        if (executionPhases is null)
        {
            searchPicker.Search(searchText);
        }
        else
        {
            executionPhases.EnterSearchInput(searchText);
            WaitUntil(
                page,
                selector,
                () => executionPhases.IsApplyActionEnabled,
                budget.RemainingMilliseconds,
                $"Search picker '{searchPicker.AutomationId}' apply action is not enabled.",
                expectedValue: "ApplyActionEnabled=true",
                lastObservedValueFactory: () => $"ApplyActionEnabled={executionPhases.IsApplyActionEnabled}");
            executionPhases.InvokeApplyAction();
        }

        WaitUntil(
            page,
            selector,
            () => string.Equals(searchPicker.SearchText, searchText, StringComparison.Ordinal),
            budget.RemainingMilliseconds,
            $"Search picker '{searchPicker.AutomationId}' did not accept search text.",
            expectedValue: searchText,
            lastObservedValueFactory: () => searchPicker.SearchText);

        if (executionPhases is null)
        {
            searchPicker.Expand();
        }
        else if (executionPhases.RequiresExpandAction)
        {
            WaitUntil(
                page,
                selector,
                () => executionPhases.IsExpandActionEnabled,
                budget.RemainingMilliseconds,
                $"Search picker '{searchPicker.AutomationId}' expand action is not enabled.",
                expectedValue: "ExpandActionEnabled=true",
                lastObservedValueFactory: () => $"ExpandActionEnabled={executionPhases.IsExpandActionEnabled}");
            executionPhases.ExpandResults();
        }

        var expectedItem = NormalizeLookupText(itemText);
        WaitUntil(
            page,
            selector,
            () => searchPicker.Items.Any(item => string.Equals(NormalizeLookupText(item), expectedItem, StringComparison.OrdinalIgnoreCase)),
            budget.RemainingMilliseconds,
            $"Search picker '{searchPicker.AutomationId}' did not show expected item.",
            expectedValue: itemText,
            lastObservedValueFactory: () => $"Items: [{string.Join(", ", searchPicker.Items)}]");

        if (executionPhases is null)
        {
            searchPicker.SelectItem(itemText);
        }
        else
        {
            executionPhases.SelectItem(itemText, budget.RemainingMilliseconds);
        }
        WaitUntil(
            page,
            selector,
            () => string.Equals(searchPicker.SelectedItemText, itemText, StringComparison.OrdinalIgnoreCase),
            budget.RemainingMilliseconds,
            $"Search picker '{searchPicker.AutomationId}' failed to select item.",
            expectedValue: itemText,
            lastObservedValueFactory: () => searchPicker.SelectedItemText);
        return page;
    }

    /// <summary>
    /// Sets date bounds in a composite popup filter and applies or cancels the operation.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the date range filter control.</param>
    /// <param name="from">Optional lower date bound. <see langword="null"/> leaves it unchanged.</param>
    /// <param name="to">Optional upper date bound. <see langword="null"/> leaves it unchanged.</param>
    /// <param name="commitMode">Whether to apply or cancel the popup operation.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the filter is not enabled, misconfigured, or fails to set values.</exception>
    public static TSelf SetDateRangeFilter<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDateRangeFilterControl>> selector,
        DateTime? from,
        DateTime? to,
        FilterPopupCommitMode commitMode = FilterPopupCommitMode.Apply,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var request = new DateRangeFilterRequest(from?.Date, to?.Date, commitMode);
        return ExecuteDateRangeFilter(page, selector, request, timeoutMs, nameof(SetDateRangeFilter));
    }

    /// <summary>
    /// Sets numeric bounds in a composite popup filter and applies or cancels the operation.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the numeric range filter control.</param>
    /// <param name="from">Optional lower numeric bound. <see langword="null"/> leaves it unchanged.</param>
    /// <param name="to">Optional upper numeric bound. <see langword="null"/> leaves it unchanged.</param>
    /// <param name="commitMode">Whether to apply or cancel the popup operation.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the filter is not enabled, misconfigured, or fails to set values.</exception>
    public static TSelf SetNumericRangeFilter<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, INumericRangeFilterControl>> selector,
        double? from,
        double? to,
        FilterPopupCommitMode commitMode = FilterPopupCommitMode.Apply,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var request = new NumericRangeFilterRequest(from, to, commitMode);
        return ExecuteNumericRangeFilter(page, selector, request, timeoutMs, nameof(SetNumericRangeFilter));
    }

    /// <summary>
    /// Completes a modal dialog using the requested action.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the dialog control.</param>
    /// <param name="actionKind">The dialog action to invoke.</param>
    /// <param name="expectedMessageContains">Optional message fragment that must be visible before completion.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the dialog is not enabled, text does not match, or the action fails.</exception>
    public static TSelf CompleteDialog<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        DialogActionKind actionKind = DialogActionKind.Confirm,
        string? expectedMessageContains = null,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        if (expectedMessageContains is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedMessageContains);
        }

        return ExecuteDialog(page, selector, actionKind, expectedMessageContains, timeoutMs, nameof(CompleteDialog));
    }

    /// <summary>
    /// Confirms a modal dialog.
    /// </summary>
    public static TSelf ConfirmDialog<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        string? expectedMessageContains = null,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return CompleteDialog(page, selector, DialogActionKind.Confirm, expectedMessageContains, timeoutMs);
    }

    /// <summary>
    /// Cancels a modal dialog.
    /// </summary>
    public static TSelf CancelDialog<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        string? expectedMessageContains = null,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return CompleteDialog(page, selector, DialogActionKind.Cancel, expectedMessageContains, timeoutMs);
    }

    /// <summary>
    /// Dismisses a modal dialog.
    /// </summary>
    public static TSelf DismissDialog<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        string? expectedMessageContains = null,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return CompleteDialog(page, selector, DialogActionKind.Dismiss, expectedMessageContains, timeoutMs);
    }

    /// <summary>
    /// Invokes a configured dialog button by its stable locator.
    /// </summary>
    public static TSelf InvokeDialogButton<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        string buttonLocator,
        string? expectedMessageContains = null,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buttonLocator);
        if (expectedMessageContains is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedMessageContains);
        }

        var normalizedLocator = buttonLocator.Trim();
        return ExecuteDialog(
            page,
            selector,
            expectedMessageContains,
            timeoutMs,
            nameof(InvokeDialogButton),
            dialog =>
            {
                if (dialog is not IAddressableDialogControl addressableDialog)
                {
                    throw new NotSupportedException(
                        $"Dialog '{dialog.AutomationId}' does not support buttons addressed by locator.");
                }

                addressableDialog.InvokeButton(normalizedLocator);
            },
            $"button locator '{normalizedLocator}'",
            DescribeDialogButton(normalizedLocator, expectedMessageContains));
    }

    /// <summary>
    /// Waits until a notification contains the expected text.
    /// </summary>
    public static TSelf WaitUntilNotificationContains<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, INotificationControl>> selector,
        string expectedText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedText);

        var notification = Resolve(selector, page);
        IReadOnlyList<string> observedMessages = [];
        string? readFailure = null;
        WaitUntil(
            page,
            selector,
            () =>
            {
                try
                {
                    observedMessages = notification is INotificationMessagesControl messages
                        ? messages.ReadVisibleMessages()
                        : [notification.Text];
                    readFailure = null;
                    return observedMessages.Any(text => ContainsText(text, expectedText));
                }
                catch (UiControlResolutionException exception) when (exception.IsTransient)
                {
                    observedMessages = [];
                    readFailure = exception.Message;
                    return false;
                }
            },
            timeoutMs,
            $"Notification '{notification.AutomationId}' did not contain expected text.",
            expectedValue: $"Contains '{expectedText}'",
            lastObservedValueFactory: () => readFailure ?? (observedMessages.Count == 0
                ? "<no visible notifications>"
                : observedMessages.Count == 1 ? observedMessages[0]
                : string.Join("; ", observedMessages.Select(text => $"[{text}]"))));
        return page;
    }

    /// <summary>
    /// Dismisses a notification when the runtime adapter exposes a dismiss action.
    /// </summary>
    public static TSelf DismissNotification<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, INotificationControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var notification = Resolve(selector, page);
        try
        {
            WaitUntil(
                page,
                selector,
                () => notification.IsEnabled,
                timeoutMs,
                $"Notification '{notification.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={notification.IsEnabled}",
                nameof(DismissNotification));

            notification.Dismiss();
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Notification '{notification.AutomationId}' failed to dismiss.",
                expectedValue: "Dismiss",
                lastObservedValueFactory: () => notification.Text,
                nameof(DismissNotification),
                ex);
        }

        return page;
    }

    /// <summary>
    /// Opens an export flow and selects or cancels a target folder.
    /// </summary>
    public static TSelf SelectExportFolder<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IFolderExportControl>> selector,
        string folderPath,
        FolderExportCommitMode commitMode = FolderExportCommitMode.Select,
        string? expectedStatusContains = null,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        if (expectedStatusContains is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedStatusContains);
        }

        return ExecuteFolderExport(
            page,
            selector,
            folderPath,
            commitMode,
            expectedStatusContains,
            timeoutMs,
            nameof(SelectExportFolder));
    }

    /// <summary>
    /// Navigates to a shell pane using the requested navigation mode.
    /// </summary>
    public static TSelf NavigateShellPane<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IShellNavigationControl>> selector,
        string paneName,
        ShellPaneNavigationMode mode = ShellPaneNavigationMode.OpenOrActivate,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneName);

        return ExecuteShellNavigation(
            page,
            selector,
            new ShellPaneNavigationRequest(paneName, mode),
            timeoutMs,
            nameof(NavigateShellPane));
    }

    /// <summary>
    /// Opens a shell pane through the configured navigation source.
    /// </summary>
    public static TSelf OpenShellPane<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IShellNavigationControl>> selector,
        string paneName,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneName);

        return ExecuteShellNavigation(
            page,
            selector,
            new ShellPaneNavigationRequest(paneName, ShellPaneNavigationMode.Open),
            timeoutMs,
            nameof(OpenShellPane));
    }

    /// <summary>
    /// Activates an already-open shell pane.
    /// </summary>
    public static TSelf ActivateShellPane<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IShellNavigationControl>> selector,
        string paneName,
        int timeoutMs = 10_000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneName);

        return ExecuteShellNavigation(
            page,
            selector,
            new ShellPaneNavigationRequest(paneName, ShellPaneNavigationMode.Activate),
            timeoutMs,
            nameof(ActivateShellPane));
    }

    /// <summary>
    /// Activates an already-open shell pane or opens it when no matching pane is open.
    /// </summary>
    public static TSelf OpenOrActivateShellPane<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IShellNavigationControl>> selector,
        string paneName,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneName);

        return ExecuteShellNavigation(
            page,
            selector,
            new ShellPaneNavigationRequest(paneName, ShellPaneNavigationMode.OpenOrActivate),
            timeoutMs,
            nameof(OpenOrActivateShellPane));
    }

    /// <summary>
    /// Selects a specific tab item control directly.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the tab item control.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the tab item is not enabled or was not selected successfully.</exception>
    public static TSelf SelectTabItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITabItemControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var tabItem = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => tabItem.IsEnabled,
            timeoutMs,
            $"Tab item '{tabItem.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={tabItem.IsEnabled}");
        tabItem.SelectTab();
        WaitUntil(
            page,
            selector,
            () => tabItem.IsSelected,
            timeoutMs,
            $"Tab item '{tabItem.AutomationId}' was not selected.",
            expectedValue: "IsSelected=true",
            lastObservedValueFactory: () => $"IsSelected={tabItem.IsSelected}");
        return page;
    }

    /// <summary>
    /// Selects a tree item within a tree control by its display text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the tree control.</param>
    /// <param name="itemText">The text of the tree item to select (searches recursively).</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="itemText"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the specified item is not found in the tree.</exception>
    /// <exception cref="UiOperationException">Thrown when the tree is not enabled or the item was not selected successfully.</exception>
    public static TSelf SelectTreeItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITreeControl>> selector,
        string itemText,
        int timeoutMs = 10000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

        var tree = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => tree.IsEnabled,
            timeoutMs,
            $"Tree '{tree.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={tree.IsEnabled}");

        var target = FindTreeItem(tree.Items, itemText);
        if (target is null)
        {
            throw new InvalidOperationException($"Tree '{tree.AutomationId}' item '{itemText}' was not found.");
        }

        target.SelectNode();
        WaitUntil(
            page,
            selector,
            () =>
            {
                if (target.IsSelected)
                {
                    return true;
                }

                var selectedTreeItem = tree.SelectedTreeItem;
                return TreeItemMatches(selectedTreeItem, target, itemText);
            },
            timeoutMs,
            $"Tree '{tree.AutomationId}' failed to select item.",
            expectedValue: itemText,
            lastObservedValueFactory: () =>
            {
                var selectedTreeItem = tree.SelectedTreeItem;
                return GetTreeItemDisplayValue(selectedTreeItem)
                    ?? GetTreeItemDisplayValue(target);
            });
        return page;
    }

    /// <summary>
    /// Sets the selected date on a date-time picker control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the date-time picker control.</param>
    /// <param name="date">The date to select.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the date picker is not enabled or the date was not set successfully.</exception>
    public static TSelf SetDate<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IDateTimePickerControl>> selector,
        DateTime date,
        int timeoutMs = 60_000)
        where TSelf : UiPage
    {
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "date-picker");
        var datePicker = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => datePicker.IsEnabled,
            budget.RemainingMilliseconds,
            $"Date picker '{datePicker.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={datePicker.IsEnabled}");
        if (datePicker is IDateTimePickerOperationControl operationControl)
        {
            operationControl.SetSelectedDate(date.Date, budget.RemainingMilliseconds);
        }
        else
        {
            datePicker.SelectedDate = date.Date;
        }

        WaitUntil(
            page,
            selector,
            () => datePicker.SelectedDate?.Date == date.Date,
            budget.RemainingMilliseconds,
            $"Date picker '{datePicker.AutomationId}' did not reach expected date.",
            expectedValue: date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => datePicker.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "<null>");
        return page;
    }

    /// <summary>
    /// Sets the selected time of day on a time picker.
    /// </summary>
    public static TSelf SetTime<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITimePickerControl>> selector,
        TimeSpan time,
        int timeoutMs = 10000)
        where TSelf : UiPage
    {
        ValidateTimeOfDay(time, nameof(time));
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "time-picker");
        var timePicker = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => timePicker.IsEnabled,
            budget.RemainingMilliseconds,
            $"Time picker '{timePicker.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={timePicker.IsEnabled}");
        if (timePicker is ITimePickerOperationControl operationControl)
        {
            operationControl.SetSelectedTime(time, budget);
        }
        else
        {
            timePicker.SelectedTime = time;
        }
        WaitUntil(
            page,
            selector,
            () => timePicker.SelectedTime == time,
            budget.RemainingMilliseconds,
            $"Time picker '{timePicker.AutomationId}' did not reach expected time.",
            expectedValue: time.ToString("c", CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => timePicker.SelectedTime?.ToString("c", CultureInfo.InvariantCulture) ?? "<null>");
        _ = budget.Remaining;
        return page;
    }

    /// <summary>
    /// Waits until a time picker reaches the expected time of day.
    /// </summary>
    public static TSelf WaitUntilTimeEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITimePickerControl>> selector,
        TimeSpan expected,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ValidateTimeOfDay(expected, nameof(expected));
        var timePicker = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => timePicker.SelectedTime == expected,
            timeoutMs,
            $"Time picker '{timePicker.AutomationId}' did not reach expected time.",
            expectedValue: expected.ToString("c", CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => timePicker.SelectedTime?.ToString("c", CultureInfo.InvariantCulture) ?? "<null>");
        return page;
    }

    /// <summary>
    /// Sets the selected date on a calendar control.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the calendar control.</param>
    /// <param name="date">The date to select.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the operation to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the calendar is not enabled or the date was not set successfully.</exception>
    public static TSelf SetDate<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ICalendarControl>> selector,
        DateTime date,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var calendar = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => calendar.IsEnabled,
            timeoutMs,
            $"Calendar '{calendar.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={calendar.IsEnabled}");
        calendar.SelectDate(date.Date);
        WaitUntil(
            page,
            selector,
            () => calendar.SelectedDates.Any(candidate => candidate.Date == date.Date),
            timeoutMs,
            $"Calendar '{calendar.AutomationId}' did not reach expected date.",
            expectedValue: date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            lastObservedValueFactory: () => calendar.SelectedDates.Any()
                ? string.Join(", ", calendar.SelectedDates.Select(static candidate => candidate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
                : "<none selected>");
        return page;
    }

    /// <summary>
    /// Waits until the progress bar value reaches at least the specified minimum.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the progress bar control.</param>
    /// <param name="expectedMin">The minimum value the progress bar should reach.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the progress bar does not reach the minimum value within the timeout.</exception>
    public static TSelf WaitUntilProgressAtLeast<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IProgressBarControl>> selector,
        double expectedMin,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var progressBar = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => progressBar.Value >= expectedMin,
            timeoutMs,
            $"Progress bar '{progressBar.AutomationId}' did not reach minimum value.",
            expectedValue: $">={expectedMin.ToString(CultureInfo.InvariantCulture)}",
            lastObservedValueFactory: () => progressBar.Value.ToString(CultureInfo.InvariantCulture));
        return page;
    }

    /// <summary>
    /// Waits until a control can be resolved.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <typeparam name="TControl">The control property type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the control.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control cannot be resolved within the timeout.</exception>
    public static TSelf WaitUntilExists<TSelf, TControl>(
        this TSelf page,
        Expression<Func<TSelf, TControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
        where TControl : class
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selector);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var accessor = selector.Compile();
        var lastObservedValue = "<not checked>";
        var timeoutMessage = $"Control did not appear. WaitUntilExists: {TryGetPropertyName(selector)}.";
        var search = new VirtualizedLookup.Command(timeoutMs, observeOnly: true);
        UiControlDefinition? address = null;
        var waitOptions = new UiWaitOptions
        {
            Timeout = timeout,
            PollInterval = TimeSpan.FromMilliseconds(100)
        };

        try
        {
            UiWait.Until(
                () =>
                {
                    try
                    {
                        var control = search.Resolve(() => page.ObserveProperty(() => accessor(page), out address));
                        lastObservedValue = control is null
                            ? "<not found: selector returned null>"
                            : DescribeResolvedControl<TControl>(control);
                        return control is not null
                            && (control is not IUiControlAvailability availability || availability.IsAvailable);
                    }
                    catch (Exception ex) when (IsRetryableResolveFailure(ex))
                    {
                        lastObservedValue = ex is System.Runtime.InteropServices.COMException comException
                            ? $"<transient UIA lookup: HRESULT=0x{comException.HResult:X8}>"
                            : $"<not found: {ex.Message}>";
                        return false;
                    }
                },
                static value => value,
                waitOptions,
                timeoutMessage);
        }
        catch (TimeoutException ex)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                timeoutMessage,
                expectedValue: "Exists=true",
                lastObservedValueFactory: () => lastObservedValue,
                nameof(WaitUntilExists),
                ex, address);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            if (ex is System.Runtime.InteropServices.COMException comException)
            {
                lastObservedValue = $"<UIA lookup failed: HRESULT=0x{comException.HResult:X8}>";
            }
            else
                lastObservedValue = $"<lookup failed: {ex.Message}>";

            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Control existence check failed. WaitUntilExists: {TryGetPropertyName(selector)}.",
                expectedValue: "Exists=true",
                lastObservedValueFactory: () => lastObservedValue,
                nameof(WaitUntilExists),
                ex, address);
        }

        return page;
    }

    /// <summary>
    /// Waits until a control reaches the expected enabled state.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the UI control.</param>
    /// <param name="expected">The expected enabled state. Defaults to <see langword="true"/>.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control does not reach the expected state within the timeout.</exception>
    public static TSelf WaitUntilIsEnabled<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IUiControl>> selector,
        bool expected = true,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        var control = Resolve(selector, page, search, out var current);
        WaitUntil(
            page,
            selector,
            () => current().IsEnabled == expected,
            timeoutMs,
            $"Control '{control.AutomationId}' did not reach expected enabled state.",
            expectedValue: $"IsEnabled={expected}",
            lastObservedValueFactory: () => $"IsEnabled={control.IsEnabled}",
            beforeWait: search.Remaining);
        return page;
    }

    /// <summary>
    /// Waits until a check box reaches the expected checked state.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the check box control.</param>
    /// <param name="expected">The expected checked state. Defaults to <see langword="true"/>.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the check box does not reach the expected state within the timeout.</exception>
    public static TSelf WaitUntilIsChecked<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ICheckBoxControl>> selector,
        bool expected = true,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        WaitForCheckedState(page, selector, expected, timeoutMs, search);
        return page;
    }

    private static void WaitForCheckedState<TSelf>(
        TSelf page,
        Expression<Func<TSelf, ICheckBoxControl>> selector,
        bool expected,
        int timeoutMs,
        VirtualizedLookup.Command search,
        [CallerMemberName] string operationName = "")
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selector);
        var resolve = selector.Compile();
        string? lastObserved = null;
        WaitUntil(
            page,
            selector,
            () =>
            {
                try
                {
                    var checkBox = search.Resolve(() => resolve(page));
                    if (checkBox is null or IUiControlAvailability { IsAvailable: false })
                    {
                        lastObserved = "<check box unavailable>";
                        return false;
                    }
                    var actual = checkBox.IsChecked;
                    lastObserved = $"IsChecked={actual}";
                    return actual == expected;
                }
                catch (Exception ex) when (ex is UiControlResolutionException resolution
                    ? resolution.IsTransient
                    : IsRetryableResolveFailure(ex))
                {
                    lastObserved = $"<check box unavailable: {ex.Message}>";
                    return false;
                }
            },
            timeoutMs,
            $"CheckBox '{TryGetPropertyName(selector)}' did not reach expected checked state.",
            expectedValue: $"IsChecked={expected}",
            lastObservedValueFactory: () => lastObserved,
            operationName: operationName,
            beforeWait: search.Remaining);
    }

    /// <summary>
    /// Waits until a radio button reaches the expected checked state.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the radio button control.</param>
    /// <param name="expected">The expected checked state.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the radio button does not reach the expected state within the timeout.</exception>
    public static TSelf WaitUntilIsSelected<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IRadioButtonControl>> selector,
        bool expected,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var radioButton = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => radioButton.IsChecked == expected,
            timeoutMs,
            $"Radio button '{radioButton.AutomationId}' did not reach expected checked state.",
            expectedValue: $"IsChecked={expected}",
            lastObservedValueFactory: () => $"IsChecked={radioButton.IsChecked}");
        return page;
    }

    /// <summary>
    /// Waits until a tab item reaches the expected selected state.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the tab item control.</param>
    /// <param name="expected">The expected selected state. Defaults to <see langword="true"/>.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the tab item does not reach the expected state within the timeout.</exception>
    public static TSelf WaitUntilIsSelected<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITabItemControl>> selector,
        bool expected = true,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var tabItem = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => tabItem.IsSelected == expected,
            timeoutMs,
            $"Tab item '{tabItem.AutomationId}' did not reach expected selected state.",
            expectedValue: $"IsSelected={expected}",
            lastObservedValueFactory: () => $"IsSelected={tabItem.IsSelected}");
        return page;
    }

    /// <summary>
    /// Waits until a toggle button reaches the expected toggled state.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the toggle button control.</param>
    /// <param name="expected">The expected toggled state.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the toggle button does not reach the expected state within the timeout.</exception>
    public static TSelf WaitUntilIsToggled<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IToggleButtonControl>> selector,
        bool expected,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var toggle = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => toggle.IsToggled == expected,
            timeoutMs,
            $"Toggle '{toggle.AutomationId}' did not reach expected toggled state.",
            expectedValue: $"IsToggled={expected}",
            lastObservedValueFactory: () => $"IsToggled={toggle.IsToggled}");
        return page;
    }

    /// <summary>
    /// Waits until a label's text equals the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the label control.</param>
    /// <param name="expectedText">The expected text value.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the label does not reach the expected text within the timeout.</exception>
    public static TSelf WaitUntilTextEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ILabelControl>> selector,
        string expectedText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return WaitUntilText(
            page,
            selector,
            static control => control.Text,
            text => string.Equals(text, expectedText, StringComparison.Ordinal),
            timeoutMs,
            "text",
            expectedText);
    }

    /// <summary>
    /// Waits until a text box's text equals the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the text box control.</param>
    /// <param name="expectedText">The expected text value.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the text box does not reach the expected text within the timeout.</exception>
    public static TSelf WaitUntilTextEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITextBoxControl>> selector,
        string expectedText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return WaitUntilText(
            page,
            selector,
            static control => control.Text,
            text => string.Equals(text, expectedText, StringComparison.Ordinal),
            timeoutMs,
            "text",
            expectedText);
    }

    /// <summary>
    /// Waits until a control's visible text equals the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the control.</param>
    /// <param name="expectedText">The expected text value.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control does not reach the expected text within the timeout.</exception>
    public static TSelf WaitUntilTextEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IUiControl>> selector,
        string expectedText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return WaitUntilText(
            page,
            selector,
            ReadVisibleText,
            text => string.Equals(text, expectedText, StringComparison.Ordinal),
            timeoutMs,
            "text",
            expectedText);
    }

    /// <summary>
    /// Waits until a label's text contains the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the label control.</param>
    /// <param name="expectedPart">The text that should appear in the label.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the label does not contain the expected text within the timeout.</exception>
    public static TSelf WaitUntilTextContains<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ILabelControl>> selector,
        string expectedPart,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return WaitUntilText(
            page,
            selector,
            static control => control.Text,
            text => text.Contains(expectedPart, StringComparison.Ordinal),
            timeoutMs,
            "text",
            $"Contains '{expectedPart}'");
    }

    /// <summary>
    /// Waits until a text box's text contains the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the text box control.</param>
    /// <param name="expectedPart">The text that should appear in the text box.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the text box does not contain the expected text within the timeout.</exception>
    public static TSelf WaitUntilTextContains<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, ITextBoxControl>> selector,
        string expectedPart,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return WaitUntilText(
            page,
            selector,
            static control => control.Text,
            text => text.Contains(expectedPart, StringComparison.Ordinal),
            timeoutMs,
            "text",
            $"Contains '{expectedPart}'");
    }

    /// <summary>
    /// Waits until a control's visible text contains the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the control.</param>
    /// <param name="expectedPart">The text that should appear in the control.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control does not contain the expected text within the timeout.</exception>
    public static TSelf WaitUntilTextContains<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IUiControl>> selector,
        string expectedPart,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return WaitUntilText(
            page,
            selector,
            ReadVisibleText,
            text => text.Contains(expectedPart, StringComparison.Ordinal),
            timeoutMs,
            "text",
            $"Contains '{expectedPart}'");
    }

    /// <summary>
    /// Selects an item in a list box by its display text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the list box control.</param>
    /// <param name="itemText">The text of the item to select.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait for the selection to complete.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    public static TSelf SelectListBoxItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IListBoxControl>> selector,
        string itemText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

        var listBox = Resolve(selector, page);
        if (listBox is not ISelectableListBoxControl selectableListBox)
        {
            throw new InvalidOperationException(
                $"ListBox '{listBox.AutomationId}' does not support interactive selection in the current runtime.");
        }

        WaitUntil(
            page,
            selector,
            () => listBox.IsEnabled,
            timeoutMs,
            $"ListBox '{listBox.AutomationId}' is not enabled.",
            expectedValue: "IsEnabled=true",
            lastObservedValueFactory: () => $"IsEnabled={listBox.IsEnabled}");

        selectableListBox.SelectItem(itemText);
        var expected = NormalizeLookupText(itemText);
        WaitUntil(
            page,
            selector,
            () => string.Equals(
                NormalizeLookupText(selectableListBox.SelectedItemText),
                expected,
                StringComparison.OrdinalIgnoreCase),
            timeoutMs,
            $"ListBox '{listBox.AutomationId}' failed to select item.",
            expectedValue: itemText,
            lastObservedValueFactory: () => selectableListBox.SelectedItemText);
        return page;
    }

    /// <summary>
    /// Waits until a list box contains an item with the specified text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the list box control.</param>
    /// <param name="expectedText">The text that should appear in one of the items.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when no item containing the expected text is found within the timeout.</exception>
    public static TSelf WaitUntilListBoxContains<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IListBoxControl>> selector,
        string expectedText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(expectedText);
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "list item wait");
        IListBoxControl? listBox = null;
        var observation = "No list item has been checked yet.";

        bool ContainsExpectedItem()
        {
            try
            {
                _ = budget.Remaining;
                listBox ??= Resolve(selector, page);
                var found = listBox is IListBoxTextProbe probe
                    ? probe.ContainsText(expectedText, budget)
                    : listBox.Items.Any(item =>
                    {
                        _ = budget.Remaining;
                        return (item.Text ?? item.Name ?? string.Empty).Contains(expectedText, StringComparison.Ordinal);
                    });
                _ = budget.Remaining;
                observation = "The last list check did not find a matching item.";
                return found;
            }
            catch (Exception exception) when (IsTransientListBoxReadFailure(exception))
            {
                observation = $"The last list check could not finish: {exception.Message}";
                listBox = null;
                return false;
            }
        }

        WaitUntil(
            page,
            selector,
            ContainsExpectedItem,
            timeoutMs,
            $"ListBox '{TryGetPropertyName(selector) ?? "<list>"}' did not contain expected item.",
            expectedValue: $"Contains '{expectedText}'",
            lastObservedValueFactory: () => observation,
            beforeWait: () => budget.Remaining);
        return page;
    }

    private static bool IsTransientListBoxReadFailure(Exception exception) => exception switch
    {
        TimeoutException => true,
        UiControlResolutionException failure => failure.IsTransient,
        System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80040201) } => true, // UIA_E_ELEMENTNOTAVAILABLE
        _ => exception.GetType().Name == "ElementNotAvailableException" || IsRetryableResolveFailure(exception)
    };

    /// <summary>
    /// Waits until a control's Name property equals the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the UI control.</param>
    /// <param name="expectedText">The expected Name value.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control's Name does not equal the expected text within the timeout.</exception>
    public static TSelf WaitUntilNameEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IUiControl>> selector,
        string expectedText,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        var control = Resolve(selector, page, search, out var current);
        WaitUntil(
            page,
            selector,
            () => string.Equals(current().Name, expectedText, StringComparison.Ordinal),
            timeoutMs,
            $"Control '{control.AutomationId}' did not reach expected name.",
            expectedValue: expectedText,
            lastObservedValueFactory: () => control.Name,
            beforeWait: search.Remaining);
        return page;
    }

    /// <summary>
    /// Waits until a control's Name property contains the expected text.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the UI control.</param>
    /// <param name="expectedPart">The text that should appear in the Name property.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the control's Name does not contain the expected text within the timeout.</exception>
    public static TSelf WaitUntilNameContains<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IUiControl>> selector,
        string expectedPart,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        var control = Resolve(selector, page, search, out var current);
        WaitUntil(
            page,
            selector,
            () => current().Name.Contains(expectedPart, StringComparison.Ordinal),
            timeoutMs,
            $"Control '{control.AutomationId}' did not contain expected text in name.",
            expectedValue: $"Contains '{expectedPart}'",
            lastObservedValueFactory: () => control.Name,
            beforeWait: search.Remaining);
        return page;
    }

    /// <summary>
    /// Waits until a list box contains at least the specified number of items.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the list box control.</param>
    /// <param name="minCount">The minimum number of items expected.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the list box does not contain the minimum number of items within the timeout.</exception>
    public static TSelf WaitUntilHasItemsAtLeast<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IListBoxControl>> selector,
        int minCount,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        var listBox = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => listBox.Items.Count >= minCount,
            timeoutMs,
            $"ListBox '{listBox.AutomationId}' did not reach minimum item count.",
            expectedValue: $">={minCount} items",
            lastObservedValueFactory: () => $"{listBox.Items.Count} items");
        return page;
    }

    /// <summary>
    /// Waits until a grid contains at least the specified number of rows.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the grid control.</param>
    /// <param name="minRows">The minimum number of rows expected.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the grid does not contain the minimum number of rows within the timeout.</exception>
    public static TSelf WaitUntilGridRowsAtLeast<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int minRows,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minRows);

        var grid = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => grid.Rows.Count >= minRows,
            timeoutMs,
            $"Grid '{grid.AutomationId}' did not reach minimum row count.",
            expectedValue: $">={minRows} rows",
            lastObservedValueFactory: () => $"{grid.Rows.Count} rows");
        return page;
    }

    /// <summary>
    /// Waits until a grid cell equals the expected value.
    /// </summary>
    /// <typeparam name="TSelf">The page type.</typeparam>
    /// <param name="page">The page instance.</param>
    /// <param name="selector">Expression selecting the grid control.</param>
    /// <param name="rowIndex">The zero-based row index.</param>
    /// <param name="columnIndex">The zero-based column index.</param>
    /// <param name="expectedValue">The expected cell value.</param>
    /// <param name="timeoutMs">Maximum time in milliseconds to wait.</param>
    /// <returns>The page instance for fluent chaining.</returns>
    /// <exception cref="UiOperationException">Thrown when the cell does not reach the expected value within the timeout.</exception>
    public static TSelf WaitUntilGridCellEquals<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string expectedValue,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);
        ArgumentNullException.ThrowIfNull(expectedValue);

        var grid = Resolve(selector, page);
        WaitUntil(
            page,
            selector,
            () => string.Equals(
                TryReadGridCellValue(grid, rowIndex, columnIndex) ?? string.Empty,
                expectedValue,
                StringComparison.Ordinal),
            timeoutMs,
            $"Grid '{grid.AutomationId}' cell [{rowIndex},{columnIndex}] did not reach expected value.",
            expectedValue: expectedValue,
            lastObservedValueFactory: () => TryReadGridCellValue(grid, rowIndex, columnIndex));
        return page;
    }

    /// <summary>
    /// Opens or activates a grid row by its zero-based index.
    /// </summary>
    public static TSelf OpenGridRow<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);

        return ExecuteGridUserAction(
            page,
            selector,
            nameof(OpenGridRow),
            timeoutMs,
            grid => grid.OpenRow(rowIndex),
            grid => $"rowIndex={rowIndex}; rows={grid.Rows.Count}");
    }

    /// <summary>
    /// Sorts a grid by a stable column name or visible header text.
    /// </summary>
    public static TSelf SortGridByColumn<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        string columnName,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);

        return ExecuteGridUserAction(
            page,
            selector,
            nameof(SortGridByColumn),
            timeoutMs,
            grid => grid.SortByColumn(columnName),
            _ => $"columnName={columnName}");
    }

    /// <summary>
    /// Scrolls a grid to the end or triggers its load-more behavior.
    /// </summary>
    public static TSelf ScrollGridToEnd<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return ExecuteGridUserAction(
            page,
            selector,
            nameof(ScrollGridToEnd),
            timeoutMs,
            grid => grid.ScrollToEnd(),
            grid => $"rows={grid.Rows.Count}");
    }

    /// <summary>
    /// Copies or reads a grid cell by zero-based row and column indexes.
    /// </summary>
    public static TSelf CopyGridCell<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);

        return ExecuteGridUserAction(
            page,
            selector,
            nameof(CopyGridCell),
            timeoutMs,
            grid => grid.CopyCell(rowIndex, columnIndex),
            grid => TryReadGridCellValue(grid, rowIndex, columnIndex));
    }

    /// <summary>
    /// Invokes a grid export action.
    /// </summary>
    public static TSelf ExportGrid<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return ExecuteGridUserAction(
            page,
            selector,
            nameof(ExportGrid),
            timeoutMs,
            grid => grid.Export(),
            grid => $"rows={grid.Rows.Count}");
    }

    /// <summary>
    /// Edits a grid cell using a provider-neutral editor request.
    /// </summary>
    public static TSelf EditGridCell<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string value,
        GridCellEditorKind editorKind = GridCellEditorKind.Text,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        string? searchText = null,
        int? timeoutMs = null)
        where TSelf : UiPage
    {
        return EditGridCell(page, selector, rowIndex, columnIndex, value, editorKind, commitMode,
            searchText, timeoutMs ?? GridCellEditRequest.DefaultTimeoutFor(editorKind));
    }

    /// <summary>Edits a grid cell with an explicit timeout.</summary>
    public static TSelf EditGridCell<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string value,
        GridCellEditorKind editorKind,
        GridCellEditCommitMode commitMode,
        string? searchText,
        int timeoutMs)
        where TSelf : UiPage
    {
        return EditGridCellCore(
            page,
            selector,
            rowIndex,
            columnIndex,
            value,
            editorKind,
            commitMode,
            searchText,
            numericInputText: null,
            numericInputCultureName: null,
            timeoutMs: timeoutMs);
    }

    private static TSelf EditGridCellCore<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string value,
        GridCellEditorKind editorKind,
        GridCellEditCommitMode commitMode,
        string? searchText,
        string? numericInputText,
        string? numericInputCultureName,
        int timeoutMs)
        where TSelf : UiPage
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);
        ArgumentNullException.ThrowIfNull(value);

        var request = new GridCellEditRequest(
            rowIndex,
            columnIndex,
            value,
            editorKind,
            commitMode,
            searchText)
        {
            TimeoutMs = timeoutMs,
            NumericInput = CreateGridNumericInput(value, numericInputText, numericInputCultureName)
        };

        return ExecuteGridCellEdit(page, selector, request, timeoutMs, nameof(EditGridCell));
    }

    /// <summary>
    /// Edits a grid cell with a text value.
    /// </summary>
    public static TSelf EditGridCellText<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string value,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            value,
            GridCellEditorKind.Text,
            commitMode,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Edits a grid cell with an invariant-culture numeric value.
    /// </summary>
    public static TSelf EditGridCellNumber<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        double value,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        return EditGridCellCore(
            page,
            selector,
            rowIndex,
            columnIndex,
            value.ToString("G17", CultureInfo.InvariantCulture),
            GridCellEditorKind.Number,
            commitMode,
            searchText: null,
            numericInputText: null,
            numericInputCultureName: null,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Edits a numeric grid cell while preserving the user-entered text for physical input.
    /// </summary>
    public static TSelf EditGridCellNumber<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        double value,
        string numericInputText,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        return EditGridCellCore(
            page,
            selector,
            rowIndex,
            columnIndex,
            value.ToString("G17", CultureInfo.InvariantCulture),
            GridCellEditorKind.Number,
            commitMode,
            searchText: null,
            numericInputText: numericInputText,
            numericInputCultureName: null,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Edits a numeric grid cell while preserving culture-specific user-entered text for physical input.
    /// </summary>
    public static TSelf EditGridCellNumber<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        double value,
        string numericInputText,
        string numericInputCultureName,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        return EditGridCellCore(
            page,
            selector,
            rowIndex,
            columnIndex,
            value.ToString("G17", CultureInfo.InvariantCulture),
            GridCellEditorKind.Number,
            commitMode,
            searchText: null,
            numericInputText: numericInputText,
            numericInputCultureName: numericInputCultureName,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Edits a grid cell with a date value formatted as yyyy-MM-dd.
    /// </summary>
    public static TSelf EditGridCellDate<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        DateTime value,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            value.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            GridCellEditorKind.Date,
            commitMode,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Edits a grid cell with an invariant, lossless time-of-day value.
    /// </summary>
    public static TSelf EditGridCellTime<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        TimeSpan value,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ValidateTimeOfDay(value, nameof(value));
        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            value.ToString("c", CultureInfo.InvariantCulture),
            GridCellEditorKind.Time,
            commitMode,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Selects a color in a grid-cell color editor addressed by zero-based indexes.
    /// </summary>
    public static TSelf EditGridCellColor<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string color,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            ColorValue.Normalize(color),
            GridCellEditorKind.Color,
            commitMode,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Selects a combo-box item inside a grid cell.
    /// </summary>
    public static TSelf SelectGridCellComboItem<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string itemText,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = UiOperationTimeoutBudget.EditorDefaultMilliseconds)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            itemText,
            GridCellEditorKind.ComboBox,
            commitMode,
            timeoutMs: timeoutMs);
    }

    /// <summary>
    /// Searches and selects an item inside a grid cell search-picker editor.
    /// </summary>
    public static TSelf SearchAndSelectGridCell<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        string searchText,
        string itemText,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(searchText);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            itemText,
            GridCellEditorKind.SearchPicker,
            commitMode,
            searchText,
            timeoutMs);
    }

    /// <summary>
    /// Sets a boolean value in a check-box grid cell addressed by zero-based indexes.
    /// </summary>
    public static TSelf SetGridCellChecked<TSelf>(
        this TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        int rowIndex,
        int columnIndex,
        bool isChecked,
        GridCellEditCommitMode commitMode = GridCellEditCommitMode.Commit,
        int timeoutMs = 5000)
        where TSelf : UiPage
    {
        return EditGridCell(
            page,
            selector,
            rowIndex,
            columnIndex,
            isChecked.ToString(CultureInfo.InvariantCulture),
            GridCellEditorKind.CheckBox,
            commitMode,
            timeoutMs: timeoutMs);
    }

    // Keep the original handle for ordinary controls. For a virtualized control, run the
    // same getter again so an outer active-card resolver cannot silently redirect the action.
    private static TControl Resolve<TSelf, TControl>(Expression<Func<TSelf, TControl>> selector, TSelf page,
        VirtualizedLookup.Command search, out Func<TControl> current)
        where TSelf : UiPage
        where TControl : IUiControl
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(page);
        var getter = selector.Compile();
        TControl Read() => getter(page) ?? throw new InvalidOperationException("Selector returned null.");
        var initial = search.Resolve(Read);
        current = search.Lookup is null ? () => initial : () => search.Resolve(Read);
        return initial;
    }

    private static TControl WaitForInputTarget<TSelf, TControl>(TSelf page,
        Expression<Func<TSelf, TControl>> selector, string kind, int timeoutMs, VirtualizedLookup.Command search,
        [CallerMemberName] string operation = "")
        where TSelf : UiPage
        where TControl : IUiControl
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        try
        {
            var control = Resolve(selector, page, search, out var current);
            WaitUntil(page, selector, () => current().IsEnabled, timeoutMs,
                $"{kind} '{control.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={control.IsEnabled}",
                operationName: operation, beforeWait: search.Remaining);
            return search.InputTarget(current);
        }
        catch (TimeoutException ex) when (search.Lookup is { } lookup)
        {
            // Both the initial traversal and final target check run outside the enabled-state wait.
            throw CreateUiOperationException(page, selector, TimeSpan.FromMilliseconds(timeoutMs), startedAtUtc,
                $"Timed out resolving virtualized {kind} '{lookup.Address.LocatorValue}' before input.",
                "IsEnabled=true", null, operation, ex, lookup.Address);
        }
    }

    private static TControl Resolve<TSelf, TControl>(Expression<Func<TSelf, TControl>> selector, TSelf page)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(page);

        var control = selector.Compile().Invoke(page);
        if (control is null)
        {
            throw new InvalidOperationException("Selector returned null.");
        }

        return control;
    }

    private static TSelf ExecuteDateRangeFilter<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IDateRangeFilterControl>> selector,
        DateRangeFilterRequest request,
        int timeoutMs,
        string actionName)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(request);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var filter = Resolve(selector, page);
        try
        {
            WaitUntil(
                page,
                selector,
                () => filter.IsEnabled,
                timeoutMs,
                $"Date range filter '{filter.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={filter.IsEnabled}",
                actionName);

            filter.SetRange(request);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Date range filter '{filter.AutomationId}' failed to execute popup operation.",
                expectedValue: DescribeDateRangeFilterRequest(request),
                lastObservedValueFactory: () => ReadDateRangeFilterValue(filter),
                actionName,
                ex);
        }

        if (request.CommitMode == FilterPopupCommitMode.Apply)
        {
            WaitUntil(
                page,
                selector,
                () => DateBoundMatches(filter.FromValue, request.From)
                    && DateBoundMatches(filter.ToValue, request.To),
                timeoutMs,
                $"Date range filter '{filter.AutomationId}' did not reach expected range.",
                expectedValue: DescribeDateRangeFilterRequest(request),
                lastObservedValueFactory: () => ReadDateRangeFilterValue(filter),
                actionName);
        }

        return page;
    }

    private static TSelf ExecuteNumericRangeFilter<TSelf>(
        TSelf page,
        Expression<Func<TSelf, INumericRangeFilterControl>> selector,
        NumericRangeFilterRequest request,
        int timeoutMs,
        string actionName)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(request);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var filter = Resolve(selector, page);
        try
        {
            WaitUntil(
                page,
                selector,
                () => filter.IsEnabled,
                timeoutMs,
                $"Numeric range filter '{filter.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={filter.IsEnabled}",
                actionName);

            filter.SetRange(request);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Numeric range filter '{filter.AutomationId}' failed to execute popup operation.",
                expectedValue: DescribeNumericRangeFilterRequest(request),
                lastObservedValueFactory: () => ReadNumericRangeFilterValue(filter),
                actionName,
                ex);
        }

        if (request.CommitMode == FilterPopupCommitMode.Apply)
        {
            WaitUntil(
                page,
                selector,
                () => NumericBoundMatches(filter.FromValue, request.From)
                    && NumericBoundMatches(filter.ToValue, request.To),
                timeoutMs,
                $"Numeric range filter '{filter.AutomationId}' did not reach expected range.",
                expectedValue: DescribeNumericRangeFilterRequest(request),
                lastObservedValueFactory: () => ReadNumericRangeFilterValue(filter),
                actionName);
        }

        return page;
    }

    private static TSelf ExecuteDialog<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        DialogActionKind actionKind,
        string? expectedMessageContains,
        int timeoutMs,
        string actionName)
        where TSelf : UiPage
    {
        return ExecuteDialog(
            page,
            selector,
            expectedMessageContains,
            timeoutMs,
            actionName,
            dialog => dialog.Complete(actionKind),
            $"action '{actionKind}'",
            DescribeDialogAction(actionKind, expectedMessageContains));
    }

    private static TSelf ExecuteDialog<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IDialogControl>> selector,
        string? expectedMessageContains,
        int timeoutMs,
        string actionName,
        Action<IDialogControl> invoke,
        string operationDescription,
        string expectedValue)
        where TSelf : UiPage
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var dialog = Resolve(selector, page);
        try
        {
            WaitUntil(
                page,
                selector,
                () => dialog.IsEnabled,
                timeoutMs,
                $"Dialog '{dialog.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={dialog.IsEnabled}",
                actionName);

            if (!string.IsNullOrWhiteSpace(expectedMessageContains))
            {
                WaitUntil(
                    page,
                    selector,
                    () => ContainsText(dialog.MessageText, expectedMessageContains),
                    timeoutMs,
                    $"Dialog '{dialog.AutomationId}' did not contain expected message.",
                    expectedValue: $"Contains '{expectedMessageContains}'",
                    lastObservedValueFactory: () => dialog.MessageText,
                    actionName);
            }

            invoke(dialog);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Dialog '{dialog.AutomationId}' failed to complete {operationDescription}.",
                expectedValue,
                lastObservedValueFactory: () => dialog.MessageText,
                actionName,
                ex);
        }

        return page;
    }

    private static TSelf ExecuteFolderExport<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IFolderExportControl>> selector,
        string folderPath,
        FolderExportCommitMode commitMode,
        string? expectedStatusContains,
        int timeoutMs,
        string actionName)
        where TSelf : UiPage
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var export = Resolve(selector, page);
        try
        {
            WaitUntil(
                page,
                selector,
                () => export.IsEnabled,
                timeoutMs,
                $"Folder export '{export.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={export.IsEnabled}",
                actionName);

            export.SelectFolder(folderPath, commitMode);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Folder export '{export.AutomationId}' failed to complete '{commitMode}'.",
                expectedValue: DescribeFolderExportRequest(folderPath, commitMode, expectedStatusContains),
                lastObservedValueFactory: () => ReadFolderExportValue(export),
                actionName,
                ex);
        }

        if (!string.IsNullOrWhiteSpace(expectedStatusContains))
        {
            WaitUntil(
                page,
                selector,
                () => ContainsText(export.StatusText, expectedStatusContains),
                timeoutMs,
                $"Folder export '{export.AutomationId}' did not reach expected status.",
                expectedValue: $"Contains '{expectedStatusContains}'",
                lastObservedValueFactory: () => ReadFolderExportValue(export),
                actionName);
        }

        return page;
    }

    private static TSelf ExecuteShellNavigation<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IShellNavigationControl>> selector,
        ShellPaneNavigationRequest request,
        int timeoutMs,
        string actionName)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PaneName);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, actionName);
        var shell = Resolve(selector, page);
        try
        {
            WaitUntil(
                page,
                selector,
                () => shell.IsEnabled,
                budget.RemainingMilliseconds,
                $"Shell navigation '{shell.AutomationId}' is not enabled.",
                expectedValue: "IsEnabled=true",
                lastObservedValueFactory: () => $"IsEnabled={shell.IsEnabled}",
                actionName);

            shell.OpenOrActivate(request with { TimeoutMs = budget.RemainingMilliseconds });
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Shell navigation '{shell.AutomationId}' failed to navigate to pane '{request.PaneName}'.",
                expectedValue: DescribeShellNavigationRequest(request),
                lastObservedValueFactory: () => DescribeShellNavigationState(ReadShellNavigationState(shell)),
                actionName,
                ex);
        }

        var stateAfterNavigation = ReadShellNavigationState(shell);
        if (stateAfterNavigation.IsObservable)
        {
            WaitUntil(
                page,
                selector,
                () => ShellNavigationReached(shell, request.PaneName),
                budget.RemainingMilliseconds,
                $"Shell navigation '{shell.AutomationId}' did not reach expected pane.",
                expectedValue: request.PaneName,
                lastObservedValueFactory: () => DescribeShellNavigationState(ReadShellNavigationState(shell)),
                actionName);
        }

        return page;
    }

    private static bool DateBoundMatches(DateTime? actual, DateTime? expected)
    {
        return expected is null || actual?.Date == expected.Value.Date;
    }

    private static bool NumericBoundMatches(double? actual, double? expected)
    {
        return expected is null || (actual is not null && Math.Abs(actual.Value - expected.Value) < 0.001);
    }

    private static bool ContainsText(string? actual, string expected)
    {
        return actual?.Contains(expected, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string DescribeDateRangeFilterRequest(DateRangeFilterRequest request)
    {
        return $"{request.CommitMode}: from={FormatDateBound(request.From)}, to={FormatDateBound(request.To)}";
    }

    private static string DescribeNumericRangeFilterRequest(NumericRangeFilterRequest request)
    {
        return $"{request.CommitMode}: from={FormatNumericBound(request.From)}, to={FormatNumericBound(request.To)}";
    }

    private static string ReadDateRangeFilterValue(IDateRangeFilterControl filter)
    {
        return $"from={FormatDateBound(filter.FromValue)}, to={FormatDateBound(filter.ToValue)}";
    }

    private static string ReadNumericRangeFilterValue(INumericRangeFilterControl filter)
    {
        return $"from={FormatNumericBound(filter.FromValue)}, to={FormatNumericBound(filter.ToValue)}";
    }

    private static string DescribeDialogAction(DialogActionKind actionKind, string? expectedMessageContains)
    {
        return string.IsNullOrWhiteSpace(expectedMessageContains)
            ? actionKind.ToString()
            : $"{actionKind}: message contains '{expectedMessageContains}'";
    }

    private static string DescribeDialogButton(string buttonLocator, string? expectedMessageContains)
    {
        return string.IsNullOrWhiteSpace(expectedMessageContains)
            ? $"Button locator='{buttonLocator}'"
            : $"Button locator='{buttonLocator}': message contains '{expectedMessageContains}'";
    }

    private static string DescribeFolderExportRequest(
        string folderPath,
        FolderExportCommitMode commitMode,
        string? expectedStatusContains)
    {
        var statusExpectation = string.IsNullOrWhiteSpace(expectedStatusContains)
            ? string.Empty
            : $", status contains '{expectedStatusContains}'";
        return $"{commitMode}: folder='{folderPath}'{statusExpectation}";
    }

    private static string ReadFolderExportValue(IFolderExportControl export)
    {
        return $"folder={export.SelectedFolderPath ?? "<none>"}, status={export.StatusText ?? "<none>"}";
    }

    private static string DescribeShellNavigationRequest(ShellPaneNavigationRequest request)
    {
        return $"{request.Mode}: pane='{request.PaneName}'";
    }

    private static bool ShellNavigationReached(IShellNavigationControl shell, string paneName)
    {
        var state = ReadShellNavigationState(shell);
        if (!string.IsNullOrWhiteSpace(state.Error))
        {
            throw new InvalidOperationException(state.Error);
        }

        return ShellPaneNameMatches(state.ActivePaneName, paneName)
            || state.OpenPaneNames.Any(openPaneName => ShellPaneNameMatches(openPaneName, paneName));
    }

    private static ShellNavigationState ReadShellNavigationState(IShellNavigationControl shell)
    {
        try
        {
            return new ShellNavigationState(
                shell.ActivePaneName,
                shell.OpenPaneNames.Where(static value => !string.IsNullOrWhiteSpace(value)).ToArray(),
                Error: null);
        }
        catch (Exception ex)
        {
            return new ShellNavigationState(null, Array.Empty<string>(), ex.Message);
        }
    }

    private static string DescribeShellNavigationState(ShellNavigationState state)
    {
        if (!string.IsNullOrWhiteSpace(state.Error))
        {
            return $"error={state.Error}";
        }

        return $"active={state.ActivePaneName ?? "<none>"}, open=[{string.Join(", ", state.OpenPaneNames)}]";
    }

    private static bool ShellPaneNameMatches(string? actual, string expected)
    {
        return !string.IsNullOrWhiteSpace(actual)
            && string.Equals(NormalizeLookupText(actual), NormalizeLookupText(expected), StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatDateBound(DateTime? value)
    {
        return value?.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "<unchanged>";
    }

    private static string FormatNumericBound(double? value)
    {
        return value?.ToString("G17", CultureInfo.InvariantCulture) ?? "<unchanged>";
    }

    private static TSelf ExecuteGridUserAction<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        string actionName,
        int timeoutMs,
        Action<IGridUserActionControl> action,
        Func<IGridControl, string?> lastObservedValueFactory)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(action);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var grid = Resolve(selector, page);
        try
        {
            if (grid is not IGridUserActionControl actionGrid)
            {
                throw new NotSupportedException(
                    $"Grid '{grid.AutomationId}' does not support user action '{actionName}' in adapter '{page.Capabilities.AdapterId}'.");
            }

            action(actionGrid);
            return page;
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Grid '{grid.AutomationId}' failed to execute user action '{actionName}'.",
                expectedValue: actionName,
                lastObservedValueFactory: () => lastObservedValueFactory(grid),
                actionName,
                ex);
        }
    }

    private static TSelf ExecuteGridCellEdit<TSelf>(
        TSelf page,
        Expression<Func<TSelf, IGridControl>> selector,
        GridCellEditRequest request,
        int timeoutMs,
        string actionName,
        Func<IGridControl, GridCellValueSnapshot>? observedValueFactory = null)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(request);
        GridCellEditRequestValidation.Validate(request);

        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        var grid = Resolve(selector, page);
        observedValueFactory ??= candidate =>
            ReadGridCellSnapshot(candidate, request.RowIndex, request.ColumnIndex);
        var originalValue = observedValueFactory(grid);
        try
        {
            if (grid is not IEditableGridControl editableGrid)
            {
                throw new NotSupportedException(
                    $"Grid '{grid.AutomationId}' does not support cell editing in adapter '{page.Capabilities.AdapterId}'.");
            }

            editableGrid.EditCell(request);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                $"Grid '{grid.AutomationId}' failed to edit cell [{request.RowIndex},{request.ColumnIndex}].",
                expectedValue: DescribeGridCellEditRequest(request),
                lastObservedValueFactory: () => observedValueFactory(grid).DisplayText,
                actionName,
                ex);
        }

        var expectedValue = request.CommitMode == GridCellEditCommitMode.Commit
            ? request.Value
            : originalValue.DisplayText;
        WaitUntil(
            page,
            selector,
            () => MatchesExpectedGridCellValue(
                observedValueFactory(grid),
                originalValue,
                request),
            timeoutMs,
            $"Grid '{grid.AutomationId}' cell [{request.RowIndex},{request.ColumnIndex}] did not reach expected edit result.",
            expectedValue: expectedValue,
            lastObservedValueFactory: () => observedValueFactory(grid).DisplayText,
            actionName);
        return page;
    }

    private static bool MatchesExpectedGridCellValue(
        GridCellValueSnapshot actualValue,
        GridCellValueSnapshot originalValue,
        GridCellEditRequest request)
    {
        if (request.CommitMode == GridCellEditCommitMode.Cancel)
        {
            return actualValue.IsNull == originalValue.IsNull
                && string.Equals(actualValue.DisplayText, originalValue.DisplayText, StringComparison.Ordinal);
        }

        if (request.EditorKind is GridCellEditorKind.ComboBox or GridCellEditorKind.SearchPicker)
        {
            return GridSelectionText.Equals(actualValue.DisplayText, request.Value);
        }

        if (request.EditorKind != GridCellEditorKind.Number)
        {
            return string.Equals(actualValue.DisplayText, request.Value, StringComparison.Ordinal);
        }

        return GridNumericPostcondition.Matches(actualValue, request.Value, request.NumericInput);
    }

    private static GridNumericInput? CreateGridNumericInput(
        string canonicalValue,
        string? numericInputText,
        string? numericInputCultureName)
    {
        if (numericInputText is null)
        {
            if (numericInputCultureName is not null)
            {
                throw new ArgumentException(
                    "A numeric input culture requires numeric input text.",
                    nameof(numericInputCultureName));
            }

            return null;
        }

        GridNumericText.ValidateCultureName(numericInputCultureName, nameof(numericInputCultureName));
        if (!GridNumericText.TryParse(canonicalValue, CultureInfo.InvariantCulture, out var numericValue))
        {
            throw new ArgumentException(
                $"Canonical numeric value '{canonicalValue}' is not valid.",
                nameof(canonicalValue));
        }

        try
        {
            return new GridNumericInput(numericValue, numericInputText, numericInputCultureName);
        }
        catch (ArgumentException exception) when (exception.ParamName == "text")
        {
            throw new ArgumentException(exception.Message, nameof(numericInputText), exception);
        }
    }

    private static string DescribeGridCellEditRequest(GridCellEditRequest request)
    {
        return $"{request.EditorKind}/{request.CommitMode}: [{request.RowIndex},{request.ColumnIndex}]='{request.Value}'";
    }

    private static string? TryReadGridCellValue(IGridControl grid, int rowIndex, int columnIndex)
    {
        return ReadGridCellSnapshot(grid, rowIndex, columnIndex).DisplayText;
    }

    private static GridCellValueSnapshot ReadGridCellSnapshot(IGridControl grid, int rowIndex, int columnIndex)
    {
        var row = grid.GetRowByIndex(rowIndex);
        if (row is null)
        {
            var missingRow = $"<missing row {rowIndex}; rows={grid.Rows.Count}>";
            return new GridCellValueSnapshot(missingRow, missingRow) { IsDisplayOnly = true };
        }

        var cells = row.Cells;
        if (columnIndex >= cells.Count)
        {
            var missingCell = $"<missing cell {rowIndex},{columnIndex}; cells={cells.Count}>";
            return new GridCellValueSnapshot(missingCell, missingCell) { IsDisplayOnly = true };
        }

        return GridRuntimeResolver.ReadCellSnapshot(grid, cells[columnIndex], columnIndex);
    }

    private static TSelf WaitUntilText<TSelf, TControl>(
        TSelf page,
        Expression<Func<TSelf, TControl>> selector,
        Func<TControl, string> textAccessor,
        Func<string, bool> predicate,
        int timeoutMs,
        string valueLabel,
        string expectedValue,
        [CallerMemberName] string operationName = "")
        where TSelf : UiPage
        where TControl : IUiControl
    {
        var search = new VirtualizedLookup.Command(timeoutMs);
        var control = Resolve(selector, page, search, out var current);
        WaitUntil(
            page,
            selector,
            () => predicate(textAccessor(current())),
            timeoutMs,
            $"Control '{control.AutomationId}' did not reach expected {valueLabel}.",
            expectedValue: expectedValue,
            lastObservedValueFactory: () => textAccessor(control),
            operationName: operationName,
            beforeWait: search.Remaining);
        return page;
    }

    private static string ReadVisibleText(IUiControl control)
    {
        var text = control switch
        {
            ILabelControl label => label.Text,
            ITextBoxControl textBox => textBox.Text,
            IComboBoxControl comboBox => comboBox.SelectedItem?.Text ?? string.Empty,
            ISelectableListBoxControl selectableListBox => FirstNonWhiteSpace(
                selectableListBox.SelectedItemText,
                JoinVisibleText(selectableListBox.Items.Select(static item => item.Text))),
            IListBoxControl listBox => JoinVisibleText(listBox.Items.Select(static item => item.Text)),
            ISearchPickerControl searchPicker => FirstNonWhiteSpace(
                searchPicker.SelectedItemText,
                searchPicker.SearchText,
                JoinVisibleText(searchPicker.Items)),
            INotificationControl notification => notification.Text,
            IDialogControl dialog => dialog.MessageText,
            IFolderExportControl export => FirstNonWhiteSpace(export.StatusText, export.SelectedFolderPath),
            IShellNavigationControl shell => FirstNonWhiteSpace(
                shell.ActivePaneName,
                JoinVisibleText(shell.OpenPaneNames)),
            ITreeItemControl treeItem => treeItem.Text,
            ITreeControl tree => ReadTreeVisibleText(tree),
            ITabControl tab => JoinVisibleText(tab.Items.Select(ReadTabItemVisibleText)),
            IGridControl grid => ReadGridVisibleText(grid),
            IReadableTextControl => UiControlText.Read(control),
            _ => null
        };

        return text ?? throw new InvalidOperationException(
            $"Control '{control.AutomationId}' does not expose readable visible text in adapter contract.");
    }

    private static string? ReadTreeVisibleText(ITreeControl tree)
    {
        return FirstNonWhiteSpace(
            tree.SelectedTreeItem is null ? null : ReadTreeItemVisibleText(tree.SelectedTreeItem),
            JoinVisibleText(tree.Items.Select(ReadTreeItemVisibleText)));
    }

    private static string ReadTreeItemVisibleText(ITreeItemControl item)
    {
        var nestedText = JoinVisibleText(item.Items.Select(ReadTreeItemVisibleText));
        return JoinVisibleText([item.Text, nestedText]);
    }

    private static string ReadTabItemVisibleText(ITabItemControl item)
    {
        return item is IReadableTextControl readable
            ? readable.Text
            : throw new InvalidOperationException(
                $"Control '{item.AutomationId}' does not expose readable visible text in adapter contract.");
    }

    private static string ReadGridVisibleText(IGridControl grid)
    {
        return JoinVisibleText(grid.Rows.SelectMany(static row => row.Cells.Select(static cell => cell.Value)));
    }

    private static string JoinVisibleText(IEnumerable<string?> values)
    {
        return string.Join(" ", values.Where(static value => !string.IsNullOrWhiteSpace(value)));
    }

    private static void WaitUntil<TSelf, TControl>(
        TSelf page,
        Expression<Func<TSelf, TControl>> selector,
        Func<bool> condition,
        int timeoutMs,
        string timeoutMessage,
        string? expectedValue = null,
        Func<string?>? lastObservedValueFactory = null,
        [CallerMemberName] string operationName = "",
        Func<TimeSpan>? beforeWait = null)
        where TSelf : UiPage
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);
        try
        {
            var waitOptions = new UiWaitOptions
            {
                Timeout = beforeWait?.Invoke() ?? timeout,
                PollInterval = TimeSpan.FromMilliseconds(100)
            };
            UiWait.Until(
                condition,
                static value => value,
                waitOptions,
                timeoutMessage);
        }
        catch (TimeoutException ex)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                timeoutMessage,
                expectedValue,
                lastObservedValueFactory,
                operationName,
                ex);
        }
        catch (Exception ex) when (ex is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(
                page,
                selector,
                timeout,
                startedAtUtc,
                timeoutMessage,
                expectedValue,
                lastObservedValueFactory,
                operationName,
                ex);
        }
    }

    private static UiOperationException CreateUiOperationException<TSelf, TControl>(
        TSelf page,
        Expression<Func<TSelf, TControl>> selector,
        TimeSpan timeout,
        DateTimeOffset startedAtUtc,
        string failureMessage,
        string? expectedValue,
        Func<string?>? lastObservedValueFactory,
        string operationName,
        Exception exception,
        UiControlDefinition? observedDefinition = null)
        where TSelf : UiPage
    {
        var finishedAtUtc = DateTimeOffset.UtcNow;
        var propertyName = TryGetPropertyName(selector);
        var definition = observedDefinition ?? (operationName == nameof(WaitUntilExists)
            ? null : TryGetControlDefinition(page.GetType(), propertyName));
        var lastObservedValue = TryReadLastObservedValue(lastObservedValueFactory);
        var failureContext = new UiFailureContext(
            OperationName: string.IsNullOrWhiteSpace(operationName) ? "UiOperation" : operationName,
            AdapterId: page.Capabilities.AdapterId,
            Timeout: timeout,
            StartedAtUtc: startedAtUtc,
            FinishedAtUtc: finishedAtUtc,
            Capabilities: page.Capabilities,
            Artifacts: Array.Empty<UiFailureArtifact>(),
            PageTypeFullName: page.GetType().FullName,
            ControlPropertyName: propertyName,
            LocatorValue: definition?.LocatorValue,
            LocatorKind: definition?.LocatorKind,
            ExpectedValue: expectedValue,
            LastObservedValue: lastObservedValue) { ControlScope = definition?.Scope };
        failureContext = AttachArtifacts(page, failureContext);
        var elapsed = finishedAtUtc - startedAtUtc;
        return new UiOperationException(
            CreateUiOperationMessage(failureMessage, timeout, elapsed, expectedValue, lastObservedValue, exception),
            failureContext,
            exception);
    }

    private static string CreateUiOperationMessage(
        string failureMessage,
        TimeSpan timeout,
        TimeSpan elapsed,
        string? expectedValue,
        string? lastObservedValue,
        Exception exception)
    {
        var timeoutMs = (int)timeout.TotalMilliseconds;
        var elapsedMs = (int)elapsed.TotalMilliseconds;

        var details = new List<string>();

        if (expectedValue is not null)
        {
            details.Add($"Expected: '{expectedValue}'");
        }

        if (lastObservedValue is not null)
        {
            details.Add($"Actual: '{lastObservedValue}'");
        }

        details.Add($"Timeout: {timeoutMs}ms");
        details.Add($"Elapsed: {elapsedMs}ms");

        var detailsText = string.Join(". ", details);

        if (exception is TimeoutException)
        {
            return $"{failureMessage} {detailsText}.";
        }

        return $"{failureMessage} Operation failed before timeout: {exception.Message}. {detailsText}.";
    }

    private static bool IsRetryableResolveFailure(Exception exception)
    {
        if (exception is System.Runtime.InteropServices.COMException comException)
        {
            return TransientUiaLookupFailure.IsRetryable(comException);
        }

        if (!IsKnownResolveFailureException(exception) || string.IsNullOrWhiteSpace(exception.Message))
        {
            return false;
        }

        if (exception.Message.Contains("not of expected type", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return exception.Message.Contains("Unknown control", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("cannot be found", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("was not found", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsKnownResolveFailureException(Exception exception)
    {
        return exception is InvalidOperationException
            || string.Equals(exception.GetType().Name, "ElementNotAvailableException", StringComparison.Ordinal);
    }

    private static string DescribeResolvedControl<TControl>(TControl control)
        where TControl : class
    {
        return control is IUiControl uiControl
            ? $"Resolved: {uiControl.AutomationId}"
            : $"Resolved: {typeof(TControl).Name}";
    }

    private static UiFailureContext AttachArtifacts(UiPage page, UiFailureContext failureContext)
    {
        if (page.ResolverInternal is not IUiArtifactCollector collector)
        {
            return failureContext;
        }

        try
        {
            var artifacts = collector.CollectAsync(failureContext).AsTask().GetAwaiter().GetResult();
            return failureContext with
            {
                Artifacts = artifacts ?? Array.Empty<UiFailureArtifact>()
            };
        }
        catch (Exception ex)
        {
            return failureContext with
            {
                Artifacts =
                [
                    new UiFailureArtifact(
                        Kind: "artifact-collection-error",
                        LogicalName: "artifact-collection-error",
                        RelativePath: $"artifacts/ui-failures/{page.Capabilities.AdapterId}/artifact-collection-error.txt",
                        ContentType: "text/plain",
                        IsRequiredByContract: false,
                        InlineTextPreview: ex.Message)
                ]
            };
        }
    }

    private static string? TryGetPropertyName<TSelf, TControl>(Expression<Func<TSelf, TControl>> selector)
    {
        return selector.Body switch
        {
            MemberExpression memberExpression => memberExpression.Member.Name,
            UnaryExpression { Operand: MemberExpression memberExpression } => memberExpression.Member.Name,
            _ => null
        };
    }

    private static UiControlDefinition? TryGetControlDefinition(Type pageType, string? propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName) || string.IsNullOrWhiteSpace(pageType.FullName))
        {
            return null;
        }

        var definitionsType = pageType.Assembly.GetType($"{pageType.FullName}Definitions");
        var definitionProperty = definitionsType?.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
        return definitionProperty?.GetValue(null) as UiControlDefinition;
    }

    private static string? TryReadLastObservedValue(Func<string?>? lastObservedValueFactory)
    {
        if (lastObservedValueFactory is null)
        {
            return null;
        }

        try
        {
            return lastObservedValueFactory();
        }
        catch (Exception ex)
        {
            return $"<error: {ex.Message}>";
        }
    }

    private static ITreeItemControl? FindTreeItem(IEnumerable<ITreeItemControl> items, string itemText)
    {
        foreach (var item in items)
        {
            if (TextMatches(item.Text, itemText) || TextMatches(item.Name, itemText))
            {
                return item;
            }

            try
            {
                item.Expand();
            }
            catch
            {
                // Tree expansion is best effort for mixed runtimes.
            }

            var nested = FindTreeItem(item.Items, itemText);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool TreeItemMatches(ITreeItemControl? actual, ITreeItemControl expected, string expectedText)
    {
        if (actual is null)
        {
            return false;
        }

        return TextMatches(actual.Text, expectedText)
            || TextMatches(actual.Name, expectedText)
            || TextMatches(actual.AutomationId, expectedText)
            || TextMatches(actual.AutomationId, expected.AutomationId)
            || TextMatches(actual.Name, expected.Name)
            || TextMatches(actual.Text, expected.Text);
    }

    private static string? GetTreeItemDisplayValue(ITreeItemControl? item)
    {
        if (item is null)
        {
            return null;
        }

        return FirstNonWhiteSpace(item.Text, item.Name, item.AutomationId);
    }

    private static string? FirstNonWhiteSpace(params string?[] values)
    {
        return values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
    }

    private static bool SpinnerValuesEqual(double actual, double expected)
    {
        return Math.Abs(actual - expected) < 0.001;
    }

    private static void ValidateTimeOfDay(TimeSpan value, string parameterName)
    {
        if (value < TimeSpan.Zero || value >= TimeSpan.FromDays(1))
        {
            throw new ArgumentOutOfRangeException(parameterName, value, "Time picker value must be within one day.");
        }
    }

    private static bool TextMatches(string? actual, string expected)
    {
        return string.Equals(NormalizeLookupText(actual), NormalizeLookupText(expected), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeLookupText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    private sealed record ShellNavigationState(
        string? ActivePaneName,
        IReadOnlyList<string> OpenPaneNames,
        string? Error)
    {
        public bool IsObservable =>
            !string.IsNullOrWhiteSpace(Error)
            || !string.IsNullOrWhiteSpace(ActivePaneName)
            || OpenPaneNames.Count > 0;
    }
}
