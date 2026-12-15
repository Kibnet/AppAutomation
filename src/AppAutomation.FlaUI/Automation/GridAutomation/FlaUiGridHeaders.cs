using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Automation.GridAutomation;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver
{
    private sealed partial class FlaUiVisualGridControl
    {
        public string ReadHeaderText(GridHeaderSelector selector, int timeoutMs = 5000,
            GridHeaderContextDefinition? context = null)
        {
            ArgumentNullException.ThrowIfNull(selector);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            context ??= new GridHeaderContextDefinition();
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "read grid header");
            var candidates = ReadHeaderMetadata(selector, context, budget);
            if (candidates.Count == 0 && selector.Kind != GridHeaderKind.Column)
                throw new InvalidOperationException($"Grid '{AutomationId}' header '{selector}' does not publish its complete UIA address. "
                    + "Expose the semantic address on the real header peer and declare HeaderContext.RuntimeAddressProperty; "
                    + "in-process group metadata alone cannot identify a UIA target.");
            return GridHeaderMetadataReader.ResolveText(candidates, selector, AutomationId);
        }

        public GridHeaderSelector CaptureFirstGroup(IReadOnlyList<string> fields, int timeoutMs = 5000,
            GridHeaderContextDefinition? context = null) => CaptureGroup(fields, timeoutMs, context,
                headers => GridHeaderMetadataReader.FirstGroup(headers, fields, AutomationId), "an available group");

        public GridHeaderSelector CaptureGroupAt(IReadOnlyList<string> fields, int position, int expectedCount,
            int timeoutMs = 5000, GridHeaderContextDefinition? context = null) => CaptureGroup(fields, timeoutMs, context,
                headers => GridHeaderMetadataReader.GroupAt(headers, fields, position, expectedCount, AutomationId),
                $"group {position + 1} of {expectedCount} available groups", ordered: true);

        private GridHeaderSelector CaptureGroup(IReadOnlyList<string> fields, int timeoutMs, GridHeaderContextDefinition? context,
            Func<IReadOnlyList<GridHeaderMetadata>, GridHeaderSelector?> find, string expected, bool ordered = false)
        {
            ArgumentNullException.ThrowIfNull(fields);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
            var budget = UiOperationTimeoutBudget.Start(timeoutMs, "capture available grid group");
            context ??= new GridHeaderContextDefinition();
            return UiWait.Until(() => find(ReadHeaderMetadata(null, context, budget, ordered)),
                static address => address is not null,
                new UiWaitOptions { Timeout = budget.Remaining, PollInterval = TimeSpan.FromMilliseconds(25) },
                $"Grid '{AutomationId}' did not expose {expected} for '{string.Join(" / ", fields)}'.")!;
        }

        private IReadOnlyList<GridHeaderMetadata> ReadHeaderMetadata(GridHeaderSelector? selector,
            GridHeaderContextDefinition context, UiOperationTimeoutBudget budget, bool ordered = false)
        {
            var (root, elements) = ReadTransientUiaLookup(() =>
            {
                var currentRoot = FindGridRoot(budget)
                    ?? throw new InvalidOperationException($"Grid '{AutomationId}' was not found.");
                if (ordered) RequireLeadingHeaderViewport(currentRoot, budget);
                ConditionBase condition = selector?.Kind == GridHeaderKind.Column
                    ? currentRoot.Automation.ConditionFactory.ByControlType(ControlType.HeaderItem)
                    : new BoolCondition(false);
                if (context.RuntimeAddressProperty is { } property)
                {
                    var properties = currentRoot.Automation.PropertyLibrary.Element;
                    var addressProperty = property switch
                    {
                        GridRowAutomationProperty.AutomationId => properties.AutomationId,
                        GridRowAutomationProperty.ItemStatus => properties.ItemStatus,
                        GridRowAutomationProperty.HelpText => properties.HelpText,
                        _ => throw new InvalidOperationException($"Unsupported header address property '{property}'.")
                    };
                    ConditionBase published = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
                        ? new PropertyCondition(addressProperty, GridHeaderSelector.AutomationValuePrefix, PropertyConditionFlags.MatchSubstring)
                        : new NotCondition(new PropertyCondition(addressProperty, string.Empty));
                    condition = condition.Or(published);
                }
                _ = budget.RemainingMilliseconds;
                return (currentRoot, currentRoot.FindAllDescendants(condition));
            }, () => budget.Remaining, () => _gridRoot = null);
            var candidates = new List<GridHeaderMetadata>();
            var captionCandidates = new List<GridHeaderMetadata>();
            var viewport = ordered ? TryRead(() => root.BoundingRectangle) : default;
            foreach (var element in elements)
            {
                _ = budget.RemainingMilliseconds;
                var top = double.NaN;
                if (ordered)
                {
                    var bounds = TryRead(() => element.BoundingRectangle);
                    if (bounds.Width <= 0 || bounds.Height <= 0 || !viewport.IntersectsWith(bounds)
                        || TryRead(() => element.IsOffscreen)) continue;
                    top = bounds.Top;
                }
                else if (selector is null && !HasVisibleBounds(element)) continue;
                // Не переносим in-process reflection в UIA и не угадываем родителя по соседней data-row.
                if (context.RuntimeAddressProperty is { } property)
                {
                    var serialized = ReadHeaderProperty(element, property);
                    var address = GridHeaderSelector.FromAutomationValue(serialized);
                    if (address is not null)
                    {
                        if (BelongsToGrid(element, root))
                            candidates.Add(new(element, address, TryRead(() => element.Name), null, top));
                        continue;
                    }
                }
                if (selector?.Kind != GridHeaderKind.Column
                    || TryRead(() => element.ControlType) != ControlType.HeaderItem) continue;
                var field = selector.Path[0].Name;
                var name = TryRead(() => element.Name);
                var caption = context.RuntimeColumnNames?.GetValueOrDefault(field) ?? field;
                if (!BelongsToGrid(element, root)) continue;
                if (string.Equals(TryRead(() => element.AutomationId), field, StringComparison.Ordinal))
                    candidates.Add(new(element, selector, name, null));
                else if (string.Equals(name, caption, StringComparison.Ordinal))
                    captionCandidates.Add(new(element, selector, name, null));
            }
            if (selector is not null && !candidates.Any(candidate => selector.Equals(candidate.Selector)))
                candidates.AddRange(captionCandidates);
            if (ordered) RequireLeadingHeaderViewport(root, budget);
            _ = budget.RemainingMilliseconds;
            return candidates;
        }

        private void RequireLeadingHeaderViewport(AutomationElement root, UiOperationTimeoutBudget budget)
        {
            _ = budget.RemainingMilliseconds;
            var scroll = ReadGridScrollState(root, includeNavigationControls: false, requireViewportEvidence: true);
            var atStart = HasNoVerticalScrollControls(scroll) || IsGridScrollAtBoundary(scroll, forward: false);
            if (atStart && scroll.RangeValuePattern is { } range)
            {
                atStart = GridScrollBoundary.IsReached(null, null, TryRead(() => (double?)range.Minimum.Value),
                    TryRead(() => (double?)range.Maximum.Value), TryRead(() => (double?)range.Value.Value), forward: false);
            }

            var gridBounds = TryRead(() => root.BoundingRectangle);
            atStart &= gridBounds.Height > 0;
            for (var parent = TryRead(() => root.Parent); atStart && parent is not null; parent = TryRead(() => parent.Parent))
            {
                _ = budget.RemainingMilliseconds;
                if (TryRead(() => parent.ControlType) == ControlType.Window) break;
                if (TryReadVerticalScrollPattern(parent) is null) continue;
                var bounds = TryRead(() => parent.BoundingRectangle);
                atStart = bounds.Height > 0 && gridBounds.Top >= bounds.Top;
            }

            GridHeaderMetadataReader.RequireLeadingViewport(atStart, AutomationId);
        }

        private static bool BelongsToGrid(AutomationElement element, AutomationElement root, bool excludeRowContents = false)
        {
            for (var parent = TryRead(() => element.Parent); parent is not null; parent = TryRead(() => parent.Parent))
            {
                if (parent.Equals(root)) return true;
                var type = TryRead(() => parent.ControlType);
                if (type is ControlType.DataGrid or ControlType.Table
                    || excludeRowContents && type is (ControlType.DataItem or ControlType.ListItem or ControlType.Edit or ControlType.HeaderItem))
                    return false;
            }
            return false;
        }

        private static string? ReadHeaderProperty(AutomationElement element, GridRowAutomationProperty property) => property switch
        {
            GridRowAutomationProperty.AutomationId => TryRead(() => element.AutomationId),
            GridRowAutomationProperty.Name => throw new InvalidOperationException("The header Name is reserved for displayed text, not a serialized address."),
            GridRowAutomationProperty.ItemStatus => TryRead(() => element.FrameworkAutomationElement.ItemStatus.Value),
            GridRowAutomationProperty.HelpText => TryRead(() => element.FrameworkAutomationElement.HelpText.Value),
            _ => throw new InvalidOperationException($"Unsupported header property '{property}'.")
        };
    }
}
