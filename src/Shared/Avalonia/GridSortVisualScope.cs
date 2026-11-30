using AppAutomation.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace AppAutomation.Avalonia;

// Headless and Recorder consume the same read-only publication and header identities.
internal sealed class GridSortVisualScope
{
    private readonly GridSortParts _parts;

    internal GridSortVisualScope(Control grid, GridSortParts parts)
    {
        Grid = grid;
        _parts = parts;
        var scopes = grid.GetVisualAncestors().OfType<Control>()
            .Where(c => AutomationProperties.GetAutomationId(c) == parts.ScopeAutomationId).Take(2).ToArray();
        if (scopes.Length != 1)
            throw new InvalidOperationException($"The grid does not have exactly one sort scope '{parts.ScopeAutomationId}'.");
        Scope = scopes[0];
        Owner = TopLevel.GetTopLevel(grid)
            ?? throw new InvalidOperationException("The grid does not have an owning window.");
        var statuses = Scope.GetVisualDescendants().OfType<Control>()
            .Where(c => AutomationProperties.GetAutomationId(c) == parts.StatusAutomationId).Take(2).ToArray();
        if (statuses.Length != 1 || ReferenceEquals(statuses[0], grid))
            throw new InvalidOperationException($"Expected one separate grid sort status '{parts.StatusAutomationId}' in its scope.");
        Status = statuses[0];
    }

    internal Control Grid { get; }
    internal Control Scope { get; }
    internal Control Status { get; }
    internal TopLevel Owner { get; }

    internal GridSortStatus Read()
    {
        if (!Grid.IsEffectivelyVisible
            || !ReferenceEquals(TopLevel.GetTopLevel(Grid), Owner)
            || !ReferenceEquals(TopLevel.GetTopLevel(Status), Owner)
            || AutomationProperties.GetAutomationId(Scope) != _parts.ScopeAutomationId
            || AutomationProperties.GetAutomationId(Status) != _parts.StatusAutomationId
            || !Grid.GetVisualAncestors().Contains(Scope) || !Status.GetVisualAncestors().Contains(Scope))
            throw new InvalidOperationException("The grid or its sort status left the original scope.");
        return GridSortStatus.Parse(AutomationProperties.GetItemStatus(Status), _parts.StatusAutomationId);
    }

    internal static string? ReadHeaderKey(Control header, GridRowAutomationProperty? property)
    {
        var value = property switch
        {
            GridRowAutomationProperty.ItemStatus => AutomationProperties.GetItemStatus(header),
            GridRowAutomationProperty.AutomationId => AutomationProperties.GetAutomationId(header),
            GridRowAutomationProperty.HelpText => AutomationProperties.GetHelpText(header),
            _ => null
        };
        if (GridHeaderSelector.FromAutomationValue(value) is { } address)
            return address.Kind == GridHeaderKind.Column ? address.Path[0].Name : null;
        var id = AutomationProperties.GetAutomationId(header);
        return id is { Length: > 0 } && GridHeaderMetadataReader.IsHeader(header, new())
            ? id : null;
    }

    internal static bool OwnsHeader(Control grid, Control header)
    {
        foreach (var parent in header.GetVisualAncestors().OfType<Control>())
        {
            if (ReferenceEquals(parent, grid)) return true;
            if (GridPropertyValueReader.TryReadPath(parent, "Columns", out _)
                && GridPropertyValueReader.TryReadPath(parent, "ItemsSource", out _))
                return false;
        }
        return false;
    }

    internal static bool OwnsHeaderHit(Control header, Visual? hit)
    {
        for (var visual = hit; visual is not null; visual = visual.GetVisualParent())
        {
            if (ReferenceEquals(visual, header)) return true;
            if (visual is Button or Thumb or ScrollBar or TextBox or ComboBox or MenuItem)
                return false;
        }
        return false;
    }
}
