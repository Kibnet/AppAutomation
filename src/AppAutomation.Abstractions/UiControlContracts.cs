namespace AppAutomation.Abstractions;

/// <summary>
/// Base interface for all UI controls in the automation framework.
/// </summary>
/// <remarks>
/// All control types derive from this interface, providing common properties
/// for identification and state. Implementations should wrap platform-specific
/// automation elements (e.g., FlaUI, Avalonia Headless).
/// </remarks>
public interface IUiControl
{
    /// <summary>
    /// Gets the automation identifier of the control.
    /// </summary>
    /// <value>The unique automation ID used to locate the control.</value>
    string AutomationId { get; }

    /// <summary>
    /// Gets the display name of the control.
    /// </summary>
    /// <value>The human-readable name of the control, often used as a fallback locator.</value>
    string Name { get; }

    /// <summary>
    /// Gets a value indicating whether the control is enabled and can accept user input.
    /// </summary>
    /// <value><see langword="true"/> if the control is enabled; otherwise, <see langword="false"/>.</value>
    bool IsEnabled { get; }
}

/// <summary>
/// Optional capability for controls whose current availability or visibility can be observed.
/// </summary>
public interface IUiControlAvailability : IUiControl
{
    /// <summary>
    /// Gets a value indicating whether the control is currently attached and visible to the user.
    /// </summary>
    bool IsAvailable { get; }
}

/// <summary>
/// Optional capability for controls that expose whether their value can be edited.
/// </summary>
public interface IReadOnlyStateControl : IUiControl
{
    /// <summary>
    /// Tries to read the current read-only state. An unavailable state must not be treated as editable.
    /// </summary>
    bool TryGetIsReadOnly(out bool isReadOnly);
}

/// <summary>
/// Represents a control that exposes visible read-only text.
/// </summary>
public interface IReadableTextControl : IUiControl
{
    /// <summary>
    /// Gets the text currently displayed by the control.
    /// </summary>
    string Text { get; }
}

/// <summary>
/// Represents a text input control such as a TextBox or text field.
/// </summary>
public interface ITextBoxControl : IUiControl
{
    /// <summary>
    /// Gets the confirmed read-only state of the text input.
    /// </summary>
    bool IsReadOnly => ReadOnlyStateReader.Read(this);

    /// <summary>
    /// Gets or sets the text content of the control.
    /// </summary>
    /// <value>The current text value of the text box.</value>
    string Text { get; set; }

    /// <summary>
    /// Enters text into the control, clearing any existing content.
    /// </summary>
    /// <param name="value">The text to enter into the control.</param>
    void Enter(string value);
}

internal interface IBudgetedTextEntry
{
    void Enter(string value, UiOperationTimeoutBudget budget);
}

/// <summary>
/// Represents a clickable button control.
/// </summary>
public interface IButtonControl : IUiControl
{
    /// <summary>
    /// Invokes (clicks) the button.
    /// </summary>
    void Invoke();
}

/// <summary>
/// Represents a read-only label control that displays text.
/// </summary>
public interface ILabelControl : IUiControl
{
    /// <summary>
    /// Gets the text content displayed by the label.
    /// </summary>
    /// <value>The label's display text.</value>
    string Text { get; }
}

/// <summary>
/// Represents an individual item within a <see cref="IListBoxControl"/>.
/// </summary>
public interface IListBoxItem
{
    /// <summary>
    /// Gets the text content of the list item.
    /// </summary>
    /// <value>The item's text, or <see langword="null"/> if not available.</value>
    string? Text { get; }

    /// <summary>
    /// Gets the name of the list item.
    /// </summary>
    /// <value>The item's name, or <see langword="null"/> if not available.</value>
    string? Name { get; }
}

/// <summary>
/// Represents a list box control containing selectable items.
/// </summary>
public interface IListBoxControl : IUiControl
{
    /// <summary>
    /// Gets the collection of items in the list box.
    /// </summary>
    /// <value>A read-only list of <see cref="IListBoxItem"/> instances.</value>
    IReadOnlyList<IListBoxItem> Items { get; }
}

internal interface IListBoxTextProbe
{
    bool ContainsText(string expectedText, UiOperationTimeoutBudget budget);
}

/// <summary>
/// Represents a list box control that supports interactive item selection.
/// </summary>
public interface ISelectableListBoxControl : IListBoxControl
{
    /// <summary>
    /// Gets the text of the currently selected item, if any.
    /// </summary>
    string? SelectedItemText { get; }

