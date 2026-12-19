namespace AppAutomation.Abstractions;

public enum SingleSelectResultsKind
{
    ComboBox = 0,
    ListBox = 1
}

public enum SingleSelectCommitMode
{
    Immediate = 0,
    Confirm = 1
}

/// <summary>Provider-neutral parts of a logical single-selection editor.</summary>
public sealed record SingleSelectParts(
    string RootLocator,
    string ResultsLocator,
    string? InputLocator = null,
    string? OpenButtonLocator = null,
    string? SelectedValueLocator = null,
    string? PopupRootLocator = null,
    string? ConfirmButtonLocator = null,
    string? CancelButtonLocator = null,
    SingleSelectResultsKind ResultsKind = SingleSelectResultsKind.ComboBox,
    SingleSelectCommitMode CommitMode = SingleSelectCommitMode.Immediate,
    bool PersistInputText = false,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = true)
{
    public static SingleSelectParts ByAutomationIds(
        string rootAutomationId,
        string resultsAutomationId,
        string? inputAutomationId = null,
        string? openButtonAutomationId = null,
        string? selectedValueAutomationId = null,
        string? popupRootAutomationId = null,
        string? confirmButtonAutomationId = null,
        string? cancelButtonAutomationId = null,
        SingleSelectResultsKind resultsKind = SingleSelectResultsKind.ComboBox,
        SingleSelectCommitMode commitMode = SingleSelectCommitMode.Immediate,
        bool persistInputText = false)
    {
        return new SingleSelectParts(
            rootAutomationId,
            resultsAutomationId,
            inputAutomationId,
            openButtonAutomationId,
            selectedValueAutomationId,
            popupRootAutomationId,
            confirmButtonAutomationId,
            cancelButtonAutomationId,
            resultsKind,
            commitMode,
            persistInputText);
    }
}

public static partial class UiControlResolverExtensions
{
    public static IUiControlResolver WithSingleSelect(
        this IUiControlResolver innerResolver,
        string propertyName,
        SingleSelectParts parts)
    {
        ArgumentNullException.ThrowIfNull(innerResolver);
        return innerResolver.WithAdapters(new SingleSelectControlAdapter(propertyName, parts));
    }
}

/// <summary>Composes an <see cref="IComboBoxControl"/> from stable primitive parts.</summary>
public sealed class SingleSelectControlAdapter : IUiControlAdapter
{
    private readonly string _propertyName;
    private readonly SingleSelectParts _parts;

    public SingleSelectControlAdapter(string propertyName, SingleSelectParts parts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        _propertyName = propertyName.Trim();
        _parts = parts ?? throw new ArgumentNullException(nameof(parts));
        ArgumentException.ThrowIfNullOrWhiteSpace(parts.RootLocator);
        ArgumentException.ThrowIfNullOrWhiteSpace(parts.ResultsLocator);
        if (parts.CommitMode == SingleSelectCommitMode.Confirm
            && string.IsNullOrWhiteSpace(parts.ConfirmButtonLocator))
        {
            throw new ArgumentException("A confirmation button locator is required for confirmed single-selection editors.", nameof(parts));
        }
    }

    public bool CanResolve(Type requestedType, UiControlDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(requestedType);
        ArgumentNullException.ThrowIfNull(definition);
        return (requestedType == typeof(IComboBoxControl) || requestedType == typeof(UiStateProbe))
            && definition.ControlType == UiControlType.ComboBox
            && string.Equals(definition.PropertyName, _propertyName, StringComparison.Ordinal);
    }

    public object Resolve(Type requestedType, UiControlDefinition definition, IUiControlResolver innerResolver)
    {
        ArgumentNullException.ThrowIfNull(innerResolver);
        if (requestedType == typeof(UiStateProbe))
            return innerResolver.ResolveStateRoot(definition, _parts.RootLocator, _parts.LocatorKind, _parts.FallbackToName);
        return new CompositeSingleSelectControl(definition.LocatorValue, _propertyName, _parts, innerResolver);
    }

