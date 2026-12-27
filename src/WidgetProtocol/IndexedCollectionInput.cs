namespace WidgetRail.WidgetProtocol;

/// <summary>A bounded worker-owned semantic range, independent of native container realization.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record IndexedCollectionLease(string LeaseId, IndexedCollectionRange Range);
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record IndexedCollectionItemReference(string LeaseId, string ItemKey);
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record IndexedCollectionInputContext(string InputScopeId, long SnapshotSequence, long Sequence = 0, long MonotonicTimestampMicroseconds = 0);
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record IndexedCollectionInputRequest(IndexedCollectionItemReference Item,
    ControllerButton Button, ControllerEventPhase Phase = ControllerEventPhase.Pressed,
    string? ContextActionOwnerId = null, string? ContextActionId = null)
{
    public IndexedCollectionPreviewAction? PreviewAction { get; init; }
    public IndexedCollectionInlineAction? InlineAction { get; init; }
    public IndexedSelectionInput? Selection { get; init; }
}

/// <summary>An explicit action inside the exact leased reading group, independent of preview ownership.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record IndexedCollectionInlineAction(string OwnerId, string ActionId);

/// <summary>An action declared inside the exact leased row's interactive preview.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record IndexedCollectionPreviewAction(string OwnerId, string ActionId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? RequestedValue { get; init; }
}

internal sealed record IndexedInputBinding(string ActionId, string OwnerId, ViewNodeKind OwnerKind, bool IsItem);