    /// <summary>
    /// Selects an item by its display text.
    /// </summary>
    /// <param name="itemText">The text of the item to select.</param>
    void SelectItem(string itemText);
}

/// <summary>
/// Optional list-box capability for selecting an item within the caller's remaining operation time.
/// </summary>
public interface ITimedSelectableListBoxControl : ISelectableListBoxControl
{
    /// <summary>Selects an item by display text within the supplied timeout.</summary>
    void SelectItem(string itemText, int timeoutMs);
}

/// <summary>
/// Optional list-box capability for selecting one item by exact display text.
/// </summary>
public interface IExactSelectableListBoxControl : ISelectableListBoxControl
{
    /// <summary>Selects an item using ordinal, case-sensitive display-text matching.</summary>
    void SelectItemExact(string itemText);
}

/// <summary>
/// Represents a check box control with a tri-state checked value.
/// </summary>
public interface ICheckBoxControl : IUiControl
{
    /// <summary>
    /// Gets or sets the checked state of the check box.
    /// </summary>
    /// <value>
    /// <see langword="true"/> if checked, <see langword="false"/> if unchecked,
    /// or <see langword="null"/> for indeterminate state.
    /// </value>
    bool? IsChecked { get; set; }
}

/// <summary>
/// Represents an individual item within a <see cref="IComboBoxControl"/>.
/// </summary>
public interface IComboBoxItem
{
    /// <summary>
    /// Gets the display text of the combo box item.
    /// </summary>
    /// <value>The item's display text.</value>
    string Text { get; }

    /// <summary>
    /// Gets the name of the combo box item.
    /// </summary>
    /// <value>The item's name identifier.</value>
    string Name { get; }
}

/// <summary>
/// Represents a combo box (drop-down) control with selectable items.
/// </summary>
public interface IComboBoxControl : IUiControl
{
    /// <summary>
    /// Gets the collection of items in the combo box.
    /// </summary>
    /// <value>A read-only list of <see cref="IComboBoxItem"/> instances.</value>
    IReadOnlyList<IComboBoxItem> Items { get; }

    /// <summary>
    /// Gets the currently selected item.
    /// </summary>
    /// <value>The selected <see cref="IComboBoxItem"/>, or <see langword="null"/> if nothing is selected.</value>
    IComboBoxItem? SelectedItem { get; }

    /// <summary>
    /// Gets or sets the zero-based index of the selected item.
    /// </summary>
    /// <value>The selected item index, or -1 if nothing is selected.</value>
    int SelectedIndex { get; set; }

    /// <summary>
    /// Selects an item by its zero-based index.
    /// </summary>
    /// <param name="index">The index of the item to select.</param>
    void SelectByIndex(int index);

    /// <summary>
    /// Expands the combo box to show its drop-down list.
    /// </summary>
    void Expand();
}

/// <summary>
/// Represents a composite search picker control that combines a search input with a results list.
/// </summary>
/// <remarks>
/// This interface abstracts a common UI pattern where users type to search and then select from filtered results.
/// Use <see cref="SearchPickerParts"/> and <see cref="UiControlResolverExtensions.WithSearchPicker"/> to compose
/// this control from individual primitive controls.
/// </remarks>
public interface ISearchPickerControl : IUiControl
{
    /// <summary>
    /// Gets the current text in the search input field.
    /// </summary>
    /// <value>The search query text.</value>
    string SearchText { get; }

    /// <summary>
    /// Gets the text of the currently selected item.
    /// </summary>
    /// <value>The selected item's text, or <see langword="null"/> if nothing is selected.</value>
    string? SelectedItemText { get; }

    /// <summary>
    /// Gets the collection of available items in the results list.
    /// </summary>
    /// <value>A read-only list of item display texts.</value>
    IReadOnlyList<string> Items { get; }

    /// <summary>
    /// Enters a search query into the search input field.
    /// </summary>
    /// <param name="value">The search text to enter.</param>
    void Search(string value);

    /// <summary>
    /// Expands the results list to show available items.
    /// </summary>
    void Expand();

    /// <summary>
    /// Selects an item from the results list by its display text.
    /// </summary>
    /// <param name="itemText">The text of the item to select.</param>
    void SelectItem(string itemText);
}

/// <summary>
/// Represents a search input with an optional, dynamically populated history popup.
/// </summary>
/// <remarks>
/// Empty history is a state of this control, not a different capability or implementation.
/// </remarks>
public interface ISearchControl : IUiControl
{
    /// <summary>Gets the current search text.</summary>
    string Text { get; }

    /// <summary>Gets the history items currently exposed by the popup.</summary>
    IReadOnlyList<string> HistoryItems { get; }