    private sealed class CompositeSingleSelectControl : IComboBoxControl, IUiControlAvailability, ISingleSelectOperationControl
    {
        private readonly string _propertyName;
        private readonly SingleSelectParts _parts;
        private readonly IUiControlResolver _resolver;
        private IReadOnlyList<IComboBoxItem>? _items = Array.Empty<IComboBoxItem>();

        public CompositeSingleSelectControl(
            string automationId,
            string propertyName,
            SingleSelectParts parts,
            IUiControlResolver resolver)
        {
            AutomationId = automationId;
            _propertyName = propertyName;
            _parts = parts;
            _resolver = resolver;
        }

        public string AutomationId { get; }

        public string Name => TryResolveRoot()?.Name ?? ReadSelectedValue() ?? AutomationId;

        public bool IsEnabled => TryResolveRoot()?.IsEnabled == true;

        public bool IsAvailable => TryResolveRoot() is { } root
            && (root as IUiControlAvailability)?.IsAvailable != false;

        public IReadOnlyList<IComboBoxItem> Items
        {
            get
            {
                if (TryResolveSurface() is { } surface)
                {
                    SetItems(surface.Items);
                }

                return _items ?? throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                    $"Single-selection results '{_parts.ResultsLocator}' are no longer available after opening.");
            }
        }

        public IComboBoxItem? SelectedItem
        {
            get
            {
                var selected = ReadSelectedValue();
                return string.IsNullOrWhiteSpace(selected) ? null : new SingleSelectItem(selected);
            }
        }

        public int SelectedIndex
        {
            get
            {
                var selected = ReadSelectedValue();
                if (string.IsNullOrWhiteSpace(selected))
                {
                    return -1;
                }

                return Items
                    .Select((item, index) => (item, index))
                    .Where(candidate => Matches(candidate.item, selected))
                    .Select(static candidate => candidate.index)
                    .DefaultIfEmpty(-1)
                    .First();
            }
            set => SelectByIndex(value);
        }

        public void SelectByIndex(int index)
        {
            var items = Items;
            if (index < 0 || index >= items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            SelectItem(items[index].Text, UiOperationTimeoutBudget.EditorDefaultMilliseconds);
        }

        public void Expand()
        {
            OpenAndResolveSurface(UiOperationTimeoutBudget.EditorDefaultMilliseconds);
            // The previous popup's captions cannot stand in for this opening's results.
            _items = null;
        }

        public void SelectLocalItem(string itemText, UiOperationTimeoutBudget budget)
        {
            var selectedValueLocator = _parts.SelectedValueLocator;
            if (_parts is { CommitMode: SingleSelectCommitMode.Immediate, ResultsKind: SingleSelectResultsKind.ListBox }
                && !string.IsNullOrWhiteSpace(selectedValueLocator)
                && (_parts.OpenButtonLocator is not null || _parts.PopupRootLocator is not null)
                && WaitForRoot(budget) is ILocalComboBoxEditor editor)
            {
                var items = editor.SelectLocalItem(itemText, budget, new LocalComboBoxParts(
                    () => _parts.InputLocator is { } input
                        ? TryResolvePart<IUiControl>("Input", UiControlType.AutomationElement, input)
                        : null,
                    () => TryResolveButton(_parts.OpenButtonLocator, "Open"),
                    () => TryResolvePart<ISelectableListBoxControl>("Results", UiControlType.ListBox, _parts.ResultsLocator,
                        requireVisibleExactMatch: true),
                    _parts.PopupRootLocator is not null ? IsPopupAvailable : null,
                    () => ReadSelectedValueText(selectedValueLocator),
                    results => SelectOnSurface(new ListSurface(results), itemText, budget)) { Registration = _parts });
                SetItems(items);
                return;
            }

            SelectItem(itemText, budget);
        }

        public void SelectItem(string itemText, int timeoutMs)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(itemText);
            SelectItem(itemText, UiOperationTimeoutBudget.Start(timeoutMs, "single-selection"));
        }

        private void SelectItem(string itemText, UiOperationTimeoutBudget budget)
        {
            var surface = OpenAndResolveSurface(budget);
            SetItems(SelectOnSurface(surface, itemText, budget));
        }

