using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation.GridAutomation;
using AppAutomation.FlaUI.Extensions;
using AppAutomation.FlaUI.Input;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Input;
using FlaUI.Core.Patterns;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3.Converters;
using CultureInfo = System.Globalization.CultureInfo;
using DateTimeStyles = System.Globalization.DateTimeStyles;
using NumberStyles = System.Globalization.NumberStyles;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver : IUiControlResolver, IUiArtifactCollector, IUiClipboardRuntime, IUiPointerRuntime, INotificationRuntimeResolver, IComboBoxFilterDisplayValueReader
{
    private const uint WindowMessageKeyDown = 0x0100;
    private const uint WindowMessageKeyUp = 0x0101;
    private const uint WindowMessageLeftButtonDown = 0x0201;
    private const uint WindowMessageLeftButtonUp = 0x0202;
    private const uint WindowMessageMouseWheel = 0x020A;
    private const int MouseKeyLeftButton = 0x0001;
    private const int VirtualKeySpace = 0x20;
    private const int SpaceKeyDownData = 0x00390001;
    private const int SpaceKeyUpData = unchecked((int)0xC0390001);

    private readonly Window _window;
    private readonly ConditionFactory _conditionFactory;

    public FlaUiControlResolver(Window window, ConditionFactory conditionFactory)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _conditionFactory = conditionFactory ?? throw new ArgumentNullException(nameof(conditionFactory));
    }

    public UiRuntimeCapabilities Capabilities { get; } = new(
        AdapterId: "flaui",
        SupportsGridCellAccess: true,
        SupportsCalendarRangeSelection: true,
        SupportsTreeNodeExpansionState: true,
        SupportsRawNativeHandles: true,
        SupportsScreenshots: true)
    {
        SupportsClipboardText = true,
        SupportsPointerInput = true
    };

    public string? ReadDisplayedValue(UiControlDefinition definition) => ReadDisplayedValueSnapshot(definition).Text;

    public string? ReadDisplayedValueSourceIdentity(UiControlDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return GetDisplaySourceIdentity(FindElement(definition));
    }

    private static string? GetDisplaySourceIdentity(AutomationElement source)
    {
        var runtimeId = TryRead(() => source.Properties.RuntimeId.ValueOrDefault);
        return runtimeId is { Length: > 0 }
            ? $"{TryRead(() => source.Properties.ProcessId.ValueOrDefault)}:{string.Join(".", runtimeId)}" : null;
    }

    public UiDisplayedValueSnapshot ReadDisplayedValueSnapshot(UiControlDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var source = FindElement(definition);
        var identity = GetDisplaySourceIdentity(source);
        if (definition.ValueReadKind != UiValueReadKind.Display)
        {
            var selection = MultiSelectSelectionValue.ReadAutomationValue(source.Properties.ItemStatus.ValueOrDefault)
                ?? ReadCommittedMultiSelectItems(source);
            if (selection is not null || definition.ValueReadKind == UiValueReadKind.CommittedSelection)
                return new UiDisplayedValueSnapshot(null, SourceIdentity: identity) { CommittedItems = selection };
            if (definition.ValueReadKind == UiValueReadKind.ConfirmedFilterSelection)
                throw new System.NotSupportedException(
                    $"Filter '{definition.LocatorValue}' does not publish its complete committed UIA selection. "
                    + "Expose Selection or set ItemStatus on its editor root using MultiSelectSelectionValue.ToAutomationValue.");
        }
        var placeholder = TryRead(() => source.Properties.HelpText.ValueOrDefault);
        UiDisplayedValueSnapshot Snapshot(string? text) => new(text, placeholder, identity);
        if (TryRead(() => source.IsOffscreen) == true)
        {
            return Snapshot(null);
        }

        var value = TryRead(() => source.Patterns.Value.PatternOrDefault?.Value.Value);
        var controlType = TryRead(() => source.ControlType);
        if (controlType == ControlType.Text)
        {
            return Snapshot(TryRead(() => source.Name));
        }

        var descendants = FindAutomationDescendants(source);
        var inputs = descendants.Where(candidate => TryRead(() => candidate.IsOffscreen) != true)
            .Select(candidate => TryRead(() => candidate.Patterns.Value.PatternOrDefault?.Value.Value))
            .Where(text => text is not null).Distinct(StringComparer.Ordinal).Take(2).ToArray();

        var visibleTexts = descendants
            .Where(candidate => TryRead(() => candidate.ControlType) == ControlType.Text
                && TryRead(() => candidate.IsOffscreen) != true)
            .Select(static candidate => TryRead(() => candidate.Name))
            .Where(IsUsefulAutomationText)
            .Select(static value => value!.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        if (visibleTexts.Length > 1)
        {
            throw new InvalidOperationException(
                $"Combo-box filter display part '{definition.LocatorValue}' has multiple visible text values. "
                + "Configure DisplayValueLocator for the committed value.");
        }

        if (visibleTexts.Length == 0 && inputs.Length > 1)
            throw new InvalidOperationException("The multi-select display exposes multiple input values. Configure DisplayValueLocator.");
        var text = visibleTexts.FirstOrDefault() ?? inputs.FirstOrDefault() ?? value ?? TryRead(() => source.Name);
        return Snapshot(string.Equals(text, TryRead(() => source.AutomationId), StringComparison.Ordinal) ? null : text);
    }

    private static string[]? ReadCommittedMultiSelectItems(AutomationElement source)
    {
        if (source.Patterns.Selection.PatternOrDefault is not global::FlaUI.UIA3.Patterns.SelectionPattern selection
            || !selection.CanSelectMultiple.TryGetValue(out var multiple) || !multiple)
            return null;

        // The generic property can map an unpublished array to empty; ask the native provider directly.
        var selected = selection.NativePattern.GetCurrentSelection()
            ?? throw new System.NotSupportedException($"Multi-select '{source.AutomationId}' did not publish its complete UIA selection.");
        return AutomationElementConverter.NativeArrayToManaged(source.Automation, selected).Select(item =>
        {
            var name = item.Name;
            return !string.IsNullOrWhiteSpace(name) ? name.Trim()
                : throw new System.NotSupportedException($"Multi-select '{source.AutomationId}' has a selected item with no accessible name.");
        }).ToArray();
    }

    public Task PointerClickAsync(UiControlDefinition target, PointerClickOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var preparation = FlaUiPointerPreparation.Enter(this, UiInputPreparationContext.Capture());
        return DesktopPointer.ClickAsync(() => FindPointerElement(target), options, cancellationToken);
    }

    public Task HoverAsync(UiControlDefinition target, Func<CancellationToken, Task> verifyWhileHovered,
        PointerHoverOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return DesktopPointer.HoverAsync(() => FindPointerElement(target), verifyWhileHovered, options, cancellationToken);
    }

    public Task DragAndDropAsync(UiControlDefinition source, UiControlDefinition target,
        PointerDragOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        return DesktopPointer.DragAndDropAsync(() => FindPointerElement(source), () => FindPointerElement(target), options, cancellationToken);
    }

    private AutomationElement FindPointerElement(UiControlDefinition definition)
    {
        var roots = definition.Scope is null
            ? GetProcessSearchRoots()
            : FindScopeRoots(definition.Scope);
        var lookupKind = definition.LocatorKind;
        var matches = FindPointerMatches(roots, definition.LocatorValue, lookupKind);
        // Fallback is a second lookup stage, never a union with primary matches. In particular,
        // an unrelated Name must not make a unique AutomationId ambiguous across process roots.
        if (matches.Length == 0 && definition.FallbackToName && lookupKind != UiLocatorKind.Name)
        {
            lookupKind = UiLocatorKind.Name;
            matches = FindPointerMatches(roots, definition.LocatorValue, lookupKind);
        }

        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
                $"Pointer target [{definition.LocatorKind}:{definition.LocatorValue}] was not found."),
            _ => throw new UiControlResolutionException(UiControlResolutionFailure.Ambiguous,
                $"Pointer target [{lookupKind}:{definition.LocatorValue}] is ambiguous ({matches.Length} controls).")
        };
    }

    private AutomationElement[] FindPointerMatches(
        IEnumerable<AutomationElement> roots, string locatorValue, UiLocatorKind locatorKind)
    {
        var condition = CreateCondition(locatorValue, locatorKind);
        return DistinctElements(roots
            .SelectMany(root => TryRead(() => root.FindAllDescendants(condition)) ?? [])
            .Where(IsAttachedAndAvailable))
            .ToArray();
    }

    public Task SetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WindowsClipboard.SetTextAsync(text, cancellationToken);
    }

    IReadOnlyList<NotificationRuntimeSnapshot>? INotificationRuntimeResolver.ReadNotifications(
        UiControlDefinition rootDefinition, NotificationControlParts parts)
    {
        try
        {
            var searchRoots = rootDefinition.Scope is null
                ? GetProcessSearchRoots()
                : FindScopeRoots(rootDefinition.Scope);
            var roots = FindVisibleNotificationMatches(searchRoots, rootDefinition.LocatorValue,
                rootDefinition.LocatorKind, rootDefinition.FallbackToName, includeRoot: true);
            return roots.Select(root =>
            {
                var text = FindNotificationPart(root, rootDefinition, parts, parts.TextLocator);
                return new NotificationRuntimeSnapshot(
                    new FlaUiLabelControl(text.AsLabel()).Text,
                    root.IsEnabled && text.IsEnabled,
                    () => new FlaUiButtonControl(FindNotificationPart(
                        root, rootDefinition, parts, parts.DismissButtonLocator!).AsButton()).Invoke());
            }).ToArray();
        }
        catch (ElementNotAvailableException exception)
        {
            throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                $"Notification '{rootDefinition.PropertyName}' changed while reading its visible instances.", exception);
        }
    }

    private AutomationElement FindNotificationPart(
        AutomationElement root, UiControlDefinition definition, NotificationControlParts parts, string locator)
    {
        var matches = FindVisibleNotificationMatches([root], locator,
            parts.LocatorKind, parts.FallbackToName, includeRoot: false);
        return matches.Length == 1 ? matches[0] : throw new UiControlResolutionException(
            matches.Length == 0 ? UiControlResolutionFailure.NotFound : UiControlResolutionFailure.Ambiguous,
            $"Notification '{definition.PropertyName}' part [{parts.LocatorKind}:{locator}] "
            + $"matched {matches.Length} visible controls inside its notification root; expected exactly one.");
    }

    private AutomationElement[] FindVisibleNotificationMatches(
        IEnumerable<AutomationElement> searchRoots,
        string locator,
        UiLocatorKind locatorKind,
        bool fallbackToName,
        bool includeRoot)
    {
        var roots = searchRoots.ToArray();
        var primary = FindVisibleNotificationMatches(roots, locator, locatorKind, includeRoot);
        return primary.Length > 0 || !fallbackToName || locatorKind == UiLocatorKind.Name
            ? primary
            : FindVisibleNotificationMatches(roots, locator, UiLocatorKind.Name, includeRoot);
    }

    private AutomationElement[] FindVisibleNotificationMatches(
        AutomationElement[] roots,
        string locator,
        UiLocatorKind locatorKind,
        bool includeRoot)
    {
        var scope = new UiControlScope(locator, locatorKind, FallbackToName: false);
        var condition = CreateCondition(locator, locatorKind);
        return DistinctElements(roots.SelectMany(root =>
                (includeRoot && MatchesLocator(root, scope)
                    ? new[] { root }
                    : Array.Empty<AutomationElement>())
                .Concat(TryRead(() => root.FindAllDescendants(condition)) ?? [])))
            .Where(candidate => IsAttachedAndAvailable(candidate) && !candidate.IsOffscreen)
            .ToArray();
    }

    public TControl Resolve<TControl>(UiControlDefinition definition)
        where TControl : class
    {
        using var preparation = FlaUiPointerPreparation.Enter(this, UiInputPreparationContext.Capture());
        try
        {
            return ResolveCore<TControl>(definition);
        }
        catch (ElementNotAvailableException exception)
        {
            throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                $"Control '{definition.LocatorValue}' became detached during resolution.", exception);
        }
    }

    private TControl ResolveCore<TControl>(UiControlDefinition definition)
        where TControl : class
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.TimePickerIntent is not null)
        {
            if (definition.ControlType == UiControlType.TimePicker)
                return ResolvePresenterTimeControl(definition) as TControl
                    ?? throw new UiControlResolutionException(UiControlResolutionFailure.TypeMismatch,
                        $"Time-picker part '{definition.PropertyName}' cannot be cast to '{typeof(TControl).FullName}'.");
            if (definition.ControlType == UiControlType.Button)
                return new FlaUiTimePickerButtonControl(this, definition, RequireTimePickerBinding(definition)) as TControl
                    ?? throw new UiControlResolutionException(UiControlResolutionFailure.TypeMismatch,
                        $"Time-picker button '{definition.PropertyName}' cannot be cast to '{typeof(TControl).FullName}'.");
        }

        if (typeof(TControl) == typeof(IGridSortRuntime))
        {
            return (TControl)(object)new FlaUiGridSortRuntime(_window, FindElement(definition), () => FindElement(definition));
        }

        if (typeof(TControl) == typeof(IMultiSelectItemsControl))
        {
            return (TControl)(object)new FlaUiMultiSelectItemsControl(FindElement(definition));
        }

        if (typeof(TControl) == typeof(ISearchHistoryItemsControl))
        {
            return (TControl)(object)new FlaUiSearchHistoryItemsControl(
                () => FindSearchHistoryButtons(definition),
                definition.LocatorValue,
                () =>
                {
                    if (definition.Scope?.AnchorLocatorValue is not { Length: > 0 } anchor)
                    {
                        return false;
                    }

                    var input = definition with
                    {
                        LocatorValue = anchor,
                        LocatorKind = definition.Scope.LocatorKind,
                        FallbackToName = definition.Scope.FallbackToName,
                        Scope = null,
                        ControlType = UiControlType.TextBox
                    };
                    DesktopPointer.ClickFallback(() => FindElement(input), "open search history from its input");
                    return true;
                });
        }

        object resolved = definition.ControlType switch
        {
            UiControlType.TextBox => new FlaUiTextBoxControl(FindElement(definition).AsTextBox(), _window,
                () => FindElement(definition)),
            UiControlType.Button => new FlaUiButtonControl(FindElement(definition).AsButton(), () => FindElement(definition).AsButton()),
            UiControlType.Label => new FlaUiLabelControl(FindElement(definition).AsLabel()),
            UiControlType.ListBox => new FlaUiListBoxControl(FindElement(definition).AsListBox(), () => FindElement(definition)),
            UiControlType.CheckBox => new FlaUiCheckBoxControl(FindElement(definition).AsCheckBox()),
            UiControlType.ComboBox => new FlaUiComboBoxControl(FindElement(definition).AsComboBox()),
            UiControlType.RadioButton => new FlaUiRadioButtonControl(FindElement(definition).AsRadioButton()),
            UiControlType.ToggleButton => new FlaUiToggleButtonControl(FindElement(definition).AsToggleButton()),
            UiControlType.Slider => new FlaUiSliderControl(FindElement(definition).AsSlider()),
            UiControlType.ProgressBar => new FlaUiProgressBarControl(FindElement(definition).AsProgressBar()),
            UiControlType.Calendar => new FlaUiCalendarControl(
                FindElement(definition).AsCalendar(),
                () => FindElement(definition).AsCalendar()),
            UiControlType.DateTimePicker => new FlaUiDateTimePickerControl(FindElement(definition).AsDateTimePicker()),
            UiControlType.TimePicker => new FlaUiTimePickerControl(FindElement(definition)),
            UiControlType.Expander => new FlaUiExpanderControl(FindElement(definition)),
            UiControlType.Menu => new FlaUiMenuControl(FindElement(definition).AsMenu()),
            UiControlType.MenuItem => new FlaUiMenuItemControl(GetProcessSearchRoots, definition),
            UiControlType.NamedItemSurface => new FlaUiNamedItemSurfaceControl(FindElement(definition), () => FindElement(definition)),
            UiControlType.Spinner => new FlaUiSpinnerControl(FindElement(definition).AsSpinner()),
            UiControlType.Tab => new FlaUiTabControl(FindElement(definition).AsTab()),
            UiControlType.TabItem => new FlaUiTabItemControl(FindElement(definition).AsTabItem()),
            UiControlType.Tree => new FlaUiTreeControl(FindElement(definition).AsTree()),
            UiControlType.TreeItem => new FlaUiTreeItemControl(FindElement(definition).AsTreeItem()),
            UiControlType.DataGridView => new FlaUiDataGridViewControl(FindElement(definition).AsDataGridView()),
            UiControlType.Grid => ResolveGrid(definition),
            UiControlType.DataGridViewRow or UiControlType.GridRow => new FlaUiGridRowControl(FindGridRow(definition)),
            UiControlType.DataGridViewCell or UiControlType.GridCell => new FlaUiGridCellControl(FindGridCell(definition)),
            _ => new FlaUiControl(FindElement(definition), _window)
        };

        return resolved as TControl
            ?? throw new UiControlResolutionException(UiControlResolutionFailure.TypeMismatch,
                $"Resolved control '{definition.PropertyName}' cannot be cast to '{typeof(TControl).FullName}'.");
    }

    public ValueTask<IReadOnlyList<UiFailureArtifact>> CollectAsync(
        UiFailureContext failureContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var screenshotArtifact = CreateScreenshotArtifact();
        var windowHandleArtifact = CreateWindowHandleArtifact();
        var processInfoArtifact = CreateProcessInfoArtifact();

        IReadOnlyList<UiFailureArtifact> artifacts =
        [
            new UiFailureArtifact(
                Kind: "logical-tree",
                LogicalName: "logical-tree",
                RelativePath: "artifacts/ui-failures/flaui/logical-tree.txt",
                ContentType: "text/plain",
                IsRequiredByContract: true,
                InlineTextPreview: BuildLogicalTreeSnapshot()),
            screenshotArtifact,
            processInfoArtifact,
            windowHandleArtifact,
            new UiFailureArtifact(
                Kind: "pointer-trace",
                LogicalName: "pointer-trace",
                RelativePath: "artifacts/ui-failures/flaui/pointer-trace.jsonl",
                ContentType: "application/x-ndjson",
                IsRequiredByContract: false,
                InlineTextPreview: DesktopPointer.GetTraceSnapshot())
        ];

        return ValueTask.FromResult(artifacts);
    }

    private GridRow FindGridRow(UiControlDefinition definition)
    {
        return definition.ControlType == UiControlType.DataGridViewRow
            ? FindElement(definition).AsGridRow()
            : FindElement(definition).AsGridRow();
    }

    private GridCell FindGridCell(UiControlDefinition definition)
    {
        return definition.ControlType == UiControlType.DataGridViewCell
            ? FindElement(definition).AsGridCell()
            : FindElement(definition).AsGridCell();
    }

    private IGridControl ResolveGrid(UiControlDefinition definition)
    {
        var element = FindElement(definition);
        if (TryRead(() => element.Patterns.Grid.IsSupported) != true)
        {
            var fallbackGrid = TryRead(() => element.AsGrid());
            return new FlaUiVisualGridControl(
                _window,
                definition.LocatorValue,
                fallbackGrid is null ? null : new FlaUiGridControl(_window, fallbackGrid, definition.LocatorValue));
        }

        return new FlaUiGridControl(_window, element.AsGrid(), definition.LocatorValue);
    }

    private AutomationElement FindElement(UiControlDefinition definition)
    {
        if (definition.TimePickerIntent is not null)
            return FindTimePickerPart(definition, RequireTimePickerBinding(definition));

        if (definition.RequireVisibleExactMatch)
        {
            return FindExactVisibleComboBoxResults(definition)
                ?? throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
                    $"Visible combo-box results [{definition.LocatorKind}:{definition.LocatorValue}] were not found.");
        }

        if (definition.Scope is not null)
        {
            return FindScopedElement(definition)
                ?? throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
                    $"Element with locator [{definition.LocatorKind}:{definition.LocatorValue}] was not found "
                    + $"inside scope [{definition.Scope.LocatorKind}:{definition.Scope.LocatorValue}].");
        }

        var element = TryRead(() => _window.FindFirstDescendant(
            CreateCondition(definition.LocatorValue, definition.LocatorKind)));
        if (element is not null)
        {
            return element;
        }

        if (definition.FallbackToName && definition.LocatorKind != UiLocatorKind.Name)
        {
            element = TryRead(() => _window.FindFirstDescendant(
                CreateCondition(definition.LocatorValue, UiLocatorKind.Name)));
            if (element is not null)
            {
                return element;
            }
        }

        var rootSearch = definition.LocatorKind switch
        {
            UiLocatorKind.AutomationId => SearchByAutomationId(definition.LocatorValue),
            UiLocatorKind.Name => SearchByName(definition.LocatorValue),
            _ => SearchByAutomationId(definition.LocatorValue)
        };

        if (rootSearch is not null)
        {
            return rootSearch;
        }

        throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
            $"Element with locator [{definition.LocatorKind}:{definition.LocatorValue}] was not found.");
    }

    private AutomationElement? FindScopedElement(UiControlDefinition definition)
    {
        var matches = DistinctElements(FindScopedCandidates(definition)).ToArray();
        if (matches.Length > 1)
        {
            throw new UiControlResolutionException(UiControlResolutionFailure.Ambiguous,
                $"Locator [{definition.LocatorKind}:{definition.LocatorValue}] is ambiguous inside scope "
                + $"[{definition.Scope!.LocatorKind}:{definition.Scope.LocatorValue}]: {matches.Length} controls. "
                + $"Candidates: {string.Join(", ", matches.Select(GetAutomationElementIdentity))}.");
        }

        return matches.SingleOrDefault();
    }

    private AutomationElement[] FindSearchHistoryButtons(UiControlDefinition definition)
    {
        var candidates = definition.Scope is null
            ? GetProcessSearchRoots().SelectMany(root => FindCandidates(root, definition))
            : FindScopedCandidates(definition);

        return DistinctElements(candidates
            .Where(IsAttachedAndAvailable)
            .Where(candidate => TryRead(() => candidate.ControlType) == ControlType.Button))
            .ToArray();
    }

    private AutomationElement[] FindScopedCandidates(UiControlDefinition definition)
    {
        var scope = definition.Scope!;
        var scopeRoots = FindScopeRoots(scope);
        return scopeRoots
            .SelectMany(root => FindCandidates(root, definition))
            .Where(IsAttachedAndAvailable)
            .ToArray();
    }

    private AutomationElement[] FindCandidates(AutomationElement root, UiControlDefinition definition)
    {
        var condition = CreateLocatorCondition(_conditionFactory, definition.LocatorValue,
            definition.LocatorKind, definition.FallbackToName);
        return TryRead(() => root.FindAllDescendants(condition)) ?? [];
    }

    private AutomationElement[] GetProcessSearchRoots()
    {
        return new[] { (AutomationElement)_window }
            .Concat(EnumerateDetachedProcessRoots())
            .ToArray();
    }

    private AutomationElement[] FindScopeRoots(UiControlScope scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.LocatorValue);
        var condition = CreateLocatorCondition(_conditionFactory, scope.LocatorValue, scope.LocatorKind, scope.FallbackToName);
        return DistinctElements(GetProcessSearchRoots()
            .SelectMany(root => TryRead(() => root.FindAll(TreeScope.Subtree, condition)) ?? [])
            .Where(candidate => MatchesLocator(candidate, scope))
            .Where(candidate => TryRead(() => candidate.IsAvailable)))
            .ToArray();
    }

    private static AutomationElement ResolveComboItemProjection(AutomationElement candidate)
    {
        for (var current = candidate; current is not null; current = TryRead(() => current.Parent))
        {
            if (TryRead(() => current.ControlType) is ControlType.ListItem or ControlType.DataItem)
            {
                return current;
            }
        }
        return candidate;
    }

    private static IEnumerable<AutomationElement> DistinctElements(IEnumerable<AutomationElement> candidates)
    {
        var runtimeIds = new HashSet<string>(StringComparer.Ordinal);
        var references = new HashSet<AutomationElement>(ReferenceEqualityComparer.Instance);
        foreach (var candidate in candidates)
        {
            var runtimeId = TryRead(() => candidate.FrameworkAutomationElement.RuntimeId.ValueOrDefault);
            if (runtimeId is { Length: > 0 }
                    ? runtimeIds.Add(string.Join(',', runtimeId))
                    : references.Add(candidate))
            {
                yield return candidate;
            }
        }
    }

    private static string GetAutomationElementIdentity(AutomationElement candidate)
    {
        var runtimeId = TryRead(() => candidate.FrameworkAutomationElement.RuntimeId.ValueOrDefault);
        if (runtimeId is { Length: > 0 })
        {
            return $"runtime:{string.Join(',', runtimeId)}";
        }

        return string.Join(
            '|',
            TryRead(() => candidate.FrameworkAutomationElement.ProcessId.ValueOrDefault),
            TryRead(() => candidate.FrameworkAutomationElement.NativeWindowHandle.ValueOrDefault),
            TryRead(() => candidate.ControlType),
            TryRead(() => candidate.AutomationId),
            TryRead(() => candidate.Name),
            TryRead(() => candidate.BoundingRectangle));
    }



    private static bool MatchesLocator(AutomationElement candidate, UiControlScope scope)
    {
        var primaryValue = scope.LocatorKind switch
        {
            UiLocatorKind.AutomationId => TryRead(() => candidate.AutomationId),
            UiLocatorKind.Name => TryRead(() => candidate.Name),
            _ => null
        };
        if (string.Equals(primaryValue, scope.LocatorValue, StringComparison.Ordinal))
        {
            return true;
        }

        return scope.FallbackToName
            && scope.LocatorKind != UiLocatorKind.Name
            && string.Equals(TryRead(() => candidate.Name), scope.LocatorValue, StringComparison.Ordinal);
    }

    private PropertyCondition CreateCondition(string locatorValue, UiLocatorKind locatorKind)
        => CreatePropertyCondition(_conditionFactory, locatorValue, locatorKind);

    private static ConditionBase CreateLocatorCondition(
        ConditionFactory factory, string locatorValue, UiLocatorKind locatorKind, bool fallbackToName)
    {
        var primary = CreatePropertyCondition(factory, locatorValue, locatorKind);
        return fallbackToName && locatorKind != UiLocatorKind.Name ? primary.Or(factory.ByName(locatorValue)) : primary;
    }

    private static PropertyCondition CreatePropertyCondition(ConditionFactory factory, string locatorValue, UiLocatorKind locatorKind)
    {
        return locatorKind switch
        {
            UiLocatorKind.AutomationId => factory.ByAutomationId(locatorValue),
            UiLocatorKind.Name => factory.ByName(locatorValue),
            _ => throw new ArgumentOutOfRangeException(nameof(locatorKind), locatorKind, "Unsupported locator kind.")
        };
    }

    private AutomationElement? SearchByAutomationId(string locatorValue)
    {
        var direct = ReadTransientUiaLookup(
            () => _window.FindAllDescendants(factory => factory.ByAutomationId(locatorValue)));
        if (direct.Length > 0)
        {
            return direct.FirstOrDefault(candidate => candidate?.IsAvailable == true);
        }

        var detached = SearchDetachedProcessRootsByAutomationId(locatorValue);
        if (detached is not null)
        {
            return detached;
        }

        var normalized = locatorValue.Trim().ToLowerInvariant();
        var descendant = ReadTransientUiaLookup(() => _window.FindAllDescendants())
            .FirstOrDefault(candidate =>
            {
                if (!candidate.IsAvailable)
                {
                    return false;
                }

                var automationId = TryRead(() => candidate.AutomationId)?.ToLowerInvariant();
                return automationId is not null && (automationId == normalized || automationId.StartsWith(normalized, StringComparison.Ordinal));
            });

        return descendant ?? SearchDetachedProcessRootsByAutomationIdPrefix(normalized);
    }

    private AutomationElement? SearchByName(string locatorValue)
    {
        var direct = ReadTransientUiaLookup(
            () => _window.FindAllDescendants(factory => factory.ByName(locatorValue)));
        if (direct.Length > 0)
        {
            return direct.FirstOrDefault(candidate => candidate?.IsAvailable == true);
        }

        var detached = SearchDetachedProcessRootsByName(locatorValue);
        if (detached is not null)
        {
            return detached;
        }

        var normalized = locatorValue.Trim().ToLowerInvariant();
        var descendant = ReadTransientUiaLookup(() => _window.FindAllDescendants())
            .FirstOrDefault(candidate =>
            {
                if (!candidate.IsAvailable)
                {
                    return false;
                }

                var name = TryRead(() => candidate.Name)?.ToLowerInvariant();
                return name is not null && (name == normalized || name.Contains(normalized, StringComparison.Ordinal));
            });

        return descendant ?? SearchDetachedProcessRootsByNameContains(normalized);
    }

    internal static T ReadTransientUiaLookup<T>(Func<T> read,
        Func<TimeSpan>? remaining = null, Action? beforeRetry = null)
    {
        ExceptionDispatchInfo? lastFailure = null;

        TimeSpan? ReadRemaining()
        {
            try
            {
                var time = remaining?.Invoke();
                if (time is { } value && value <= TimeSpan.Zero)
                    throw new TimeoutException("The UIA lookup operation exceeded its timeout.");
                return time;
            }
            catch (TimeoutException) when (lastFailure is not null)
            {
                lastFailure.Throw();
                throw;
            }
        }

        for (var attempt = 0; ; attempt++)
        {
            var time = ReadRemaining();
            if (attempt > 0)
            {
                var delay = TimeSpan.FromMilliseconds(25);
                Thread.Sleep(time is { } value && value < delay ? value : delay);
                _ = ReadRemaining();
                beforeRetry?.Invoke();
                _ = ReadRemaining();
            }
            try
            {
                var result = read();
                _ = ReadRemaining();
                return result;
            }
            catch (System.Runtime.InteropServices.COMException exception) when (
                attempt < 2 && TransientUiaLookupFailure.IsRetryable(exception))
            {
                lastFailure = ExceptionDispatchInfo.Capture(exception);
            }
            catch (TimeoutException) when (lastFailure is not null)
            {
                // A nested root lookup can exhaust the same budget during recovery.
                _ = ReadRemaining();
                throw;
            }
        }
    }

    private AutomationElement? SearchDetachedProcessRootsByAutomationId(string locatorValue)
    {
        foreach (var root in EnumerateDetachedProcessRoots())
        {
            var direct = TryRead(() => root.FindAllDescendants(factory => factory.ByAutomationId(locatorValue)))
                ?? Array.Empty<AutomationElement>();
            var match = direct.FirstOrDefault(IsAttachedAndAvailable);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private AutomationElement? SearchDetachedProcessRootsByName(string locatorValue)
    {
        foreach (var root in EnumerateDetachedProcessRoots())
        {
            var direct = TryRead(() => root.FindAllDescendants(factory => factory.ByName(locatorValue)))
                ?? Array.Empty<AutomationElement>();
            var match = direct.FirstOrDefault(IsAttachedAndAvailable);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private AutomationElement? SearchDetachedProcessRootsByAutomationIdPrefix(string normalizedLocatorValue)
    {
        foreach (var root in EnumerateDetachedProcessRoots())
        {
            var match = FindAutomationDescendants(root)
                .FirstOrDefault(candidate =>
                {
                    if (!IsAttachedAndAvailable(candidate))
                    {
                        return false;
                    }

                    var automationId = TryRead(() => candidate.AutomationId)?.ToLowerInvariant();
                    return automationId is not null
                        && (automationId == normalizedLocatorValue || automationId.StartsWith(normalizedLocatorValue, StringComparison.Ordinal));
                });
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private AutomationElement? SearchDetachedProcessRootsByNameContains(string normalizedLocatorValue)
    {
        foreach (var root in EnumerateDetachedProcessRoots())
        {
            var match = FindAutomationDescendants(root)
                .FirstOrDefault(candidate =>
                {
                    if (!IsAttachedAndAvailable(candidate))
                    {
                        return false;
                    }

                    var name = TryRead(() => candidate.Name)?.ToLowerInvariant();
                    return name is not null
                        && (name == normalizedLocatorValue || name.Contains(normalizedLocatorValue, StringComparison.Ordinal));
                });
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private AutomationElement[] EnumerateDetachedProcessRoots()
    {
        var processId = TryRead(() => _window.FrameworkAutomationElement.ProcessId.ValueOrDefault);
        if (processId <= 0)
        {
            return Array.Empty<AutomationElement>();
        }

        var desktop = TryRead(() => _window.Automation.GetDesktop());
        if (desktop is null)
        {
            return Array.Empty<AutomationElement>();
        }

        var windowHandle = TryRead(() => _window.FrameworkAutomationElement.NativeWindowHandle.ValueOrDefault);
        var roots = TryRead(() => desktop.FindAllChildren(factory => factory.ByProcessId(processId)))
            ?? Array.Empty<AutomationElement>();

        return roots
            .Where(candidate => candidate?.IsAvailable == true && !IsSameNativeWindow(candidate, windowHandle))
            .ToArray();
    }

    private static bool IsSameNativeWindow(AutomationElement candidate, IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        var candidateHandle = TryRead(() => candidate.FrameworkAutomationElement.NativeWindowHandle.ValueOrDefault);
        return candidateHandle != IntPtr.Zero && candidateHandle == windowHandle;
    }

    private static bool IsAttachedAndAvailable(AutomationElement? candidate)
    {
        if (candidate is null)
        {
            return false;
        }

        try
        {
            return candidate.IsAvailable
                && candidate.Parent is not null;
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
            return false;
        }
    }

    private static T? TryRead<T>(Func<T> accessor)
    {
        try
        {
            return accessor();
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
            return default;
        }
    }

    private string BuildLogicalTreeSnapshot()
    {
        var builder = new StringBuilder();
        AppendElement(builder, _window, depth: 0);

        foreach (var candidate in _window.FindAllDescendants())
        {
            AppendElement(builder, candidate, depth: 1);
        }

        return builder.ToString().TrimEnd();
    }

    private static void AppendElement(StringBuilder builder, AutomationElement element, int depth)
    {
        builder.Append(' ', depth * 2)
            .Append(TryRead(() => element.ControlType.ToString()) ?? "<unknown>")
            .Append(" | Id=")
            .Append(TryRead(() => element.AutomationId) ?? string.Empty)
            .Append(" | Name=")
            .Append(TryRead(() => element.Name) ?? string.Empty)
            .AppendLine();
    }

    private UiFailureArtifact CreateScreenshotArtifact()
    {
        try
        {
            using var dpi = WindowsPointerBackend.PhysicalDpiScope.Enter();
            using var screenshot = _window.Capture();
            return new UiFailureArtifact(
                Kind: "screenshot",
                LogicalName: "window-screenshot",
                RelativePath: "artifacts/ui-failures/flaui/window.png",
                ContentType: "image/png",
                IsRequiredByContract: true,
                InlineTextPreview: $"{screenshot.Width}x{screenshot.Height}");
        }
        catch (Exception ex) when (!DesktopPointer.IsTerminalFailure(ex))
        {
            return new UiFailureArtifact(
                Kind: "screenshot-unavailable",
                LogicalName: "window-screenshot",
                RelativePath: "artifacts/ui-failures/flaui/window.png",
                ContentType: "text/plain",
                IsRequiredByContract: false,
                InlineTextPreview: ex.Message);
        }
    }

    private UiFailureArtifact CreateWindowHandleArtifact()
    {
        var handle = TryRead(() => _window.FrameworkAutomationElement.NativeWindowHandle.ValueOrDefault);
        var isAvailable = handle != IntPtr.Zero;

        return new UiFailureArtifact(
            Kind: "window-handle",
            LogicalName: "window-handle",
            RelativePath: "artifacts/ui-failures/flaui/window-handle.txt",
            ContentType: "text/plain",
            IsRequiredByContract: isAvailable,
            InlineTextPreview: isAvailable
                ? $"0x{handle.ToInt64():X}"
                : "Window handle unavailable.");
    }

    private UiFailureArtifact CreateProcessInfoArtifact()
    {
        var processId = TryRead(() => _window.FrameworkAutomationElement.ProcessId.ValueOrDefault);
        if (processId <= 0)
        {
            return new UiFailureArtifact(
                Kind: "process-info",
                LogicalName: "process-info",
                RelativePath: "artifacts/ui-failures/flaui/process-info.txt",
                ContentType: "text/plain",
                IsRequiredByContract: false,
                InlineTextPreview: "Process id unavailable.");
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            var startedAt = TryRead(() => process.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            return new UiFailureArtifact(
                Kind: "process-info",
                LogicalName: "process-info",
                RelativePath: "artifacts/ui-failures/flaui/process-info.txt",
                ContentType: "text/plain",
                IsRequiredByContract: true,
                InlineTextPreview: $"Pid={processId}; Name={process.ProcessName}; StartedAtUtc={startedAt ?? "<unknown>"}");
        }
        catch (Exception ex) when (!DesktopPointer.IsTerminalFailure(ex))
        {
            return new UiFailureArtifact(
                Kind: "process-info",
                LogicalName: "process-info",
                RelativePath: "artifacts/ui-failures/flaui/process-info.txt",
                ContentType: "text/plain",
                IsRequiredByContract: false,
                InlineTextPreview: $"Pid={processId}; Error={ex.Message}");
        }
    }

    private abstract class FlaUiControlBase<TControl> : IUiControlAvailability, IContextMenuOwnerControl
        where TControl : AutomationElement
    {
        private readonly FlaUiPointerPreparation? _pointerPreparation = FlaUiPointerPreparation.Capture();

        protected IDisposable EnterPointerPreparation() => FlaUiPointerPreparation.EnterCaptured(_pointerPreparation);

        protected FlaUiControlBase(TControl inner)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        protected TControl Inner { get; }

        public TControl NativeElement => Inner;

        public string AutomationId => TryRead(() => Inner.AutomationId) ?? string.Empty;

        public string Name => TryRead(() => Inner.Name) ?? string.Empty;

        public bool IsEnabled => TryRead(() => Inner.IsEnabled);

        public bool IsAvailable => TryRead(() => Inner.IsAvailable && !Inner.IsOffscreen);

        public void InvokeContextMenuItem(IReadOnlyList<string> path, int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            FlaUiContextMenuRuntime.Invoke(Inner, path, timeoutMs);
        }

        protected static TResult? TryRead<TResult>(Func<TResult> accessor)
        {
            try
            {
                return accessor();
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                return default;
            }
        }
    }

    private sealed class FlaUiControl : FlaUiControlBase<AutomationElement>, IReadableTextControl, ILocalComboBoxEditor
    {
        private readonly Window? _ownerWindow;

        public FlaUiControl(AutomationElement inner, Window? ownerWindow = null) : base(inner)
        {
            _ownerWindow = ownerWindow;
        }

        public bool? ReadPopupOpen(Func<IButtonControl?> resolveOpenButton) =>
            (resolveOpenButton() as FlaUiButtonControl)?.IsToggledOn;

        public IReadOnlyList<string> SelectLocalItem(string itemText, UiOperationTimeoutBudget budget, LocalComboBoxParts parts)
        {
            using var preparation = EnterPointerPreparation();
            var editor = AutomationId;
            var registration = parts.Registration;
            IButtonControl? button = null;
            FlaUiControl? committedValue = null;
            IButtonControl? ResolveOpenButton() => button ??= FindOpenButton();
            return SelectLocalComboBox(editor, itemText, commit: true, budget,
                () => parts.IsPopupOpen?.Invoke() ?? ReadPopupOpen(ResolveOpenButton),
                () =>
                {
                    var open = LocalComboBoxSelection.WaitForOpenButton(editor, FindOpenButton, budget, button);
                    button = open;
                    _ = budget.Remaining;
                    open.Invoke();
                },
                FindResults,
                ReadCommittedText,
                foregroundOwner: Inner,
                prepareForeground: () => PrepareForPhysicalInput(
                    FindEditorComboBoxPart(Inner, registration, registration?.InputLocator, IsVisibleEditorComboBoxPart) ?? Inner,
                    _ownerWindow));

            IButtonControl? FindOpenButton() =>
                FindEditorComboBoxPart(Inner, registration, registration?.OpenButtonLocator, IsVisibleEditorComboBoxPart) is { } part
                    ? new FlaUiButtonControl(part.AsButton())
                    : parts.ResolveOpenButton();

            LocalComboBoxSurface<AutomationElement>? FindResults() =>
                FindEditorComboBoxPart(Inner, registration, registration?.ResultsLocator, IsVisibleComboBoxResults) is { } part
                    ? new(part)
                    : parts.ResolveSurface<AutomationElement>(static results => (results as FlaUiListBoxControl)?.NativeElement);

            string? ReadCommittedText()
            {
                if (committedValue is null && FindEditorComboBoxPart(Inner, registration, registration?.SelectedValueLocator,
                        IsVisibleEditorComboBoxPart, includeEditor: true) is { } part)
                {
                    committedValue = new FlaUiControl(part);
                }

                try
                {
                    return committedValue is not null ? committedValue.Text : parts.ReadCommittedText();
                }
                catch (Exception exception) when (committedValue is not null
                    && exception is ElementNotAvailableException or UiControlResolutionException { IsTransient: true })
                {
                    committedValue = null;
                    return null;
                }
            }
        }

        public string Text
        {
            get
            {
                if (!Inner.IsAvailable)
                {
                    throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                        $"Text source '{AutomationId}' is unavailable.");
                }

                return Inner.Patterns.Value.IsSupported
                    ? Inner.Patterns.Value.Pattern.Value.Value
                    : ReadAutomationElementVisibleText(Inner) ?? string.Empty;
            }
        }
    }

    private sealed class FlaUiTextBoxControl : FlaUiControlBase<TextBox>, IClipboardPasteTarget, IReadOnlyStateControl, IBudgetedTextEntry, IBudgetedControlClick
    {
        private readonly Window? _ownerWindow;
        private readonly Func<AutomationElement>? _resolveCurrent;

        public FlaUiTextBoxControl(TextBox inner, Window? ownerWindow = null, Func<AutomationElement>? resolveCurrent = null) : base(inner)
        {
            _ownerWindow = ownerWindow;
            _resolveCurrent = resolveCurrent;
        }

        void IBudgetedControlClick.Click(UiOperationTimeoutBudget budget)
        {
            using var preparation = EnterPointerPreparation();
            DesktopPointer.ClickFallback(() =>
            {
                _ = budget.Remaining;
                return _resolveCurrent?.Invoke() ?? Inner;
            }, "open time picker from its real input", new PointerClickOptions { Timeout = budget.Remaining });
        }

        public string Text
        {
            get => TryRead(() => Inner.Text) ?? string.Empty;
            set => Inner.Text = value;
        }

        public void Enter(string value) =>
            EnterCore(value, budget: null);

        void IBudgetedTextEntry.Enter(string value, UiOperationTimeoutBudget budget) =>
            EnterCore(value, budget);

        private void EnterCore(string value, UiOperationTimeoutBudget? budget)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (budget is not null || _ownerWindow is not null)
            {
                if (!Inner.IsEnabled)
                    throw new InvalidOperationException($"Text control '{AutomationId}' is disabled.");
                budget ??= UiOperationTimeoutBudget.Start(5000, "text entry");
            }

            if (Inner.Patterns.Value.TryGetPattern(out var pattern))
            {
                if (pattern.IsReadOnly.ValueOrDefault)
                    throw new InvalidOperationException($"Text control '{AutomationId}' is read-only.");

                PrepareInput();
                pattern.SetValue(value);
                return;
            }

            PrepareInput();
            Inner.EnterText(value);

            void PrepareInput()
            {
                if (budget is null) return;
                FocusForTextInput(budget, "entering text");
                _ = budget.Remaining;
            }
        }

        public bool TryGetIsReadOnly(out bool isReadOnly)
        {
            var observed = TryRead(() => Inner.Patterns.Value.IsSupported
                ? (bool?)Inner.Patterns.Value.Pattern.IsReadOnly.Value
                : null);
            isReadOnly = observed ?? default;
            return observed.HasValue;
        }

        public Task PasteFromClipboardAsync(int timeoutMs, CancellationToken cancellationToken = default)
        {
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "clipboard paste");
            FocusForTextInput(budget, "clipboard paste", cancellationToken);
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);
            return Task.CompletedTask;
        }

        private void FocusForTextInput(UiOperationTimeoutBudget budget, string action, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = budget.Remaining;
            if (TryRead(() => Inner.Properties.HasKeyboardFocus.Value))
                return;

            (_ownerWindow ?? FindContainingWindow(Inner))?.SetForeground();
            Inner.Focus();
            _ = UiWait.Until(
                () => TryRead(() => Inner.Properties.HasKeyboardFocus.Value) == true,
                static hasFocus => hasFocus,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(25)
                },
                $"Text control '{AutomationId}' did not receive keyboard focus before {action}.",
                cancellationToken);
        }

        private static Window? FindContainingWindow(AutomationElement element)
        {
            for (var current = TryRead(() => element.Parent);
                 current is not null;
                 current = TryRead(() => current.Parent))
            {
                if (TryRead(() => current.ControlType) == ControlType.Window)
                {
                    return TryRead(current.AsWindow);
                }
            }

            return null;
        }
    }

    private sealed class FlaUiButtonControl : FlaUiControlBase<Button>, IButtonControl, IReadableTextControl
    {
        private readonly Func<Button>? _resolveCurrent;

        public FlaUiButtonControl(Button inner, Func<Button>? resolveCurrent = null) : base(inner)
        {
            _resolveCurrent = resolveCurrent;
        }

        public string Text => ReadAutomationElementVisibleText(Inner) ?? string.Empty;

        public bool? IsToggledOn => TryRead<bool?>(() => Inner.Patterns.Toggle.TryGetPattern(out var toggle)
            ? toggle.ToggleState.Value switch { ToggleState.On => true, ToggleState.Off => false, _ => null }
            : null);

        public void Invoke()
        {
            using var preparation = EnterPointerPreparation();
            if (Inner.Patterns.Toggle.IsSupported && IsOpenToggleButton(Inner))
            {
                Inner.Patterns.Toggle.Pattern.Toggle();
                return;
            }

            if (Inner.Patterns.Invoke.IsSupported)
            {
                Inner.Invoke();
                return;
            }

            if (Inner.Patterns.Toggle.IsSupported)
            {
                Inner.Patterns.Toggle.Pattern.Toggle();
                return;
            }

            if (_resolveCurrent is not null)
                DesktopPointer.ClickFallback(() => _resolveCurrent(), "button lacks supported semantic action");
            else
                DesktopPointer.ClickFallback(Inner, "button lacks supported semantic action");
        }

        private static bool IsOpenToggleButton(AutomationElement element)
        {
            return IsOpenToggleToken(TryRead(() => element.AutomationId))
                || IsOpenToggleToken(TryRead(() => element.Name));
        }

        private static bool IsOpenToggleToken(string? value)
        {
            return !string.IsNullOrWhiteSpace(value)
                && (value.EndsWith("OpenButton", StringComparison.OrdinalIgnoreCase)
                    || value.Contains("PopupOpenButton", StringComparison.OrdinalIgnoreCase));
        }

    }

    private sealed class FlaUiLabelControl : FlaUiControlBase<Label>, ILabelControl
    {
        public FlaUiLabelControl(Label inner) : base(inner)
        {
        }

        public string Text => TryRead(() => Inner.Text) ?? ReadAutomationElementVisibleText(Inner) ?? string.Empty;
    }

    private sealed class FlaUiListBoxControl : FlaUiControlBase<ListBox>, IExactSelectableListBoxControl, ITimedSelectableListBoxControl, IReadableTextControl
    {
        private readonly Func<AutomationElement?>? _resolveCurrentList;

        public FlaUiListBoxControl(ListBox inner, Func<AutomationElement?>? resolveCurrentList = null) : base(inner)
        {
            _resolveCurrentList = resolveCurrentList;
        }

        public IReadOnlyList<IListBoxItem> Items =>
            ReadItems();

        public string Text
        {
            get
            {
                var selectedText = SelectedItemText;
                return !string.IsNullOrWhiteSpace(selectedText)
                    ? selectedText
                    : string.Join(" ", Items.Select(static item => item.Text).Where(static text => !string.IsNullOrWhiteSpace(text)));
            }
        }

        public string? SelectedItemText => ReadSelectedText();

        private IListBoxItem[] ReadItems()
        {
            return GetSelectableItems()
                .Select(candidate =>
                {
                    var text = ReadAutomationElementText(candidate);
                    return (IListBoxItem)new FlaUiListBoxItem(text, text);
                })
                .Where(static item => !string.IsNullOrWhiteSpace(item.Text) || !string.IsNullOrWhiteSpace(item.Name))
                .ToArray();
        }

        public void SelectItem(string itemText)
        {
            SelectItem(itemText, TimeSpan.FromSeconds(1), exact: false);
        }

        public void SelectItem(string itemText, int timeoutMs)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            SelectItem(itemText, TimeSpan.FromMilliseconds(timeoutMs), exact: false);
        }

        public void SelectItemExact(string itemText)
        {
            SelectItem(itemText, TimeSpan.FromSeconds(1), exact: true);
        }

        internal void SelectItem(string itemText, TimeSpan timeout)
        {
            SelectItem(itemText, timeout, exact: false);
        }

        internal IReadOnlyList<string> ActivateItem(string itemText, TimeSpan timeout, bool verifyListSelection,
            Action<Func<AutomationElement>>? click = null) =>
            SelectItem(itemText, timeout, exact: false, activate: true, verifyListSelection: verifyListSelection, click);

        private IReadOnlyList<string> SelectItem(string itemText, TimeSpan timeout, bool exact, bool activate = false,
            bool verifyListSelection = true, Action<Func<AutomationElement>>? click = null)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentException.ThrowIfNullOrWhiteSpace(itemText);

            var normalizedTarget = NormalizeLookupText(itemText);
            var stopwatch = Stopwatch.StartNew();
            // Immediate composite editors need the captions after their popup has closed.
            List<string>? captions = verifyListSelection ? null : [];
            AutomationElement? candidateList = null;
            bool MatchesCaption(string? text) => exact
                ? string.Equals(text, itemText, StringComparison.Ordinal)
                : string.Equals(NormalizeLookupText(text), normalizedTarget, StringComparison.OrdinalIgnoreCase);

            AutomationElement? ResolveCandidate(AutomationElement? list)
            {
                candidateList = list;
                captions?.Clear();
                var matches = ReadSelectableItems(list).Where(element =>
                {
                    var text = ReadAutomationElementText(element);
                    if (!string.IsNullOrWhiteSpace(text)) captions?.Add(text);
                    return MatchesCaption(text);
                }).Take(2).ToArray();
                if (matches.Length > 1)
                {
                    throw new InvalidOperationException($"ListBox item '{itemText}' is ambiguous ({matches.Length} matches).");
                }
                return matches.SingleOrDefault();
            }

            AutomationElement? candidate;
            do
            {
                candidate = ResolveCandidate(ResolveCurrentList());
                if (candidate is not null)
                {
                    break;
                }

                Thread.Sleep(50);
            }
            while (stopwatch.Elapsed < timeout);

            if (candidate is null)
            {
                throw new InvalidOperationException($"ListBox item '{itemText}' was not found.");
            }

            bool SelectionMatchesTarget()
            {
                return exact
                    ? string.Equals(ReadSelectedText(), itemText, StringComparison.Ordinal)
                    : SelectionMatches(normalizedTarget);
            }

            // Select may commit the value and close its popup before UIA returns. Never replay
            // a delivered semantic action against that old projection; the picker/grid caller
            // confirms the committed value outside the results list.
            if (!activate && TrySelect(candidate))
            {
                return [];
            }

            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException($"ListBox item '{itemText}' lookup exhausted the selection timeout.");
            }
            AutomationElement ResolveCurrentCandidate()
            {
                var canRebind = !activate || verifyListSelection;
                var list = canRebind ? ResolveCurrentList() : candidateList;
                var check = PointerTargetRecheck.ListMissing;
                Exception? observationError = null;
                if (activate && candidate is { } item && list is not null)
                {
                    (check, observationError) = RecheckItem(item, list);
                    if (check == PointerTargetRecheck.Passed) return item;
                }

                // A grid may recreate its results while preparing the pointer target. A standalone
                // editor must not substitute a different item after matching its open popup.
                if (canRebind && ResolveCandidate(list) is { } rebound) return candidate = rebound;

                var message = $"ListBox item '{itemText}' is no longer available for selection.";
                if (activate) throw new PointerTargetRecheckException(message, check, observationError);
                throw new InvalidOperationException(message);
            }

            (PointerTargetRecheck Check, Exception? ObservationError) RecheckItem(AutomationElement item, AutomationElement list)
            {
                var check = PointerTargetRecheck.ListChanged;
                try
                {
                    if (!ReferenceEquals(candidateList, list) && !list.Equals(candidateList)) return (check, null);
                    check = PointerTargetRecheck.ListUnavailable;
                    if (!list.IsAvailable) return (check, null);
                    check = PointerTargetRecheck.ListOffscreen;
                    if (list.IsOffscreen) return (check, null);
                    check = PointerTargetRecheck.ListDisabled;
                    if (!list.IsEnabled) return (check, null);
                    check = PointerTargetRecheck.ListBoundsEmpty;
                    if (list.BoundingRectangle is not { Width: > 0, Height: > 0 }) return (check, null);
                    check = PointerTargetRecheck.ItemUnavailable;
                    if (!item.IsAvailable) return (check, null);
                    check = PointerTargetRecheck.RawParentChain;
                    for (var parent = item.Parent; parent is not null; parent = parent.Parent)
                    {
                        if (!parent.Equals(list)) continue;
                        check = PointerTargetRecheck.CaptionMissing;
                        var caption = ReadAutomationElementText(item);
                        if (MatchesCaption(caption)) return (PointerTargetRecheck.Passed, null);
                        return (string.IsNullOrWhiteSpace(caption) ? check : PointerTargetRecheck.CaptionMismatch, null);
                    }
                    return (check, null);
                }
                catch (Exception exception) when (!DesktopPointer.IsTerminalFailure(exception))
                {
                    return (check, exception);
                }
            }
            if (activate)
            {
                // A composite editor needs the item's real activation/release lifecycle,
                // not just its selected bit. The caller verifies the committed grid value.
                if (click is not null)
                    click(ResolveCurrentCandidate);
                else
                    DesktopPointer.ClickFallback(ResolveCurrentCandidate, "activate single-select result",
                        new PointerClickOptions { Timeout = remaining }, initialTarget: candidate);
            }
            else
            {
                TryClick(ResolveCurrentCandidate, remaining);
            }
            if (!verifyListSelection || SelectionStateUnavailable() || SelectionMatchesTarget())
            {
                return captions ?? [];
            }

            throw new InvalidOperationException($"ListBox item '{itemText}' could not be selected.");
        }

        private List<AutomationElement> GetSelectableItems()
        {
            var timeout = Stopwatch.StartNew();
            List<AutomationElement> items;
            do
            {
                items = ReadSelectableItems();
                if (items.Count > 0)
                {
                    return items;
                }

                Thread.Sleep(50);
            }
            while (timeout.Elapsed < TimeSpan.FromSeconds(1));

            return items;
        }

        private AutomationElement? ResolveCurrentList() => _resolveCurrentList is null ? Inner : _resolveCurrentList();

        private List<AutomationElement> ReadSelectableItems() => ReadSelectableItems(ResolveCurrentList());

        private static List<AutomationElement> ReadSelectableItems(AutomationElement? currentList)
        {
            var items = new List<AutomationElement>();
            if (currentList is null) return items;

            try
            {
                foreach (var item in currentList.AsListBox().Items)
                {
                    if (item is not null && !items.Contains(item))
                    {
                        items.Add(item);
                    }
                }
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                // Some providers do not expose direct list items.
            }

            foreach (var candidate in FindAutomationDescendants(currentList))
            {
                if (candidate is null || candidate == currentList || items.Contains(candidate) || !IsListItemCandidate(candidate)
                    || HasListItemAncestor(candidate, currentList))
                {
                    continue;
                }

                var text = ReadAutomationElementText(candidate);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    items.Add(candidate);
                }
            }

            return items;
        }

        private static bool HasListItemAncestor(AutomationElement candidate, AutomationElement list)
        {
            for (var parent = TryRead(() => candidate.Parent); parent is not null && !parent.Equals(list);
                 parent = TryRead(() => parent.Parent))
            {
                if (parent.ControlType is ControlType.ListItem or ControlType.DataItem)
                {
                    return true;
                }
            }

            return false;
        }

        private string? ReadSelectedText()
        {
            var selectedCandidate = GetSelectableItems().FirstOrDefault(candidate =>
            {
                try
                {
                    return candidate.Patterns.SelectionItem.IsSupported
                        && candidate.Patterns.SelectionItem.Pattern.IsSelected.Value;
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    return false;
                }
            });

            return selectedCandidate is null
                ? null
                : ReadAutomationElementText(selectedCandidate);
        }

        private bool SelectionMatches(string expectedText)
        {
            if (string.IsNullOrWhiteSpace(expectedText))
            {
                return true;
            }

            try
            {
                return string.Equals(
                    NormalizeLookupText(ReadSelectedText()),
                    expectedText,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                return false;
            }
        }

        private bool SelectionStateUnavailable()
        {
            var currentList = _resolveCurrentList is null ? Inner : _resolveCurrentList();
            if (currentList is null) return true;
            try
            {
                if (!currentList.IsAvailable || currentList.IsOffscreen || currentList.Parent is null) return true;
                return currentList.FindAllDescendants().Length == 0;
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                return true;
            }
        }

        private static bool IsListItemCandidate(AutomationElement candidate)
        {
            return candidate.ControlType == ControlType.ListItem
                || candidate.ControlType == ControlType.Text
                || candidate.ControlType == ControlType.DataItem;
        }

        private static bool TrySelect(AutomationElement candidate)
        {
            if (candidate.Patterns.SelectionItem.IsSupported)
            {
                // A failing call may already have applied selection. Do not turn ambiguous
                // delivery into a second user action, just as with Invoke below.
                candidate.Patterns.SelectionItem.Pattern.Select();
                return true;
            }

            return false;
        }

        private static void TryClick(Func<AutomationElement> resolveCandidate, TimeSpan timeout)
        {
            var candidate = resolveCandidate();
            if (candidate.Patterns.Invoke.IsSupported)
            {
                // Do not replay an Invoke whose delivery failed ambiguously.
                candidate.Patterns.Invoke.Pattern.Invoke();
                return;
            }

            DesktopPointer.ClickFallback(resolveCandidate, "list candidate lacks Invoke",
                new PointerClickOptions { Timeout = timeout });
        }
    }

    private sealed class FlaUiListBoxItem : IListBoxItem
    {
        public FlaUiListBoxItem(string? text, string? name)
        {
            Text = text;
            Name = name;
        }

        public string? Text { get; }

        public string? Name { get; }
    }

    private sealed class FlaUiCheckBoxControl : FlaUiControlBase<CheckBox>, ICheckBoxControl, IReadableTextControl
    {
        public FlaUiCheckBoxControl(CheckBox inner) : base(inner)
        {
        }

        public string Text => ReadAutomationElementVisibleText(Inner) ?? string.Empty;

        public bool? IsChecked
        {
            get => TryRead(() => Inner.IsChecked);
            set => Inner.IsChecked = value == true;
        }

        public void SetChecked(bool value, string itemText, AutomationElement viewport)
        {
            using var preparation = EnterPointerPreparation();
            if (IsChecked == value)
            {
                return;
            }

            System.Drawing.Point clickPoint = default;
            DesktopPointer.ClickPrepared(() => Inner, element =>
            {
                var visible = System.Drawing.Rectangle.Intersect(element.BoundingRectangle, viewport.BoundingRectangle);
                if (visible.Width <= 0 || visible.Height <= 0)
                    throw new InvalidOperationException($"Multi-select checkbox '{itemText}' is outside its items viewport.");
                clickPoint = new(visible.Left + visible.Width / 2, visible.Top + visible.Height / 2);
            }, _ => clickPoint,
                reason: $"multi-select checkbox '{itemText}' requires a user click to update its item selection");

            var timeout = Stopwatch.StartNew();
            while (timeout.Elapsed < TimeSpan.FromSeconds(1))
            {
                if (IsChecked == value)
                {
                    return;
                }

                Thread.Sleep(25);
            }

            throw new InvalidOperationException(
                $"Multi-select checkbox '{itemText}' did not change to '{value}' after a user click.");
        }
    }

    private sealed class FlaUiMultiSelectItemsControl : FlaUiControlBase<AutomationElement>, IMultiSelectItemsControl,
        IMultiSelectSelectionSnapshotControl
    {
        private const int RealizationAttempts = 4;
        private const int RealizationDelayMs = 50;
        private const int MaxScrollSteps = 512;
        private const int MaxStepReductions = 3;
        private const double FastTraversalScale = 0.8 / 0.5;
        private (MultiSelectScroll? Scroll, FlaUiMultiSelectViewportItems.Viewport Visible, MultiSelectItemSnapshot[] Items)? _lastItems;

        public FlaUiMultiSelectItemsControl(AutomationElement inner) : base(inner)
        {
        }

        public IReadOnlyList<string> Items
        {
            get
            {
                var descendants = FindAutomationDescendants(Inner);
                var checkBoxItems = GetItems(ReadCurrentItems(descendants), descendants);
                var selectableItems = ReadSelectableItems(descendants);
                return FlaUiMultiSelectItemProjections.PreferSelectableItems(
                    checkBoxItems.Select(static item => item.Text).ToArray(),
                    selectableItems.Select(static item => item.Text).ToArray())
                    ? selectableItems.Select(static item => item.Text).ToArray()
                    : checkBoxItems.Select(static item => item.Text).ToArray();
            }
        }

        public IReadOnlyList<string> SelectedItems
        {
            get
            {
                var descendants = FindAutomationDescendants(Inner);
                var visibleCheckBoxes = ReadCurrentItems(descendants);
                var checkBoxItems = _lastItems is null && TryReadCompleteVisibleSelection(visibleCheckBoxes, out _)
                    ? visibleCheckBoxes.Select(static item => new MultiSelectItemSnapshot(
                        item.Text, item.Control.IsChecked == true)).ToArray()
                    : GetItems(visibleCheckBoxes, descendants);
                var selectableItems = ReadSelectableItems(descendants);
                return FlaUiMultiSelectItemProjections.PreferSelectableItems(
                    checkBoxItems.Select(static item => item.Text).ToArray(),
                    selectableItems.Select(static item => item.Text).ToArray())
                    ? ReadSelectableSelection(selectableItems)
                    : checkBoxItems.Where(static item => item.IsChecked).Select(static item => item.Text).ToArray();
            }
        }

        public void SetSelectedItems(IReadOnlyCollection<string> values)
        {
            _ = SetSelectedItemsAndGetAvailableItems(values);
        }

        public IReadOnlyList<string> SetSelectedItemsAndGetAvailableItems(IReadOnlyCollection<string> values) =>
            SetSelectedItems(values, acceptSnapshot: null)!;

        public IReadOnlyList<string>? TrySetSelectedItems(
            IReadOnlyCollection<string> values,
            Func<IReadOnlyList<string>, IReadOnlyList<string>, bool> acceptSnapshot) =>
            SetSelectedItems(values, acceptSnapshot);

        private IReadOnlyList<string>? SetSelectedItems(
            IReadOnlyCollection<string> values,
            Func<IReadOnlyList<string>, IReadOnlyList<string>, bool>? acceptSnapshot)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentNullException.ThrowIfNull(values);
            var normalizedValues = NormalizeRequestedItems(values);
            _lastItems = null;
            var descendants = FindAutomationDescendants(Inner);
            var visibleCheckBoxes = ReadCurrentItems(descendants);
            var visibleCheckBoxTexts = visibleCheckBoxes.Select(static item => item.Text).ToArray();
            var trySelectable = normalizedValues.Count == 0 || !normalizedValues.Overlaps(visibleCheckBoxTexts);
            var selectableItems = trySelectable || acceptSnapshot is not null ? ReadSelectableItems(descendants) : [];
            var selectableTexts = selectableItems.Select(static item => item.Text).ToArray();
            if (trySelectable && FlaUiMultiSelectItemProjections.PreferSelectableItems(visibleCheckBoxTexts, selectableTexts)
                && normalizedValues.IsSubsetOf(selectableTexts))
            {
                return SetSelectableItems(normalizedValues, selectableItems, selectableTexts, acceptSnapshot);
            }

            var scroll = FindMultiSelectScroll(Inner, descendants);
            var (items, current) = ReadAllItems(visibleCheckBoxes, scroll);
            if (items.Items.Count > 0)
            {
                if (acceptSnapshot is not null)
                {
                    var checkBoxTexts = items.Items.Select(static item => item.State.Text).ToArray();
                    var accepted = FlaUiMultiSelectItemProjections.PreferSelectableItems(checkBoxTexts, selectableTexts)
                        ? acceptSnapshot(selectableTexts, ReadSelectableSelection(selectableItems))
                        : acceptSnapshot(checkBoxTexts, items.Items.Where(static item => item.IsChecked == true)
                            .Select(static item => item.State.Text).ToArray());
                    if (!accepted)
                        return null;
                }

                var visible = ApplyCheckBoxChanges(items, current, normalizedValues, scroll);
                return RememberItems(scroll, visible, items).Select(static item => item.Text).ToArray();
            }

            var remaining = ReadSelectableItems();
            return SetSelectableItems(normalizedValues, remaining, remaining.Select(static item => item.Text).ToArray(), acceptSnapshot);
        }

        private MultiSelectItemSnapshot[] GetItems(MultiSelectCheckBox[] initialItems, AutomationElement[] descendants)
        {
            if (_lastItems is { } cached && (cached.Scroll?.IsAt(cached.Visible.Position) ?? true))
            {
                var visible = ObserveViewport(cached.Visible.Position, initialItems, cached.Scroll is not null);
                if ((cached.Scroll?.IsAt(cached.Visible.Position) ?? true) && cached.Visible.Matches(visible, compareSelection: true))
                    return cached.Items;
            }

            _lastItems = null;
            var scroll = FindMultiSelectScroll(Inner, descendants);
            var (items, viewport) = ReadAllItems(initialItems, scroll);
            return RememberItems(scroll, viewport, items);
        }

        private SelectableItemSnapshot[] ReadSelectableItems(AutomationElement[]? descendants = null)
        {
            var candidates = (descendants ?? FindAutomationDescendants(Inner))
                .Where(static candidate => candidate.ControlType is ControlType.ListItem or ControlType.DataItem)
                .Select(candidate => new SelectableItemSnapshot(
                    ReadMultiSelectItemCaption(candidate)?.Trim() ?? string.Empty,
                    candidate,
                    IsSelected(candidate)))
                .Where(static item => !string.IsNullOrWhiteSpace(item.Text))
                .ToArray();
            return FlaUiMultiSelectItemProjections.Normalize(
                candidates,
                static item => item.Text,
                static item => TryRead(() => item.Control.BoundingRectangle),
                static item => TryRead(() => item.Control.Patterns.SelectionItem.IsSupported) == true);
        }

        private static string[] ReadSelectableSelection(SelectableItemSnapshot[] items) =>
            items.Where(static item => item.IsSelected).Select(static item => item.Text).ToArray();

        private string[]? SetSelectableItems(
            HashSet<string> requestedValues,
            SelectableItemSnapshot[] items,
            string[] texts,
            Func<IReadOnlyList<string>, IReadOnlyList<string>, bool>? acceptSnapshot)
        {
            if (acceptSnapshot is not null && !acceptSnapshot(texts, ReadSelectableSelection(items)))
                return null;

            FlaUiMultiSelectItemProjections.ValidateRequestedItems(texts, requestedValues);
            var allowsMultiple = TryRead(() =>
                Inner.Patterns.Selection.PatternOrDefault?.CanSelectMultiple.Value);
            if (requestedValues.Count == 1 && allowsMultiple != true)
            {
                var target = items.Single(item => requestedValues.Contains(item.Text));
                if (!target.IsSelected)
                {
                    DesktopPointer.ClickFallback(target.Control,
                        "single-select filter item requires a user click to commit");
                }

                return texts;
            }

            foreach (var item in items.Where(item => item.IsSelected && !requestedValues.Contains(item.Text)))
            {
                RemoveFromSelection(item);
            }

            foreach (var item in items.Where(item => !item.IsSelected && requestedValues.Contains(item.Text)))
            {
                AddToSelection(item);
            }

            return texts;
        }

        private static bool IsSelected(AutomationElement item)
        {
            try
            {
                return item.Patterns.SelectionItem.IsSupported
                    && item.Patterns.SelectionItem.Pattern.IsSelected.Value;
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                return false;
            }
        }

        private static void AddToSelection(SelectableItemSnapshot item)
        {
            var pattern = item.Control.Patterns.SelectionItem.PatternOrDefault
                ?? throw new InvalidOperationException(
                    $"Selectable filter item '{item.Text}' does not expose a SelectionItem pattern.");
            try
            {
                pattern.AddToSelection();
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                pattern.Select();
            }
        }

        private static void RemoveFromSelection(SelectableItemSnapshot item)
        {
            var pattern = item.Control.Patterns.SelectionItem.PatternOrDefault
                ?? throw new InvalidOperationException(
                    $"Selectable filter item '{item.Text}' does not expose a SelectionItem pattern.");
            pattern.RemoveFromSelection();
        }

        private MultiSelectItemSnapshot[] RememberItems(
            MultiSelectScroll? scroll, FlaUiMultiSelectViewportItems.Viewport visible, FlaUiMultiSelectViewportItems items)
        {
            var snapshot = items.Items.Select(static item => new MultiSelectItemSnapshot(
                item.State.Text, item.IsChecked == true)).ToArray();
            _lastItems = (scroll, visible, snapshot);
            return snapshot;
        }

        private (FlaUiMultiSelectViewportItems Items, FlaUiMultiSelectViewportItems.Viewport Current) ReadAllItems(
            MultiSelectCheckBox[] initialItems, MultiSelectScroll? scroll)
        {
            var position = scroll?.ReadPosition() ?? 0;
            var current = ObserveViewport(position, initialItems, scroll is not null);
            // A popup can remember a nonzero offset. Verify the way back as well: moving the
            // scrollbar alone does not make a tree read at the top trustworthy.
            if (scroll is not null)
            {
                for (var attempt = 1; attempt < RealizationAttempts && current.HasKnownGap; attempt++)
                {
                    Thread.Sleep(RealizationDelayMs);
                    if (scroll.IsAt(position))
                        current = current.Include(ObserveViewport(position, ReadCurrentItems(), trackPosition: true));
                }
                if (current.HasKnownGap)
                    throw new InvalidOperationException("Multi-select item traversal could not read all rows in the initial viewport.");

                current = Traverse(scroll, current, forward: false);
            }

            var items = new FlaUiMultiSelectViewportItems();
            current = items.Append(current, overlap: 0);
            if (scroll is not null)
                current = Traverse(scroll, current, forward: true, items);
            return (items, current);
        }

        private FlaUiMultiSelectViewportItems.Viewport Traverse(
            MultiSelectScroll scroll,
            FlaUiMultiSelectViewportItems.Viewport current,
            bool forward,
            FlaUiMultiSelectViewportItems? items = null)
        {
            var boundary = forward ? scroll.Maximum : scroll.Minimum;
            var increment = scroll.InitialTraversalIncrement;
            var canIncrease = scroll.CanIncreaseTraversalIncrement;
            for (var step = 0; !scroll.At(current.Position, boundary); step++)
            {
                if (step == MaxScrollSteps || !scroll.TryStep(current.Position, forward, out var position, increment))
                    throw new InvalidOperationException("Multi-select items could not be read across the full scroll range.");

                var observed = TryReadMovedViewport(scroll, current, position, forward, scroll.At(position, boundary));
                for (var retry = 0; observed is null && retry < MaxStepReductions; retry++)
                {
                    if (!scroll.TryShorterStep(current.Position, position, forward, out position))
                        break;
                    increment = Math.Abs(position - current.Position);
                    canIncrease = false;
                    observed = TryReadMovedViewport(scroll, current, position, forward, scroll.At(position, boundary));
                }
                if (observed is not { } observation)
                    throw new InvalidOperationException("Multi-select item traversal could not verify continuous row coverage across viewports.");

                var (viewport, overlap) = observation;
                // RangeValue steps are not necessarily in pixels. Grow them only when the
                // previous confirmed viewport kept a substantial overlap.
                if (canIncrease && overlap >= 3 && overlap * 3 >= 2 * Math.Min(current.Rows.Length, viewport.Rows.Length))
                    increment = Math.Min(2 * Math.Abs(position - current.Position), scroll.Maximum - scroll.Minimum);
                current = items?.Append(viewport, overlap) ?? viewport;
            }

            return current;
        }

        private (FlaUiMultiSelectViewportItems.Viewport Viewport, int Overlap)? TryReadMovedViewport(
            MultiSelectScroll scroll, FlaUiMultiSelectViewportItems.Viewport previous, double position, bool forward, bool boundary)
        {
            FlaUiMultiSelectViewportItems.Viewport? accepted = null;
            var overlap = 0;
            var expectedShift = scroll.GetExpectedShift(previous.Position, position);
            int? FindOverlap(FlaUiMultiSelectViewportItems.Viewport sample) => forward
                ? FlaUiMultiSelectViewportItems.FindOverlap(previous, sample, expectedShift)
                : FlaUiMultiSelectViewportItems.FindOverlap(sample, previous, expectedShift);

            for (var attempt = 0; attempt < RealizationAttempts; attempt++)
            {
                if (attempt > 0)
                    Thread.Sleep(RealizationDelayMs);
                if (!scroll.IsAt(position))
                    continue;

                var sample = ObserveViewport(position, ReadCurrentItems(), trackPosition: true);
                if (!scroll.IsAt(position) || (accepted is not null && previous.ContainsUnmovedRowsOf(sample)))
                    continue;

                // At a boundary, include rows realized late without losing earlier matches
                // when an intermediate sample temporarily omits some of them.
                var combined = accepted?.Include(sample) ?? sample;
                if (FindOverlap(combined) is not { } shared)
                    continue;
                if (!boundary)
                    return (combined, shared);
                (accepted, overlap) = (combined, shared);
            }

            return accepted is not null && scroll.IsAt(position) ? (accepted, overlap) : null;
        }

        private FlaUiMultiSelectViewportItems.Viewport ObserveViewport(
            double position, MultiSelectCheckBox[] items, bool trackPosition, bool readSelection = true) =>
            new(position, TryRead(() => Inner.BoundingRectangle), items.Select(item =>
                new FlaUiMultiSelectViewportItems.Observation(
                    item.Text, readSelection ? item.Control.IsChecked : null, item.Bounds,
                    trackPosition ? ReadPositionInSet(item.Element) : 0)).ToArray());

        private static int ReadPositionInSet(AutomationElement element)
        {
            if (TryRead(() => element.Parent) is { } parent
                && TryRead(() => parent.ControlType) is ControlType.ListItem or ControlType.DataItem
                && TryRead(() => parent.FrameworkAutomationElement.PositionInSet.ValueOrDefault) is > 0 and var rowPosition)
                return rowPosition;
            return TryRead(() => element.FrameworkAutomationElement.PositionInSet.ValueOrDefault);
        }

        private FlaUiMultiSelectViewportItems.Viewport ApplyCheckBoxChanges(
            FlaUiMultiSelectViewportItems items,
            FlaUiMultiSelectViewportItems.Viewport current,
            IReadOnlySet<string> requestedValues,
            MultiSelectScroll? scroll)
        {
            // Prove uniqueness across all viewports before changing the first checkbox.
            var changes = items.PlanChanges(requestedValues);
            var navigationBudget = MaxScrollSteps * 2;
            foreach (var viewport in changes.GroupBy(static change => change.Item.Viewport)
                         .OrderByDescending(static group => group.Key.Position))
            {
                var target = viewport.Key;
                var moved = scroll is not null && !scroll.IsAt(target.Position);
                if (moved)
                    scroll!.MoveTo(target.Position, ref navigationBudget);
                var visible = ReadReboundItems(scroll, target, moved ? current : null);
                foreach (var (item, shouldBeChecked) in viewport)
                {
                    var checkBox = visible[item.Index];
                    checkBox.Control.SetChecked(shouldBeChecked, checkBox.Text, Inner);
                    item.IsChecked = shouldBeChecked;
                }

                current = target;
            }

            return changes.Length == 0 ? current : items.WithCurrentSelection(current);
        }

        private MultiSelectCheckBox[] ReadReboundItems(
            MultiSelectScroll? scroll,
            FlaUiMultiSelectViewportItems.Viewport target,
            FlaUiMultiSelectViewportItems.Viewport? previous)
        {
            for (var attempt = 0; attempt < RealizationAttempts; attempt++)
            {
                if (attempt > 0)
                    Thread.Sleep(RealizationDelayMs);
                var checkBoxes = ReadCurrentItems();
                var sample = ObserveViewport(target.Position, checkBoxes, scroll is not null, readSelection: false);
                if ((scroll?.IsAt(target.Position) ?? true) && target.Matches(sample)
                    && (previous is null || !previous.ContainsUnmovedRowsOf(sample)))
                    return checkBoxes;
            }

            throw new InvalidOperationException("Multi-select checkboxes could not be rebound to their observed viewport.");
        }

        private MultiSelectCheckBox[] ReadCurrentItems(AutomationElement[]? descendants = null)
        {
            var viewport = TryRead(() => Inner.BoundingRectangle);
            if (viewport.Width <= 0 || viewport.Height <= 0)
                return [];

            var currentItems = new List<MultiSelectCheckBox>();
            foreach (var candidate in descendants ?? FindAutomationDescendants(Inner))
            {
                if (candidate.ControlType != ControlType.CheckBox
                    || TryRead(() => candidate.IsAvailable && !candidate.IsOffscreen) != true)
                    continue;

                var bounds = TryRead(() => candidate.BoundingRectangle);
                if (System.Drawing.Rectangle.Intersect(viewport, bounds) is not { Width: > 0, Height: > 0 })
                    continue;

                var text = ReadMultiSelectItemCaption(candidate)?.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                    currentItems.Add(new(text, candidate, new FlaUiCheckBoxControl(candidate.AsCheckBox()), bounds));
            }

            return FlaUiMultiSelectItemProjections.Normalize(
                currentItems,
                static item => item.Text,
                static item => item.Bounds,
                static item => TryRead(() => item.Element.Patterns.Toggle.IsSupported) == true)
                .OrderBy(static item => item.Bounds.Top).ThenBy(static item => item.Bounds.Left).ToArray();
        }

        private static string? ReadMultiSelectItemCaption(AutomationElement item)
        {
            static string? ReadSingleRenderedCaption(AutomationElement root)
            {
                var captions = FindAutomationDescendants(root)
                    .Where(static candidate => candidate.ControlType == ControlType.Text)
                    .Select(static candidate => TryRead(() => candidate.Name)?.Trim())
                    .Where(static text => !string.IsNullOrWhiteSpace(text))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                return captions.Length == 1 ? captions[0] : null;
            }

            var parent = TryRead(() => item.Parent);
            return ReadSingleRenderedCaption(item)
                ?? (parent is null ? null : ReadSingleRenderedCaption(parent))
                ?? ReadAutomationElementText(item);
        }

        private bool TryReadCompleteVisibleSelection(
            IReadOnlyCollection<MultiSelectCheckBox> visible,
            out string[] selectedTexts)
        {
            selectedTexts = [];
            if (!Inner.Patterns.Selection.IsSupported
                || !Inner.Patterns.Selection.Pattern.CanSelectMultiple.ValueOrDefault)
            {
                return false;
            }

            var selected = TryRead(() => Inner.Patterns.Selection.Pattern.Selection.Value);
            if (selected is null)
            {
                return false;
            }

            selectedTexts = selected.Select(ReadAutomationElementText)
                .Select(static text => text?.Trim() ?? string.Empty)
                .ToArray();
            return selectedTexts.All(static text => !string.IsNullOrWhiteSpace(text))
                && selectedTexts.OrderBy(text => text, StringComparer.OrdinalIgnoreCase).SequenceEqual(
                    visible.Where(item => item.Control.IsChecked == true).Select(item => item.Text)
                        .OrderBy(text => text, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)
                && FlaUiMultiSelectItemProjections.CanUseVisibleSelection(
                    [], visible.Select(static item => item.Text).ToArray(), selectedTexts);
        }

        private static MultiSelectScroll? FindMultiSelectScroll(AutomationElement root, AutomationElement[] descendants)
        {
            if (FindVerticalScrollPattern(root, descendants) is { } source)
            {
                var (viewport, scroll) = source;
                var viewSize = scroll.VerticalViewSize.ValueOrDefault;
                var pixelsPerPercent = viewSize is > 0 and < 100
                    ? TryRead(() => viewport.BoundingRectangle).Height * (100 / viewSize - 1) / 100
                    : 0;
                var step = viewSize is > 0 and < 100 ? 50 * viewSize / (100 - viewSize) : 0;
                return new(() => scroll.VerticalScrollPercent.Value, 0, 100, 0.001, step, pixelsPerPercent,
                    position => scroll.SetScrollPercent(-1, position),
                    amount => scroll.Scroll(ScrollAmount.NoAmount, amount));
            }

            if (FindVerticalScrollBarRange(root, descendants) is not { } range)
                return null;
            var minimum = range.Minimum.ValueOrDefault;
            var maximum = range.Maximum.ValueOrDefault;
            var largeChange = range.LargeChange.ValueOrDefault;
            var smallChange = range.SmallChange.ValueOrDefault;
            if (!double.IsFinite(smallChange) || smallChange <= 0)
                smallChange = 0;
            // LargeChange can be smaller than a viewport and the range need not be in pixels.
            var rangeStep = largeChange > 0 && double.IsFinite(largeChange) ? Math.Clamp(smallChange, largeChange / 2, largeChange)
                : smallChange > 0 ? smallChange : (maximum - minimum) / MaxScrollSteps;
            return new(() => range.Value.Value, minimum, maximum, Math.Min(0.001, rangeStep / 100),
                rangeStep, 0, range.SetValue);
        }

        private static (AutomationElement Viewport, IScrollPattern Pattern)? FindVerticalScrollPattern(
            AutomationElement root, AutomationElement[] descendants)
        {
            foreach (var candidate in descendants.Prepend(root).Concat(EnumerateLocalScrollAncestors(root)))
            {
                if (candidate.Patterns.Scroll.PatternOrDefault is { } scroll && scroll.VerticallyScrollable.ValueOrDefault)
                    return (candidate, scroll);
            }
            return null;
        }

        private static IRangeValuePattern? FindVerticalScrollBarRange(AutomationElement root, AutomationElement[] descendants)
        {
            if (root.ControlType == ControlType.ScrollBar && IsVerticalScrollBar(root))
            {
                var rootRange = root.Patterns.RangeValue.PatternOrDefault;
                if (rootRange is not null
                    && rootRange.IsReadOnly.ValueOrDefault == false
                    && rootRange.Maximum.ValueOrDefault > rootRange.Minimum.ValueOrDefault)
                {
                    return rootRange;
                }
            }

            var descendantRange = descendants
                .Where(static candidate => candidate.ControlType == ControlType.ScrollBar)
                .Where(IsVerticalScrollBar)
                .Select(static candidate => candidate.Patterns.RangeValue.PatternOrDefault)
                .FirstOrDefault(static candidate =>
                    candidate is not null
                    && candidate.IsReadOnly.ValueOrDefault == false
                    && candidate.Maximum.ValueOrDefault > candidate.Minimum.ValueOrDefault);
            if (descendantRange is not null)
            {
                return descendantRange;
            }

            foreach (var ancestor in EnumerateLocalScrollAncestors(root))
            {
                var ancestorRange = FindAutomationDescendants(ancestor)
                    .Where(static candidate => candidate.ControlType == ControlType.ScrollBar)
                    .Where(IsVerticalScrollBar)
                    .Select(static candidate => candidate.Patterns.RangeValue.PatternOrDefault)
                    .FirstOrDefault(static candidate =>
                        candidate is not null
                        && candidate.IsReadOnly.ValueOrDefault == false
                        && candidate.Maximum.ValueOrDefault > candidate.Minimum.ValueOrDefault);
                if (ancestorRange is not null)
                {
                    return ancestorRange;
                }
            }

            return null;
        }

        private static IEnumerable<AutomationElement> EnumerateLocalScrollAncestors(AutomationElement root)
        {
            // A locator may target an inner items panel, but the surrounding page scroll viewer is not part of the popup.
            for (var current = TryRead(() => root.Parent);
                 current is not null && current.ControlType != ControlType.Window;
                 current = TryRead(() => current.Parent))
            {
                if (!HasComparableScrollBounds(root, current))
                {
                    yield break;
                }

                yield return current;
            }
        }

        private static bool HasComparableScrollBounds(AutomationElement root, AutomationElement candidate)
        {
            var rootBounds = TryRead(() => root.BoundingRectangle);
            var candidateBounds = TryRead(() => candidate.BoundingRectangle);
            if (rootBounds.Width <= 0
                || rootBounds.Height <= 0
                || candidateBounds.Width <= 0
                || candidateBounds.Height <= 0)
            {
                return false;
            }

            if (System.Drawing.Rectangle.Intersect(rootBounds, candidateBounds) is not { Width: > 0, Height: > 0 })
            {
                return false;
            }

            var maximumWidth = Math.Max(rootBounds.Width * 2, rootBounds.Width + 128);
            var maximumHeight = Math.Max(rootBounds.Height * 2, rootBounds.Height + 128);
            return candidateBounds.Width <= maximumWidth
                && candidateBounds.Height <= maximumHeight;
        }

        private static bool IsVerticalScrollBar(AutomationElement element)
        {
            var orientation = element.FrameworkAutomationElement.Orientation.ValueOrDefault;
            if (orientation == OrientationType.Vertical)
            {
                return true;
            }

            var bounds = element.BoundingRectangle;
            return bounds.Height > bounds.Width;
        }

        private static HashSet<string> NormalizeRequestedItems(IEnumerable<string> values)
        {
            var normalized = values.Select(static value => value?.Trim() ?? string.Empty).ToArray();
            if (normalized.Any(string.IsNullOrWhiteSpace)
                || normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Length)
            {
                throw new ArgumentException("Multi-select item values must be non-empty and distinct.", nameof(values));
            }

            return normalized.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class MultiSelectScroll(
            Func<double> readPosition, double minimum, double maximum, double tolerance, double step,
            double pixelsPerUnit, Action<double> setPosition, Action<ScrollAmount>? scroll = null)
        {
            private bool _canSetPosition = true;
            private bool _useAbsoluteSteps = step > 0;
            private bool _useSmallIncrements = true;

            public double Minimum => minimum;
            public double Maximum => maximum;

            public double InitialTraversalIncrement => pixelsPerUnit > 0 ? step * FastTraversalScale : step;

            public bool CanIncreaseTraversalIncrement => scroll is null;

            public double ReadPosition()
            {
                var position = readPosition();
                return double.IsFinite(position) && position >= minimum - tolerance && position <= maximum + tolerance
                    ? position
                    : throw new InvalidOperationException("Multi-select scrollbar did not report a valid position.");
            }

            public bool At(double first, double second) => Math.Abs(first - second) <= tolerance;

            public bool IsAt(double position) => At(ReadPosition(), position);

            public double? GetExpectedShift(double from, double to) =>
                pixelsPerUnit > 0 ? Math.Abs(to - from) * pixelsPerUnit : null;

            public bool TryStep(double from, bool forward, out double position, double? increment = null)
            {
                if (_useAbsoluteSteps)
                {
                    var distance = increment ?? step;
                    var boundary = forward ? maximum : minimum;
                    // Avoid a final fractional-pixel step that could leave the same realized rows.
                    var target = pixelsPerUnit > 0 && Math.Abs(boundary - from) <= distance * 1.1
                        ? boundary : Math.Clamp(from + (forward ? distance : -distance), minimum, maximum);
                    if (TrySetPosition(target) && WaitForPosition(p => Past(p, from, forward), out position))
                        return true;
                    if (scroll is not null)
                        _useAbsoluteSteps = false;
                }

                position = from;
                if (scroll is null)
                    return false;

                if (_useSmallIncrements)
                {
                    var amount = forward ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement;
                    if (TryScroll(() => scroll(amount)) && WaitForPosition(p => Past(p, from, forward), out position))
                        return true;
                    _useSmallIncrements = false;
                }

                var page = forward ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement;
                return TryScroll(() => scroll(page)) && WaitForPosition(p => Past(p, from, forward), out position);
            }

            public bool TryShorterStep(double from, double attempted, bool forward, out double position)
            {
                position = from;
                // Retry the original increment before spending the remaining attempts on smaller steps.
                var distance = Math.Abs(attempted - from);
                var shorter = distance > step + tolerance && step > 0
                    ? step : distance / 2;
                return TrySetPosition(from + (forward ? shorter : -shorter))
                    && WaitForPosition(p => Past(p, from, forward) && Past(attempted, p, forward), out position);
            }

            public void MoveTo(double target, ref int remainingSteps)
            {
                if (IsAt(target) || TrySetPosition(target) && WaitForPosition(p => At(p, target), out _))
                    return;
                if (Follow(target, ref remainingSteps))
                    return;

                // Quantized providers can miss a target when approaching it from the bottom.
                // Replaying the forward path is a fallback, with one budget shared by all changes.
                if ((TrySetPosition(minimum) && WaitForPosition(p => At(p, minimum), out _)
                     || Follow(minimum, ref remainingSteps)) && Follow(target, ref remainingSteps))
                    return;

                throw new InvalidOperationException("Multi-select items could not return to an observed viewport.");
            }

            private bool Follow(double target, ref int remainingSteps)
            {
                var position = ReadPosition();
                var forward = position < target;
                while (!At(position, target))
                {
                    if (remainingSteps <= 0 || Past(position, target, forward))
                        return false;
                    remainingSteps--;
                    if (!TryStep(position, forward, out position))
                        return false;
                }

                return true;
            }

            private bool Past(double position, double reference, bool forward) =>
                (forward ? position - reference : reference - position) > tolerance;

            private bool TrySetPosition(double position) =>
                _canSetPosition && (_canSetPosition = TryScroll(() => setPosition(position)));

            private bool WaitForPosition(Func<double, bool> isReady, out double position)
            {
                for (var attempt = 0; attempt < RealizationAttempts; attempt++)
                {
                    if (attempt > 0)
                        Thread.Sleep(RealizationDelayMs);
                    position = ReadPosition();
                    if (isReady(position))
                        return true;
                }

                position = default;
                return false;
            }

            private static bool TryScroll(Action action)
            {
                try
                {
                    action();
                    return true;
                }
                catch (Exception exception) when (
                    (exception is System.Runtime.InteropServices.COMException or System.NotSupportedException
                        or global::FlaUI.Core.Exceptions.NotSupportedException or NotImplementedException
                        or InvalidOperationException or ArgumentException)
                    && !DesktopPointer.IsTerminalFailure(exception))
                {
                    return false;
                }
            }
        }

        private sealed record MultiSelectCheckBox(
            string Text,
            AutomationElement Element,
            FlaUiCheckBoxControl Control,
            System.Drawing.Rectangle Bounds);

        private sealed record MultiSelectItemSnapshot(string Text, bool IsChecked);

        private sealed record SelectableItemSnapshot(
            string Text,
            AutomationElement Control,
            bool IsSelected);
    }

    private sealed class FlaUiSearchHistoryItemsControl : ISearchHistoryItemsControl, ISearchHistoryPopupControl
    {
        private readonly FlaUiPointerPreparation? _pointerPreparation = FlaUiPointerPreparation.Capture();
        private readonly Func<AutomationElement[]> _resolveButtons;
        private readonly string _locator;
        private readonly Func<bool> _openPopup;

        public FlaUiSearchHistoryItemsControl(
            Func<AutomationElement[]> resolveButtons,
            string locator,
            Func<bool> openPopup)
        {
            _resolveButtons = resolveButtons;
            _locator = locator;
            _openPopup = openPopup;
        }

        public bool TryOpen()
        {
            using var preparation = FlaUiPointerPreparation.EnterCaptured(_pointerPreparation);
            return _openPopup();
        }

        public string AutomationId => _locator;

        public string Name => _locator;

        public bool IsEnabled => _resolveButtons().Any(candidate => TryRead(() => candidate.IsEnabled));

        public bool IsAvailable => _resolveButtons().Any(candidate =>
            TryRead(() => candidate.IsAvailable && !candidate.IsOffscreen));

        public IReadOnlyList<string> Items => _resolveButtons()
            .Select(ReadText)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        public void Apply(string itemText)
        {
            using var preparation = FlaUiPointerPreparation.EnterCaptured(_pointerPreparation);
            ArgumentException.ThrowIfNullOrWhiteSpace(itemText);
            var matches = _resolveButtons()
                .Where(candidate => string.Equals(ReadText(candidate), itemText, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new InvalidOperationException($"Search history item '{itemText}' was not found.");
            }

            if (matches.Length > 1)
            {
                throw new InvalidOperationException($"Search history item '{itemText}' is ambiguous.");
            }

            new FlaUiButtonControl(matches[0].AsButton()).Invoke();
        }

        private static string ReadText(AutomationElement button)
        {
            return ReadAutomationElementVisibleText(button)
                ?? TryRead(() => button.Name)
                ?? string.Empty;
        }
    }

    private sealed class FlaUiComboBoxControl : FlaUiControlBase<ComboBox>, IComboBoxControl, IReadableTextControl,
        IComboBoxIndexOperationControl
    {
        public FlaUiComboBoxControl(ComboBox inner) : base(inner)
        {
        }

        public IReadOnlyList<IComboBoxItem> Items =>
            GetSelectableItems()
                .Select(ToComboBoxItem)
                .ToArray();

        public IComboBoxItem? SelectedItem
        {
            get
            {
                var selectedText = ReadSelectedText();
                if (string.IsNullOrWhiteSpace(selectedText))
                {
                    return null;
                }

                return new FlaUiComboBoxTextItem(selectedText, selectedText);
            }
        }

        public string Text => SelectedItem?.Text ?? string.Empty;

        public int SelectedIndex
        {
            get
            {
                var selected = SelectedItem;
                if (selected is null)
                {
                    return -1;
                }

                var selectedText = selected.Text;
                for (var index = 0; index < Items.Count; index++)
                {
                    if (string.Equals(NormalizeLookupText(Items[index].Text), NormalizeLookupText(selectedText), StringComparison.OrdinalIgnoreCase))
                    {
                        return index;
                    }
                }

                return -1;
            }
            set => SelectByIndex(value);
        }

        public void SelectByIndex(int index) => SelectByIndex(index,
            UiOperationTimeoutBudget.Start(UiOperationTimeoutBudget.EditorDefaultMilliseconds, "combo-box selection"));

        public void SelectByIndex(int index, UiOperationTimeoutBudget budget)
        {
            using var preparation = EnterPointerPreparation();
            var items = GetSelectableItems();
            if (index < 0 || index >= items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            Expand();

            var candidate = items[index];
            var expectedText = NormalizeLookupText(ReadAutomationElementText(candidate));

            try
            {
                Inner.Select(index);
                if (SelectionMatches(expectedText))
                {
                    return;
                }
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                // Fall back to direct item interaction below.
            }

            TryClick(candidate, budget);
        }

        public void Expand()
        {
            try
            {
                Inner.Expand();
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                // Some providers do not expose expand directly.
            }
        }

        internal void SelectItem(string itemText, TimeSpan timeout)
        {
            using var preparation = EnterPointerPreparation();
            ArgumentException.ThrowIfNullOrWhiteSpace(itemText);
            if (timeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout), "Combo-box selection timeout must be positive.");
            }

            var normalizedTarget = NormalizeLookupText(itemText);
            var stopwatch = Stopwatch.StartNew();
            var budget = UiOperationTimeoutBudget.Start((int)Math.Ceiling(timeout.TotalMilliseconds), "combo-box selection");
            string[] observedItems = [];

            Expand();
            do
            {
                var items = GetSelectableItems();
                observedItems = items
                    .Select(ReadAutomationElementText)
                    .Where(static text => !string.IsNullOrWhiteSpace(text))
                    .Select(static text => text!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var matches = items.Select((candidate, index) => (candidate, index))
                    .Where(item => string.Equals(
                        NormalizeLookupText(ReadAutomationElementText(item.candidate)),
                        normalizedTarget,
                        StringComparison.OrdinalIgnoreCase))
                    .Take(2).ToArray();
                if (matches.Length > 1)
                {
                    throw new InvalidOperationException($"Combo-box item '{itemText}' is ambiguous ({matches.Length} matches).");
                }
                var index = matches.Length == 1 ? matches[0].index : -1;
                if (index >= 0)
                {
                    SelectByIndex(index, budget);
                    if (SelectionMatches(normalizedTarget))
                    {
                        Inner.Collapse();
                        return;
                    }
                }

                Thread.Sleep(50);
            }
            while (stopwatch.Elapsed < timeout);

            var observed = observedItems.Length == 0
                ? "<none>"
                : string.Join(", ", observedItems.Select(static value => $"'{value}'"));
            throw new InvalidOperationException(
                $"Combo-box item '{itemText}' was not found or selected within {timeout.TotalMilliseconds:0} ms. Observed items: {observed}.");
        }

        private List<AutomationElement> GetSelectableItems()
        {
            var items = new List<AutomationElement>();

            try
            {
                foreach (var item in Inner.Items)
                {
                    if (item is not null && !items.Contains(item))
                    {
                        items.Add(item);
                    }
                }
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                // Some providers do not expose direct combo box items.
            }

            if (items.Count > 0)
            {
                return DistinctElements(items).ToList();
            }

            foreach (var candidate in FindAutomationDescendants(Inner))
            {
                if (candidate is null || items.Contains(candidate) || !IsComboItemCandidate(candidate))
                {
                    continue;
                }

                var text = ReadAutomationElementText(candidate);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    items.Add(candidate);
                }
            }

            return DistinctElements(items.Select(ResolveComboItemProjection)).ToList();
        }

        private IComboBoxItem ToComboBoxItem(AutomationElement item)
        {
            if (item is ComboBoxItem comboBoxItem)
            {
                return new FlaUiComboBoxItem(comboBoxItem);
            }

            var text = ReadAutomationElementText(item) ?? string.Empty;
            return new FlaUiComboBoxTextItem(text, text);
        }

        private string? ReadSelectedText()
        {
            var selected = TryRead(() => Inner.SelectedItem);
            if (selected is ComboBoxItem comboBoxItem)
            {
                return ReadAutomationElementText(comboBoxItem);
            }

            if (selected is AutomationElement selectedElement)
            {
                return ReadAutomationElementText(selectedElement);
            }

            var selectedText = selected?.ToString();
            if (!string.IsNullOrWhiteSpace(selectedText))
            {
                return selectedText;
            }

            var selectedCandidate = GetSelectableItems().FirstOrDefault(candidate =>
            {
                try
                {
                    return candidate.Patterns.SelectionItem.IsSupported
                        && candidate.Patterns.SelectionItem.Pattern.IsSelected.Value;
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    return false;
                }
            });

            if (selectedCandidate is not null)
            {
                return ReadAutomationElementText(selectedCandidate);
            }

            var valuePatternText = TryRead(() =>
            {
                if (Inner.Patterns.Value.IsSupported)
                {
                    return Inner.Patterns.Value.Pattern.Value;
                }

                return null;
            });
            if (!string.IsNullOrWhiteSpace(valuePatternText))
            {
                return valuePatternText;
            }

            return null;
        }

        private bool SelectionMatches(string expectedText)
        {
            if (string.IsNullOrWhiteSpace(expectedText))
            {
                return true;
            }

            return string.Equals(
                NormalizeLookupText(ReadSelectedText()),
                expectedText,
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsComboItemCandidate(AutomationElement candidate)
        {
            return candidate.ControlType == ControlType.ListItem
                || candidate.ControlType == ControlType.Text
                || candidate.ControlType == ControlType.Button
                || candidate.ControlType == ControlType.DataItem;
        }

        private static bool TryClick(AutomationElement candidate, UiOperationTimeoutBudget budget)
        {
            var remaining = budget.Remaining;
            if (candidate.Patterns.Invoke.IsSupported)
            {
                // Do not replay an Invoke whose delivery failed ambiguously.
                candidate.Patterns.Invoke.Pattern.Invoke();
                return true;
            }

            DesktopPointer.ClickFallback(candidate, "combo candidate lacks Invoke",
                new PointerClickOptions { Timeout = remaining });
            return true;
        }
    }

    private sealed class FlaUiComboBoxItem : IComboBoxItem
    {
        private readonly ComboBoxItem _inner;

        public FlaUiComboBoxItem(ComboBoxItem inner)
        {
            _inner = inner;
        }

        public string Text => _inner.Text ?? string.Empty;

        public string Name => _inner.Name ?? Text;
    }

    private sealed record FlaUiComboBoxTextItem(string Text, string Name) : IComboBoxItem;

    private sealed class FlaUiRadioButtonControl : FlaUiControlBase<RadioButton>, IRadioButtonControl, IReadableTextControl
    {
        public FlaUiRadioButtonControl(RadioButton inner) : base(inner)
        {
        }

        public string Text => ReadAutomationElementVisibleText(Inner) ?? string.Empty;

        public bool? IsChecked
        {
            get => TryRead(() => Inner.IsChecked);
            set => Inner.IsChecked = value == true;
        }
    }

    private sealed class FlaUiToggleButtonControl : FlaUiControlBase<ToggleButton>, IToggleButtonControl, IReadableTextControl
    {
        public FlaUiToggleButtonControl(ToggleButton inner) : base(inner)
        {
        }

        public string Text => ReadAutomationElementVisibleText(Inner) ?? string.Empty;

        public bool IsToggled => TryRead(() => Inner.IsToggled) == true;

        public void Toggle()
        {
            Inner.Toggle();
        }
    }

    private sealed class FlaUiSliderControl : FlaUiControlBase<Slider>, ISliderControl
    {
        public FlaUiSliderControl(Slider inner) : base(inner)
        {
        }

        public double Value
        {
            get => TryRead(() => Inner.Value);
            set => Inner.Value = value;
        }
    }

    private sealed class FlaUiProgressBarControl : FlaUiControlBase<ProgressBar>, IProgressBarControl
    {
        public FlaUiProgressBarControl(ProgressBar inner) : base(inner)
        {
        }

        public double Value => TryRead(() => Inner.Value);
    }

    private sealed class FlaUiCalendarControl :
        FlaUiControlBase<Calendar>,
        ICalendarControl,
        ICommittedCalendarSelectionControl
    {
        private readonly Func<Calendar> _resolveCalendar;

        public FlaUiCalendarControl(Calendar inner) : this(inner, () => inner)
        {
        }

        public FlaUiCalendarControl(Calendar inner, Func<Calendar> resolveCalendar) : base(inner)
        {
            _resolveCalendar = resolveCalendar;
        }

        public IReadOnlyList<DateTime> SelectedDates =>
            TryRead(() => Inner.SelectedDates) ?? Array.Empty<DateTime>();

        public void SelectDate(DateTime selectedDate)
        {
            FlaUiCalendarSelection.SelectDate(Inner, selectedDate);
        }

        bool ICommittedCalendarSelectionControl.TrySelectDate(
            DateTime selectedDate,
            Func<bool> isSelectionCommitted,
            TimeSpan selectionTimeout,
            TimeSpan confirmationTimeout)
        {
            return FlaUiCalendarSelection.TrySelectDate(
                _resolveCalendar,
                selectedDate,
                isSelectionCommitted,
                selectionTimeout,
                confirmationTimeout);
        }
    }

    private sealed class FlaUiDateTimePickerControl : FlaUiControlBase<DateTimePicker>, IDateTimePickerControl, IReadOnlyStateControl
    {
        public FlaUiDateTimePickerControl(DateTimePicker inner) : base(inner)
        {
        }

        public DateTime? SelectedDate
        {
            get => ReadSelectedDate();
            set
            {
                if (!TrySetSelectedDate(value))
                {
                    throw new InvalidOperationException("Unable to set the selected date for this DateTimePicker");
                }
            }
        }

        public bool TryGetIsReadOnly(out bool isReadOnly)
        {
            var inputs = TryRead(() => Inner.FindAllDescendants()
                .Where(candidate => candidate.ControlType == ControlType.Edit)
                .ToArray());
            if (inputs is null || inputs.Length > 1)
            {
                isReadOnly = default;
                return false;
            }

            var valueSurface = inputs.Length == 1 ? inputs[0] : Inner;
            var observed = TryRead(() => valueSurface.Patterns.Value.IsSupported
                ? (bool?)valueSurface.Patterns.Value.Pattern.IsReadOnly.Value
                : null);
            isReadOnly = observed ?? default;
            return observed.HasValue;
        }

        private DateTime? ReadSelectedDate()
        {
            var selectedDate = TryRead(() => Inner.SelectedDate);
            if (selectedDate.HasValue)
            {
                return selectedDate.Value;
            }

            var textInput = FindTextInput();
            if (textInput is null)
            {
                return null;
            }

            var text = TryRead(() => textInput.Text);
            if (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var currentCultureDate))
            {
                return currentCultureDate;
            }

            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var invariantDate)
                ? invariantDate
                : null;
        }

        private bool TrySetSelectedDate(DateTime? value)
        {
            if (!value.HasValue)
            {
                try
                {
                    Inner.SelectedDate = null;
                    return true;
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    return false;
                }
            }

            try
            {
                Inner.SelectedDate = value;
                if (ReadSelectedDate()?.Date == value.Value.Date)
                {
                    return true;
                }
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                // Fall back to text input below.
            }

            var textInput = FindTextInput();
            if (textInput is null)
            {
                return false;
            }

            var candidates = new[]
            {
                value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                value.Value.ToString("M/d/yyyy", CultureInfo.InvariantCulture),
                value.Value.ToShortDateString(),
                value.Value.ToString("d", CultureInfo.CurrentCulture)
            };

            foreach (var candidate in candidates)
            {
                try
                {
                    textInput.Text = candidate;
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    continue;
                }

                if (ReadSelectedDate()?.Date == value.Value.Date)
                {
                    return true;
                }
            }

            return false;
        }

        private TextBox? FindTextInput()
        {
            var rootTextBox = TryRead(() => Inner.AsTextBox());
            if (rootTextBox is not null && TryRead(() => rootTextBox.IsAvailable))
            {
                return rootTextBox;
            }

            var descendant = Inner.FindAllDescendants()
                .FirstOrDefault(candidate => candidate.ControlType == ControlType.Edit);

            return descendant?.AsTextBox();
        }
    }

    private sealed class FlaUiTimePickerControl : FlaUiControlBase<AutomationElement>, ITimePickerControl
    {
        public FlaUiTimePickerControl(AutomationElement inner) : base(inner)
        {
        }

        public TimeSpan? SelectedTime
        {
            get => ReadTime();
            set
            {
                if (!value.HasValue || !TrySetTime(value.Value))
                {
                    throw new InvalidOperationException("Unable to set the selected time for this TimePicker.");
                }
            }
        }

        private TimeSpan? ReadTime()
        {
            var text = ReadValueText();
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var invariantTime)
                || TimeSpan.TryParse(text, CultureInfo.CurrentCulture, out invariantTime))
            {
                return invariantTime;
            }

            return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dateTime)
                || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out dateTime)
                    ? dateTime.TimeOfDay
                    : null;
        }

        private string? ReadValueText()
        {
            var value = TryRead(() => Inner.Patterns.Value.IsSupported
                ? Inner.Patterns.Value.Pattern.Value
                : null);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            return TryRead(() => FindTextInput()?.Text);
        }

        private bool TrySetTime(TimeSpan value)
        {
            foreach (var candidate in new[]
                     {
                         value.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
                         value.ToString(@"hh\:mm", CultureInfo.InvariantCulture)
                     })
            {
                try
                {
                    if (Inner.Patterns.Value.IsSupported)
                    {
                        Inner.Patterns.Value.Pattern.SetValue(candidate);
                    }
                    else if (FindTextInput() is { } textBox)
                    {
                        textBox.Text = candidate;
                    }
                    else
                    {
                        return false;
                    }
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    continue;
                }

                if (ReadTime() == value)
                {
                    return true;
                }
            }

            return false;
        }

        private TextBox? FindTextInput()
        {
            try
            {
                return Inner.FindAllDescendants()
                    .FirstOrDefault(static candidate => candidate.ControlType == ControlType.Edit)
                    ?.AsTextBox();
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                return null;
            }
        }
    }

    private sealed class FlaUiExpanderControl : FlaUiControlBase<AutomationElement>, IExpanderControl
    {
        public FlaUiExpanderControl(AutomationElement inner) : base(inner)
        {
        }

        public bool IsExpanded
        {
            get
            {
                var pattern = Inner.Patterns.ExpandCollapse.PatternOrDefault;
                if (pattern is not null)
                {
                    return pattern.ExpandCollapseState.Value is
                        ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded;
                }

                var header = ResolveHeaderToggle();
                return header.Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;
            }
        }

        public void Expand() => SetExpanded(true);

        public void Collapse() => SetExpanded(false);

        private void SetExpanded(bool expanded)
        {
            using var preparation = EnterPointerPreparation();
            if (IsExpanded == expanded)
            {
                return;
            }

            var pattern = Inner.Patterns.ExpandCollapse.PatternOrDefault;
            if (pattern is not null)
            {
                if (expanded)
                {
                    pattern.Expand();
                }
                else
                {
                    pattern.Collapse();
                }

                return;
            }

            ResolveHeaderToggle().Patterns.Toggle.Pattern.Toggle();
        }

        private AutomationElement ResolveHeaderToggle()
        {
            var level = Inner.FindAllChildren();
            while (level.Length > 0)
            {
                var candidates = level
                    .Where(static candidate => candidate.Patterns.Toggle.IsSupported)
                    .ToArray();
                if (candidates.Length == 1)
                {
                    return candidates[0];
                }

                if (candidates.Length > 1)
                {
                    throw new InvalidOperationException(
                        $"Expander '{AutomationId}' has multiple accessible header toggle candidates at the same depth.");
                }

                level = level.SelectMany(static candidate => candidate.FindAllChildren()).ToArray();
            }

            throw new InvalidOperationException(
                $"Expander '{AutomationId}' exposes neither ExpandCollapse pattern nor an accessible header toggle.");
        }
    }

    private static class FlaUiContextMenuRuntime
    {
        public static void Invoke(AutomationElement owner, IReadOnlyList<string> path, int timeoutMs)
        {
            var exactPath = MenuPathValue.Normalize(path);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "context-menu");
            UiWait.Until(
                () => FlaUiMenuControl.IsInteractable(owner),
                static ready => ready,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Context-menu owner '{TryRead(() => owner.AutomationId)}' did not become visible and enabled.");

            var visibleBefore = FindVisibleMenuItems(owner)
                .Select(GetAutomationElementIdentity)
                .ToHashSet(StringComparer.Ordinal);
            owner.Focus();
            DesktopPointer.ClickFallback(owner, "context menu requires right click", new PointerClickOptions { Button = PointerButton.Right });

            var popupItems = UiWait.Until(
                () => FindVisibleMenuItems(owner)
                    .Where(candidate => !visibleBefore.Contains(GetAutomationElementIdentity(candidate)))
                    .ToArray(),
                static candidates => candidates.Length > 0,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Control '{TryRead(() => owner.AutomationId)}' did not open an addressable context menu.");

            var popupItemIdentities = popupItems
                .Select(GetAutomationElementIdentity)
                .ToHashSet(StringComparer.Ordinal);
            var rootItems = popupItems
                .Where(static candidate => !string.IsNullOrWhiteSpace(TryRead(() => candidate.Name)))
                .Where(candidate => !HasCaptionedPopupAncestor(candidate, popupItemIdentities))
                .Select(static candidate => candidate.AsMenuItem())
                .ToArray();
            var popupRoots = rootItems
                .Select(static item => TryRead(() => item.Parent))
                .Where(static parent => parent is not null)
                .Select(static parent => GetAutomationElementIdentity(parent!))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (rootItems.Length == 0 || popupRoots.Length != 1)
            {
                Keyboard.Type(VirtualKeyShort.ESCAPE);
                throw new InvalidOperationException(
                    $"Context-menu owner '{TryRead(() => owner.AutomationId)}' opened an ambiguous popup.");
            }

            try
            {
                FlaUiMenuControl.InvokePath(
                    () => rootItems,
                    exactPath,
                    budget,
                    rootIsPopup: true);
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                Keyboard.Type(VirtualKeyShort.ESCAPE);
                throw;
            }
        }

        private static AutomationElement[] FindVisibleMenuItems(AutomationElement owner)
        {
            var processId = TryRead(() => owner.FrameworkAutomationElement.ProcessId.ValueOrDefault);
            var desktop = TryRead(() => owner.Automation.GetDesktop());
            if (processId <= 0 || desktop is null)
            {
                return [];
            }

            var roots = TryRead(() => desktop.FindAllChildren(factory => factory.ByProcessId(processId))) ?? [];
            return roots
                .SelectMany(static root =>
                    (TryRead(() => root.FindAllDescendants()) ?? []).Prepend(root))
                .Where(static candidate => candidate.ControlType == ControlType.MenuItem)
                .Where(static candidate =>
                    TryRead(() => candidate.IsAvailable)
                    && TryRead(() => candidate.BoundingRectangle) is { Width: > 0, Height: > 0 })
                .DistinctBy(GetAutomationElementIdentity)
                .ToArray();
        }

        private static bool HasCaptionedPopupAncestor(
            AutomationElement candidate,
            HashSet<string> popupItemIdentities)
        {
            for (var parent = TryRead(() => candidate.Parent);
                 parent is not null
                 && parent.ControlType == ControlType.MenuItem
                 && popupItemIdentities.Contains(GetAutomationElementIdentity(parent));
                 parent = TryRead(() => parent.Parent))
            {
                if (!string.IsNullOrWhiteSpace(TryRead(() => parent.Name)))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class FlaUiMenuControl : FlaUiControlBase<Menu>, IMenuControl
    {
        public FlaUiMenuControl(Menu inner) : base(inner)
        {
        }

        public IReadOnlyList<IMenuItemControl> Items => Inner.Items
            .Where(IsVisible).Select(static item => (IMenuItemControl)new ObservedMenuItem(item)).ToArray();

        public void Dismiss()
        {
            if (TryRead(() => Inner.IsAvailable) && !TryRead(() => Inner.IsOffscreen)
                && TryRead(() => Inner.BoundingRectangle) is { Width: > 0, Height: > 0 })
                Keyboard.Type(VirtualKeyShort.ESCAPE);
        }

        private sealed class ObservedMenuItem(MenuItem item) : IMenuItemControl
        {
            public string AutomationId => TryRead(() => item.AutomationId) ?? string.Empty;
            public string Name => ReadVisibleCaption(item);
            public bool IsEnabled => TryRead(() => item.IsEnabled);
            public void Invoke(int timeoutMs) => InvokeLeaf(item, TimeSpan.FromMilliseconds(timeoutMs), waitForPopupClose: true);
        }

        public void InvokeItem(IReadOnlyList<string> path, int timeoutMs)
        {
            using var preparation = EnterPointerPreparation();
            var exactPath = MenuPathValue.Normalize(path);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "menu");
            UiWait.Until(
                () => TryRead(() => Inner.IsEnabled),
                static enabled => enabled,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu '{AutomationId}' did not become enabled.");
            InvokePath(
                () => Inner.Items.ToArray(),
                exactPath,
                budget,
                rootIsPopup: false);
        }

        internal static void InvokePath(
            Func<MenuItem[]> rootItems,
            IReadOnlyList<string> exactPath,
            UiOperationTimeoutBudget budget,
            bool rootIsPopup)
        {
            Func<MenuItem[]> currentItems = rootItems;
            var openedItems = new List<MenuItem>();
            try
            {
                for (var index = 0; index < exactPath.Count; index++)
                {
                    var item = FindUniqueItem(currentItems, exactPath[index], budget.Remaining);
                    if (index == exactPath.Count - 1)
                    {
                        InvokeLeaf(item, budget.Remaining, rootIsPopup || index > 0);
                        return;
                    }

                    if (!item.IsEnabled)
                    {
                        throw new InvalidOperationException($"Menu item '{exactPath[index]}' is disabled.");
                    }

                    var childItems = ExpandAndReadChildItems(item, budget.Remaining);
                    openedItems.Add(item);
                    currentItems = () => childItems;
                }
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                CloseOpenedItems(openedItems);
                throw;
            }
        }

        private static void CloseOpenedItems(List<MenuItem> openedItems)
        {
            for (var index = openedItems.Count - 1; index >= 0; index--)
            {
                var pattern = TryRead(() => openedItems[index].Patterns.ExpandCollapse.PatternOrDefault);
                if (pattern is not null)
                {
                    if (TryRead(() => pattern.ExpandCollapseState.Value) != ExpandCollapseState.Collapsed)
                    {
                        pattern.Collapse();
                    }

                    continue;
                }

                Keyboard.Type(VirtualKeyShort.ESCAPE);
            }
        }

        private static MenuItem FindUniqueItem(
            Func<MenuItem[]> itemSource,
            string caption,
            TimeSpan timeout)
        {
            var matches = UiWait.Until(
                () => itemSource()
                    .Where(item => string.Equals(
                        ReadVisibleCaption(item),
                        caption,
                        StringComparison.Ordinal))
                    .ToArray(),
                static candidates => candidates.Length > 0,
                new UiWaitOptions
                {
                    Timeout = timeout,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu item '{caption}' did not become available.");
            return matches.Length == 1
                ? matches[0]
                : throw new InvalidOperationException(
                    $"Menu item caption '{caption}' is ambiguous among siblings ({matches.Length} matches).");
        }

        private static void InvokeLeaf(MenuItem item, TimeSpan timeout, bool waitForPopupClose)
        {
            if (!item.IsEnabled)
            {
                throw new InvalidOperationException($"Menu item '{item.Text}' is disabled.");
            }

            if (HasSubmenu(item))
            {
                throw new InvalidOperationException($"Menu item '{item.Text}' is not a leaf item.");
            }

            InvokeNativeItem(item);
            if (waitForPopupClose)
            {
                WaitForPopupClose(item, timeout);
            }
        }

        internal static void InvokeNativeItem(MenuItem item)
        {
            if (item.Patterns.Invoke.IsSupported)
            {
                item.Invoke();
            }
            else
            {
                DesktopPointer.ClickFallback(item, "menu item lacks Invoke");
            }
        }

        private static string ReadVisibleCaption(MenuItem item)
        {
            var descendantCaption = (TryRead(() => item.FindAllDescendants()) ?? [])
                .Where(static candidate => candidate.ControlType == ControlType.Text)
                .Select(static candidate => TryRead(() => candidate.Name))
                .FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text));
            return !string.IsNullOrWhiteSpace(descendantCaption)
                ? descendantCaption.Trim()
                : (TryRead(() => item.Text) ?? string.Empty).Trim();
        }

        internal static bool HasSubmenu(MenuItem item)
        {
            var pattern = item.Patterns.ExpandCollapse.PatternOrDefault;
            return pattern is not null
                && pattern.ExpandCollapseState.Value != ExpandCollapseState.LeafNode;
        }

        internal static MenuItem[] ExpandAndReadChildItems(MenuItem item, TimeSpan timeout)
        {
            var pattern = item.Patterns.ExpandCollapse.PatternOrDefault;
            if (pattern is not null && pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed)
            {
                pattern.Expand();
            }
            else if (pattern is null)
            {
                item.Focus();
                Keyboard.Type(VirtualKeyShort.RETURN);
            }

            return UiWait.Until(
                () => item.FindAllChildren(static condition => condition.ByControlType(ControlType.MenuItem))
                    .Select(static child => child.AsMenuItem())
                    .ToArray(),
                static children => children.Length > 0,
                new UiWaitOptions
                {
                    Timeout = timeout,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu item '{item.Text}' did not expose its submenu items.");
        }

        internal static void WaitUntilVisible(MenuItem item, TimeSpan timeout)
        {
            UiWait.Until(
                () => IsInteractable(item),
                static ready => ready,
                new UiWaitOptions
                {
                    Timeout = timeout,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu item '{item.Text}' did not become visible and enabled.");
        }

        internal static void WaitForPopupClose(MenuItem item, TimeSpan timeout)
        {
            UiWait.Until(
                () => !IsVisible(item),
                static closed => closed,
                new UiWaitOptions
                {
                    Timeout = timeout,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu item '{item.Text}' was invoked, but its menu did not close.");
        }

        internal static bool IsInteractable(MenuItem item)
        {
            return IsVisible(item) && TryRead(() => item.IsEnabled);
        }

        internal static bool IsInteractable(AutomationElement element)
        {
            return TryRead(() => element.IsAvailable)
                && TryRead(() => element.IsEnabled)
                && !TryRead(() => element.IsOffscreen)
                && TryRead(() => element.BoundingRectangle) is { Width: > 0, Height: > 0 };
        }

        internal static bool IsVisible(MenuItem item)
        {
            return TryRead(() => item.IsAvailable)
                && TryRead(() => item.BoundingRectangle) is { Width: > 0, Height: > 0 };
        }

    }

    private sealed class FlaUiMenuItemControl : IMenuItemControl
    {
        private readonly FlaUiPointerPreparation? _pointerPreparation = FlaUiPointerPreparation.Capture();
        private readonly Func<AutomationElement[]> _searchRoots;
        private readonly UiControlDefinition _definition;

        public FlaUiMenuItemControl(
            Func<AutomationElement[]> searchRoots,
            UiControlDefinition definition)
        {
            _searchRoots = searchRoots;
            _definition = definition;
        }

        public string AutomationId => _definition.LocatorKind == UiLocatorKind.AutomationId
            ? _definition.LocatorValue
            : _definition.PropertyName;

        public string Name => _definition.LocatorKind == UiLocatorKind.Name
            ? _definition.LocatorValue
            : _definition.PropertyName;

        public bool IsEnabled => FindVisibleMatches().FirstOrDefault()?.IsEnabled ?? false;

        public void Invoke(int timeoutMs)
        {
            using var preparation = FlaUiPointerPreparation.EnterCaptured(_pointerPreparation);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "menu-item");
            var item = UiWait.Until(
                FindVisibleMatches,
                static matches => matches.Length > 0,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Direct menu item with locator [{_definition.LocatorKind}:{_definition.LocatorValue}] " +
                "did not become addressable. Use the owning menu and an exact path for nested items.");
            if (item.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Menu item locator '{_definition.LocatorValue}' is ambiguous ({item.Length} visible matches).");
            }

            var target = item[0];
            if (!target.IsEnabled)
            {
                throw new InvalidOperationException($"Menu item '{target.Text}' is disabled.");
            }

            if (FlaUiMenuControl.HasSubmenu(target))
            {
                throw new InvalidOperationException($"Menu item '{target.Text}' is not a leaf item.");
            }

            FlaUiMenuControl.WaitUntilVisible(target, budget.Remaining);
            var waitForPopupClose = HasMenuItemAncestor(target);
            if (waitForPopupClose)
            {
                DesktopPointer.ClickFallback(target, "popup menu requires pointer activation");
            }
            else
            {
                FocusContainingWindow(target);
                TryFocus(target);
                Keyboard.Type(VirtualKeyShort.RETURN);
                Keyboard.Type(VirtualKeyShort.ESCAPE);
            }

            if (waitForPopupClose)
            {
                FlaUiMenuControl.WaitForPopupClose(target, budget.Remaining);
            }
        }

        private MenuItem[] FindVisibleMatches()
        {
            return _searchRoots()
                .SelectMany(static root =>
                    (TryRead(() => root.FindAllDescendants()) ?? []).Prepend(root))
                .Where(static candidate => candidate.ControlType == ControlType.MenuItem)
                .Where(static candidate => TryRead(() => candidate.IsAvailable))
                .Select(static candidate => candidate.AsMenuItem())
                .Where(FlaUiMenuControl.IsVisible)
                .Where(MatchesDefinition)
                .DistinctBy(GetVisibleIdentity)
                .ToArray();
        }

        private static string GetVisibleIdentity(MenuItem item)
        {
            return string.Join(
                '|',
                TryRead(() => item.FrameworkAutomationElement.ProcessId.ValueOrDefault),
                TryRead(() => item.AutomationId),
                TryRead(() => item.Name),
                TryRead(() => item.BoundingRectangle));
        }

        private bool MatchesDefinition(MenuItem item)
        {
            if (_definition.LocatorKind == UiLocatorKind.AutomationId
                && string.Equals(TryRead(() => item.AutomationId), _definition.LocatorValue, StringComparison.Ordinal))
            {
                return true;
            }

            return (_definition.LocatorKind == UiLocatorKind.Name || _definition.FallbackToName)
                && string.Equals(TryRead(() => item.Name), _definition.LocatorValue, StringComparison.Ordinal);
        }

        private static bool HasMenuItemAncestor(MenuItem item)
        {
            for (var current = TryRead(() => item.Parent); current is not null; current = TryRead(() => current.Parent))
            {
                if (current.ControlType == ControlType.MenuItem)
                {
                    return true;
                }
            }

            return false;
        }

        private static void FocusContainingWindow(AutomationElement item)
        {
            for (var current = TryRead(() => item.Parent); current is not null; current = TryRead(() => current.Parent))
            {
                if (current.ControlType != ControlType.Window)
                {
                    continue;
                }

                TryFocus(current);
                Thread.Sleep(50);
                return;
            }
        }

    }

    private sealed class FlaUiSpinnerControl : FlaUiControlBase<Spinner>, ISpinnerControl, ISpinnerValueOperationControl
    {
        public FlaUiSpinnerControl(Spinner inner) : base(inner)
        {
        }

        public double Value
        {
            get => TryRead(() => Inner.Value);
            set => SetValue(value, UiOperationTimeoutBudget.Start(UiOperationTimeoutBudget.EditorDefaultMilliseconds, "spinner"));
        }

        public void SetValue(double value, UiOperationTimeoutBudget budget)
        {
            using var preparation = EnterPointerPreparation();
            try
            {
                Inner.Value = value;
            }
            catch (ArgumentException) when (TryEnterValue(value, budget))
            {
                // Avalonia NumericUpDown can expose a RangeValue pattern that rejects
                // values accepted by its visible editor. Use that real editor as the
                // provider fallback and let the Page postcondition verify the result.
            }
        }

        private bool TryEnterValue(double value, UiOperationTimeoutBudget budget)
        {
            var input = TryRead(() => Inner.FindAllDescendants()
                .FirstOrDefault(static candidate => candidate.ControlType == ControlType.Edit)
                ?.AsTextBox());
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            if (input is not null && TryRead(() => input.IsEnabled))
            {
                input.EnterText(text);
                Keyboard.Type(VirtualKeyShort.RETURN);
                return true;
            }

            Inner.Focus();
            DesktopPointer.ClickFallback(Inner, "spinner editor requires pointer activation",
                new PointerClickOptions { Timeout = budget.Remaining });
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            Keyboard.Type(text);
            Keyboard.Type(VirtualKeyShort.RETURN);
            return true;
        }
    }

    private sealed class FlaUiTabControl : FlaUiControlBase<Tab>, ITabControl, IShellPaneTabActivation
    {
        public FlaUiTabControl(Tab inner) : base(inner)
        {
        }

        public IReadOnlyList<ITabItemControl> Items =>
            Inner.TabItems.Select(item => (ITabItemControl)new FlaUiTabItemControl(item)).ToArray();

        public void SelectTabItem(string itemText)
        {
            using var preparation = EnterPointerPreparation();
            var item = Inner.TabItems.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, itemText, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"Tab item '{itemText}' was not found.");
            new FlaUiTabItemControl(item).SelectTab();
        }

        public ShellPaneTabActivation? FindPaneActivation(Predicate<ITabItemControl> matches)
        {
            var panes = Inner.TabItems.Where(IsMatchingPane).ToArray();
            if (UniquePane(panes.Where(static item => !item.IsOffscreen)) is { } visible)
                return new ShellPaneTabActivation(true, budget => ClickPane(visible, budget));
            return UniquePane(panes) is { } hidden
                ? new ShellPaneTabActivation(false, budget => SelectHiddenPane(hidden, budget))
                : null;

            bool IsMatchingPane(TabItem item) => matches(new FlaUiTabItemControl(item)) && item.IsAvailable;

            static TabItem? UniquePane(IEnumerable<TabItem> candidates)
            {
                var matching = candidates.Take(2).ToArray();
                if (matching.Length > 1)
                    throw new InvalidOperationException("More than one shell pane tab matches the requested name.");
                return matching.SingleOrDefault();
            }

            void ClickPane(TabItem pane, UiOperationTimeoutBudget budget)
            {
                using var preparation = EnterPointerPreparation();
                // A visible docking tab can require real activation, not just SelectionItem.Select.
                DesktopPointer.ClickFallback(
                    () => UniquePane(Inner.TabItems.Where(item => IsMatchingPane(item) && !item.IsOffscreen))
                        ?? throw new InvalidOperationException("The shell pane tab is no longer visible."),
                    "shell pane activation", new PointerClickOptions
                    {
                        Timeout = budget.Remaining,
                        RejectInteractiveDescendantHit = true
                    },
                    initialTarget: pane);
            }

            void SelectHiddenPane(TabItem pane, UiOperationTimeoutBudget budget)
            {
                if (!IsMatchingPane(pane) || !pane.Patterns.SelectionItem.IsSupported)
                    throw new InvalidOperationException("The existing offscreen shell pane tab cannot be activated.");
                _ = budget.Remaining;
                pane.Patterns.SelectionItem.Pattern.Select();
            }
        }
    }

    private sealed class FlaUiTabItemControl : FlaUiControlBase<TabItem>, ITabItemControl, IReadableTextControl
    {
        public FlaUiTabItemControl(TabItem inner) : base(inner)
        {
        }

        public string Text => ReadAutomationElementVisibleText(Inner) ?? string.Empty;

        public bool IsSelected => TryRead(() => Inner.IsSelected) == true;

        public void SelectTab()
        {
            using var preparation = EnterPointerPreparation();
            if (IsSelected)
            {
                return;
            }

            if (Inner.Patterns.SelectionItem.IsSupported)
            {
                try
                {
                    Inner.Patterns.SelectionItem.Pattern.Select();
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    // Selection is idempotent; read its result before the provider fallback.
                }
            }

            if (!IsSelected)
            {
                DesktopPointer.ClickFallback(Inner, "tab SelectionItem did not select");
                if (!IsSelected)
                {
                    throw new InvalidOperationException($"Tab '{Inner.AutomationId}' did not become selected.");
                }
            }
        }
    }

    private sealed class FlaUiTreeControl : FlaUiControlBase<Tree>, ITreeControl
    {
        public FlaUiTreeControl(Tree inner) : base(inner)
        {
        }

        public IReadOnlyList<ITreeItemControl> Items =>
            Inner.Items.Select(item => (ITreeItemControl)new FlaUiTreeItemControl(item)).ToArray();

        public ITreeItemControl? SelectedTreeItem
        {
            get
            {
                var selected = TryRead(() => Inner.SelectedTreeItem);
                return selected is null ? null : new FlaUiTreeItemControl(selected);
            }
        }
    }

    private sealed class FlaUiTreeItemControl : FlaUiControlBase<TreeItem>, ITreeItemControl, IReadableTextControl
    {
        private bool _selectedByInteraction;

        public FlaUiTreeItemControl(TreeItem inner) : base(inner)
        {
        }

        public bool IsSelected
        {
            get
            {
                if (_selectedByInteraction)
                {
                    return true;
                }

                if (TryRead(() => Inner.IsSelected) == true)
                {
                    return true;
                }

                try
                {
                    return Inner.Patterns.SelectionItem.IsSupported
                        && Inner.Patterns.SelectionItem.Pattern.IsSelected.Value;
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    return false;
                }
            }
            set
            {
                if (value)
                {
                    SelectNode();
                    return;
                }

                _selectedByInteraction = false;

                try
                {
                    Inner.IsSelected = false;
                }
                catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
                {
                    // Tree nodes without selection support cannot be force-unselected.
                }
            }
        }

        public string Text => TryRead(() => Inner.Text) ?? ReadAutomationElementVisibleText(Inner) ?? string.Empty;

        public IReadOnlyList<ITreeItemControl> Items =>
            Inner.Items.Select(item => (ITreeItemControl)new FlaUiTreeItemControl(item)).ToArray();

        public void Expand()
        {
            try
            {
                Inner.Expand();
            }
            catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
            {
                // Ignore expansion failures for leaf nodes.
            }
        }

        public void SelectNode()
        {
            using var preparation = EnterPointerPreparation();
            if (TrySelectTreeItem(Inner))
            {
                _selectedByInteraction = true;
                return;
            }

            var normalizedTargetText = NormalizeLookupText(ReadAutomationElementText(Inner));
            foreach (var candidate in GetFallbackSelectionCandidates(normalizedTargetText))
            {
                if (TryActivateTreeSelectionCandidate(candidate))
                {
                    _selectedByInteraction = true;
                    return;
                }
            }
        }

        private IEnumerable<AutomationElement> GetFallbackSelectionCandidates(string normalizedTargetText)
        {
            return Inner.FindAllDescendants()
                .Where(candidate => candidate is not null && IsTreeSelectionCandidate(candidate))
                .OrderBy(candidate => GetTreeSelectionCandidatePriority(candidate, normalizedTargetText));
        }
    }


    private static string? ReadObjectText(object? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.GetType().GetProperty("Text")?.GetValue(value)?.ToString();
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var content = value.GetType().GetProperty("Content")?.GetValue(value)?.ToString();
        if (!string.IsNullOrWhiteSpace(content))
        {
            return content;
        }

        var display = value.ToString();
        return IsUsefulAutomationText(display) ? display : null;
    }

    private static AutomationElement[] FindAutomationDescendants(AutomationElement element)
    {
        return TryRead(() => element.FindAllDescendants()) ?? Array.Empty<AutomationElement>();
    }

    private static AutomationElement? ResolveGridEditorPart(
        AutomationElement searchRoot,
        AutomationElement cell,
        AutomationElement? gridRoot,
        GridRelativeLocator? locator,
        Func<GridRelativeLocator, InvalidOperationException> ambiguityFactory,
        bool includeOffscreen = false)
    {
        if (locator is null)
        {
            return null;
        }

        AutomationElement[] FindMatchingDescendants(AutomationElement root)
        {
            var condition = locator.LocatorKind switch
            {
                UiLocatorKind.AutomationId => root.Automation.ConditionFactory.ByAutomationId(locator.LocatorValue),
                UiLocatorKind.Name => root.Automation.ConditionFactory.ByName(locator.LocatorValue),
                _ => throw new InvalidOperationException($"Unsupported grid part locator '{locator.LocatorKind}'.")
            };
            return TryRead(() => root.FindAllDescendants(condition)) ?? [];
        }

        bool Matches(AutomationElement candidate) =>
            (locator.LocatorKind switch
            {
                UiLocatorKind.AutomationId => string.Equals(
                    TryRead(() => candidate.AutomationId),
                    locator.LocatorValue,
                    StringComparison.Ordinal),
                UiLocatorKind.Name => string.Equals(
                    TryRead(() => candidate.Name),
                    locator.LocatorValue,
                    StringComparison.Ordinal),
                _ => false
            })
            && TryRead(() => candidate.IsAvailable)
            && (includeOffscreen || locator.Scope == GridRelativeLocatorScope.DetachedPopup
                || !TryRead(() => candidate.IsOffscreen));

        if (locator.Scope == GridRelativeLocatorScope.EditorRoot)
        {
            var editorMatches = new[] { cell }
                .Concat(FindMatchingDescendants(cell))
                .Where(Matches)
                .Take(2)
                .ToArray();
            if (editorMatches.Length == 0 && gridRoot is not null)
            {
                var cellBounds = TryRead(() => cell.BoundingRectangle);
                editorMatches = FindMatchingDescendants(gridRoot)
                    .Where(Matches)
                    .Where(candidate =>
                    {
                        var candidateBounds = TryRead(() => candidate.BoundingRectangle);
                        return candidateBounds.Width > 0
                            && candidateBounds.Height > 0
                            && System.Drawing.Rectangle.Intersect(cellBounds, candidateBounds) is { Width: > 0, Height: > 0 };
                    })
                    .Take(2)
                    .ToArray();
            }

            if (editorMatches.Length > 1)
            {
                throw ambiguityFactory(locator);
            }

            return editorMatches.SingleOrDefault();
        }

        if (locator.Scope == GridRelativeLocatorScope.Row)
        {
            AutomationElement? rowRoot = null;
            for (var current = cell; current is not null; current = TryRead(() => current.Parent))
            {
                if (TryRead(() => current.ControlType) == ControlType.DataItem)
                {
                    rowRoot = current;
                    break;
                }
            }

            if (rowRoot is null)
            {
                return null;
            }

            var rowMatches = new[] { rowRoot }
                .Concat(FindMatchingDescendants(rowRoot))
                .Where(Matches)
                .Take(2)
                .ToArray();
            if (rowMatches.Length > 1)
            {
                throw ambiguityFactory(locator);
            }

            return rowMatches.SingleOrDefault();
        }

        if (locator.Scope == GridRelativeLocatorScope.DetachedPopup)
        {
            var cellMatches = new[] { cell }
                .Concat(FindGridEditorPartDescendants(cell, locator))
                .Where(Matches)
                .Where(HasUsableGridPopupSurface)
                .Take(2)
                .ToArray();
            if (cellMatches.Length > 1)
            {
                throw ambiguityFactory(locator);
            }

            if (cellMatches.Length == 1)
            {
                return cellMatches[0];
            }
        }

        IEnumerable<AutomationElement> candidates = locator.Scope switch
        {
            GridRelativeLocatorScope.Cell =>
                new[] { cell }.Concat(FindMatchingDescendants(cell)),
            GridRelativeLocatorScope.GridRoot when gridRoot is not null =>
                new[] { gridRoot }.Concat(FindMatchingDescendants(gridRoot)),
            GridRelativeLocatorScope.DetachedPopup => FindProcessElements(searchRoot, locator),
            _ => Array.Empty<AutomationElement>()
        };
        var matches = candidates
            .Where(Matches)
            .ToArray();
        if (locator.Scope == GridRelativeLocatorScope.DetachedPopup
            && matches.Length > 1)
        {
            var usableMatches = matches
                .Where(HasUsableGridPopupSurface)
                .ToArray();
            if (usableMatches.Length > 0)
            {
                matches = usableMatches;
            }

            var anchorBounds = TryRead(() => cell.BoundingRectangle);
            var ranked = matches
                .Select(candidate => new
                {
                    Element = candidate,
                    Distance = GetGridPopupAnchorDistance(
                        anchorBounds,
                        TryRead(() => candidate.BoundingRectangle))
                })
                .OrderBy(static candidate => candidate.Distance)
                .Take(2)
                .ToArray();
            if (ranked.Length > 0
                && (ranked.Length == 1 || ranked[0].Distance < ranked[1].Distance))
            {
                return ranked[0].Element;
            }
        }

        if (matches.Length > 1)
        {
            throw ambiguityFactory(locator);
        }

        return matches.SingleOrDefault();
    }

    private static AutomationElement[] FindGridEditorPartDescendants(
        AutomationElement root,
        GridRelativeLocator locator)
    {
        const int maximumDepth = 12;
        var matches = new List<AutomationElement>(2);
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        pending.Enqueue((root, 0));
        while (pending.Count > 0 && matches.Count < 2)
        {
            var current = pending.Dequeue();
            if (current.Depth >= maximumDepth)
            {
                continue;
            }

            var children = TryRead(current.Element.FindAllChildren)
                ?? Array.Empty<AutomationElement>();
            foreach (var child in children)
            {
                if (GridEditorPartMatches(child, locator))
                {
                    matches.Add(child);
                    if (matches.Count == 2)
                    {
                        break;
                    }
                }

                pending.Enqueue((child, current.Depth + 1));
            }
        }

        return matches.ToArray();
    }

    private static AutomationElement[] FindProcessElements(
        AutomationElement searchRoot,
        GridRelativeLocator locator)
    {
        var processId = TryRead(() => searchRoot.FrameworkAutomationElement.ProcessId.ValueOrDefault);
        var desktop = TryRead(() => searchRoot.Automation.GetDesktop());
        if (processId <= 0 || desktop is null)
        {
            return Array.Empty<AutomationElement>();
        }

        var roots = TryRead(() => desktop.FindAllChildren(factory => factory.ByProcessId(processId)))
            ?? Array.Empty<AutomationElement>();
        var searchWindowHandle = FindNativeWindowHandle(searchRoot);
        var orderedRoots = roots
            .OrderBy(root => FindNativeWindowHandle(root) == searchWindowHandle ? 1 : 0)
            .ToArray();
        foreach (var rootGroup in orderedRoots.GroupBy(root =>
                     FindNativeWindowHandle(root) == searchWindowHandle))
        {
            var matches = new List<AutomationElement>();
            foreach (var root in rootGroup)
            {
                if (root is null || !TryRead(() => root.IsAvailable))
                {
                    continue;
                }

                if (GridEditorPartMatches(root, locator))
                {
                    matches.Add(root);
                }

                var rootMatches = locator.LocatorKind switch
                {
                    UiLocatorKind.AutomationId => TryRead(() => root.FindAllDescendants(
                        factory => factory.ByAutomationId(locator.LocatorValue))),
                    UiLocatorKind.Name => TryRead(() => root.FindAllDescendants(
                        factory => factory.ByName(locator.LocatorValue))),
                    _ => Array.Empty<AutomationElement>()
                };
                if (rootMatches is { Length: > 0 })
                {
                    matches.AddRange(rootMatches);
                }
            }

            if (matches.Count > 0)
            {
                return matches.ToArray();
            }
        }

        return Array.Empty<AutomationElement>();
    }

    private static bool GridEditorPartMatches(
        AutomationElement candidate,
        GridRelativeLocator locator)
    {
        return locator.LocatorKind switch
        {
            UiLocatorKind.AutomationId => string.Equals(
                TryRead(() => candidate.AutomationId),
                locator.LocatorValue,
                StringComparison.Ordinal),
            UiLocatorKind.Name => string.Equals(
                TryRead(() => candidate.Name),
                locator.LocatorValue,
                StringComparison.Ordinal),
            _ => false
        };
    }

    private static bool HasUsableGridPopupSurface(AutomationElement candidate)
    {
        var bounds = TryRead(() => candidate.BoundingRectangle);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        return !TryRead(() => candidate.IsOffscreen)
            || FindAutomationDescendants(candidate).Any(descendant =>
            {
                var descendantBounds = TryRead(() => descendant.BoundingRectangle);
                return descendantBounds.Width > 0
                    && descendantBounds.Height > 0
                    && !TryRead(() => descendant.IsOffscreen);
            });
    }

    private static long GetGridPopupAnchorDistance(
        System.Drawing.Rectangle anchor,
        System.Drawing.Rectangle popup)
    {
        if (anchor.Width <= 0 || anchor.Height <= 0 || popup.Width <= 0 || popup.Height <= 0)
        {
            return long.MaxValue;
        }

        var horizontalGap = popup.Right < anchor.Left
            ? anchor.Left - popup.Right
            : anchor.Right < popup.Left
                ? popup.Left - anchor.Right
                : 0;
        var verticalGap = popup.Bottom < anchor.Top
            ? anchor.Top - popup.Bottom
            : anchor.Bottom < popup.Top
                ? popup.Top - anchor.Bottom
                : 0;
        return ((long)horizontalGap * horizontalGap) + ((long)verticalGap * verticalGap);
    }

    private static IEnumerable<AutomationElement> EnumerateProcessElements(AutomationElement searchRoot)
    {
        var processId = TryRead(() => searchRoot.FrameworkAutomationElement.ProcessId.ValueOrDefault);
        var desktop = TryRead(() => searchRoot.Automation.GetDesktop());
        if (processId <= 0 || desktop is null)
        {
            return Array.Empty<AutomationElement>();
        }

        var roots = TryRead(() => desktop.FindAllChildren(factory => factory.ByProcessId(processId)))
            ?? Array.Empty<AutomationElement>();
        return roots.SelectMany(root => new[] { root }.Concat(FindAutomationDescendants(root)));
    }

    private static bool IsVisualGridRow(AutomationElement candidate, string rowPrefix)
    {
        var automationId = TryRead(() => candidate.AutomationId);
        return automationId?.StartsWith(rowPrefix, StringComparison.Ordinal) == true
            && !automationId.Contains("_Cell", StringComparison.Ordinal)
            && ParseVisualGridIndex(automationId, "_Row") != int.MaxValue;
    }

    private static bool IsVisualGridCell(AutomationElement candidate, string cellPrefix)
    {
        var automationId = TryRead(() => candidate.AutomationId);
        return automationId?.StartsWith(cellPrefix, StringComparison.Ordinal) == true
            && HasExactVisualGridIndexSuffix(automationId, "_Cell");
    }

    private static bool HasExactVisualGridIndexSuffix(string? automationId, string marker)
    {
        if (string.IsNullOrWhiteSpace(automationId))
        {
            return false;
        }

        var markerIndex = automationId.LastIndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return false;
        }

        var digitStart = markerIndex + marker.Length;
        var digitEnd = digitStart;
        while (digitEnd < automationId.Length && char.IsDigit(automationId[digitEnd]))
        {
            digitEnd++;
        }

        return digitEnd > digitStart && digitEnd == automationId.Length;
    }

    private static int ParseVisualGridIndex(string? automationId, string marker)
    {
        if (string.IsNullOrWhiteSpace(automationId))
        {
            return int.MaxValue;
        }

        var markerIndex = automationId.LastIndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return int.MaxValue;
        }

        var digitStart = markerIndex + marker.Length;
        var digitEnd = digitStart;
        while (digitEnd < automationId.Length && char.IsDigit(automationId[digitEnd]))
        {
            digitEnd++;
        }

        if (digitEnd == digitStart)
        {
            return int.MaxValue;
        }

        var digits = automationId[digitStart..digitEnd];
        return int.TryParse(digits, System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index
            : int.MaxValue;
    }

    private static string? ReadVisualGridCellText(AutomationElement element)
    {
        return ReadGridCellText(element);
    }

    private static string? ReadAutomationElementText(AutomationElement element)
    {
        if (element is null)
        {
            return null;
        }

        var name = TryRead(() => element.Name);
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        try
        {
            if (element.Patterns.Value.IsSupported)
            {
                var value = element.Patterns.Value.Pattern.Value;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
            // Ignore pattern access errors and continue with fallbacks.
        }

        var descendants = FindAutomationDescendants(element);
        var textChild = descendants
            .FirstOrDefault(candidate => candidate.ControlType == ControlType.Text);
        if (textChild is not null)
        {
            var textChildName = TryRead(() => textChild.Name);
            if (IsUsefulAutomationText(textChildName))
            {
                return textChildName;
            }
        }

        var namedDescendant = descendants
            .Select(static candidate => TryRead(() => candidate.Name))
            .FirstOrDefault(IsUsefulAutomationText);
        if (!string.IsNullOrWhiteSpace(namedDescendant))
        {
            return namedDescendant;
        }

        var automationId = TryRead(() => element.AutomationId);
        return string.IsNullOrWhiteSpace(automationId) ? name : automationId;
    }

    private static string? ReadAutomationElementVisibleText(AutomationElement element)
    {
        return ReadAutomationElementVisibleText(element, preferValue: false, skipButtonDescendants: false);
    }

    private static string? ReadGridCellText(AutomationElement element, bool preserveEmpty = false)
    {
        return ReadAutomationElementVisibleText(element, preferValue: true, skipButtonDescendants: true,
            preserveEmpty: preserveEmpty);
    }

    private static string? ReadAutomationElementVisibleText(
        AutomationElement element,
        bool preferValue,
        bool skipButtonDescendants,
        bool preserveEmpty = false)
    {
        if (element is null)
        {
            return null;
        }

        // Empty text on a text surface is evidence, unlike an unnamed container or a failed read.
        var name = ReadName(element);
        var value = ReadValue(element);
        if (SelectPrimaryAutomationText(name, value, preferValue, preserveEmpty) is { } primaryText)
        {
            return primaryText;
        }

        var descendants = preserveEmpty
            ? TryRead(() => element.FindAllDescendants())
            : FindAutomationDescendants(element);
        if (descendants is null) return null;
        var observedEmpty = false;
        var textChildName = descendants
            .Where(candidate => TryRead(() => candidate.ControlType) == ControlType.Text)
            .Select(candidate =>
            {
                var text = ReadName(candidate);
                observedEmpty |= preserveEmpty && text == string.Empty;
                return text;
            })
            .FirstOrDefault(IsUsefulAutomationText);
        if (textChildName is not null)
        {
            return textChildName;
        }

        foreach (var candidate in descendants)
        {
            if (skipButtonDescendants
                && TryRead(() => candidate.ControlType) == ControlType.Button)
            {
                continue;
            }

            if (preferValue)
            {
                value = ReadValue(candidate);
                observedEmpty |= preserveEmpty && value == string.Empty;
                if (IsUsefulAutomationText(value))
                {
                    return value;
                }
            }

            var candidateName = TryRead(() => candidate.Name);
            if (IsUsefulAutomationText(candidateName))
            {
                return candidateName;
            }
        }

        if (preferValue && IsUsefulAutomationText(name)) return name;
        return observedEmpty || preserveEmpty && name == string.Empty && TryRead(() => element.ControlType) == ControlType.Text
            ? string.Empty : null;

        string? ReadName(AutomationElement candidate) => preserveEmpty
            ? TryRead(() => candidate.Properties.Name.TryGetValue(out var text) ? text : null)
            : TryRead(() => candidate.Name);

        string? ReadValue(AutomationElement candidate) => preserveEmpty
            ? TryRead(() => candidate.Patterns.Value.PatternOrDefault is { } pattern
                && pattern.Value.TryGetValue(out var text) ? text : null)
            : TryRead(() => candidate.Patterns.Value.PatternOrDefault?.Value.Value);
    }

    internal static string? SelectPrimaryAutomationText(string? name, string? value, bool preferValue, bool preserveEmpty)
    {
        if (!preferValue && IsUsefulAutomationText(name)) return name;
        return IsUsefulAutomationText(value) || (preserveEmpty && value == string.Empty) ? value : null;
    }

    internal static bool IsUsefulAutomationText(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && !LooksLikeFrameworkControlTypeName(value)
            && !string.Equals(value, "TextBlock", StringComparison.Ordinal)
            && !string.Equals(value, "ContentPresenter", StringComparison.Ordinal);
    }

    private static bool LooksLikeFrameworkControlTypeName(string value)
    {
        return value.StartsWith("Avalonia.Controls.", StringComparison.Ordinal)
            || value.StartsWith("System.Windows.Controls.", StringComparison.Ordinal)
            || value.StartsWith("Microsoft.UI.Xaml.Controls.", StringComparison.Ordinal)
            || value.StartsWith("Windows.UI.Xaml.Controls.", StringComparison.Ordinal)
            || value.StartsWith("FlaUI.Core.AutomationElements.", StringComparison.Ordinal);
    }

    private static bool TrySelectTreeItem(TreeItem treeItem)
    {
        try
        {
            if (treeItem.Patterns.SelectionItem.IsSupported)
            {
                treeItem.Patterns.SelectionItem.Pattern.Select();
                return true;
            }
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
        }

        if (TrySendSpaceToFocusedTreeItem(treeItem))
        {
            return true;
        }

        try
        {
            treeItem.Select();
            return true;
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
        }

        return false;
    }

    private static bool TrySendSpaceToFocusedTreeItem(TreeItem treeItem)
    {
        try
        {
            treeItem.Focus();
            if (TryRead(() => treeItem.Properties.HasKeyboardFocus.Value) != true)
            {
                return false;
            }

            var windowHandle = FindNativeWindowHandle(treeItem);
            if (windowHandle == IntPtr.Zero)
            {
                return false;
            }

            SendMessage(
                windowHandle,
                WindowMessageKeyDown,
                new IntPtr(VirtualKeySpace),
                new IntPtr(SpaceKeyDownData));
            SendMessage(
                windowHandle,
                WindowMessageKeyUp,
                new IntPtr(VirtualKeySpace),
                new IntPtr(SpaceKeyUpData));
            return true;
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
        }

        return false;
    }

    private static bool TrySendDoubleClickToContainingWindow(
        AutomationElement element,
        bool useBoundsCenter = false)
    {
        var bounds = element.BoundingRectangle;
        System.Drawing.Point screenPoint;
        if (useBoundsCenter)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return false;
            }

            screenPoint = new System.Drawing.Point(
                bounds.Left + bounds.Width / 2,
                bounds.Top + bounds.Height / 2);
        }
        else if (!element.TryGetClickablePoint(out screenPoint))
        {
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return false;
            }

            screenPoint = new System.Drawing.Point(
                bounds.Left + bounds.Width / 2,
                bounds.Top + bounds.Height / 2);
        }

        var windowHandle = FindNativeWindowHandle(element);
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        var clientPoint = new NativePoint(screenPoint.X, screenPoint.Y);
        if (!ScreenToClient(windowHandle, ref clientPoint))
        {
            return false;
        }

        var packedPoint = new IntPtr(
            (clientPoint.X & 0xFFFF) | ((clientPoint.Y & 0xFFFF) << 16));
        SendMessage(
            windowHandle,
            WindowMessageLeftButtonDown,
            new IntPtr(MouseKeyLeftButton),
            packedPoint);
        SendMessage(windowHandle, WindowMessageLeftButtonUp, IntPtr.Zero, packedPoint);
        Thread.Sleep(50);
        SendMessage(
            windowHandle,
            WindowMessageLeftButtonDown,
            new IntPtr(MouseKeyLeftButton),
            packedPoint);
        SendMessage(windowHandle, WindowMessageLeftButtonUp, IntPtr.Zero, packedPoint);
        return true;
    }

    private static IntPtr FindNativeWindowHandle(AutomationElement element)
    {
        AutomationElement? current = element;
        while (current is not null)
        {
            var windowHandle = TryRead(
                () => current.FrameworkAutomationElement.NativeWindowHandle.ValueOrDefault);
            if (windowHandle != IntPtr.Zero)
            {
                return windowHandle;
            }

            current = TryRead(() => current.Parent);
        }

        return IntPtr.Zero;
    }

    private static bool TryActivateTreeSelectionCandidate(AutomationElement candidate)
    {
        return TrySelectTreeSelectionCandidate(candidate)
            || TryInvokeTreeSelectionCandidate(candidate)
            || TryClickTreeSelectionCandidate(candidate);
    }

    private static bool TryClickTreeSelectionCandidate(AutomationElement candidate)
    {
        try
        {
            DesktopPointer.ClickFallback(candidate, "tree selection requires pointer activation");
            return true;
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
        }

        return false;
    }

    private static bool TryInvokeTreeSelectionCandidate(AutomationElement candidate)
    {
        if (candidate.Patterns.Invoke.IsSupported)
        {
            // An ambiguous Invoke failure must not trigger a second, physical activation.
            candidate.Patterns.Invoke.Pattern.Invoke();
            return true;
        }

        return false;
    }

    private static bool TrySelectTreeSelectionCandidate(AutomationElement candidate)
    {
        try
        {
            if (candidate.Patterns.SelectionItem.IsSupported)
            {
                candidate.Patterns.SelectionItem.Pattern.Select();
                return candidate.Patterns.SelectionItem.Pattern.IsSelected.Value;
            }
        }
        catch (Exception pointerFallbackException) when (!DesktopPointer.IsTerminalFailure(pointerFallbackException))
        {
        }

        return false;
    }

    private static bool IsTreeSelectionCandidate(AutomationElement candidate)
    {
        return candidate.ControlType == ControlType.Text
            || candidate.ControlType == ControlType.Button
            || candidate.ControlType == ControlType.Custom
            || candidate.ControlType == ControlType.Pane
            || candidate.ControlType == ControlType.Group
            || candidate.ControlType == ControlType.TreeItem
            || candidate.ControlType == ControlType.ListItem;
    }

    private static int GetTreeSelectionCandidatePriority(AutomationElement candidate, string normalizedTargetText)
    {
        var candidateText = NormalizeLookupText(ReadAutomationElementText(candidate));
        if (!string.IsNullOrWhiteSpace(normalizedTargetText)
            && string.Equals(candidateText, normalizedTargetText, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return candidate.ControlType switch
        {
            ControlType.Text => 1,
            ControlType.Button => 2,
            ControlType.Custom => 3,
            ControlType.Pane => 4,
            ControlType.Group => 5,
            ControlType.TreeItem => 6,
            ControlType.ListItem => 7,
            _ => int.MaxValue
        };
    }

    private static string NormalizeLookupText(string? value)
    {
        return value?.Trim() ?? string.Empty;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(
        IntPtr windowHandle,
        uint message,
        IntPtr wordParameter,
        IntPtr longParameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr windowHandle, ref NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }
}
