using System.Collections;
using System.Text;
using System.Runtime.CompilerServices;
using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation.GridAutomation;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel.Conditions;
using AppAutomation.Avalonia.Headless.Session;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaControl = Avalonia.Controls.Control;
using AvaloniaListBox = Avalonia.Controls.ListBox;
using AvaloniaTemplatedControl = Avalonia.Controls.Primitives.TemplatedControl;
using AvaloniaWindow = Avalonia.Controls.Window;

namespace AppAutomation.Avalonia.Headless.Automation;

public sealed partial class HeadlessControlResolver : IUiControlResolver, IUiArtifactCollector, IUiClipboardRuntime, INotificationRuntimeResolver, IComboBoxFilterDisplayValueReader
{
    private readonly ConditionalWeakTable<AvaloniaControl, DisplaySourceIdentity> _displaySourceIds = new();
    private sealed record DisplaySourceIdentity(string Value);
    private readonly Window _window;
    private readonly ConditionFactory _conditionFactory;
    private readonly string _screenshotDirectory;
    private readonly bool _supportsRenderedFrames;

    public HeadlessControlResolver(AvaloniaWindow window)
        : this(window, null)
    {
    }

    public HeadlessControlResolver(AvaloniaWindow window, HeadlessScreenshotOptions? screenshotOptions)
    {
        _window = new Window(window ?? throw new ArgumentNullException(nameof(window)));
        _conditionFactory = new ConditionFactory();
        _supportsRenderedFrames = HeadlessScreenshotCapture.IsRenderingBackendAvailable(window);
        var root = screenshotOptions?.ArtifactDirectory
            ?? new HeadlessScreenshotOptions().ArtifactDirectory;
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _screenshotDirectory = Path.GetFullPath(root);
        if (!string.Equals(
                Path.GetPathRoot(_screenshotDirectory),
                Path.GetPathRoot(AppContext.BaseDirectory),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The headless failure artifact directory must be on the same filesystem root as AppContext.BaseDirectory.",
                nameof(screenshotOptions));
        }
    }

    public UiRuntimeCapabilities Capabilities => new(
        AdapterId: "avalonia-headless",
        SupportsGridCellAccess: true,
        SupportsCalendarRangeSelection: false,
        SupportsTreeNodeExpansionState: false,
        SupportsRawNativeHandles: false,
        SupportsScreenshots: _supportsRenderedFrames && HeadlessScreenshotCapture.IsWindowVisible(_window.Native))
    {
        SupportsClipboardText = true
    };

    public string? ReadDisplayedValue(UiControlDefinition definition) => ReadDisplayedValueSnapshot(definition).Text;

    public string? ReadDisplayedValueSourceIdentity(UiControlDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return GetDisplaySourceIdentity(FindElement(definition).Control);
    }

    private string GetDisplaySourceIdentity(AvaloniaControl source) =>
        _displaySourceIds.GetValue(source, _ => new(Guid.NewGuid().ToString("N"))).Value;

