using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace AppAutomation.Avalonia;

internal static class GridHeaderViewport
{
    internal static bool IsAtStart(Control grid, IEnumerable<Control> headers)
    {
        // A page scroll may crop the leading groups even when the grid's own offset is zero.
        foreach (var ancestor in grid.GetVisualAncestors())
        {
            if ((ancestor.ClipToBounds || ancestor is ScrollViewer)
                && grid.TranslatePoint(default, ancestor) is not { Y: >= 0 })
                return false;
        }

        // Native grids can move the group headers through a ScrollViewer owned by the grid's
        // template even when the headers are not visual descendants of that ScrollViewer.
        var templateViewports = grid.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(viewer => viewer.IsEffectivelyVisible && ReferenceEquals(viewer.TemplatedParent, grid));
        var headerViewports = headers.SelectMany(header => header.GetVisualAncestors()
            .TakeWhile(parent => !ReferenceEquals(parent, grid)).OfType<ScrollViewer>());
        return templateViewports.Concat(headerViewports).Distinct()
            .All(static viewer => double.IsFinite(viewer.Offset.Y) && viewer.Offset.Y <= 0);
    }
}