        private IReadOnlyList<string> SelectOnSurface(ISingleSelectSurface surface, string itemText, UiOperationTimeoutBudget budget)
        {
            var selection = WaitForSingleMatch(surface, itemText, budget.Remaining);

            surface.Select(selection.Match!, budget);
            if (_parts.CommitMode == SingleSelectCommitMode.Confirm)
            {
                InvokeButton(_parts.ConfirmButtonLocator!, "Confirm", budget.Remaining);
            }

            if (!string.IsNullOrWhiteSpace(_parts.PopupRootLocator))
            {
                WaitForPopupClosure(budget.Remaining);
            }

            WaitForCommittedSelection(selection.Match!, budget.Remaining);
            return selection.AvailableItems;
        }

        private void SetItems(IReadOnlyList<string> items) =>
            _items = items.Select(static text => (IComboBoxItem)new SingleSelectItem(text)).ToArray();

        private ISingleSelectSurface OpenAndResolveSurface(int timeoutMs) =>
            OpenAndResolveSurface(UiOperationTimeoutBudget.Start(timeoutMs, "single-selection"));

        private IUiControl WaitForRoot(UiOperationTimeoutBudget budget)
        {
            IUiControl? root = null;
            UiWait.Until(
                () =>
                {
                    root = TryResolveRoot();
                    return root is not null
                        && root.IsEnabled
                        && (root as IUiControlAvailability)?.IsAvailable != false;
                },
                static ready => ready,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Single-selection editor '{_parts.RootLocator}' did not become available.");
            return root!;
        }

        private ISingleSelectSurface OpenAndResolveSurface(UiOperationTimeoutBudget budget)
        {
            var root = WaitForRoot(budget);
            IButtonControl? button = null;
            IButtonControl? ResolveOpenButton() => button ??= TryResolveButton(_parts.OpenButtonLocator, "Open");
            bool? ReadOpen() => !string.IsNullOrWhiteSpace(_parts.PopupRootLocator)
                ? IsPopupAvailable()
                : _parts.ResultsKind == SingleSelectResultsKind.ListBox
                    ? (root as ILocalComboBoxEditor)?.ReadPopupOpen(ResolveOpenButton)
                    : null;

            var surface = LocalComboBoxSelection.OpenAndResolve(budget, ReadOpen,
                string.IsNullOrWhiteSpace(_parts.OpenButtonLocator) ? null : () =>
                {
                    button = LocalComboBoxSelection.WaitForOpenButton(_parts.RootLocator,
                        () => TryResolveButton(_parts.OpenButtonLocator, "Open"), budget, button);
                    _ = budget.Remaining;
                    button.Invoke();
                },
                () => TryResolveSurface() is { IsEnabled: true } available ? available : null,
                $"Single-selection results '{_parts.ResultsLocator}' did not become available.");
            surface.Expand();
            return surface;
        }

        private IUiControl? TryResolveRoot() =>
            TryResolvePart<IUiControl>("Root", UiControlType.AutomationElement, _parts.RootLocator);

        private T? TryResolvePart<T>(string suffix, UiControlType type, string locator,
            bool requireVisibleExactMatch = false) where T : class
        {
            try
            {
                return _resolver.Resolve<T>(Definition(suffix, type, locator, requireVisibleExactMatch));
            }
            catch (UiControlResolutionException exception) when (exception.IsTransient)
            {
                return null;
            }
        }

        private ISingleSelectSurface? TryResolveSurface()
        {
            try
            {
                ISingleSelectSurface surface = _parts.ResultsKind switch
                {
                    SingleSelectResultsKind.ComboBox => new ComboSurface(
                        _resolver.Resolve<IComboBoxControl>(Definition("Results", UiControlType.ComboBox, _parts.ResultsLocator))),
                    SingleSelectResultsKind.ListBox => new ListSurface(
                        _resolver.Resolve<ISelectableListBoxControl>(Definition("Results", UiControlType.ListBox, _parts.ResultsLocator,
                            requireVisibleExactMatch: true))),
                    _ => throw new NotSupportedException($"Unsupported single-selection results kind '{_parts.ResultsKind}'.")
                };
                return surface.IsAvailable ? surface : null;
            }
            catch (UiControlResolutionException exception) when (exception.IsTransient)
            {
                return null;
            }
        }

        private string? ReadSelectedValue()
        {
            if (!string.IsNullOrWhiteSpace(_parts.SelectedValueLocator))
            {
                var value = ReadSelectedValueText(_parts.SelectedValueLocator);
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }

            if (TryResolveRoot() is IComboBoxControl comboBox)
            {
                return comboBox.SelectedItem?.Text;
            }

            if (_parts.CommitMode == SingleSelectCommitMode.Immediate && TryResolveSurface() is { } surface)
            {
                return surface.SelectedText;
            }

            throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
                $"Single-selection editor '{_parts.RootLocator}' has no accessible committed selection source. " +
                "Configure SelectedValueLocator for a value part that remains readable when the popup is closed.");
        }