    public UiDisplayedValueSnapshot ReadDisplayedValueSnapshot(UiControlDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var source = FindElement(definition).Control;
        return HeadlessRuntime.Dispatch(() =>
        {
            var identity = GetDisplaySourceIdentity(source);
            if (definition.ValueReadKind != UiValueReadKind.Display)
            {
                var selection = HeadlessMultiSelectSelection.ReadClosed(source);
                if (selection is null && definition.ValueReadKind == UiValueReadKind.ConfirmedFilterSelection)
                    throw new NotSupportedException($"Filter '{definition.LocatorValue}' does not expose its complete committed selection.");
                if (selection is not null || definition.ValueReadKind == UiValueReadKind.CommittedSelection)
                    return new UiDisplayedValueSnapshot(null, SourceIdentity: identity) { CommittedItems = selection };
            }
            string? placeholder = null;
            UiDisplayedValueSnapshot Snapshot(string? text) => new(text, placeholder, identity);
            if (!source.IsEffectivelyVisible)
            {
                return Snapshot(null);
            }

            if (source is global::Avalonia.Controls.TextBox
                or global::Avalonia.Controls.TextBlock
                or global::Avalonia.Controls.Label)
            {
                placeholder = (source as global::Avalonia.Controls.TextBox)?.PlaceholderText?.ToString();
                return Snapshot(ReadControlVisibleText(source) ?? string.Empty);
            }

            var descendants = ControlTree.EnumerateDescendants(source).ToArray();
            var inputs = descendants.OfType<global::Avalonia.Controls.TextBox>()
                .Where(input => input.IsEffectivelyVisible).Take(2).ToArray();
            placeholder = inputs.Length == 1 ? inputs[0].PlaceholderText?.ToString() : AutomationProperties.GetHelpText(source);
            var visibleTexts = descendants
                .OfType<global::Avalonia.Controls.TextBlock>()
                .Where(static block => block.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(block.Text))
                .Select(static block => block.Text!.Trim())
                .Distinct(StringComparer.Ordinal)
                .Take(2)
                .ToArray();
            if (visibleTexts.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Combo-box filter display part '{definition.LocatorValue}' has multiple visible text values. "
                    + "Configure DisplayValueLocator for the committed value.");
            }

            var valueProvider = global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(source)
                ?.GetProvider<global::Avalonia.Automation.Provider.IValueProvider>();
            if (visibleTexts.Length == 0 && inputs.Length > 1)
                throw new InvalidOperationException("The multi-select display exposes multiple input values. Configure DisplayValueLocator.");
            var text = visibleTexts.FirstOrDefault() ?? inputs.FirstOrDefault()?.Text ?? valueProvider?.Value
                ?? ReadControlVisibleText(source) ?? AutomationProperties.GetName(source);
            return Snapshot(string.Equals(text, AutomationProperties.GetAutomationId(source), StringComparison.Ordinal) ? null : text);
        });
    }

    public async Task SetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();

        var writeTask = HeadlessRuntime.Dispatch(() =>
        {
            var clipboard = _window.Native.Clipboard
                ?? throw new InvalidOperationException("The headless window does not expose a clipboard.");
            return clipboard.SetTextAsync(text);
        }, cancellationToken);
        await writeTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    IReadOnlyList<NotificationRuntimeSnapshot>? INotificationRuntimeResolver.ReadNotifications(
        UiControlDefinition rootDefinition, NotificationControlParts parts)
    {
        return HeadlessRuntime.Dispatch(() =>
        {
            var roots = FindNotificationRoots(_window.Native, rootDefinition);
            return (IReadOnlyList<NotificationRuntimeSnapshot>)roots.Select(root =>
            {
                var text = FindNotificationPart(root, rootDefinition, parts, parts.TextLocator);
                return new NotificationRuntimeSnapshot(
                    ReadControlVisibleText(text) ?? AutomationElement.ReadControlName(text),
                    root.IsEffectivelyEnabled && text.IsEffectivelyEnabled,
                    () =>
                    {
                        var button = HeadlessRuntime.Dispatch(() => FindNotificationPart(
                            root, rootDefinition, parts, parts.DismissButtonLocator!));
                        new HeadlessButtonControl(AutomationElement.WrapControl(button).AsButton()).Invoke();
                    });
            }).ToArray();
        });
    }

    internal static AvaloniaControl[] FindNotificationRoots(AvaloniaControl window, UiControlDefinition definition)
    {
        var scopes = definition.Scope is null ? [window] : ControlTree.EnumerateDescendants(window)
            .Prepend(window).Where(control => MatchesLocator(control, definition.Scope)).ToArray();
        return FindVisibleNotificationMatches(scopes.SelectMany(root => ControlTree.EnumerateDescendants(root).Prepend(root)),
            definition.LocatorValue, definition.LocatorKind, definition.FallbackToName);
    }

    internal static AvaloniaControl FindNotificationPart(
        AvaloniaControl root, UiControlDefinition definition, NotificationControlParts parts, string locator)
    {
        var matches = FindVisibleNotificationMatches(ControlTree.EnumerateDescendants(root),
            locator, parts.LocatorKind, parts.FallbackToName);
        return matches.Length == 1 ? matches[0] : throw new UiControlResolutionException(
            matches.Length == 0 ? UiControlResolutionFailure.NotFound : UiControlResolutionFailure.Ambiguous,
            $"Notification '{definition.PropertyName}' part [{parts.LocatorKind}:{locator}] "
            + $"matched {matches.Length} visible controls inside its notification root; expected exactly one.");
    }

    internal static AvaloniaControl[] FindVisibleNotificationMatches(
        IEnumerable<AvaloniaControl> candidates,
        string locator,
        UiLocatorKind locatorKind,
        bool fallbackToName)
    {
        var visible = candidates.Where(static candidate => candidate.IsEffectivelyVisible).Distinct().ToArray();
        var primary = visible.Where(candidate => MatchesLocator(candidate,
            new UiControlScope(locator, locatorKind, FallbackToName: false))).ToArray();
        return primary.Length > 0 || !fallbackToName || locatorKind == UiLocatorKind.Name
            ? primary
            : visible.Where(candidate => MatchesLocator(candidate,
                new UiControlScope(locator, UiLocatorKind.Name, FallbackToName: false))).ToArray();
    }

    public TControl Resolve<TControl>(UiControlDefinition definition)
        where TControl : class
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (typeof(TControl) == typeof(UiStateProbe))
            return (TControl)(object)CreateStateProbe(definition);

        if (definition.TimePickerIntent is not null)
        {
            return ResolveConfiguredTimePicker<TControl>(definition);
        }

        if (typeof(TControl) == typeof(IGridSortRuntime))
        {
            return (TControl)(object)new HeadlessGridSortRuntime(FindElement(definition));
        }

        if (typeof(TControl) == typeof(IMultiSelectItemsControl))
        {
            return (TControl)(object)new HeadlessMultiSelectItemsControl(FindElement(definition));
        }

        if (typeof(TControl) == typeof(ISearchHistoryItemsControl))
        {
            return (TControl)(object)new HeadlessSearchHistoryItemsControl(
                () => FindSearchHistoryButtons(definition),
                definition.LocatorValue,
                () =>
                {
                    if (definition.Scope?.AnchorLocatorValue is not { Length: > 0 } anchor)
                    {
                        return false;
                    }

                    var input = FindElement(definition with
                    {
                        LocatorValue = anchor,
                        LocatorKind = definition.Scope.LocatorKind,
                        FallbackToName = definition.Scope.FallbackToName,
                        Scope = null,
                        ControlType = UiControlType.TextBox
                    });
                    AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                    {
                        input.Control.Focus();
                        input.Control.Dispatcher.RunJobs();
                    });
                    if (FindSearchHistoryButtons(definition).Length == 0)
                    {
                        input.AsTextBox().Click();
                    }
                    return true;
                });
        }

        object resolved = definition.ControlType switch
        {
            UiControlType.TextBox => new HeadlessTextBoxControl(FindElement(definition).AsTextBox()),
            UiControlType.Button => new HeadlessButtonControl(FindElement(definition).AsButton()),
            UiControlType.Label => new HeadlessLabelControl(FindElement(definition).AsLabel()),
            UiControlType.ListBox => new HeadlessListBoxControl(FindElement(definition).AsListBox()),
            UiControlType.CheckBox => new HeadlessCheckBoxControl(FindElement(definition).AsCheckBox()),
            UiControlType.ComboBox => new HeadlessComboBoxControl(FindElement(definition).AsComboBox()),
            UiControlType.RadioButton => new HeadlessRadioButtonControl(FindElement(definition).AsRadioButton()),
            UiControlType.ToggleButton => new HeadlessToggleButtonControl(FindElement(definition).AsToggleButton()),
            UiControlType.Slider => new HeadlessSliderControl(FindElement(definition).AsSlider()),
            UiControlType.ProgressBar => new HeadlessProgressBarControl(FindElement(definition).AsProgressBar()),
            UiControlType.Calendar => new HeadlessCalendarControl(FindElement(definition).AsCalendar()),
            UiControlType.DateTimePicker => new HeadlessDateTimePickerControl(FindElement(definition).AsDateTimePicker()),
            UiControlType.TimePicker => new HeadlessTimePickerControl(FindElement(definition).AsTimePicker()),
            UiControlType.Expander => new HeadlessExpanderControl(FindElement(definition).AsExpander()),
            UiControlType.Menu => new HeadlessMenuControl(FindElement(definition).AsMenu()),
            UiControlType.MenuItem => new HeadlessMenuItemControl(FindElement(definition).AsMenuItem()),
            UiControlType.NamedItemSurface => new HeadlessNamedItemSurfaceControl(FindElement(definition), definition),
            UiControlType.Spinner => new HeadlessSpinnerControl(FindElement(definition).AsSpinner()),
            UiControlType.Tab => new HeadlessTabControl(FindElement(definition).AsTab()),
            UiControlType.TabItem => new HeadlessTabItemControl(FindElement(definition).AsTabItem()),
            UiControlType.Tree => new HeadlessTreeControl(FindElement(definition).AsTree()),
            UiControlType.TreeItem => new HeadlessTreeItemControl(FindElement(definition).AsTreeItem()),
            UiControlType.DataGridView or UiControlType.Grid => ResolveGrid(definition),
            UiControlType.DataGridViewRow or UiControlType.GridRow => new HeadlessGridRowControl(FindGridRow(definition)),
            UiControlType.DataGridViewCell or UiControlType.GridCell => new HeadlessGridCellControl(FindGridCell(definition)),
            UiControlType.ShellNavigation => new HeadlessShellNavigationControl(FindElement(definition)),
            _ => new HeadlessUiControl(FindElement(definition))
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

        var logicalTree = BuildLogicalTreeSnapshot();
        var controlState = BuildControlStateSnapshot(failureContext.LocatorValue, failureContext.LocatorKind);

        var artifacts = new List<UiFailureArtifact>
        {
            new UiFailureArtifact(
                Kind: "logical-tree",
                LogicalName: "logical-tree",
                RelativePath: "artifacts/ui-failures/avalonia-headless/logical-tree.txt",
                ContentType: "text/plain",
                IsRequiredByContract: true,
                InlineTextPreview: logicalTree),
            new UiFailureArtifact(
                Kind: "control-state",
                LogicalName: "control-state",
                RelativePath: "artifacts/ui-failures/avalonia-headless/control-state.txt",
                ContentType: "text/plain",
                IsRequiredByContract: true,
                InlineTextPreview: controlState)
        };

        try
        {
            var path = Path.Combine(_screenshotDirectory, Guid.NewGuid().ToString("N"), "window.png");
            var captured = HeadlessScreenshotCapture.Capture(_window.Native, path);
            artifacts.Add(new UiFailureArtifact(
                Kind: "screenshot",
                LogicalName: "window-screenshot",
                RelativePath: Path.GetRelativePath(AppContext.BaseDirectory, captured.Path),
                ContentType: "image/png",
                IsRequiredByContract: false,
                InlineTextPreview: $"{captured.Width}x{captured.Height}; {captured.Path}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            artifacts.Add(new UiFailureArtifact(
                Kind: "screenshot-unavailable",
                LogicalName: "window-screenshot",
                RelativePath: "artifacts/ui-failures/avalonia-headless/screenshot-unavailable.txt",
                ContentType: "text/plain",
                IsRequiredByContract: false,
                InlineTextPreview: ex.Message));
        }

        return ValueTask.FromResult<IReadOnlyList<UiFailureArtifact>>(artifacts);
    }

    private GridRow FindGridRow(UiControlDefinition definition)
    {
        return FindElement(definition).AsGridRow();
    }

    private GridCell FindGridCell(UiControlDefinition definition)
    {
        return FindElement(definition).AsGridCell();
    }

    private IGridControl ResolveGrid(UiControlDefinition definition)
    {
        var element = FindElement(definition);
        return new HeadlessVisualGridControl(_window, element);
    }

    private AutomationElement FindElement(UiControlDefinition definition)
    {
        var context = UiInputPreparationContext.Capture();
        var element = FindElementCore(definition);
        element.PointerIntent = new HeadlessPointerIntent(_window.Native, () => FindElementCore(definition), context);
        return element;
    }

    private AutomationElement FindElementCore(UiControlDefinition definition)
    {
        if (definition.Lookup is not null)
            return FindVirtualizedElement(definition);

        if (definition.TimePickerIntent is not null)
        {
            return FindTimePickerPart(definition);
        }

        if (definition.RequireVisibleExactMatch)
        {
            return FindVisibleComboBoxResults(definition)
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

        var element = _window.FindFirstDescendant(CreateCondition(definition.LocatorValue, definition.LocatorKind));
        if (element is not null)
        {
            return element;
        }

        if (definition.FallbackToName && definition.LocatorKind != UiLocatorKind.Name)
        {
            element = _window.FindFirstDescendant(CreateCondition(definition.LocatorValue, UiLocatorKind.Name));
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

    private static bool IsAttachedAndVisible(AvaloniaControl candidate) =>
        candidate.IsAttachedToVisualTree() && candidate.IsEffectivelyVisible;

    private AutomationElement? FindVisibleComboBoxResults(UiControlDefinition definition) => HeadlessRuntime.Dispatch(() =>
    {
        var descendants = definition.Scope is { } scope
            ? FindScopedDescendants(scope)
            : ControlTree.EnumerateDescendants(_window.Native);
        var candidates = descendants.OfType<AvaloniaListBox>()
            .Distinct().Where(IsAttachedAndVisible).ToArray();
        var matches = FindMatches(definition.LocatorKind);
        if (matches.Length == 0 && definition.FallbackToName && definition.LocatorKind != UiLocatorKind.Name)
            matches = FindMatches(UiLocatorKind.Name);

        if (matches.Length > 1)
            throw new UiControlResolutionException(UiControlResolutionFailure.Ambiguous,
                $"More than one visible combo-box result matches [{definition.LocatorKind}:{definition.LocatorValue}].");

        return matches.Length == 1 ? AutomationElement.WrapControl(matches[0]) : null;

        AvaloniaListBox[] FindMatches(UiLocatorKind kind)
        {
            var condition = CreateCondition(definition.LocatorValue, kind);
            return candidates.Where(condition.Match).Take(2).ToArray();
        }
    });

    private IEnumerable<AvaloniaControl> FindScopedDescendants(UiControlScope scope) =>
        ControlTree.EnumerateDescendants(_window.Native)
            .Where(candidate => MatchesLocator(candidate, scope))
            .SelectMany(ControlTree.EnumerateDescendants);

    private AutomationElement? FindScopedElement(UiControlDefinition definition)
    {
        return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
        {
            var scope = definition.Scope!;
            var matches = FindScopedDescendants(scope)
                .Where(candidate => MatchesLocator(
                    candidate,
                    new UiControlScope(
                        definition.LocatorValue,
                        definition.LocatorKind,
                        definition.FallbackToName)))
                .Distinct()
                .ToArray();
            if (matches.Length > 1)
            {
                throw new UiControlResolutionException(UiControlResolutionFailure.Ambiguous,
                    $"Locator [{definition.LocatorKind}:{definition.LocatorValue}] is ambiguous inside scope "
                    + $"[{scope.LocatorKind}:{scope.LocatorValue}]: {matches.Length} controls. "
                    + $"Candidates: {string.Join(", ", matches.Select(candidate => $"{candidate.GetType().Name} '{candidate.Name}'"))}.");
            }

            var match = matches.SingleOrDefault();
            return match is null ? null : AutomationElement.WrapControl(match);
        });
    }

    private Button[] FindSearchHistoryButtons(UiControlDefinition definition)
    {
        return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
        {
            var roots = definition.Scope is null
                ? new[] { (global::Avalonia.Controls.Control)_window.Native }
                : ControlTree.EnumerateDescendants(_window.Native)
                    .Where(candidate => MatchesLocator(candidate, definition.Scope))
                    .ToArray();
            return roots
                .SelectMany(ControlTree.EnumerateDescendants)
                .OfType<global::Avalonia.Controls.Button>()
                .Where(static candidate => candidate.IsAttachedToVisualTree() && candidate.IsEffectivelyVisible)
                .Where(candidate => MatchesSearchHistoryLocator(candidate, definition))
                .Select(static candidate => AutomationElement.WrapControl(candidate).AsButton())
                .ToArray();
        });
    }

    private static bool MatchesSearchHistoryLocator(
        global::Avalonia.Controls.Button candidate,
        UiControlDefinition definition)
    {
        return MatchesLocator(
            candidate,
            new UiControlScope(
                definition.LocatorValue,
                definition.LocatorKind,
                definition.FallbackToName));
    }

    private static bool MatchesLocator(
        global::Avalonia.Controls.Control candidate,
        UiControlScope scope)
    {
        var locatorValue = scope.LocatorValue.Trim();
        var primaryValue = scope.LocatorKind switch
        {
            UiLocatorKind.AutomationId => AutomationProperties.GetAutomationId(candidate),
            UiLocatorKind.Name => AutomationProperties.GetName(candidate),
            _ => null
        };
        if (string.Equals(primaryValue, locatorValue, StringComparison.Ordinal))
        {
            return true;
        }

        return scope.FallbackToName
            && scope.LocatorKind != UiLocatorKind.Name
            && string.Equals(AutomationProperties.GetName(candidate), locatorValue, StringComparison.Ordinal);
    }

    private PropertyCondition CreateCondition(string locatorValue, UiLocatorKind locatorKind)
    {
        return locatorKind switch
        {
            UiLocatorKind.AutomationId => _conditionFactory.ByAutomationId(locatorValue),
            UiLocatorKind.Name => _conditionFactory.ByName(locatorValue),
            _ => throw new ArgumentOutOfRangeException(nameof(locatorKind), locatorKind, "Unsupported locator kind.")
        };
    }

    private AutomationElement? SearchByAutomationId(string locatorValue)
    {
        var normalized = locatorValue.Trim();
        return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
        {
            var match = FindByAutomationId(normalized);
            if (match is null && TryGetDerivedEditorRootAutomationId(normalized, out var rootAutomationId))
            {
                var editorRoot = FindByAutomationId(rootAutomationId);
                if (editorRoot is AvaloniaTemplatedControl templatedEditor)
                {
                    templatedEditor.ApplyTemplate();
                    match = FindByAutomationId(normalized);
                }
            }

            return match is null ? null : AutomationElement.WrapControl(match);
        });
    }

    private AvaloniaControl? FindByAutomationId(string automationId)
    {
        return ControlTree.EnumerateDescendants(_window.Native)
            .FirstOrDefault(candidate =>
                string.Equals(
                    AutomationProperties.GetAutomationId(candidate) ?? string.Empty,
                    automationId,
                    StringComparison.Ordinal));
    }

    private static bool TryGetDerivedEditorRootAutomationId(
        string automationId,
        out string rootAutomationId)
    {
        string[] supportedSuffixes =
        [
            "_Input",
            "_OpenButton",
            "_Results",
            "_ClearButton",
            "_ApplyButton"
        ];

        foreach (var suffix in supportedSuffixes)
        {
            if (automationId.EndsWith(suffix, StringComparison.Ordinal)
                && automationId.Length > suffix.Length)
            {
                rootAutomationId = automationId[..^suffix.Length];
                return true;
            }
        }

        rootAutomationId = string.Empty;
        return false;
    }

    private AutomationElement? SearchByName(string locatorValue)
    {
        var normalized = locatorValue.Trim();
        return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
        {
            var match = ControlTree.EnumerateDescendants(_window.Native)
                .FirstOrDefault(candidate =>
                {
                    var name = AutomationProperties.GetName(candidate) ?? candidate.Name ?? string.Empty;
                    return string.Equals(name, normalized, StringComparison.Ordinal)
                           || string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase);
                });
            return match is null ? null : AutomationElement.WrapControl(match);
        });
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

    private string BuildControlStateSnapshot(string? locatorValue, UiLocatorKind? locatorKind)
    {
        if (string.IsNullOrWhiteSpace(locatorValue) || locatorKind is null)
        {
            return "No locator context available.";
        }

        var element = locatorKind.Value switch
        {
            UiLocatorKind.AutomationId => SearchByAutomationId(locatorValue),
            UiLocatorKind.Name => SearchByName(locatorValue),
            _ => null
        };

        if (element is null)
        {
            return $"Element [{locatorKind}:{locatorValue}] was not found during artifact collection.";
        }

        var builder = new StringBuilder();
        builder.Append("ControlType=").Append(TryRead(() => element.ControlType.ToString()) ?? "<unknown>").AppendLine();
        builder.Append("AutomationId=").Append(TryRead(() => element.AutomationId) ?? string.Empty).AppendLine();
        builder.Append("Name=").Append(TryRead(() => element.Name) ?? string.Empty).AppendLine();
        builder.Append("IsEnabled=").Append(TryRead(() => element.IsEnabled) is bool isEnabled ? isEnabled.ToString() : "<unknown>");
        return builder.ToString();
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

    private static T? TryRead<T>(Func<T> accessor)
    {
        try
        {
            return accessor();
        }
        catch
        {
            return default;
        }
    }

    private static bool IsVisualGridRow(AutomationElement candidate, string rowPrefix) =>
        IsVisualGridRow(candidate.AutomationId, rowPrefix);

    private static bool IsVisualGridRow(string? automationId, string rowPrefix)
    {
        return automationId?.StartsWith(rowPrefix, StringComparison.Ordinal) == true
            && !automationId.Contains("_Cell", StringComparison.Ordinal)
            && ParseVisualGridIndex(automationId, "_Row") != int.MaxValue;
    }

    private static bool IsVisualGridCell(AutomationElement candidate, string cellPrefix)
    {
        var automationId = candidate.AutomationId;
        return automationId.StartsWith(cellPrefix, StringComparison.Ordinal)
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
        return int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
            ? index
            : int.MaxValue;
    }

    private static string? ReadVisualGridCellText(AutomationElement element)
    {
        return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
        {
            var directValue = ReadControlVisibleText(element.Control);
            if (!string.IsNullOrWhiteSpace(directValue))
            {
                return directValue;
            }

            var directName = AutomationElement.ReadControlName(element.Control);
            if (!string.IsNullOrWhiteSpace(directName))
            {
                return directName;
            }

            return ControlTree.EnumerateDescendants(element.Control)
                .Select(static candidate =>
                    ReadControlVisibleText(candidate) ?? AutomationElement.ReadControlName(candidate))
                .FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name));
        });
    }

    private static string? ReadControlVisibleText(global::Avalonia.Controls.Control control)
    {
        return control switch
        {
            global::Avalonia.Controls.TextBox textBox => textBox.Text,
            global::Avalonia.Controls.TextBlock textBlock => textBlock.Text,
            global::Avalonia.Controls.Label label => label.Content?.ToString(),
            global::Avalonia.Controls.CheckBox checkBox => checkBox.Content?.ToString(),
            global::Avalonia.Controls.RadioButton radioButton => radioButton.Content?.ToString(),
            global::Avalonia.Controls.Primitives.ToggleButton toggleButton => toggleButton.Content?.ToString(),
            global::Avalonia.Controls.Button button => button.Content?.ToString(),
            global::Avalonia.Controls.ComboBox comboBox => ReadComboBoxItemText(comboBox.SelectedItem),
            global::Avalonia.Controls.DatePicker datePicker => datePicker.SelectedDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            global::Avalonia.Controls.TimePicker timePicker => timePicker.SelectedTime?.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
            global::Avalonia.Controls.TabItem tabItem => tabItem.Header?.ToString(),
            global::Avalonia.Controls.TreeViewItem treeViewItem => treeViewItem.Header?.ToString(),
            global::Avalonia.Controls.Slider slider => slider.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            global::Avalonia.Controls.ProgressBar progressBar => progressBar.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null
        };
    }

    private static string? ReadComboBoxItemText(object? item)
    {
        return item switch
        {
            null => null,
            global::Avalonia.Controls.ComboBoxItem comboBoxItem => comboBoxItem.Content?.ToString(),
            global::Avalonia.Controls.ContentControl contentControl => contentControl.Content?.ToString(),
            _ => item.ToString()
        };
    }

    private static IReadOnlyList<string> ReadDisplayValues(object? item, string? gridAutomationId)
    {
        if (item is null)
        {
            return Array.Empty<string>();
        }

        if (item is string text)
        {
            return [text];
        }

        var properties = item.GetType()
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(static property => property.CanRead)
            .ToArray();

        var displayProperties = properties
            .Where(static property =>
                property.PropertyType == typeof(string)
                && property.GetIndexParameters().Length == 0
                && !property.Name.Contains("Automation", StringComparison.Ordinal)
                && !property.Name.EndsWith("Id", StringComparison.Ordinal))
            .ToArray();

        if (!string.IsNullOrWhiteSpace(gridAutomationId))
        {
            var automationPrefix = properties
                .Where(static property =>
                    property.PropertyType == typeof(string)
                    && property.GetIndexParameters().Length == 0)
                .Select(property => new
                {
                    property.Name,
                    Value = property.GetValue(item) as string
                })
                .Where(candidate =>
                    candidate.Name.Contains("Automation", StringComparison.Ordinal)
                    && candidate.Value?.StartsWith(
                        $"{gridAutomationId}_Row",
                        StringComparison.Ordinal) == true)
                .Select(static candidate => candidate.Name[..candidate.Name.IndexOf("Automation", StringComparison.Ordinal)])
                .FirstOrDefault(static prefix => !string.IsNullOrWhiteSpace(prefix));
            if (automationPrefix is not null)
            {
                var scopedProperties = displayProperties
                    .Where(property => property.Name.StartsWith(automationPrefix, StringComparison.Ordinal))
                    .ToArray();
                if (scopedProperties.Length > 0)
                {
                    displayProperties = scopedProperties;
                }
            }
        }

        return displayProperties
            .Select(property => property.GetValue(item)?.ToString() ?? string.Empty)
            .ToArray();
    }

    private abstract class HeadlessControlBase<TControl> : IUiControlAvailability, IContextMenuOwnerControl
        where TControl : AutomationElement
    {
        protected HeadlessControlBase(TControl inner)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        protected TControl Inner { get; }

        public AvaloniaControl NativeControl => Inner.Control;

        public string AutomationId => Inner.AutomationId ?? string.Empty;

        public string Name => Inner.Name ?? string.Empty;

        public bool IsEnabled => Inner.IsEnabled;

        public bool IsAvailable => Inner.IsAvailable && HeadlessRuntime.Dispatch(() => NativeControl.IsEffectivelyVisible);

        public void InvokeContextMenuItem(IReadOnlyList<string> path, int timeoutMs)
        {
            HeadlessContextMenuRuntime.Invoke(Inner.Control, path, timeoutMs);
        }
    }

    private sealed class HeadlessUiControl : HeadlessControlBase<AutomationElement>, IReadableTextControl, ILocalComboBoxEditor
    {
        public HeadlessUiControl(AutomationElement inner) : base(inner)
        {
        }

        public string Text => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(
            () => ReadControlVisibleText(Inner.Control)
                ?? global::Avalonia.Automation.AutomationProperties.GetName(Inner.Control)
                ?? string.Empty);

        public bool? ReadPopupOpen(Func<IButtonControl?> resolveOpenButton) => HeadlessLocalComboBox.ReadPopupOpen(NativeControl);

        public IReadOnlyList<string> SelectLocalItem(string itemText, UiOperationTimeoutBudget budget, LocalComboBoxParts parts)
        {
            var editor = AutomationId;
            var input = (parts.ResolveInput() as HeadlessUiControl)?.NativeControl;
            return HeadlessLocalComboBox.Select(editor, NativeControl, itemText, commit: true, budget, () => input,
                () => parts.ResolveSurface(static results => (results as HeadlessListBoxControl)?.NativeControl),
                () =>
                {
                    var button = LocalComboBoxSelection.WaitForOpenButton(editor, parts.ResolveOpenButton, budget);
                    if (input is not null)
                    {
                        _ = budget.Remaining;
                        HeadlessRuntime.Dispatch(() => input.Focus());
                    }
                    _ = budget.Remaining;
                    button.Invoke();
                }, parts.IsPopupOpen, parts.ReadCommittedText, Inner.PointerIntent);
        }
    }

    private sealed class HeadlessShellNavigationControl : HeadlessControlBase<AutomationElement>, IShellNavigationControl, IReadableTextControl
    {
        public HeadlessShellNavigationControl(AutomationElement inner) : base(inner)
        {
        }

        public string? ActivePaneName => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            ReadPaneCandidates()
                .FirstOrDefault(static candidate => candidate.IsActive)
                ?.PrimaryName);

        public IReadOnlyList<string> OpenPaneNames => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            ReadPaneCandidates()
                .SelectMany(static candidate => candidate.Names)
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray());

        public string Text => ActivePaneName ?? string.Join(" ", OpenPaneNames);

        public void OpenOrActivate(ShellPaneNavigationRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentException.ThrowIfNullOrWhiteSpace(request.PaneName);

            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                var candidates = ReadPaneCandidates();
                var target = candidates.FirstOrDefault(candidate => PaneNameMatches(candidate, request.PaneName))
                    ?? throw new InvalidOperationException(
                        $"Shell pane '{request.PaneName}' was not found under shell '{AutomationId}'.");

                SetActive(target.Target, true);
                foreach (var candidate in candidates.Where(candidate =>
                             !ReferenceEquals(candidate.Target, target.Target)
                             && candidate.Target is not global::Avalonia.Controls.Control))
                {
                    SetActive(candidate.Target, false);
                }

                return true;
            });
        }

        private IReadOnlyList<ShellPaneCandidate> ReadPaneCandidates()
        {
            var dataContextCandidates = ReadDataContextPaneCandidates();
            return dataContextCandidates.Count > 0
                ? dataContextCandidates
                : ReadControlPaneCandidates();
        }

        private IReadOnlyList<ShellPaneCandidate> ReadDataContextPaneCandidates()
        {
            return EnumeratePaneItems(Inner.Control)
                .Concat(EnumeratePaneItems(Inner.Control.DataContext))
                .Select(static item => CreateDataContextPaneCandidate(item))
                .Where(static candidate => candidate is not null)
                .Select(static candidate => candidate!)
                .DistinctBy(static candidate => candidate.Target)
                .Where(static candidate => candidate.Names.Count > 0)
                .ToArray();
        }

        private IReadOnlyList<ShellPaneCandidate> ReadControlPaneCandidates()
        {
            return ControlTree.EnumerateDescendants(Inner.Control)
                .Select(static control => new ShellPaneCandidate(control, ReadPaneNames(control), IsActive(control)))
                .Where(static candidate => candidate.Names.Count > 0)
                .ToArray();
        }

        private static IEnumerable<object> EnumeratePaneItems(object? source)
        {
            if (source is null)
            {
                yield break;
            }

            foreach (var item in EnumerateEnumerable(source))
            {
                yield return item;
            }

            foreach (var item in EnumerateEnumerable(ReadPropertyValue(source, "ItemsSource")))
            {
                yield return item;
            }

            foreach (var item in EnumerateEnumerable(ReadPropertyValue(source, "ViewModelsCollection")))
            {
                yield return item;
            }

            var layout = ReadPropertyValue(source, "Layout");
            foreach (var item in EnumerateEnumerable(ReadPropertyValue(layout, "ViewModelsCollection")))
            {
                yield return item;
            }
        }

        private static IEnumerable<object> EnumerateEnumerable(object? source)
        {
            if (source is not IEnumerable enumerable || source is string)
            {
                yield break;
            }

            foreach (var item in enumerable)
            {
                if (item is not null)
                {
                    yield return item;
                }
            }
        }

        private static ShellPaneCandidate CreateDataContextPaneCandidate(object item)
        {
            if (item is global::Avalonia.Controls.Control control)
            {
                var target = control.DataContext ?? control;
                var names = NormalizePaneNames(ReadPaneNames(control).Concat(ReadPaneNames(target)));
                return new ShellPaneCandidate(target, names, IsActive(control) || IsActive(target));
            }

            return new ShellPaneCandidate(item, ReadPaneNames(item), IsActive(item));
        }

        private static IReadOnlyList<string> ReadPaneNames(global::Avalonia.Controls.Control control)
        {
            var values = new[]
            {
                AutomationProperties.GetAutomationId(control),
                control.Name,
                ReadStringProperty(control, "Header"),
                ReadStringProperty(control, "Title"),
                ReadStringProperty(control.DataContext, "ViewModelId"),
                ReadStringProperty(control.DataContext, "Header"),
                ReadStringProperty(control.DataContext, "Title")
            };

            return NormalizePaneNames(values);
        }

        private static IReadOnlyList<string> ReadPaneNames(object item)
        {
            var values = new[]
            {
                ReadStringProperty(item, "ViewModelId"),
                ReadStringProperty(item, "AutomationId"),
                ReadStringProperty(item, "Name"),
                ReadStringProperty(item, "Header"),
                ReadStringProperty(item, "Title")
            };

            return NormalizePaneNames(values);
        }

        private static IReadOnlyList<string> NormalizePaneNames(IEnumerable<string?> values)
        {
            return values
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static bool IsActive(global::Avalonia.Controls.Control control)
        {
            return ReadBooleanProperty(control, "IsActive")
                   || ReadBooleanProperty(control.DataContext, "IsActive");
        }

        private static bool IsActive(object item)
        {
            return item is global::Avalonia.Controls.Control control
                ? IsActive(control)
                : ReadBooleanProperty(item, "IsActive");
        }

        private static bool PaneNameMatches(ShellPaneCandidate candidate, string paneName)
        {
            var normalizedPaneName = NormalizeLookupText(paneName);
            return candidate.Names.Any(name =>
                string.Equals(NormalizeLookupText(name), normalizedPaneName, StringComparison.OrdinalIgnoreCase));
        }

        private static void SetActive(object? target, bool isActive)
        {
            var property = target?.GetType().GetProperty(
                "IsActive",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            if (property?.CanWrite == true && property.PropertyType == typeof(bool))
            {
                property.SetValue(target, isActive);
                return;
            }

            if (target is global::Avalonia.Controls.Control { DataContext: { } dataContext }
                && !ReferenceEquals(dataContext, target))
            {
                SetActive(dataContext, isActive);
            }
        }

        private static bool ReadBooleanProperty(object? target, string propertyName)
        {
            var property = target?.GetType().GetProperty(
                propertyName,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            return property?.CanRead == true
                   && property.PropertyType == typeof(bool)
                   && property.GetValue(target) is true;
        }

        private static object? ReadPropertyValue(object? target, string propertyName)
        {
            var property = target?.GetType().GetProperty(
                propertyName,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            return property?.CanRead == true
                ? property.GetValue(target)
                : null;
        }

        private static string? ReadStringProperty(object? target, string propertyName)
        {
            var property = target?.GetType().GetProperty(
                propertyName,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            return property?.CanRead == true
                ? property.GetValue(target)?.ToString()
                : null;
        }

        private static string NormalizeLookupText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        private sealed record ShellPaneCandidate(
            object Target,
            IReadOnlyList<string> Names,
            bool IsActive)
        {
            public string? PrimaryName => Names.FirstOrDefault();
        }
    }

    private sealed class HeadlessTextBoxControl : HeadlessControlBase<TextBox>, IClipboardPasteTarget, IReadOnlyStateControl, IBudgetedControlClick
    {
        public HeadlessTextBoxControl(TextBox inner) : base(inner)
        {
        }

        public string Text
        {
            get => Inner.Text ?? string.Empty;
            set => Inner.Text = value;
        }

        public void Enter(string value)
        {
            Inner.Enter(value);
        }

        void IBudgetedControlClick.Click(UiOperationTimeoutBudget budget)
        {
            ArgumentNullException.ThrowIfNull(budget);
            _ = budget.Remaining;
            var target = Inner.PointerIntent?.Resolve() ?? Inner;
            HeadlessPointerInput.ClickControl(target.Control, Inner.PointerIntent, budget, () =>
            {
                if (Inner.PointerIntent is { } intent && !ReferenceEquals(intent.Resolve().Control, target.Control))
                    throw new InvalidOperationException("The time-picker input changed before the pointer gesture.");
                _ = budget.Remaining;
            });
        }

        public bool TryGetIsReadOnly(out bool isReadOnly)
        {
            isReadOnly = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(
                () => ((global::Avalonia.Controls.TextBox)Inner.Control).IsReadOnly);
            return true;
        }

        public Task PasteFromClipboardAsync(int timeoutMs, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            cancellationToken.ThrowIfCancellationRequested();
            Inner.PasteFromClipboard();
            return Task.CompletedTask;
        }
    }

    private sealed class HeadlessButtonControl : HeadlessControlBase<Button>, IButtonControl, IReadableTextControl
    {
        public HeadlessButtonControl(Button inner) : base(inner)
        {
        }

        public string Text => Inner.Text;

        public void Invoke()
        {
            Inner.Invoke();
        }
    }

    private sealed class HeadlessLabelControl : HeadlessControlBase<Label>, ILabelControl
    {
        public HeadlessLabelControl(Label inner) : base(inner)
        {
        }

        public string Text => Inner.Text ?? Name;
    }

    private sealed class HeadlessListBoxControl : HeadlessControlBase<ListBox>,
        IExactSelectableListBoxControl, ITimedSelectableListBoxControl, IListBoxTextProbe
    {
        private readonly HeadlessListBoxItems _items;

        public HeadlessListBoxControl(ListBox inner) : base(inner)
        {
            _items = new HeadlessListBoxItems(inner);
        }

        public IReadOnlyList<IListBoxItem> Items => _items;

        public bool ContainsText(string expectedText, UiOperationTimeoutBudget budget) =>
            Inner.ContainsText(expectedText, budget);

        public string? SelectedItemText => Inner.SelectedItemText;

        public void SelectItem(string itemText)
        {
            Inner.SelectItem(itemText);
        }

        public void SelectItem(string itemText, int timeoutMs)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            Inner.SelectItem(itemText, timeoutMs);
        }

        public void SelectItemExact(string itemText)
        {
            Inner.SelectItemExact(itemText);
        }
    }

    private sealed class HeadlessListBoxItems(ListBox inner) : IReadOnlyList<IListBoxItem>
    {
        // Counting a virtualized list must not materialize its captions. Enumeration
        // reads one complete snapshot, restarting if materialization changes the items.
        public int Count => inner.ItemCount;

        public IListBoxItem this[int index] => new HeadlessListBoxItem(inner.Items[index]);

        public IEnumerator<IListBoxItem> GetEnumerator() =>
            inner.Items.Select(item => (IListBoxItem)new HeadlessListBoxItem(item)).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class HeadlessListBoxItem : IListBoxItem
    {
        private readonly ListBoxItem _inner;

        public HeadlessListBoxItem(ListBoxItem inner)
        {
            _inner = inner;
        }

        public string? Text => _inner.Text;

        public string? Name => _inner.Name;
    }

    private sealed class HeadlessCheckBoxControl : HeadlessControlBase<CheckBox>, ICheckBoxControl, IReadableTextControl
    {
        public HeadlessCheckBoxControl(CheckBox inner) : base(inner)
        {
        }

        public string Text => Inner.Text;

        public bool? IsChecked
        {
            get => Inner.IsChecked;
            set => Inner.IsChecked = value;
        }
    }

    private sealed class HeadlessMultiSelectItemsControl : HeadlessControlBase<AutomationElement>, IMultiSelectItemsControl
    {
        public HeadlessMultiSelectItemsControl(AutomationElement inner) : base(inner)
        {
        }

        public IReadOnlyList<string> Items => ReadItems()
            .ToArray();

        public IReadOnlyList<string> SelectedItems =>
            AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                ReadSelectedItemsCore());

        public void SetSelectedItems(IReadOnlyCollection<string> values)
            => _ = SetSelectedItemsAndGetAvailableItems(values);

        public IReadOnlyList<string> SetSelectedItemsAndGetAvailableItems(IReadOnlyCollection<string> values)
        {
            ArgumentNullException.ThrowIfNull(values);
            var normalizedValues = NormalizeRequestedItems(values);

            return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
            {
                string[] available;
                if (FindListBoxCore() is { } listBox)
                {
                    available = SetListBoxSelectedItems(listBox, normalizedValues);
                }
                else if (ReadCheckBoxesCore() is { Length: > 0 } checkBoxes)
                {
                    available = checkBoxes.Select(item => item.Text).ToArray();
                    ValidateAvailableItems(available, normalizedValues);
                    foreach (var item in checkBoxes)
                    {
                        item.Control.IsChecked = normalizedValues.Contains(item.Text);
                    }
                }
                else if (FindComboBoxCore() is { } comboBox)
                {
                    available = SetComboBoxSelectedItem(comboBox, normalizedValues);
                }
                else
                {
                    throw new InvalidOperationException(
                        "Multi-select items container does not expose checkbox, ListBox, or ComboBox items.");
                }

                Inner.Control.Dispatcher.RunJobs();
                return available;
            });
        }

        private string[] ReadItems()
        {
            return AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(ReadItemsCore);
        }

        private string[] ReadItemsCore()
        {
            if (FindListBoxCore() is { } listBox)
            {
                return ReadListBoxItemTexts(listBox);
            }

            var checkBoxes = ReadCheckBoxesCore();
            if (checkBoxes.Length > 0)
            {
                return checkBoxes.Select(static item => item.Text).ToArray();
            }

            if (FindComboBoxCore() is { } comboBox)
            {
                return comboBox.Items.Cast<object?>().Select(ReadItemText).ToArray();
            }

            return [];
        }

        private string[] ReadSelectedItemsCore()
        {
            if (FindListBoxCore() is { } listBox)
            {
                return ListItemCaptionReader.ReadSelectionSnapshot(listBox, snapshot =>
                {
                    if (ReadNativePopupSnapshot(listBox, snapshot) is { } native)
                    {
                        return native.CheckedIndexes.Order().Select(index => native.Captions[index]).ToArray();
                    }
                    if (FindFirstRowCheckBox(listBox, snapshot.RequireContainer) is not null)
                    {
                        return Enumerable.Range(0, listBox.Items.Count)
                            .Where(index => RequireRowCheckBox(snapshot.RequireContainer(index)).IsChecked == true)
                            .Select(index => snapshot.ReadCaption(index)?.Trim() ?? string.Empty).ToArray();
                    }
                    if (listBox.SelectionMode == global::Avalonia.Controls.SelectionMode.Single)
                    {
                        return listBox.SelectedIndex < 0
                            ? []
                            : new[] { snapshot.ReadCaption(listBox.SelectedIndex)?.Trim() ?? string.Empty };
                    }

                    var selectedItems = listBox.SelectedItems;
                    if (selectedItems is null)
                    {
                        return [];
                    }

                    return Enumerable.Range(0, listBox.Items.Count)
                        .Where(index => selectedItems.Contains(listBox.Items[index]))
                        .Select(index => snapshot.ReadCaption(index)?.Trim() ?? string.Empty)
                        .ToArray();
                });
            }

            var checkBoxes = ReadCheckBoxesCore();
            if (checkBoxes.Length > 0)
                return checkBoxes.Where(item => item.Control.IsChecked == true).Select(item => item.Text).ToArray();

            if (FindComboBoxCore() is { } comboBox)
            {
                return comboBox.SelectedItem is null ? [] : [ReadItemText(comboBox.SelectedItem)];
            }

            return [];
        }

        private MultiSelectCheckBox[] ReadCheckBoxesCore()
        {
            return ControlTree.EnumerateDescendants(Inner.Control)
                .OfType<global::Avalonia.Controls.CheckBox>()
                .Select(static checkBox => new MultiSelectCheckBox(ReadItemText(checkBox), checkBox))
                .Where(static item => !string.IsNullOrWhiteSpace(item.Text))
                .ToArray();
        }

        private global::Avalonia.Controls.ListBox? FindListBoxCore()
        {
            if (Inner.Control is global::Avalonia.Controls.ListBox list)
                return list;
            var candidates = ControlTree.EnumerateDescendants(Inner.Control)
                .OfType<global::Avalonia.Controls.ListBox>().Take(2).ToArray();
            return candidates.Length switch
            {
                0 => null,
                1 => candidates[0],
                _ => throw new InvalidOperationException(
                    "Multi-select items contain multiple lists. Configure the real selectable-items container locator.")
            };
        }

        private static global::Avalonia.Controls.CheckBox? FindFirstRowCheckBox(
            global::Avalonia.Controls.ListBox listBox, Func<int, AvaloniaControl> requireContainer)
        {
            if (listBox.Items.Count == 0) return null;
            var container = listBox.ItemTemplate is not null || listBox.Items[0] is AvaloniaControl
                ? requireContainer(0) : listBox.ContainerFromIndex(0);
            return container is null ? null : FindRowCheckBox(container);
        }

        private static global::Avalonia.Controls.CheckBox RequireRowCheckBox(AvaloniaControl container) =>
            FindRowCheckBox(container)
            ?? throw new InvalidOperationException("Multi-select checkbox rows expose inconsistent templates.");

        private static global::Avalonia.Controls.CheckBox? FindRowCheckBox(AvaloniaControl container)
        {
            var checkBoxes = container.GetVisualDescendants().OfType<global::Avalonia.Controls.CheckBox>().Take(2).ToArray();
            return checkBoxes.Length switch
            {
                0 => null,
                1 => checkBoxes[0],
                _ => throw new InvalidOperationException("A multi-select item exposes multiple checkbox targets.")
            };
        }

        private global::Avalonia.Controls.ComboBox? FindComboBoxCore()
        {
            return Inner.Control as global::Avalonia.Controls.ComboBox
                ?? ControlTree.EnumerateDescendants(Inner.Control)
                    .OfType<global::Avalonia.Controls.ComboBox>()
                    .FirstOrDefault();
        }

        private static string[] SetListBoxSelectedItems(
            global::Avalonia.Controls.ListBox listBox,
            HashSet<string> requestedValues)
        {
            return ListItemCaptionReader.ReadSelectionSnapshot(listBox, snapshot =>
            {
                if (ReadNativePopupSnapshot(listBox, snapshot) is { } native)
                {
                    ValidateAvailableItems(native.Captions, requestedValues);
                    var changes = Enumerable.Range(0, native.Captions.Length)
                        .Where(index => native.CheckedIndexes.Contains(index) != requestedValues.Contains(native.Captions[index]));
                    ApplyCheckboxRows(snapshot, native.Captions, changes, native);
                    return native.Captions;
                }

                var currentItems = listBox.Items.Cast<object?>().ToArray();
                var captions = new string[currentItems.Length];
                var hasCheckboxRows = FindFirstRowCheckBox(listBox, snapshot.RequireContainer) is not null;
                List<int> changedRows = [];
                for (var index = 0; index < captions.Length; index++)
                {
                    var checkBox = hasCheckboxRows ? RequireRowCheckBox(snapshot.RequireContainer(index)) : null;
                    var caption = snapshot.ReadCaption(index)?.Trim() ?? string.Empty;
                    captions[index] = caption;
                    if (checkBox is not null && checkBox.IsChecked != requestedValues.Contains(caption))
                        changedRows.Add(index);
                }

                ValidateAvailableItems(captions, requestedValues);
                if (hasCheckboxRows)
                    ApplyCheckboxRows(snapshot, captions, changedRows);
                else
                    ApplyListSelection(currentItems, captions);
                return captions;
            });

            void ApplyCheckboxRows(ListItemCaptionReader.Snapshot snapshot, string[] available, IEnumerable<int> changedRows,
                HeadlessMultiSelectPopupSnapshot? native = null)
            {
                foreach (var index in changedRows)
                {
                    var container = snapshot.RequireContainer(index);
                    if (!string.Equals(snapshot.ReadCaption(index)?.Trim(), available[index], StringComparison.Ordinal))
                        throw new InvalidOperationException("A realized multi-select checkbox row does not match its caption snapshot.");
                    native?.RequireSameRow(index, container);
                    var checkBox = RequireRowCheckBox(container);
                    var selected = requestedValues.Contains(available[index]);
                    if (checkBox.IsChecked == selected) continue;

                    snapshot.BeginMutation();
                    checkBox.IsChecked = selected;
                }
            }

            void ApplyListSelection(object?[] items, string[] available)
            {
                if (listBox.SelectionMode == global::Avalonia.Controls.SelectionMode.Single)
                {
                    if (requestedValues.Count > 1)
                    {
                        throw new InvalidOperationException("The physical ListBox allows at most one selected item.");
                    }

                    if (requestedValues.Count == 0)
                    {
                        listBox.SelectedIndex = -1;
                    }
                    else
                    {
                        ClickListBoxItem(listBox, Array.FindIndex(available, requestedValues.Contains));
                    }
                    return;
                }

                var selectedItems = listBox.SelectedItems
                    ?? throw new InvalidOperationException("The physical ListBox does not expose a selected-items collection.");
                selectedItems.Clear();
                for (var index = 0; index < items.Length; index++)
                {
                    if (requestedValues.Contains(available[index]))
                    {
                        selectedItems.Add(items[index]);
                    }
                }
            }
        }

        private static HeadlessMultiSelectPopupSnapshot? ReadNativePopupSnapshot(global::Avalonia.Controls.ListBox listBox,
            ListItemCaptionReader.Snapshot snapshot) =>
            HeadlessMultiSelectPopupSnapshot.TryRead(listBox, snapshot, static container => FindRowCheckBox(container)?.IsChecked);

        private static string[] ReadListBoxItemTexts(global::Avalonia.Controls.ListBox listBox)
        {
            return ListItemCaptionReader.ReadListSnapshot(listBox, snapshot =>
                Enumerable.Range(0, listBox.Items.Count)
                    .Select(index => snapshot.ReadCaption(index)?.Trim() ?? string.Empty)
                    .ToArray(), compareTrimmed: true);
        }

        private static void ClickListBoxItem(global::Avalonia.Controls.ListBox listBox, int index)
        {
            HeadlessPointerInput.ClickItem(listBox, index);
        }

        private static string[] SetComboBoxSelectedItem(
            global::Avalonia.Controls.ComboBox comboBox,
            HashSet<string> requestedValues)
        {
            if (requestedValues.Count > 1)
            {
                throw new InvalidOperationException("The physical ComboBox allows at most one selected item.");
            }

            var items = comboBox.Items.Cast<object?>().ToArray();
            var available = items.Select(ReadItemText).ToArray();
            ValidateAvailableItems(available, requestedValues);
            comboBox.SelectedItem = requestedValues.Count == 0
                ? null
                : items.Single(item => requestedValues.Contains(ReadItemText(item)));
            return available;
        }

        private static string ReadItemText(object? item)
        {
            return item?.ToString()?.Trim() ?? string.Empty;
        }

        private static string ReadItemText(global::Avalonia.Controls.CheckBox checkBox)
        {
            var accessibleName = AutomationProperties.GetName(checkBox);
            if (!string.IsNullOrWhiteSpace(accessibleName))
            {
                return accessibleName.Trim();
            }

            var visibleContent = checkBox.GetVisualDescendants()
                .OfType<AvaloniaControl>()
                .Where(static control => control.IsVisible)
                .ToArray();
            accessibleName = visibleContent.Select(AutomationProperties.GetName)
                .FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name));
            if (!string.IsNullOrWhiteSpace(accessibleName))
            {
                return accessibleName.Trim();
            }

            var caption = string.Join(" ", visibleContent
                .OfType<global::Avalonia.Controls.TextBlock>()
                .Select(static text => text.Text?.Trim())
                .Where(static text => !string.IsNullOrWhiteSpace(text)));
            if (!string.IsNullOrWhiteSpace(caption))
            {
                return caption;
            }

            if (checkBox.Content is string content)
            {
                return content.Trim();
            }

            throw new InvalidOperationException(
                $"CheckBox '{AutomationProperties.GetAutomationId(checkBox)}' does not expose a readable UI caption. "
                + "Expose visible item text or AutomationProperties.Name on the real checkbox.");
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

        private static void ValidateAvailableItems(
            IEnumerable<string> availableValues,
            IReadOnlySet<string> requestedValues)
        {
            var matched = new HashSet<string>(requestedValues.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var caption in availableValues)
            {
                if (requestedValues.Contains(caption) && !matched.Add(caption))
                {
                    throw new InvalidOperationException(
                        $"Multi-select item '{caption}' is ambiguous: more than one matching item.");
                }
            }

            if (matched.Count != requestedValues.Count)
            {
                var missing = requestedValues.Where(value => !matched.Contains(value));
                throw new InvalidOperationException(
                    $"Multi-select items were not found: [{string.Join(", ", missing)}].");
            }
        }

        private sealed record MultiSelectCheckBox(string Text, global::Avalonia.Controls.CheckBox Control);
    }

    private sealed class HeadlessSearchHistoryItemsControl : ISearchHistoryItemsControl, ISearchHistoryPopupControl
    {
        private readonly Func<IReadOnlyList<Button>> _resolveButtons;
        private readonly string _locator;
        private readonly Func<bool> _openPopup;

        public HeadlessSearchHistoryItemsControl(
            Func<IReadOnlyList<Button>> resolveButtons,
            string locator,
            Func<bool> openPopup)
        {
            _resolveButtons = resolveButtons;
            _locator = locator;
            _openPopup = openPopup;
        }

        public bool TryOpen() => _openPopup();

        public string AutomationId => _locator;

        public string Name => _locator;

        public bool IsEnabled => _resolveButtons().Any(static button => button.IsEnabled);

        public bool IsAvailable => _resolveButtons().Any(static button => button.IsAvailable);

        public IReadOnlyList<string> Items => _resolveButtons()
            .Select(ReadText)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        public void Apply(string itemText)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(itemText);
            var buttons = _resolveButtons();
            var matches = buttons
                .Where(candidate => string.Equals(ReadText(candidate), itemText, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new InvalidOperationException(buttons.Count == 0
                    ? $"Search history item '{itemText}' is not available for selection."
                    : $"Search history item '{itemText}' was not found.");
            }

            if (matches.Length > 1)
            {
                throw new InvalidOperationException($"Search history item '{itemText}' is ambiguous.");
            }

            if (!matches[0].IsAvailable || !matches[0].IsEnabled)
            {
                throw new InvalidOperationException($"Search history item '{itemText}' is not available for selection.");
            }

            matches[0].Invoke();
        }

        private static string ReadText(Button button)
        {
            return !string.IsNullOrWhiteSpace(button.Name)
                ? button.Name
                : button.Text;
        }
    }

    private sealed class HeadlessComboBoxControl : HeadlessControlBase<ComboBox>, IComboBoxControl, IReadableTextControl
    {
        public HeadlessComboBoxControl(ComboBox inner) : base(inner)
        {
        }

        public IReadOnlyList<IComboBoxItem> Items =>
            Inner.Items.Select(item => (IComboBoxItem)new HeadlessComboBoxItem(item)).ToArray();

        public IComboBoxItem? SelectedItem => Inner.SelectedItem is { } item ? new HeadlessComboBoxItem(item) : null;

        public string Text => SelectedItem?.Text ?? string.Empty;

        public int SelectedIndex
        {
            get => Inner.SelectedIndex;
            set => Inner.SelectedIndex = value;
        }

        public void SelectByIndex(int index)
        {
            Inner.Select(index);
        }

        public void Expand()
        {
            Inner.Expand();
        }
    }

    private sealed class HeadlessComboBoxItem : IComboBoxItem
    {
        private readonly ComboBoxItem _inner;

        public HeadlessComboBoxItem(ComboBoxItem inner)
        {
            _inner = inner;
        }

        public string Text => _inner.Text ?? string.Empty;

        public string Name => _inner.Name ?? Text;
    }

    private sealed class HeadlessRadioButtonControl : HeadlessControlBase<RadioButton>, IRadioButtonControl, IReadableTextControl
    {
        public HeadlessRadioButtonControl(RadioButton inner) : base(inner)
        {
        }

        public string Text => Inner.Text;

        public bool? IsChecked
        {
            get => Inner.IsChecked;
            set => Inner.IsChecked = value;
        }
    }

    private sealed class HeadlessToggleButtonControl : HeadlessControlBase<ToggleButton>, IToggleButtonControl, IReadableTextControl
    {
        public HeadlessToggleButtonControl(ToggleButton inner) : base(inner)
        {
        }

        public string Text => Inner.Text;

        public bool IsToggled => Inner.IsToggled;

        public void Toggle()
        {
            Inner.Toggle();
        }
    }

    private sealed class HeadlessSliderControl : HeadlessControlBase<Slider>, ISliderControl
    {
        public HeadlessSliderControl(Slider inner) : base(inner)
        {
        }

        public double Value
        {
            get => Inner.Value;
            set => Inner.Value = value;
        }
    }

    private sealed class HeadlessProgressBarControl : HeadlessControlBase<ProgressBar>, IProgressBarControl
    {
        public HeadlessProgressBarControl(ProgressBar inner) : base(inner)
        {
        }

        public double Value => Inner.Value;
    }

    private sealed class HeadlessCalendarControl : HeadlessControlBase<Calendar>, ICalendarControl
    {
        public HeadlessCalendarControl(Calendar inner) : base(inner)
        {
        }

        public IReadOnlyList<DateTime> SelectedDates => Inner.SelectedDates ?? Array.Empty<DateTime>();

        public void SelectDate(DateTime selectedDate)
        {
            Inner.SelectDate(selectedDate);
        }
    }

    private sealed class HeadlessDateTimePickerControl : HeadlessControlBase<DateTimePicker>, IDateTimePickerControl
    {
        public HeadlessDateTimePickerControl(DateTimePicker inner) : base(inner)
        {
        }

        public DateTime? SelectedDate
        {
            get => Inner.SelectedDate;
            set => Inner.SelectedDate = value;
        }
    }

    private sealed class HeadlessTimePickerControl : HeadlessControlBase<TimePicker>, ITimePickerControl
    {
        public HeadlessTimePickerControl(TimePicker inner) : base(inner)
        {
        }

        public TimeSpan? SelectedTime
        {
            get => Inner.SelectedTime;
            set => Inner.SelectedTime = value;
        }
    }

    private sealed class HeadlessExpanderControl : HeadlessControlBase<Expander>, IExpanderControl
    {
        public HeadlessExpanderControl(Expander inner) : base(inner)
        {
        }

        public bool IsExpanded => Inner.IsExpanded;

        public void Expand() => Inner.Expand();

        public void Collapse() => Inner.Collapse();
    }

    private static class HeadlessContextMenuRuntime
    {
        public static void Invoke(AvaloniaControl owner, IReadOnlyList<string> path, int timeoutMs)
        {
            var exactPath = MenuPathValue.Normalize(path);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "context-menu");
            var ownerAutomationId = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(
                () => AutomationProperties.GetAutomationId(owner) ?? owner.Name ?? owner.GetType().Name);
            UiWait.Until(
                () => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(
                    () => owner.IsEffectivelyEnabled),
                static enabled => enabled,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Context-menu owner '{ownerAutomationId}' did not become enabled.");

            var contextMenu = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(
                () => owner.ContextMenu);
            var menuFlyout = AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(
                () => owner.ContextFlyout as global::Avalonia.Controls.MenuFlyout);
            if (contextMenu is null && menuFlyout is null)
            {
                throw new InvalidOperationException(
                    $"Control '{ownerAutomationId}' does not expose a ContextMenu or MenuFlyout.");
            }

            try
            {
                if (contextMenu is not null)
                {
                    AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                    {
                        contextMenu.Open(owner);
                        owner.Dispatcher.RunJobs();
                        return true;
                    });
                    WaitUntilOpen(
                        () => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() => contextMenu.IsOpen),
                        budget);
                    HeadlessMenuControl.InvokePath(
                        () => WrapItems(contextMenu.Items),
                        exactPath,
                        budget);
                    return;
                }

                AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    menuFlyout!.ShowAt(owner);
                    owner.Dispatcher.RunJobs();
                    return true;
                });
                WaitUntilOpen(
                    () => AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() => menuFlyout!.IsOpen),
                    budget);
                HeadlessMenuControl.InvokePath(
                    () => WrapItems(menuFlyout!.Items),
                    exactPath,
                    budget);
            }
            finally
            {
                AppAutomation.Avalonia.Headless.Session.HeadlessRuntime.Dispatch(() =>
                {
                    contextMenu?.Close();
                    menuFlyout?.Hide();
                    owner.Dispatcher.RunJobs();
                    return true;
                });
            }
        }

        private static MenuItem[] WrapItems(IEnumerable items)
        {
            return items
                .OfType<global::Avalonia.Controls.MenuItem>()
                .Select(static item => new MenuItem(item))
                .ToArray();
        }

        private static void WaitUntilOpen(
            Func<bool> isOpen,
            UiOperationTimeoutBudget budget)
        {
            UiWait.Until(
                isOpen,
                static open => open,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                "The owner's context menu did not open.");
        }
    }

    private sealed class HeadlessMenuControl : HeadlessControlBase<Menu>, IMenuControl
    {
        public HeadlessMenuControl(Menu inner) : base(inner)
        {
        }

        public IReadOnlyList<IMenuItemControl> Items => Inner.Items
            .Select(static item => (IMenuItemControl)new HeadlessMenuItemControl(item)).ToArray();

        public void Dismiss() => Inner.Dismiss();

        public void InvokeItem(IReadOnlyList<string> path, int timeoutMs)
        {
            var exactPath = MenuPathValue.Normalize(path);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "menu");
            UiWait.Until(
                () => Inner.IsEnabled,
                static enabled => enabled,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu '{AutomationId}' did not become enabled.");
            InvokePath(() => Inner.Items, exactPath, budget);
        }

        internal static void InvokePath(
            Func<MenuItem[]> rootItems,
            IReadOnlyList<string> exactPath,
            UiOperationTimeoutBudget budget)
        {
            Func<MenuItem[]> currentItems = rootItems;
            var openedItems = new List<MenuItem>();
            try
            {
                for (var index = 0; index < exactPath.Count; index++)
                {
                    var caption = exactPath[index];
                    var item = FindUniqueItem(currentItems, caption, budget.Remaining);
                    if (index == exactPath.Count - 1)
                    {
                        item.Invoke();
                        return;
                    }

                    if (!item.IsEnabled)
                    {
                        throw new InvalidOperationException($"Menu item '{caption}' is disabled.");
                    }

                    item.Expand();
                    UiWait.Until(
                        () => item.IsExpanded,
                        static expanded => expanded,
                        new UiWaitOptions
                        {
                            Timeout = budget.Remaining,
                            PollInterval = TimeSpan.FromMilliseconds(50)
                        },
                        $"Menu item '{caption}' did not open its submenu.");
                    openedItems.Add(item);
                    currentItems = () => item.Items;
                }
            }
            finally
            {
                for (var index = openedItems.Count - 1; index >= 0; index--)
                {
                    openedItems[index].Collapse();
                }
            }
        }

        private static MenuItem FindUniqueItem(
            Func<MenuItem[]> itemSource,
            string caption,
            TimeSpan timeout)
        {
            var matches = UiWait.Until(
                () => itemSource()
                    .Where(item => string.Equals(item.Name, caption, StringComparison.Ordinal))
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

    }

    private sealed class HeadlessMenuItemControl : HeadlessControlBase<MenuItem>, IMenuItemControl
    {
        public HeadlessMenuItemControl(MenuItem inner) : base(inner)
        {
        }

        public void Invoke(int timeoutMs)
        {
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "menu-item");
            UiWait.Until(
                () => Inner.IsEnabled,
                static enabled => enabled,
                new UiWaitOptions
                {
                    Timeout = budget.Remaining,
                    PollInterval = TimeSpan.FromMilliseconds(50)
                },
                $"Menu item '{AutomationId}' did not become enabled.");
            Inner.Invoke();
        }
    }

    private sealed class HeadlessSpinnerControl : HeadlessControlBase<Spinner>, ISpinnerControl, IAppliedSpinnerValueControl
    {
        public HeadlessSpinnerControl(Spinner inner) : base(inner)
        {
        }

        public double Value
        {
            get => Inner.Value;
            set => Inner.Value = value;
        }

        public double? ReadAppliedValue() => Inner.ReadAppliedValue();
    }

    private sealed class HeadlessTabControl : HeadlessControlBase<Tab>, ITabControl
    {
        public HeadlessTabControl(Tab inner) : base(inner)
        {
        }

        public IReadOnlyList<ITabItemControl> Items =>
            Inner.Items.Select(item => (ITabItemControl)new HeadlessTabItemControl(item)).ToArray();

        public void SelectTabItem(string itemText)
        {
            Inner.SelectTabItem(itemText);
        }
    }

    private sealed class HeadlessTabItemControl : HeadlessControlBase<TabItem>, ITabItemControl, IReadableTextControl
    {
        public HeadlessTabItemControl(TabItem inner) : base(inner)
        {
        }

        public string Text => Inner.Text;

        public bool IsSelected => Inner.IsSelected;

        public void SelectTab()
        {
            Inner.Select();
        }
    }

    private sealed class HeadlessTreeControl : HeadlessControlBase<Tree>, ITreeControl
    {
        public HeadlessTreeControl(Tree inner) : base(inner)
        {
        }

        public IReadOnlyList<ITreeItemControl> Items =>
            Inner.Items.Select(item => (ITreeItemControl)new HeadlessTreeItemControl(item)).ToArray();

        public ITreeItemControl? SelectedTreeItem => Inner.SelectedTreeItem is null
            ? null
            : new HeadlessTreeItemControl(Inner.SelectedTreeItem);
    }

    private sealed class HeadlessTreeItemControl : HeadlessControlBase<TreeItem>, ITreeItemControl, IReadableTextControl
    {
        public HeadlessTreeItemControl(TreeItem inner) : base(inner)
        {
        }

        public bool IsSelected
        {
            get => Inner.IsSelected;
            set => Inner.IsSelected = value;
        }

        public string Text => Inner.Text ?? Name;

        public IReadOnlyList<ITreeItemControl> Items =>
            Inner.Items.Select(item => (ITreeItemControl)new HeadlessTreeItemControl(item)).ToArray();

        public void Expand()
        {
            Inner.Expand();
        }

        public void SelectNode()
        {
            Inner.Select();
        }
    }

}