/// <summary>Logical ancestry shared by trusted host admission and worker revalidation.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class IndexedCollectionInputContract
{
    public static void ValidateReference(IndexedCollectionItemReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!Guid.TryParseExact(reference.LeaseId, "N", out _) || reference.ItemKey is null ||
            !ProtocolValidationIdentifierContext.IsSafeIdentifier(reference.ItemKey))
            throw new ArgumentException("Indexed item reference is invalid.", nameof(reference));
    }

    public static void ValidateContext(IndexedCollectionInputContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.InputScopeId is null || !ProtocolValidationIdentifierContext.IsSafeIdentifier(context.InputScopeId) ||
            context.SnapshotSequence <= 0 || context.Sequence < 0 || context.MonotonicTimestampMicroseconds < 0)
            throw new ArgumentException("Indexed input context is invalid.", nameof(context));
    }

    public static void ValidateInput(IndexedCollectionInputRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateReference(request.Item);
        if (!Enum.IsDefined(request.Button) || !Enum.IsDefined(request.Phase))
            throw new ArgumentException("Indexed input button or phase is invalid.", nameof(request));
        if ((request.ContextActionId is null) != (request.ContextActionOwnerId is null) ||
            request.ContextActionId is { } action && !ProtocolValidationIdentifierContext.IsSafeIdentifier(action) ||
            request.ContextActionOwnerId is { } owner && !ProtocolValidationIdentifierContext.IsSafeIdentifier(owner))
            throw new ArgumentException("Indexed context selection identity is invalid.", nameof(request));
        if (request.Selection is { } selection &&
            (selection.Epoch < 0 || !Enum.IsDefined(selection.Gesture) || request.ContextActionId is not null ||
             request.PreviewAction is not null || request.InlineAction is not null || request.Button != ControllerButton.A || request.Phase != ControllerEventPhase.Pressed))
            throw new ArgumentException("Invalid indexed selection input.", nameof(request));
        if (request.PreviewAction is { } preview &&
            (request.ContextActionId is not null || request.InlineAction is not null || request.Button != ControllerButton.A || request.Phase != ControllerEventPhase.Pressed ||
             preview.OwnerId is null || preview.ActionId is null ||
             !ProtocolValidationIdentifierContext.IsSafeIdentifier(preview.OwnerId) || !ProtocolValidationIdentifierContext.IsSafeIdentifier(preview.ActionId) ||
             preview.RequestedValue is { } requested && !double.IsFinite(requested)))
            throw new ArgumentException("Indexed preview action identity is invalid.", nameof(request));
        if (request.InlineAction is { } inline &&
            (request.ContextActionId is not null || request.PreviewAction is not null || request.Selection is not null ||
             request.Button != ControllerButton.A || request.Phase != ControllerEventPhase.Pressed ||
             inline.OwnerId is null || inline.ActionId is null ||
             !ProtocolValidationIdentifierContext.IsSafeIdentifier(inline.OwnerId) || !ProtocolValidationIdentifierContext.IsSafeIdentifier(inline.ActionId)))
            throw new ArgumentException("Indexed inline action identity is invalid.", nameof(request));
    }

    internal static IReadOnlyList<ViewNode> ResolveOwnerPath(ViewSnapshot parent, IndexedCollectionRangeRequest request)
    {
        var binding = IndexedCollectionContract.Resolve(parent, request);
        if (binding.Projection.ActiveInputScopeId != binding.Scope)
            throw new InvalidOperationException("The indexed collection is outside the active input scope.");
        var path = new List<ViewNode>();
        if (!Find(binding.Projection.Root)) throw new InvalidOperationException("Indexed ancestry is unavailable.");
        var scopeStart = path.FindLastIndex(node => node.InputScopeId is not null);
        if (scopeStart > 0) path.RemoveRange(0, scopeStart);
        // The path is used only during admission. Leases retain item data, not
        // an obsolete parent tree or its page-level shortcut definitions.
        return path.AsReadOnly();

        bool Find(ViewNode node)
        {
            path.Add(node);
            if (ReferenceEquals(node, binding.Node)) return true;
            foreach (var child in node.Children) if (Find(child)) return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    // Ownership is separate from admission. A disabled owner still claims its
    // declared shortcut; a stale worker reply must never become host navigation.
    internal static bool ClaimsInput(IReadOnlyList<ViewNode> owners, ViewNode item,
        ControllerButton button, ControllerEventPhase phase) => button == ControllerButton.A ||
        ControllerShortcutResolver.ResolvePath(owners.Append(item).ToArray(), button, phase).Status != ControllerShortcutResolutionStatus.NoMatch;

    internal static IndexedInputBinding? Resolve(IReadOnlyList<ViewNode> owners, ViewNode item,
        IndexedCollectionInputRequest request)
        => Resolve(owners, item, request, out _);

    internal static IndexedInputBinding? Resolve(IReadOnlyList<ViewNode> owners, ViewNode item,
        IndexedCollectionInputRequest request, out ViewNode? declaration)
    {
        declaration = null;
        ValidateInput(request);
        if (owners.LastOrDefault() is { Kind: ViewNodeKind.FocusPresentationSurface, FocusPreviewSource: not null } surfaceOwner)
            return surfaceOwner.FocusPreview?.EnterButton is not null && request.PreviewAction is { } deferred
                ? ResolvePreview(item,deferred,available:true, out declaration) : null;
        var path = owners.Append(item).ToArray();
        var collectionAvailable = owners.Where(node => node.Kind == ViewNodeKind.IndexedCollection)
            .All(ControllerShortcutResolutionContract.OwnerAvailable);
        if (request.InlineAction is { } inline)
            return collectionAvailable && !owners.Any(node=>node.IndexedSelection?.IsActive==true) && item.IsReadingGroup && ControllerShortcutResolutionContract.OwnerAvailable(item)
                ? ResolveInline(item, inline, true, out declaration) : null;
        if (request.Selection is { } selection)
        {
            var declared = owners.LastOrDefault(node => node.Kind == ViewNodeKind.IndexedCollection)?.IndexedSelection;
            var held=selection.Gesture is IndexedSelectionGesture.BeginAdd or IndexedSelectionGesture.Add;
            return collectionAvailable && ControllerShortcutResolutionContract.OwnerAvailable(item) &&
                declared is not null && declared.Epoch == selection.Epoch &&
                (!held || declared.SupportsHeldSelection) &&
                (selection.Gesture==IndexedSelectionGesture.BeginAdd?!declared.IsActive:declared.IsActive)
                ? new("indexed.selection", item.Id, item.Kind, true) : null;
        }
        if (request.PreviewAction is { } preview)
        {
            var surface = owners.LastOrDefault(node => node.Kind == ViewNodeKind.FocusPresentationSurface);
            return surface?.FocusPreview?.EnterButton is not null && collectionAvailable &&
                ControllerShortcutResolutionContract.OwnerAvailable(item) && item.FocusPresentation is { } fragment
                ? ResolvePreview(fragment, preview, available: true, out declaration) : null;
        }
        if (request.ContextActionId is not null || request.ContextActionOwnerId is not null)
        {
            if (request.ContextActionId is null || request.ContextActionOwnerId is null || request.Phase != ControllerEventPhase.Pressed)
                throw new ArgumentException("Context selection requires an exact owner, action and pressed phase.", nameof(request));
            var owner = path.SingleOrDefault(node => node.Id == request.ContextActionOwnerId);
            declaration = owner;
            var action = owner?.ContextActions.SingleOrDefault(candidate => candidate.ActionId == request.ContextActionId);
            return owner is not null && ControllerShortcutResolutionContract.OwnerAvailable(owner) &&
                action is { IsDisabled: false, IsBusy: false } && (!ReferenceEquals(owner, item) || collectionAvailable)
                ? new(action.ActionId, owner.Id, owner.Kind, ReferenceEquals(owner, item)) : null;
        }
        if (request.Button == ControllerButton.A)
        {
            declaration = item;
            return request.Phase == ControllerEventPhase.Pressed && item.ActionId is { } action &&
                collectionAvailable && ControllerShortcutResolutionContract.OwnerAvailable(item) ? new(action, item.Id, item.Kind, true) : null;
        }
        var shortcut = ControllerShortcutResolver.ResolvePath(path, request.Button, request.Phase);
        declaration = shortcut.Owner;
        return shortcut.Status == ControllerShortcutResolutionStatus.Resolved && (!ReferenceEquals(shortcut.Owner, item) || collectionAvailable)
            ? new(shortcut.Shortcut!.ActionId, shortcut.Owner!.Id, shortcut.Owner.Kind, ReferenceEquals(shortcut.Owner, item)) : null;
    }

    private static IndexedInputBinding? ResolveInline(ViewNode node, IndexedCollectionInlineAction action, bool available, out ViewNode? declaration)
    {
        declaration = null;
        available &= ControllerShortcutResolutionContract.OwnerAvailable(node);
        if (node.Id == action.OwnerId)
        {
            if (!available || !ReadingGroupContentContract.IsInlineAction(node) || node.ActionId != action.ActionId) return null;
            declaration = node;
            return new(action.ActionId,node.Id,node.Kind,true);
        }
        // Controls are leaf interaction owners. Never descend through one to
        // turn an invalid nested target into an admitted action.
        if (node.Kind is ViewNodeKind.Button || node.Kind == ViewNodeKind.ActionSurface && !node.IsReadingGroup) return null;
        foreach (var child in node.Children)
            if (ResolveInline(child,action,available,out declaration) is { } match) return match;
        return null;
    }

    private static IndexedInputBinding? ResolvePreview(ViewNode node, IndexedCollectionPreviewAction action, bool available, out ViewNode? declaration)
    {
        declaration = null;
        available &= ControllerShortcutResolutionContract.OwnerAvailable(node);
        if (node.Id == action.OwnerId)
        {
            if (!available) return null;
            declaration = node;
            if (node.Kind == ViewNodeKind.Slider)
                return action.ActionId == node.ValueChangedActionId && action.RequestedValue is { } value &&
                    node.Minimum is { } minimum && node.Maximum is { } maximum && node.Step is { } step &&
                    SliderValueContract.IsValidRequestedValue(value, minimum, maximum, step)
                    ? new(action.ActionId, node.Id, node.Kind, true) : null;
            return action.RequestedValue is null && (node.ActionId == action.ActionId || node.Kind == ViewNodeKind.Select &&
                node.SelectOptions.Any(option => option.ActionId == action.ActionId && !option.IsDisabled && !option.IsBusy))
                ? new(action.ActionId, node.Id, node.Kind, true) : null;
        }
        foreach (var child in node.Children)
            if (ResolvePreview(child, action, available, out declaration) is { } match) return match;
        return null;
    }
}