        private void WaitForCommittedSelection(string expected, TimeSpan timeout)
        {
            UiControlResolutionException? lastFailure = null;
            var result = UiWait.TryUntil(
                () =>
                {
                    try
                    {
                        var actual = ReadSelectedValue();
                        lastFailure = null;
                        return string.Equals(actual?.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
                    }
                    catch (UiControlResolutionException exception) when (exception.IsTransient)
                    {
                        lastFailure = exception;
                        return false;
                    }
                },
                static committed => committed,
                new UiWaitOptions { Timeout = timeout, PollInterval = TimeSpan.FromMilliseconds(50) });
            if (!result.Success)
            {
                throw new TimeoutException(
                    $"Single-selection editor '{_parts.RootLocator}' did not commit item '{expected}'. {lastFailure?.Message}".TrimEnd(),
                    lastFailure);
            }
        }

        private string? ReadSelectedValueText(string locator)
        {
            try
            {
                var control = _resolver.Resolve<IUiControl>(Definition("ValueText", UiControlType.AutomationElement, locator));
                if (control is IUiControlAvailability { IsAvailable: false })
                {
                    throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                        $"Committed value part '{locator}' is unavailable.");
                }

                return control switch
                {
                    ITextBoxControl textBox => textBox.Text,
                    ILabelControl label => label.Text,
                    IReadableTextControl readable => readable.Text,
                    _ => throw new UiControlResolutionException(UiControlResolutionFailure.TypeMismatch,
                        $"Committed value part '{locator}' does not expose readable text.")
                };
            }
            catch (UiControlResolutionException exception)
            {
                throw new UiControlResolutionException(exception.Failure,
                    $"Single-selection editor '{_parts.RootLocator}' cannot read committed value part '{locator}': {exception.Message}",
                    exception);
            }
        }

        private void InvokeButton(string locator, string suffix, TimeSpan timeout)
        {
            IButtonControl? button = null;
            UiWait.Until(
                () => (button = TryResolveButton(locator, suffix))?.IsEnabled == true,
                static ready => ready,
                new UiWaitOptions { Timeout = timeout, PollInterval = TimeSpan.FromMilliseconds(50) },
                $"Single-selection {suffix.ToLowerInvariant()} button '{locator}' did not become available.");
            button!.Invoke();
        }

        private IButtonControl? TryResolveButton(string? locator, string suffix)
        {
            if (string.IsNullOrWhiteSpace(locator))
            {
                return null;
            }

            return TryResolvePart<IButtonControl>(suffix, UiControlType.Button, locator);
        }

        private void WaitForPopupClosure(TimeSpan timeout)
        {
            UiWait.Until(
                IsPopupAvailable,
                static isAvailable => !isAvailable,
                new UiWaitOptions { Timeout = timeout, PollInterval = TimeSpan.FromMilliseconds(50) },
                $"Single-selection popup '{_parts.PopupRootLocator}' did not close.");
        }

        private static SelectionMatch WaitForSingleMatch(
            ISingleSelectSurface surface,
            string itemText,
            TimeSpan timeout)
        {
            var result = UiWait.TryUntil(
                () => FindSingleMatch(surface, itemText),
                static candidate => candidate.Match is not null,
                new UiWaitOptions { Timeout = timeout, PollInterval = TimeSpan.FromMilliseconds(50) });
            if (!result.Success || result.Value.Match is null)
            {
                throw new InvalidOperationException(
                    $"Single-selection item '{itemText}' was not found. Available items: [{string.Join(", ", result.Value.AvailableItems)}].");
            }

            return result.Value;
        }

