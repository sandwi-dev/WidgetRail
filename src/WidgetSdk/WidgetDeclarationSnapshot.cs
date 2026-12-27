using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Copies mutable declaration lists before retaining or publishing item trees.</summary>
internal static class WidgetDeclarationSnapshot
{
    internal static ViewNode Freeze(ViewNode node, int depth, ref int count, bool indexed = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (indexed && node.LocalCommand is not null)
            throw new ArgumentException("Indexed rows use the collection OnAction handler so the item lease can be checked.");
        if (node.Children is null || node.StyleClasses is null || node.Shortcuts is null || node.ContextActions is null || node.SelectOptions is null)
            throw new ArgumentException("Declaration collections cannot be null.");
        if (node.IndexedOccurrenceKeys is { Count: > IndexedCollectionLimits.MaximumContinuityItems })
            throw new ArgumentException("Declaration exceeds the indexed continuity bound.");
        if (node.IndexedSelection is { } selectionState && (selectionState.Indices is null || selectionState.Indices.Count > IndexedCollectionSelection.MaximumItems))
            throw new ArgumentException("Indexed selection exceeds its bound.");
        if (node.IndexedGroups is { Count: > IndexedCollectionLimits.MaximumGroups })
            throw new ArgumentException("Declaration exceeds the indexed group bound.");
        if (node.Children.Count > ProtocolConstants.MaximumNodeCount - count)
            throw new ArgumentException("Declaration exceeds the protocol tree bound.");
        if (depth > ProtocolConstants.MaximumTreeDepth || ++count > ProtocolConstants.MaximumNodeCount)
            throw new ArgumentException("Collection item declaration exceeds the protocol tree bound.");
        var children = new ViewNode[node.Children.Count];
        for (var index = 0; index < children.Length; index++)
            children[index] = Freeze(node.Children[index], depth + 1, ref count, indexed);
        return node with
        {
            Children = Array.AsReadOnly(children),
            StyleClasses = Array.AsReadOnly(node.StyleClasses.ToArray()),
            Shortcuts = Array.AsReadOnly(node.Shortcuts.ToArray()),
            ContextActions = Array.AsReadOnly(node.ContextActions.ToArray()),
            SelectOptions = Array.AsReadOnly(node.SelectOptions.ToArray()),
            IndexedOccurrenceKeys = node.IndexedOccurrenceKeys is { } keys ? Array.AsReadOnly(keys.ToArray()) : null,
            IndexedGroups = node.IndexedGroups is { } groups ? Array.AsReadOnly(groups.ToArray()) : null,
            IndexedSelection = node.IndexedSelection is { } selection ? selection with { Indices = Array.AsReadOnly(selection.Indices.Take(IndexedCollectionSelection.MaximumItems + 1).ToArray()) } : null,
            FocusPresentation = node.FocusPresentation is { } focus ? Freeze(focus, depth + 1, ref count, indexed) : null,
            DefaultFocusPresentation = node.DefaultFocusPresentation is { } fallback ? Freeze(fallback, depth + 1, ref count, indexed) : null,
        };
    }

}
