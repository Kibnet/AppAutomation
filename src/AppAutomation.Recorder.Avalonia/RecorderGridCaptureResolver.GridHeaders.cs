using AppAutomation.Abstractions;
using AppAutomation.Avalonia;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using static AppAutomation.Recorder.Avalonia.RecorderSemanticValueModel;
using static AppAutomation.Recorder.Avalonia.RecorderCaptureControlReader;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderGridCaptureResolver
{
    internal bool TryResolveGridHeaderSemanticValue(Control source, out SemanticValueCandidate candidate,
        out string error, out bool handled)
    {
        candidate = null!;
        error = string.Empty;
        handled = false;
        if (!TryResolveGridHint(source, out var hint, out var grid)) return false;
        var definition = FindGridDefinition(hint);
        var context = definition?.HeaderContext ?? new GridHeaderContextDefinition();
        bool IsHeaderOwner(Control control)
        {
            if (!GridHeaderMetadataReader.IsHeader(control, context)) return false;
            // A filter editor inside a column header can expose the very same column.
            // Only collapse nested parts; sibling headers remain distinct candidates.
            return control.DataContext is not { } data || !control.GetVisualAncestors().OfType<Control>()
                .TakeWhile(parent => !ReferenceEquals(parent, grid))
                .Any(parent => ReferenceEquals(parent.DataContext, data) && GridHeaderMetadataReader.IsHeader(parent, context));
        }
        var owner = source.GetVisualAncestors().OfType<Control>().Prepend(source)
            .TakeWhile(c => !ReferenceEquals(c, grid))
            .FirstOrDefault(IsHeaderOwner);
        if (owner is null) return false;
        handled = true;
        var nodes = grid.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && IsHeaderOwner(c))
            .Where(c => !c.GetVisualAncestors().OfType<Control>().TakeWhile(a => !ReferenceEquals(a, grid))
                .Any(GridCellMetadataExtractor.IsNativeDataGrid))
            .Select(c =>
            {
                var parts = c.GetVisualDescendants().OfType<TextBlock>()
                    .Where(static t => t.IsEffectivelyVisible && t.Name != "PART_ItemCountElement")
                    .Select(static t => t.Text).Where(static t => t is not null).ToArray();
                return new GridHeaderNode(c, c.TranslatePoint(default, grid)?.Y ?? double.NaN,
                    ExtractTextValue(c) ?? (parts.Length > 0 ? string.Join(" ", parts) : null),
                    context.RuntimeAddressProperty switch
                    {
                        GridRowAutomationProperty.AutomationId => AutomationProperties.GetAutomationId(c),
                        GridRowAutomationProperty.ItemStatus => AutomationProperties.GetItemStatus(c),
                        GridRowAutomationProperty.HelpText => AutomationProperties.GetHelpText(c),
                        _ => null
                    }, AutomationProperties.GetName(c));
            })
            .ToArray();
        var headers = GridHeaderMetadataReader.Read(nodes, context, grid);
        var header = headers.SingleOrDefault(h => ReferenceEquals(h.Source, owner));
        if (header?.Selector is not { } address)
        {
            error = $"Grid '{hint.TargetLocatorValue}' header: {header?.Error ?? "public header metadata is unavailable"}.";
            return false;
        }
        try
        {
            var text = GridHeaderMetadataReader.ResolveText(headers, address, hint.TargetLocatorValue);
            var logical = new GridHeaderSelector(address.Kind, address.Path.Select(p => address.Kind == GridHeaderKind.Band ? p
                : p with { Name = definition?.FindColumnBySourceField(p.Name)?.LogicalName ?? p.Name }).ToArray());
            var locator = _selectorResolver.Resolve(grid, UiControlType.Grid);
            if (!locator.Success || locator.Control is null) { error = locator.Message; return false; }
            // Header text can fall back to matching a caption in grid.Columns. A visibility
            // check must instead prove the source field on the selected header itself.
            var unmapped = address.Kind == GridHeaderKind.Column
                && (definition?.FindColumnBySourceField(address.Path[0].Name) is null
                    || !address.Equals(GridHeaderMetadataReader.Read(
                        [nodes.Single(node => ReferenceEquals(node.Source, owner))], context).SingleOrDefault()?.Selector));
            candidate = new(locator.Control, RecorderValueKind.Text, RecorderValueAccessorKind.GridHeaderText,
                StringValue: text, Header: logical, DisplayText: text,
                GroupPosition: address.Kind == GridHeaderKind.Group ? ReadGroupPosition(headers, grid, owner, address) : null,
                UnmappedGridColumn: unmapped);
            return true;
        }
        catch (InvalidOperationException ex) { error = ex.Message; return false; }
    }

    private static RecorderGridGroupPosition ReadGroupPosition(IReadOnlyList<GridHeaderMetadata> headers,
        Control grid, Control selected, GridHeaderSelector address)
    {
        var available = headers.Where(header => header.Source is Control control && control.Bounds.Height > 0
            && header.Top + control.Bounds.Height > 0 && header.Top < grid.Bounds.Height).ToArray();
        try
        {
            var groups = GridHeaderMetadataReader.OrderedGroups(available,
                address.Path.Select(static part => part.Name).ToArray(), AutomationProperties.GetAutomationId(grid) ?? grid.GetType().Name);
            var fromStart = GridHeaderViewport.IsAtStart(grid, groups.Select(static group => (Control)group.Source));
            return new(Array.FindIndex(groups, group => ReferenceEquals(group.Source, selected)), groups.Length, fromStart);
        }
        catch (InvalidOperationException)
        {
            return new(-1, 0);
        }
    }
}