        private static SelectionMatch FindSingleMatch(ISingleSelectSurface surface, string itemText)
        {
            var availableItems = surface.Items;
            var matches = availableItems
                .Where(candidate => string.Equals(candidate.Trim(), itemText.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Single-selection item '{itemText}' is ambiguous. Matching items: [{string.Join(", ", matches)}].");
            }

            return new SelectionMatch(availableItems, matches.SingleOrDefault());
        }

        private bool IsPopupAvailable()
        {
            IUiControl popupRoot;
            try
            {
                popupRoot = _resolver.Resolve<IUiControl>(Definition(
                    "PopupRoot",
                    UiControlType.AutomationElement,
                    _parts.PopupRootLocator!));
            }
            catch (UiControlResolutionException exception) when (exception.IsTransient)
            {
                return false;
            }

            return popupRoot is IUiControlAvailability availability
                ? availability.IsAvailable
                : throw new InvalidOperationException(
                    $"Single-selection popup '{_parts.PopupRootLocator}' must expose {nameof(IUiControlAvailability)}.");
        }

        private UiControlDefinition Definition(string suffix, UiControlType type, string locator,
            bool requireVisibleExactMatch = false) =>
            new($"{_propertyName}{suffix}", type, locator, _parts.LocatorKind, _parts.FallbackToName)
            {
                RequireVisibleExactMatch = requireVisibleExactMatch
            };

        private static bool Matches(IComboBoxItem item, string value)
        {
            return string.Equals(item.Text.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private sealed record SelectionMatch(IReadOnlyList<string> AvailableItems, string? Match);
    }

    private interface ISingleSelectSurface
    {
        bool IsEnabled { get; }

        bool IsAvailable { get; }

        IReadOnlyList<string> Items { get; }

        string? SelectedText { get; }

        void Expand();

        void Select(string text, UiOperationTimeoutBudget budget);
    }

    private sealed class ComboSurface(IComboBoxControl inner) : ISingleSelectSurface
    {
        public bool IsEnabled => inner.IsEnabled;

        public bool IsAvailable => inner is not IUiControlAvailability { IsAvailable: false };

        public IReadOnlyList<string> Items => inner.Items.Select(static item => item.Text ?? item.Name).ToArray();

        public string? SelectedText => inner.SelectedItem?.Text ?? inner.SelectedItem?.Name;

        public void Expand() => inner.Expand();

        public void Select(string text, UiOperationTimeoutBudget budget)
        {
            var index = Items
                .Select((item, candidateIndex) => (item, candidateIndex))
                .Single(candidate => string.Equals(candidate.item.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase))
                .candidateIndex;
            UiPageExtensions.SelectComboBoxIndex(inner, index, budget);
        }
    }

    private sealed class ListSurface(ISelectableListBoxControl inner) : ISingleSelectSurface
    {
        public bool IsEnabled => inner.IsEnabled;

        public bool IsAvailable => inner is not IUiControlAvailability { IsAvailable: false };

        public IReadOnlyList<string> Items => inner.Items.Select(static item => item.Text ?? item.Name ?? string.Empty).ToArray();

        public string? SelectedText => inner.SelectedItemText;

        public void Expand()
        {
        }

        public void Select(string text, UiOperationTimeoutBudget budget)
        {
            if (inner is ITimedSelectableListBoxControl timed)
                timed.SelectItem(text, budget.RemainingMilliseconds);
            else
            {
                _ = budget.Remaining;
                inner.SelectItem(text);
            }
        }
    }

    private sealed record SingleSelectItem(string Text) : IComboBoxItem
    {
        public string Name => Text;
    }
}

internal interface ISingleSelectOperationControl
{
    void SelectItem(string itemText, int timeoutMs);

    void SelectLocalItem(string itemText, UiOperationTimeoutBudget budget) =>
        SelectItem(itemText, budget.RemainingMilliseconds);
}
