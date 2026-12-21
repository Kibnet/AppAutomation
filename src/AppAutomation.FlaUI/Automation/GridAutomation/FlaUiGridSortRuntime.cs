using System.Diagnostics;
using System.Drawing;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Input;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver
{
    private sealed class FlaUiGridSortRuntime(Window window, AutomationElement grid, Func<AutomationElement> resolveGrid)
        : IGridSortRuntime
    {
        private readonly FlaUiPointerPreparation? _preparation = FlaUiPointerPreparation.Capture();

        public void EnsureSort(GridSortParts parts, GridSortTarget target, GridSortDirection direction,
            UiOperationTimeoutBudget budget)
        {
            _ = budget.Remaining;
            using var preparation = FlaUiPointerPreparation.EnterCaptured(_preparation);
            var scope = FindAncestors(grid)
                .Where(element => element.Properties.AutomationId.ValueOrDefault == parts.ScopeAutomationId)
                .Take(2).ToArray();
            if (scope.Length != 1)
                throw new InvalidOperationException($"The grid does not expose exactly one sort scope '{parts.ScopeAutomationId}'.");

            var owner = scope[0];
            var statuses = owner.FindAllDescendants(factory => factory.ByAutomationId(parts.StatusAutomationId)).Distinct().ToArray();
            if (statuses.Length != 1 || statuses[0].Equals(grid))
                throw new InvalidOperationException($"Expected one separate grid sort status '{parts.StatusAutomationId}' in its scope.");
            var status = statuses[0];
            var process = window.Properties.ProcessId.Value;
            var nativeWindow = DesktopPointerTargetResolver.FindWindow(window);
            if (grid.Properties.ProcessId.Value != process || status.Properties.ProcessId.Value != process
                || DesktopPointerTargetResolver.FindWindow(grid) != nativeWindow
                || DesktopPointerTargetResolver.FindWindow(status) != nativeWindow)
                throw new InvalidOperationException("The grid sort status must belong to the same window as the grid.");

            GridSortOperation.Ensure(target.Key, direction, budget, Read, Click);

            GridSortStatus Read()
            {
                if (!grid.IsAvailable || grid.IsOffscreen || !status.IsAvailable
                    || owner.Properties.AutomationId.ValueOrDefault != parts.ScopeAutomationId
                    || status.Properties.AutomationId.ValueOrDefault != parts.StatusAutomationId
                    || !FindAncestors(grid).Contains(owner) || !FindAncestors(status).Contains(owner))
                    throw new InvalidOperationException("The grid or its sort status left the original scope.");
                return GridSortStatus.Parse(status.Properties.ItemStatus.ValueOrDefault, parts.StatusAutomationId);
            }

            void Click(GridSortStatus before)
            {
                var property = target.AddressProperty switch
                {
                    GridRowAutomationProperty.ItemStatus => grid.Automation.PropertyLibrary.Element.ItemStatus,
                    GridRowAutomationProperty.HelpText => grid.Automation.PropertyLibrary.Element.HelpText,
                    GridRowAutomationProperty.AutomationId => grid.Automation.PropertyLibrary.Element.AutomationId,
                    _ => null
                };
                var field = target.Address.Path[0].Name;
                var factory = grid.Automation.ConditionFactory;
                ConditionBase condition = factory.ByAutomationId(field).And(factory.ByControlType(ControlType.HeaderItem));
                if (property is not null)
                    condition = condition.Or(new PropertyCondition(property, target.Address.ToAutomationValue()));

                AutomationElement? FindHeader()
                {
                    _ = budget.Remaining;
                    var matches = grid.FindAllDescendants(condition).Distinct().Where(element =>
                    {
                        if (!OwnsHeader(grid, element)) return false;
                        var serialized = target.AddressProperty switch
                        {
                            GridRowAutomationProperty.ItemStatus => element.Properties.ItemStatus.ValueOrDefault,
                            GridRowAutomationProperty.HelpText => element.Properties.HelpText.ValueOrDefault,
                            GridRowAutomationProperty.AutomationId => element.Properties.AutomationId.ValueOrDefault,
                            _ => null
                        };
                        var address = GridHeaderSelector.FromAutomationValue(serialized);
                        return address is not null ? address.Equals(target.Address)
                            : element.Properties.ControlType.ValueOrDefault == ControlType.HeaderItem
                                && element.Properties.AutomationId.ValueOrDefault == field;
                    }).Take(2).ToArray();
                    return matches.Length > 1
                        ? throw new InvalidOperationException($"Grid sort header '{target.Key}' is ambiguous.")
                        : matches.SingleOrDefault();
                }

                using var dpi = WindowsPointerBackend.PhysicalDpiScope.Enter();
                RequireUnchanged();
                var header = FindHeader();
                if (header is not null && !HasArea(Bounds(header)) && header.Patterns.ScrollItem.TryGetPattern(out var scroll))
                {
                    _ = budget.Remaining;
                    BorrowedWindowScope.Send(header, () => scroll.ScrollIntoView());
                }
                header = FindHeader();
                if (header is null || !HasArea(Bounds(header)))
                {
                    // Use the native grid's scoped horizontal reveal, with an exact-header predicate,
                    // not the caption fallback used for read-only header text.
                    new FlaUiVisualGridControl(window, grid.AutomationId, gridRoot: grid).RevealSortHeader(
                        target.Key, budget, () => ViewportHeader() is { } candidate && HasArea(Bounds(candidate)),
                        () => ViewportHeader() is { } candidate ? candidate.BoundingRectangle : Rectangle.Empty);
                    header = FindHeader();
                }
                if (header is null || !HasArea(Bounds(header)) || !header.IsEnabled)
                    throw new InvalidOperationException($"Grid sort header '{target.Key}' is not visible and enabled.");

                var point = default(Point);
                AutomationElement? resolvedHeader = null;
                DesktopPointer.ClickAt(ResolveVisible,
                    candidate =>
                    {
                        var bounds = Bounds(candidate);
                        point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                        resolvedHeader = candidate;
                        return point;
                    }, new PointerClickOptions { Timeout = budget.Remaining, RejectInteractiveDescendantHit = true },
                    header, () =>
                    {
                        var fresh = ResolveVisible();
                        if (!fresh.Equals(resolvedHeader) || !Bounds(fresh).Contains(point)
                            || FindAncestorsAtPoint(point).TakeWhile(hit => !hit.Equals(fresh))
                                .Any(hit => hit.Properties.ControlType.ValueOrDefault == ControlType.Thumb))
                            throw new InvalidOperationException($"Grid sort header '{target.Key}' moved before the click.");
                    }, reason: "exact grid sort header click");

                IEnumerable<AutomationElement> FindAncestorsAtPoint(Point hitPoint)
                {
                    if (grid.Automation.FromPoint(hitPoint) is not { } hit) return [];
                    return FindAncestors(hit).Prepend(hit);
                }

                AutomationElement? ViewportHeader()
                {
                    RequireUnchanged();
                    return FindHeader();
                }

                AutomationElement ResolveVisible()
                {
                    if (!grid.Equals(resolveGrid()))
                        throw new InvalidOperationException("The grid instance changed before sort input.");
                    var candidate = ViewportHeader();
                    return candidate is not null && candidate.IsEnabled && HasArea(Bounds(candidate))
                        ? candidate
                        : throw new InvalidOperationException($"Grid sort header '{target.Key}' is no longer clickable.");
                }

                void RequireUnchanged()
                {
                    _ = budget.Remaining;
                    GridSortOperation.RequireUnchanged(before, Read());
                }
            }
        }

        private Rectangle Bounds(AutomationElement header) => header.IsOffscreen
            ? Rectangle.Empty : Rectangle.Intersect(grid.BoundingRectangle, header.BoundingRectangle);

        private static bool HasArea(Rectangle bounds) => bounds.Width > 0 && bounds.Height > 0;

        private static bool OwnsHeader(AutomationElement grid, AutomationElement header)
        {
            foreach (var parent in FindAncestors(header))
            {
                if (parent.Equals(grid)) return true;
                if (parent.Properties.ControlType.ValueOrDefault is ControlType.DataGrid or ControlType.Table) return false;
            }
            return false;
        }

        private static IEnumerable<AutomationElement> FindAncestors(AutomationElement child)
        {
            for (var parent = child.Parent; parent is not null; parent = parent.Parent)
                yield return parent;
        }
    }

    private sealed partial class FlaUiVisualGridControl
    {
        internal void RevealSortHeader(string columnKey, UiOperationTimeoutBudget budget, Func<bool> visible,
            Func<Rectangle> bounds) =>
            EnsureNativeColumnVisible(columnKey, Stopwatch.StartNew(), budget.RemainingMilliseconds,
                targetIsVisible: visible, targetBounds: bounds, allowUserInput: false);
    }
}