    /// <summary>Gets a value indicating whether the history popup is currently open.</summary>
    bool IsHistoryOpen { get; }

    /// <summary>Enters a non-empty search value.</summary>
    void EnterSearch(string value);

    /// <summary>Clears the current search value.</summary>
    void ClearSearch();

    /// <summary>Opens history when history is available.</summary>
    void OpenHistory();

    /// <summary>Applies an exact value from search history.</summary>
    void ApplySearchFromHistory(string value);
}

/// <summary>
/// Provider primitive used by <see cref="ISearchControl"/> to expose and invoke history items.
/// </summary>
public interface ISearchHistoryItemsControl : IUiControlAvailability
{
    /// <summary>Gets the currently visible history item texts.</summary>
    IReadOnlyList<string> Items { get; }

    /// <summary>Invokes the history item with the requested display text.</summary>
    void Apply(string itemText);
}

/// <summary>Optional UI capability for opening a history popup without a separate button.</summary>
public interface ISearchHistoryPopupControl
{
    /// <summary>Opens the real popup when its history surface is available.</summary>
    bool TryOpen();
}

/// <summary>
/// Represents the checkbox-items surface inside a multi-select popup.
/// </summary>
public interface IMultiSelectItemsControl : IUiControl
{
    /// <summary>
    /// Gets all available item texts.
    /// </summary>
    IReadOnlyList<string> Items { get; }

    /// <summary>
    /// Gets the currently selected item texts.
    /// </summary>
    IReadOnlyList<string> SelectedItems { get; }

    /// <summary>
    /// Sets the exact selected item set.
    /// </summary>
    /// <param name="values">The item texts that should remain selected.</param>
    void SetSelectedItems(IReadOnlyCollection<string> values);

