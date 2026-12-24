using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Input;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;

namespace AppAutomation.FlaUI.Automation;

public sealed partial class FlaUiControlResolver
{
    private AutomationElement FindVirtualizedElement(UiControlDefinition definition)
    {
        var scope = definition.Scope!;
        var id = definition.VirtualizedSearch!.ScrollId;
        var scopeCondition = CreateLocatorCondition(_conditionFactory, scope.LocatorValue, scope.LocatorKind, scope.FallbackToName);
        var viewerCondition = _conditionFactory.ByAutomationId(id);
        var targetCondition = _conditionFactory.ByAutomationId(definition.LocatorValue);
        return VirtualizedTraversal.Find<AutomationElement>(definition, Read, Move);

        (AutomationElement Viewer, IScrollPattern Pattern) Viewer()
        {
            BorrowedWindowScope.Current?.Verify();
            var card = VirtualizedTraversal.One(_window.FindAll(TreeScope.Subtree, scopeCondition),
                "parent", scope.LocatorValue);
            var viewer = VirtualizedTraversal.One(card.FindAllDescendants(viewerCondition), "scroll viewer", id);
            definition.Lookup!.CheckOwner((Identity(_window), Identity(card), Identity(viewer)));
            if (viewer.IsOffscreen || !viewer.Patterns.Scroll.TryGetPattern(out var pattern))
                throw new InvalidOperationException($"'{id}' is not an available UIA scroll viewer.");
            return (viewer, pattern);
        }

        VirtualizedFrame<AutomationElement> Read()
        {
            var (viewer, scroll) = Viewer();
            var view = scroll.VerticallyScrollable.Value ? scroll.VerticalViewSize.Value / 100 : 1;
            var offset = view == 1 ? 0 : (1 - view) * scroll.VerticalScrollPercent.Value / 100;
            var position = new VirtualizedPosition(offset, view);
            var bounds = viewer.BoundingRectangle;
            if (bounds.Height <= 0)
                throw new InvalidOperationException($"'{id}' has no usable viewport.");
            VirtualizedHit hit = default;
            AutomationElement? candidate = null;
            foreach (var target in viewer.FindAllDescendants(targetCondition))
            {
                var rect = target.BoundingRectangle;
                if (!bounds.IntersectsWith(rect) || target.IsOffscreen)
                    continue;
                if (candidate is not null)
                    throw VirtualizedTraversal.Duplicate(definition.LocatorValue);
                if (definition.ControlType == UiControlType.CheckBox && target.ControlType != ControlType.CheckBox)
                    throw new UiControlResolutionException(UiControlResolutionFailure.TypeMismatch,
                        $"'{definition.LocatorValue}' is not a check box.");
                candidate = target;
                hit = new(position, offset + (rect.Top - bounds.Top) * view / bounds.Height,
                    offset + (rect.Bottom - bounds.Top) * view / bounds.Height);
            }
            return new(position, candidate, hit);
        }

        void Move(double offset)
        {
            var (viewer, scroll) = Viewer();
            var range = 1 - scroll.VerticalViewSize.Value / 100;
            if (range <= 0)
                throw new InvalidOperationException($"'{id}' lost its scroll range.");
            var requested = Math.Clamp(offset / range * 100, 0, 100);
            BorrowedWindowScope.Send(viewer, () => scroll.SetScrollPercent(-1, requested));
        }

        static string Identity(AutomationElement element) =>
            element.Properties.RuntimeId.Value is { Length: > 0 } runtimeId
                ? string.Join(".", runtimeId)
                : throw new InvalidOperationException("The scroll scope has no UIA runtime identity.");
    }
}
