using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel;
using AppAutomation.Avalonia.Headless.Session;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace AppAutomation.Avalonia.Headless.Automation;

public sealed partial class HeadlessControlResolver
{
    private sealed class HeadlessGridSortRuntime(AutomationElement element) : IGridSortRuntime
    {
        public void EnsureSort(GridSortParts parts, GridSortTarget target, GridSortDirection direction,
            UiOperationTimeoutBudget budget)
        {
            _ = budget.Remaining;
            var scope = HeadlessRuntime.Dispatch(() =>
            {
                var bound = new GridSortVisualScope(element.Control, parts);
                if (element.PointerIntent is { } intent && !ReferenceEquals(bound.Owner, TopLevel.GetTopLevel(intent.SearchRoot)))
                    throw new InvalidOperationException("The grid is not attached to the resolved window.");
                return bound;
            });
            var preparation = new HeadlessPointerPreparation(element.PointerIntent, () => budget.Remaining);
            GridSortOperation.Ensure(target.Key, direction, budget,
                () => HeadlessRuntime.Dispatch(scope.Read),
                before => HeadlessRuntime.Dispatch(() => ClickHeader(scope, target, before, preparation, budget)));
        }

        private static void ClickHeader(GridSortVisualScope scope, GridSortTarget target, GridSortStatus before,
            HeadlessPointerPreparation preparation, UiOperationTimeoutBudget budget)
        {
            RequireUnchanged();
            var header = FindHeader();
            if (header is not null && !HasArea(Bounds(header)))
            {
                header.BringIntoView();
                RefreshLayout();
                header = FindHeader();
            }
            if (header is null || !HasArea(Bounds(header)))
                header = RevealWithScrollBar();
            if (header is null || !HasArea(Bounds(header)) || !header.IsEffectivelyEnabled)
                throw new InvalidOperationException($"Grid sort header '{target.Key}' is not visible and enabled.");

            var point = Bounds(header).Center;
            scope.Owner.MouseMove(point, RawInputModifiers.None);
            RequireUnchanged();
            if (!ReferenceEquals(FindHeader(), header) || !Bounds(header).Contains(point)
                || !GridSortVisualScope.OwnsHeaderHit(header, scope.Owner.InputHitTest(point) as Visual))
                throw new InvalidOperationException($"Grid sort header '{target.Key}' moved or is covered.");
            preparation.RequireOriginalHit(header, scope.Owner, point);
            _ = budget.Remaining;
            try { scope.Owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None); }
            finally { scope.Owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None); }
            scope.Owner.Dispatcher.RunJobs();

            void RequireUnchanged()
            {
                _ = budget.Remaining;
                GridSortOperation.RequireUnchanged(before, scope.Read());
            }

            Rect Bounds(Control control) => HeadlessPointerPreparation.VisibleBounds(control, scope.Owner)
                .Intersect(HeadlessPointerPreparation.VisibleBounds(scope.Grid, scope.Owner));

            Control? FindHeader()
            {
                var candidates = scope.Grid.GetVisualDescendants().OfType<Control>()
                    .Where(c => c.IsEffectivelyVisible
                        && GridSortVisualScope.ReadHeaderKey(c, target.AddressProperty) == target.Address.Path[0].Name
                        && GridSortVisualScope.OwnsHeader(scope.Grid, c)).Take(2).ToArray();
                return candidates.Length > 1
                    ? throw new InvalidOperationException($"Grid sort header '{target.Key}' is ambiguous.")
                    : candidates.SingleOrDefault();
            }

            void RefreshLayout()
            {
                scope.Owner.UpdateLayout();
                scope.Owner.Dispatcher.RunJobs();
                RequireUnchanged();
            }

            Control? RevealWithScrollBar()
            {
                var bars = scope.Grid.GetVisualDescendants().OfType<ScrollBar>()
                    .Where(bar => bar.Orientation == Orientation.Horizontal && bar.IsEffectivelyVisible
                        && bar.IsEffectivelyEnabled && bar.Maximum > bar.Minimum
                        && GridSortVisualScope.OwnsHeader(scope.Grid, bar)).Take(2).ToArray();
                if (bars.Length != 1) return null;
                var bar = bars[0];
                var original = bar.Value;
                var revealed = false;
                Exception? revealError = null;
                try
                {
                    bar.SetCurrentValue(RangeBase.ValueProperty, bar.Minimum);
                    RefreshLayout();
                    while (true)
                    {
                        if (FindHeader() is { } visible && HasArea(Bounds(visible)))
                        {
                            revealed = true;
                            return visible;
                        }
                        var previous = bar.Value;
                        if (previous >= bar.Maximum || !ReferenceEquals(TopLevel.GetTopLevel(bar), scope.Owner)) break;
                        var increment = bar.LargeChange > 0 ? bar.LargeChange : bar.SmallChange;
                        if (increment <= 0) break;
                        bar.SetCurrentValue(RangeBase.ValueProperty, Math.Min(bar.Maximum, previous + increment));
                        RefreshLayout();
                        if (bar.Value <= previous) break;
                    }
                    return null;
                }
                catch (Exception error)
                {
                    revealError = error;
                    throw;
                }
                finally
                {
                    try
                    {
                        if (!revealed && bar.Value != original
                            && ReferenceEquals(TopLevel.GetTopLevel(scope.Grid), scope.Owner)
                            && GridSortVisualScope.OwnsHeader(scope.Grid, bar))
                        {
                            bar.SetCurrentValue(RangeBase.ValueProperty, original);
                            scope.Owner.UpdateLayout();
                        }
                    }
                    catch (Exception cleanupError) when (revealError is not null)
                    {
                        revealError.Data["AppAutomation.CleanupException"] = cleanupError;
                    }
                }
            }
        }

        private static bool HasArea(Rect bounds) => bounds.Width > 0 && bounds.Height > 0;
    }
}
