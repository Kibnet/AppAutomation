using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Internal.AutomationModel;
using AppAutomation.Avalonia.Headless.Session;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CheckBox = Avalonia.Controls.CheckBox;

namespace AppAutomation.Avalonia.Headless.Automation;

public sealed partial class HeadlessControlResolver
{
    private AutomationElement FindVirtualizedElement(UiControlDefinition definition) => HeadlessRuntime.Dispatch(() =>
    {
        var window = _window.Native;
        var id = definition.VirtualizedSearch!.ScrollId;
        var control = VirtualizedTraversal.Find<Control>(definition, Read, Move);
        return AutomationElement.WrapControl(control);

        ScrollViewer Viewer()
        {
            var scope = definition.Scope!;
            var parent = VirtualizedTraversal.One(window.GetVisualDescendants().OfType<Control>()
                .Where(c => MatchesLocator(c, scope)), "parent", scope.LocatorValue);
            var viewer = VirtualizedTraversal.One(parent.GetVisualDescendants().OfType<Control>()
                .Where(c => AutomationProperties.GetAutomationId(c) == id), "scroll viewer", id);
            if (viewer is not ScrollViewer scroll || !scroll.IsEffectivelyVisible)
                throw new InvalidOperationException($"'{id}' is not a visible scroll viewer.");
            definition.Lookup!.CheckOwner((window, parent, viewer));
            return scroll;
        }

        VirtualizedFrame<Control> Read()
        {
            var viewer = Viewer();
            var extent = Math.Max(viewer.Extent.Height, viewer.Viewport.Height);
            var position = new VirtualizedPosition(viewer.Offset.Y / extent, viewer.Viewport.Height / extent);
            var targets = viewer.GetVisualDescendants().OfType<Control>()
                .Where(c => AutomationProperties.GetAutomationId(c) == definition.LocatorValue);
            Control? candidate = null;
            VirtualizedHit hit = default;
            foreach (var target in targets)
            {
                if (!target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0 ||
                    target.TranslatePoint(default, viewer) is not { } origin)
                    continue;
                if (origin.X >= viewer.Viewport.Width || origin.X + target.Bounds.Width <= 0 ||
                    origin.Y >= viewer.Viewport.Height || origin.Y + target.Bounds.Height <= 0)
                    continue;
                if (candidate is not null)
                    throw VirtualizedTraversal.Duplicate(definition.LocatorValue);
                if (definition.ControlType == UiControlType.CheckBox && target is not CheckBox)
                    throw new UiControlResolutionException(UiControlResolutionFailure.TypeMismatch,
                        $"'{definition.LocatorValue}' is not a check box.");
                candidate = target;
                hit = new(position, (viewer.Offset.Y + origin.Y) / extent,
                    (viewer.Offset.Y + origin.Y + target.Bounds.Height) / extent);
            }
            return new(position, candidate, hit);
        }

        void Move(double offset)
        {
            var viewer = Viewer();
            viewer.Offset = new Vector(viewer.Offset.X, offset * viewer.Extent.Height);
            viewer.UpdateLayout();
            viewer.Dispatcher.RunJobs();
            viewer.UpdateLayout();
        }
    });
}