    /// <summary>
    /// Validates and sets the exact selected item set, returning the available-item snapshot used for validation.
    /// </summary>
    /// <remarks>
    /// Virtualized providers can override this operation to avoid enumerating the same popup twice.
    /// </remarks>
    /// <param name="values">The item texts that should remain selected.</param>
    /// <returns>All item texts that were available when the selection was validated.</returns>
    IReadOnlyList<string> SetSelectedItemsAndGetAvailableItems(IReadOnlyCollection<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var availableItems = Items;
        if (availableItems.Distinct(StringComparer.OrdinalIgnoreCase).Count() != availableItems.Count)
        {
            throw new InvalidOperationException("Multi-select items container exposes duplicate item text.");
        }

        var missingItems = values
            .Where(requested => !availableItems.Contains(requested, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (missingItems.Length > 0)
        {
            throw new InvalidOperationException(
                $"Multi-select items were not found: [{string.Join(", ", missingItems)}].");
        }

        SetSelectedItems(values);
        return availableItems;
    }
}

/// <summary>
/// Represents a composite multi-select popup with explicit apply and cancel actions.
/// </summary>
public interface IMultiSelectControl : IUiControl
{
    /// <summary>
    /// Gets all available item texts.
    /// </summary>
    IReadOnlyList<string> Items { get; }

    /// <summary>
    /// Gets the committed or currently pending selected item texts.
    /// </summary>
    IReadOnlyList<string> SelectedItems { get; }

    /// <summary>
    /// Gets a value indicating whether the popup is currently open.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// Opens the popup.
    /// </summary>
    void Open();

    /// <summary>
    /// Sets the exact pending selected item set.
    /// </summary>
    /// <param name="values">The item texts that should remain selected.</param>
    void SetSelectedItems(IReadOnlyCollection<string> values);

    /// <summary>
    /// Applies the pending selection and closes the popup.
    /// </summary>
    void Apply();

    /// <summary>
    /// Cancels the pending selection and closes the popup.
    /// </summary>
    void Cancel();
}

/// <summary>
/// Represents a logical ComboBoxEditor-style filter whose selected value set may contain zero, one, or many items.
/// </summary>
/// <remarks>
/// The selected item count is action data. It does not select a different control contract or execution path.
/// </remarks>
public interface IComboBoxFilterControl : IMultiSelectControl
{
}

/// <summary>
/// Represents a radio button control within a mutually exclusive group.
/// </summary>
public interface IRadioButtonControl : IUiControl
{
    /// <summary>
    /// Gets or sets the checked state of the radio button.
    /// </summary>
    /// <value>
    /// <see langword="true"/> if selected, <see langword="false"/> if not selected,
    /// or <see langword="null"/> for indeterminate state.
    /// </value>
    bool? IsChecked { get; set; }
}

/// <summary>
/// Represents a toggle button control that switches between on/off states.
/// </summary>
public interface IToggleButtonControl : IUiControl
{
    /// <summary>
    /// Gets a value indicating whether the toggle is currently in the "on" state.
    /// </summary>
    /// <value><see langword="true"/> if toggled on; otherwise, <see langword="false"/>.</value>
    bool IsToggled { get; }

    /// <summary>
    /// Toggles the button to the opposite state.
    /// </summary>
    void Toggle();
}

/// <summary>
/// Represents a content container with an expanded or collapsed state.
/// </summary>
public interface IExpanderControl : IUiControl
{
    /// <summary>
    /// Gets a value indicating whether the content is expanded.
    /// </summary>
    bool IsExpanded { get; }

    /// <summary>
    /// Expands the content container.
    /// </summary>
    void Expand();

    /// <summary>
    /// Collapses the content container.
    /// </summary>
    void Collapse();
}

/// <summary>
/// Represents a control that selects a color without exposing a provider-specific color type.
/// </summary>
public interface IColorPickerControl : IUiControl
{
    /// <summary>
    /// Gets or sets the selected color as canonical <c>#AARRGGBB</c> text.
    /// </summary>
    string Color { get; set; }
}

/// <summary>
/// Represents a menu whose items are addressed by an exact root-to-leaf caption path.
/// </summary>
public interface IMenuControl : IUiControl
{
    /// <summary>Gets the currently materialized root items, without opening the menu.</summary>
    IReadOnlyList<IMenuItemControl> Items => throw new NotSupportedException("The menu provider does not expose readable items.");

    /// <summary>Dismisses this menu without invoking an item.</summary>
    void Dismiss() => throw new NotSupportedException("The menu provider does not support dismissing the menu.");

    /// <summary>
    /// Opens the menu hierarchy and invokes one unambiguous leaf item.
    /// </summary>
    void InvokeItem(IReadOnlyList<string> path, int timeoutMs);
}

/// <summary>
/// Represents a stable, directly addressable menu item.
/// </summary>
public interface IMenuItemControl : IUiControl
{
    /// <summary>
    /// Invokes the item through the provider's native menu gesture.
    /// </summary>
    void Invoke(int timeoutMs);
}

/// <summary>
/// Optional runtime capability implemented by controls that can own a context menu.
/// </summary>
public interface IContextMenuOwnerControl : IUiControl
{
    /// <summary>
    /// Opens the owner's context menu and invokes one exact root-to-leaf item path.
    /// </summary>
    void InvokeContextMenuItem(IReadOnlyList<string> path, int timeoutMs);
}

/// <summary>
/// Represents a slider control for selecting a value within a range.
/// </summary>
public interface ISliderControl : IUiControl
{
    /// <summary>
    /// Gets or sets the current value of the slider.
    /// </summary>
    /// <value>The slider's current position value.</value>
    double Value { get; set; }
}

/// <summary>
/// Represents a progress bar control that displays completion progress.
/// </summary>
public interface IProgressBarControl : IUiControl
{
    /// <summary>
    /// Gets the current progress value.
    /// </summary>
    /// <value>The progress value, typically between 0 and 100.</value>
    double Value { get; }
}

/// <summary>
/// Represents a calendar control for date selection.
/// </summary>
public interface ICalendarControl : IUiControl
{
    /// <summary>
    /// Gets the collection of currently selected dates.
    /// </summary>
    /// <value>A read-only list of selected <see cref="DateTime"/> values.</value>
    IReadOnlyList<DateTime> SelectedDates { get; }

    /// <summary>
    /// Selects a specific date on the calendar.
    /// </summary>
    /// <param name="selectedDate">The date to select.</param>
    void SelectDate(DateTime selectedDate);
}

/// <summary>
/// Represents a date-time picker control for selecting a single date.
/// </summary>
public interface IDateTimePickerControl : IUiControl
{
    /// <summary>
    /// Gets the confirmed read-only state of the date editor.
    /// </summary>
    bool IsReadOnly => ReadOnlyStateReader.Read(this);

    /// <summary>
    /// Gets or sets the selected date.
    /// </summary>
    /// <value>The selected <see cref="DateTime"/>, or <see langword="null"/> if no date is selected.</value>
    DateTime? SelectedDate { get; set; }
}

/// <summary>
/// Represents a time-of-day picker control.
/// </summary>
public interface ITimePickerControl : IUiControl
{
    /// <summary>
    /// Gets or sets the selected time of day.
    /// </summary>
    TimeSpan? SelectedTime { get; set; }
}

/// <summary>
/// Represents a numeric spinner (up/down) control.
/// </summary>
public interface ISpinnerControl : IUiControl
{
    /// <summary>
    /// Gets or sets the current numeric value of the spinner.
    /// </summary>
    /// <value>The spinner's current value.</value>
    double Value { get; set; }
}

internal interface ISpinnerValueOperationControl
{
    void SetValue(double value, UiOperationTimeoutBudget budget);
}

internal interface IAppliedSpinnerValueControl
{
    double? ReadAppliedValue();
}

internal interface IComboBoxIndexOperationControl
{
    void SelectByIndex(int index, UiOperationTimeoutBudget budget);
}

/// <summary>
/// Describes how a popup filter operation should be finished.
/// </summary>
public enum FilterPopupCommitMode
{
    /// <summary>
    /// Apply the entered filter values.
    /// </summary>
    Apply = 0,

    /// <summary>
    /// Cancel the popup operation.
    /// </summary>
    Cancel = 1
}

/// <summary>
/// Describes which primitive editor kind is used inside a composite filter popup.
/// </summary>
public enum FilterValueEditorKind
{
    /// <summary>
    /// A text box editor. Dates use yyyy-MM-dd; numbers use invariant culture.
    /// </summary>
    TextBox = 0,

    /// <summary>
    /// A date-time picker editor.
    /// </summary>
    DateTimePicker = 1,

    /// <summary>
    /// A numeric spinner editor.
    /// </summary>
    Spinner = 2
}

/// <summary>
/// Describes a date range filter popup request.
/// </summary>
/// <param name="From">The optional lower date bound. <see langword="null"/> leaves this bound unchanged.</param>
/// <param name="To">The optional upper date bound. <see langword="null"/> leaves this bound unchanged.</param>
/// <param name="CommitMode">Whether to apply or cancel the popup operation.</param>
public sealed record DateRangeFilterRequest(
    DateTime? From,
    DateTime? To,
    FilterPopupCommitMode CommitMode = FilterPopupCommitMode.Apply);

/// <summary>
/// Describes a numeric range filter popup request.
/// </summary>
/// <param name="From">The optional lower numeric bound. <see langword="null"/> leaves this bound unchanged.</param>
/// <param name="To">The optional upper numeric bound. <see langword="null"/> leaves this bound unchanged.</param>
/// <param name="CommitMode">Whether to apply or cancel the popup operation.</param>
public sealed record NumericRangeFilterRequest(
    double? From,
    double? To,
    FilterPopupCommitMode CommitMode = FilterPopupCommitMode.Apply);

/// <summary>
/// Represents a composite popup filter for date ranges.
/// </summary>
public interface IDateRangeFilterControl : IUiControl
{
    /// <summary>
    /// Gets the current lower date bound when it can be read from the configured editor.
    /// </summary>
    DateTime? FromValue { get; }

    /// <summary>
    /// Gets the current upper date bound when it can be read from the configured editor.
    /// </summary>
    DateTime? ToValue { get; }

    /// <summary>
    /// Opens the filter popup if an open trigger is configured.
    /// </summary>
    void Open();

    /// <summary>
    /// Sets date bounds and applies or cancels the popup operation.
    /// </summary>
    /// <param name="request">The range request.</param>
    void SetRange(DateRangeFilterRequest request);
}

/// <summary>
/// Represents a composite popup filter for numeric ranges.
/// </summary>
public interface INumericRangeFilterControl : IUiControl
{
    /// <summary>
    /// Gets the current lower numeric bound when it can be read from the configured editor.
    /// </summary>
    double? FromValue { get; }

    /// <summary>
    /// Gets the current upper numeric bound when it can be read from the configured editor.
    /// </summary>
    double? ToValue { get; }

    /// <summary>
    /// Opens the filter popup if an open trigger is configured.
    /// </summary>
    void Open();

    /// <summary>
    /// Sets numeric bounds and applies or cancels the popup operation.
    /// </summary>
    /// <param name="request">The range request.</param>
    void SetRange(NumericRangeFilterRequest request);
}

/// <summary>
/// Describes how a modal dialog operation should be completed.
/// </summary>
public enum DialogActionKind
{
    /// <summary>
    /// Invoke the dialog's confirm/accept action.
    /// </summary>
    Confirm = 0,

    /// <summary>
    /// Invoke the dialog's cancel action.
    /// </summary>
    Cancel = 1,

    /// <summary>
    /// Invoke the dialog's dismiss/close action.
    /// </summary>
    Dismiss = 2
}

/// <summary>
/// Describes how a folder export picker operation should be completed.
/// </summary>
public enum FolderExportCommitMode
{
    /// <summary>
    /// Select the requested folder and continue the export.
    /// </summary>
    Select = 0,

    /// <summary>
    /// Cancel the export picker operation.
    /// </summary>
    Cancel = 1
}

/// <summary>
/// Represents a modal dialog with a readable message and explicit completion actions.
/// </summary>
public interface IDialogControl : IUiControl
{
    /// <summary>
    /// Gets the dialog message text.
    /// </summary>
    string MessageText { get; }

    /// <summary>
    /// Completes the dialog using the requested action.
    /// </summary>
    /// <param name="actionKind">The dialog action to invoke.</param>
    void Complete(DialogActionKind actionKind = DialogActionKind.Confirm);
}

/// <summary>
/// Represents a dialog whose configured buttons can be invoked by their stable locator.
/// </summary>
public interface IAddressableDialogControl : IDialogControl
{
    /// <summary>
    /// Invokes exactly one button registered for this dialog under the supplied locator.
    /// </summary>
    /// <param name="buttonLocator">The stable locator registered in <see cref="DialogControlParts"/>.</param>
    void InvokeButton(string buttonLocator);
}

/// <summary>
/// Represents a toast, notification, or status message that can be asserted by text.
/// </summary>
public interface INotificationControl : IUiControl
{
    /// <summary>
    /// Gets the current notification text. A composite family with several visible
    /// instances requires <see cref="UiPageExtensions.WaitUntilNotificationContains{TSelf}"/>
    /// instead of choosing an arbitrary instance.
    /// </summary>
    string Text { get; }

    /// <summary>
    /// Dismisses the notification when a dismiss action is configured by the runtime adapter.
    /// </summary>
    void Dismiss();
}

// Optional built-in provider capability; public notification registrations remain unchanged.
internal interface INotificationRuntimeResolver
{
    IReadOnlyList<NotificationRuntimeSnapshot>? ReadNotifications(
        UiControlDefinition rootDefinition, NotificationControlParts parts);
}

internal sealed record NotificationRuntimeSnapshot(string Text, bool IsEnabled, Action Dismiss);

internal interface INotificationMessagesControl
{
    IReadOnlyList<string> ReadVisibleMessages();
}

/// <summary>
/// Represents an export flow that chooses a target folder through stable in-app controls.
/// </summary>
public interface IFolderExportControl : IUiControl
{
    /// <summary>
    /// Gets the currently entered or selected folder path when it can be read.
    /// </summary>
    string? SelectedFolderPath { get; }

    /// <summary>
    /// Gets the export status text when a status part is configured.
    /// </summary>
    string? StatusText { get; }

    /// <summary>
    /// Opens the export picker and selects or cancels the folder operation.
    /// </summary>
    /// <param name="folderPath">The folder path to enter for select mode.</param>
    /// <param name="commitMode">Whether to select the folder or cancel the picker.</param>
    void SelectFolder(string folderPath, FolderExportCommitMode commitMode = FolderExportCommitMode.Select);
}

/// <summary>
/// Describes how shell navigation should handle the requested pane.
/// </summary>
public enum ShellPaneNavigationMode
{
    /// <summary>
    /// Activate an already-open pane when possible; otherwise open it through the navigation source.
    /// </summary>
    OpenOrActivate = 0,

    /// <summary>
    /// Open the pane through the navigation source.
    /// </summary>
    Open = 1,

    /// <summary>
    /// Activate an already-open pane.
    /// </summary>
    Activate = 2
}

/// <summary>
/// Describes which primitive control is used as the shell navigation source.
/// </summary>
public enum ShellNavigationSourceKind
{
    /// <summary>
    /// A tree control is used as the navigation source.
    /// </summary>
    Tree = 0,

    /// <summary>
    /// A selectable list box is used as the navigation source.
    /// </summary>
    ListBox = 1,

    /// <summary>
    /// A tab control is used as the navigation source.
    /// </summary>
    Tab = 2
}

/// <summary>
/// Describes a shell pane navigation request.
/// </summary>
/// <param name="PaneName">The visible pane or navigation item name.</param>
/// <param name="Mode">How to open or activate the pane.</param>
public sealed record ShellPaneNavigationRequest(
    string PaneName,
    ShellPaneNavigationMode Mode = ShellPaneNavigationMode.OpenOrActivate)
{
    /// <summary>Gets the remaining time available for the runtime navigation action.</summary>
    public int TimeoutMs { get; init; } = 5000;
}

/// <summary>
/// Represents application shell navigation over stable page and pane anchors.
/// </summary>
public interface IShellNavigationControl : IUiControl
{
    /// <summary>
    /// Gets the active pane name when it can be observed.
    /// </summary>
    string? ActivePaneName { get; }

    /// <summary>
    /// Gets the names of currently open panes when they can be observed.
    /// </summary>
    IReadOnlyList<string> OpenPaneNames { get; }

    /// <summary>
    /// Opens or activates the requested shell pane.
    /// </summary>
    /// <param name="request">The navigation request.</param>
    void OpenOrActivate(ShellPaneNavigationRequest request);
}

/// <summary>
/// Represents an individual tab within a <see cref="ITabControl"/>.
/// </summary>
public interface ITabItemControl : IUiControl
{
    /// <summary>
    /// Gets a value indicating whether this tab is currently selected.
    /// </summary>
    /// <value><see langword="true"/> if the tab is selected; otherwise, <see langword="false"/>.</value>
    bool IsSelected { get; }

    /// <summary>
    /// Selects this tab, making it the active tab.
    /// </summary>
    void SelectTab();
}

/// <summary>
/// Represents a tab control containing multiple tab items.
/// </summary>
public interface ITabControl : IUiControl
{
    /// <summary>
    /// Gets the collection of tab items.
    /// </summary>
    /// <value>A read-only list of <see cref="ITabItemControl"/> instances.</value>
    IReadOnlyList<ITabItemControl> Items { get; }

    /// <summary>
    /// Selects a tab by its display text.
    /// </summary>
    /// <param name="itemText">The text of the tab to select.</param>
    void SelectTabItem(string itemText);
}

/// <summary>
/// Represents an individual node within a tree control.
/// </summary>
public interface ITreeItemControl : IUiControl
{
    /// <summary>
    /// Gets or sets a value indicating whether this tree node is selected.
    /// </summary>
    /// <value><see langword="true"/> if selected; otherwise, <see langword="false"/>.</value>
    bool IsSelected { get; set; }

    /// <summary>
    /// Gets the display text of the tree node.
    /// </summary>
    /// <value>The node's text label.</value>
    string Text { get; }

    /// <summary>
    /// Gets the child items of this tree node.
    /// </summary>
    /// <value>A read-only list of child <see cref="ITreeItemControl"/> instances.</value>
    IReadOnlyList<ITreeItemControl> Items { get; }

    /// <summary>
    /// Expands the tree node to reveal its children.
    /// </summary>
    void Expand();

    /// <summary>
    /// Selects this tree node.
    /// </summary>
    void SelectNode();
}

/// <summary>
/// Represents a hierarchical tree control.
/// </summary>
public interface ITreeControl : IUiControl
{
    /// <summary>
    /// Gets the root-level items of the tree.
    /// </summary>
    /// <value>A read-only list of root <see cref="ITreeItemControl"/> instances.</value>
    IReadOnlyList<ITreeItemControl> Items { get; }

    /// <summary>
    /// Gets the currently selected tree item.
    /// </summary>
    /// <value>The selected <see cref="ITreeItemControl"/>, or <see langword="null"/> if nothing is selected.</value>
    ITreeItemControl? SelectedTreeItem { get; }
}

/// <summary>
/// Represents an individual cell within a grid row.
/// </summary>
public interface IGridCellControl
{
    /// <summary>
    /// Gets the value displayed in the cell.
    /// </summary>
    /// <value>The cell's string value.</value>
    string Value { get; }
}

/// <summary>
/// Represents a row within a grid control.
/// </summary>
public interface IGridRowControl
{
    /// <summary>
    /// Gets the collection of cells in this row.
    /// </summary>
    /// <value>A read-only list of <see cref="IGridCellControl"/> instances.</value>
    IReadOnlyList<IGridCellControl> Cells { get; }
}

/// <summary>
/// Represents a data grid control with rows and cells.
/// </summary>
public interface IGridControl : IUiControl
{
    /// <summary>
    /// Gets all rows in the grid.
    /// </summary>
    /// <value>A read-only list of <see cref="IGridRowControl"/> instances.</value>
    IReadOnlyList<IGridRowControl> Rows { get; }

    /// <summary>
    /// Gets a row by its zero-based index.
    /// </summary>
    /// <param name="index">The row index.</param>
    /// <returns>The <see cref="IGridRowControl"/> at the specified index, or <see langword="null"/> if the index is out of range.</returns>
    IGridRowControl? GetRowByIndex(int index);
}

/// <summary>
/// Represents a grid control that can execute user-level grid actions.
/// </summary>
/// <remarks>
/// Implement this interface only when the runtime adapter has stable provider support for
/// row activation, column sorting, scrolling, cell copy, and export triggers. Callers should
/// use <see cref="UiPageExtensions"/> methods so unsupported runtimes report consistent diagnostics.
/// </remarks>
public interface IGridUserActionControl : IGridControl
{
    /// <summary>
    /// Opens or activates a row by its zero-based index.
    /// </summary>
    /// <param name="rowIndex">The zero-based row index.</param>
    void OpenRow(int rowIndex);

    /// <summary>
    /// Sorts the grid by the specified column.
    /// </summary>
    /// <param name="columnName">The stable column name or visible header text.</param>
    void SortByColumn(string columnName);

    /// <summary>
    /// Scrolls the grid to the end or triggers its load-more behavior.
    /// </summary>
    void ScrollToEnd();

    /// <summary>
    /// Copies or reads a cell value by zero-based row and column indexes.
    /// </summary>
    /// <param name="rowIndex">The zero-based row index.</param>
    /// <param name="columnIndex">The zero-based column index.</param>
    /// <returns>The copied cell value when the runtime can read it.</returns>
    string CopyCell(int rowIndex, int columnIndex);

    /// <summary>
    /// Invokes the grid export action.
    /// </summary>
    void Export();
}

/// <summary>
/// Describes the editor kind used for a grid cell edit operation.
/// </summary>
public enum GridCellEditorKind
{
    /// <summary>
    /// A text editor.
    /// </summary>
    Text = 0,

    /// <summary>
    /// A numeric editor such as a spin editor.
    /// </summary>
    Number = 1,

    /// <summary>
    /// A date editor.
    /// </summary>
    Date = 2,

    /// <summary>
    /// A combo box editor.
    /// </summary>
    ComboBox = 3,

    /// <summary>
    /// A composite search picker editor.
    /// </summary>
    SearchPicker = 4,

    /// <summary>
    /// A time-of-day picker editor.
    /// </summary>
    Time = 5,

    /// <summary>
    /// A color picker editor.
    /// </summary>
    Color = 6,

    /// <summary>
    /// A boolean check-box editor.
    /// </summary>
    CheckBox = 7
}

/// <summary>
/// Describes how a grid cell edit operation should be finished.
/// </summary>
public enum GridCellEditCommitMode
{
    /// <summary>
    /// Commit the edited value.
    /// </summary>
    Commit = 0,

    /// <summary>
    /// Cancel the edit and keep the original value.
    /// </summary>
    Cancel = 1
}

/// <summary>
/// Describes a provider-neutral grid cell edit request.
/// </summary>
/// <param name="RowIndex">The zero-based row index.</param>
/// <param name="ColumnIndex">The zero-based column index.</param>
/// <param name="Value">The final value or selected display item.</param>
/// <param name="EditorKind">The editor kind expected inside the cell.</param>
/// <param name="CommitMode">Whether to commit or cancel the edit.</param>
/// <param name="SearchText">Optional search text for composite search picker editors.</param>
public sealed record GridCellEditRequest(
    int RowIndex,
    int ColumnIndex,
    string Value,
    GridCellEditorKind EditorKind = GridCellEditorKind.Text,
    GridCellEditCommitMode CommitMode = GridCellEditCommitMode.Commit,
    string? SearchText = null)
{
    /// <summary>
    /// Maximum time available to provider-specific editor discovery and selection.
    /// </summary>
    public int TimeoutMs { get; init; } = DefaultTimeoutFor(EditorKind);

    internal static int DefaultTimeoutFor(GridCellEditorKind editorKind) =>
        editorKind is GridCellEditorKind.Number or GridCellEditorKind.ComboBox
            ? UiOperationTimeoutBudget.EditorDefaultMilliseconds
            : 5000;

    /// <summary>
    /// Optional cell-scoped parts for composite or templated editors.
    /// </summary>
    public GridCellEditorParts? EditorParts { get; init; }

    /// <summary>
    /// Optional validated user-entered numeric representation for a physical input path.
    /// </summary>
    public GridNumericInput? NumericInput { get; init; }
}

/// <summary>
/// Represents a grid control that can activate and edit cells.
/// </summary>
public interface IEditableGridControl : IGridControl
{
    /// <summary>
    /// Activates a cell editor, writes the requested value and commits or cancels the edit.
    /// </summary>
    /// <param name="request">The edit request.</param>
    void EditCell(GridCellEditRequest request);
}
