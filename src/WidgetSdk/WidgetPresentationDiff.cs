using System.Runtime.InteropServices;
using System.Text.Json;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

internal enum WidgetPresentationTransactionKind
{
    IncrementalUpdate,
    OrdinaryCheckpoint,
    RecoveryCheckpoint,
}

internal sealed record WidgetPresentationPublication(
    WidgetPresentationTransactionKind TransactionKind,
    long RequestBaseSequence,
    long RecoveryOriginSequence,
    ViewSnapshot Snapshot,
    PresentationUpdateBatch? Update,
    string? FallbackReason)
{
    internal bool IsUpdate => Update is not null;

    // The size comparison already validated both encodings. Keep only the
    // winner for this send. Neither the widget nor its base snapshot caches it.
    internal ReadOnlyMemory<byte> EncodedPayload { get; init; }
}

internal static class WidgetPresentationDiff
{
    internal static WidgetPresentationPublication Create(
        ViewSnapshot? previous,
        ViewSnapshot current,
        string presentationGeneration,
        long expectedBaseSequence,
        PresentationUpdateCapabilities capabilities,
        WidgetPresentationTransactionKind transactionKind,
        long recoveryOriginSequence = 0)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(capabilities);
        var validAuthority = transactionKind switch
        {
            WidgetPresentationTransactionKind.IncrementalUpdate =>
                expectedBaseSequence > 0 && recoveryOriginSequence == 0,
            WidgetPresentationTransactionKind.OrdinaryCheckpoint =>
                expectedBaseSequence == 0 && recoveryOriginSequence == 0,
            WidgetPresentationTransactionKind.RecoveryCheckpoint =>
                expectedBaseSequence == 0 && recoveryOriginSequence > 0,
            _ => false,
        };
        if (!validAuthority)
            throw new ArgumentException(
                "Presentation transaction authority is incomplete or malformed.",
                nameof(transactionKind));
        current = NormalizeVirtualWindowReentry(previous, current, expectedBaseSequence);
        if (transactionKind is not WidgetPresentationTransactionKind.IncrementalUpdate)
            return Checkpoint("checkpoint_requested");
        if (!capabilities.SupportsAtomicUpdates) return Checkpoint("capability_unavailable");
        if (previous is null) return Checkpoint("missing_base");
        if (!string.Equals(previous.WidgetInstanceId, current.WidgetInstanceId, StringComparison.Ordinal))
            return Checkpoint("instance_changed");
        if (previous.Sequence != expectedBaseSequence) return Checkpoint("base_mismatch");
        if (current.Sequence <= previous.Sequence) return Checkpoint("sequence_not_advanced");
        if (!ValidGeneration(presentationGeneration)) return Checkpoint("invalid_generation");
        if (current.ProtocolVersion > previous.ProtocolVersion)
            return Checkpoint("snapshot_protocol_advanced");

        current = current with
        {
            ProtocolVersion = Math.Max(
                current.ProtocolVersion, ProtocolConstants.AtomicPresentationUpdateVersion),
        };
        if (!StableRelationships(previous.Root, current.Root))
            return Checkpoint("unstable_identity");
        if (!SameJson(previous.PinnedLayouts, current.PinnedLayouts))
            return Checkpoint(SameJson(
                previous.PinnedLayouts.Select(layout => layout with { Root = null, InitialFocusId = null, ActiveInputScopeId = null }),
                current.PinnedLayouts.Select(layout => layout with { Root = null, InitialFocusId = null, ActiveInputScopeId = null }))
                    ? "pinned_layout_content_changed" : "pinned_layout_catalog_changed");
        if (!SameJson(previous.EmbeddedMediaSession, current.EmbeddedMediaSession))
            return Checkpoint("embedded_media_changed");
        if (!SameJson(previous.FocusGroupEntryRequest, current.FocusGroupEntryRequest))
            return Checkpoint("focus_group_entry_request_changed");
        if (!SameJson(previous.ScrollRevealRequest, current.ScrollRevealRequest))
            return Checkpoint("scroll_reveal_request_changed");

        var operations = new List<PresentationUpdateOperation>();
        AddDocumentChanges(previous, current, operations);
        if (!string.Equals(previous.Root.Id, current.Root.Id, StringComparison.Ordinal))
            return Checkpoint("unstable_root");
        DiffNode(previous.Root, current.Root, operations);

        var operationLimit = Math.Min(
            capabilities.MaximumOperationsPerBatch,
            ProtocolConstants.MaximumPresentationUpdateOperations);
        if (operations.Count > operationLimit) return Checkpoint("operation_limit");
        var batch = new PresentationUpdateBatch
        {
            WidgetInstanceId = current.WidgetInstanceId,
            PresentationGeneration = presentationGeneration,
            BaseSequence = previous.Sequence,
            Sequence = current.Sequence,
            Operations = operations,
        };
        byte[] updateBytes;
        try
        {
            updateBytes = PresentationUpdateJson.Serialize(batch);
        }
        catch (ProtocolValidationException)
        {
            return Checkpoint("unsafe_diff");
        }
        var byteLimit = Math.Min(
            capabilities.MaximumBatchBytes,
            ProtocolConstants.MaximumPresentationUpdateBytes);
        var checkpointBytes = SnapshotJson.Serialize(current);
        if (updateBytes.Length > byteLimit || updateBytes.Length >= checkpointBytes.Length)
            return Checkpoint("checkpoint_smaller") with { EncodedPayload = checkpointBytes };
        return new(
            transactionKind, expectedBaseSequence, recoveryOriginSequence,
            current, batch, null) { EncodedPayload = updateBytes };

        WidgetPresentationPublication Checkpoint(string reason) =>
            new(
                transactionKind, expectedBaseSequence, recoveryOriginSequence,
                current, null, reason);
    }

    internal static PresentationUpdateBatch? TryCoalesce(
        PresentationUpdateBatch first,
        PresentationUpdateBatch second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (!string.Equals(first.WidgetInstanceId, second.WidgetInstanceId, StringComparison.Ordinal) ||
            !string.Equals(first.PresentationGeneration, second.PresentationGeneration, StringComparison.Ordinal) ||
            first.Sequence != second.BaseSequence ||
            first.Operations.Any(operation => operation.Kind != PresentationUpdateOperationKind.SetProperties) ||
            second.Operations.Any(operation => operation.Kind != PresentationUpdateOperationKind.SetProperties))
            return null;

        var ordered = new List<(string? Target, PresentationPropertyChange Change)>();
        var index = new Dictionary<(string? Target, PresentationProperty Property), int>();
        foreach (var operation in first.Operations.Concat(second.Operations))
        {
            foreach (var change in operation.Properties!)
            {
                var key = (operation.TargetId, change.Property);
                if (index.TryGetValue(key, out var existing))
                    ordered[existing] = (operation.TargetId, change);
                else
                {
                    index.Add(key, ordered.Count);
                    ordered.Add((operation.TargetId, change));
                }
            }
        }
        var operations = ordered
            .GroupBy(item => item.Target, StringComparer.Ordinal)
            .Select(group => new PresentationUpdateOperation
            {
                Kind = PresentationUpdateOperationKind.SetProperties,
                TargetId = group.Key,
                Properties = group.Select(item => item.Change).ToArray(),
            })
            .ToArray();
        var result = first with { Sequence = second.Sequence, Operations = operations };
        try
        {
            _ = PresentationUpdateJson.Serialize(result);
            return result;
        }
        catch (ProtocolValidationException)
        {
            return null;
        }
    }

    private static bool ValidGeneration(string value) =>
        value is { Length: 32 or 64 } && value.All(char.IsAsciiHexDigit);

    // Most optional fields are absent on both nodes. Avoid creating two JSON
    // documents and strings just to compare nulls. Keep wire comparison for
    // distinct complex values and numbers (including positive/negative zero).
    private static bool KnownEqual<T>(T previous, T current) =>
        previous is null ? current is null :
        !typeof(T).IsValueType && (ReferenceEquals(previous, current) ||
            previous is string text && current is string other && text == other);

    private static bool SameJson<T>(T previous, T current) =>
        KnownEqual(previous, current) || SameEncoding(
            PresentationUpdateJson.Value(previous), PresentationUpdateJson.Value(current));

    // Compare the serializer's exact tokens, including number spelling and
    // escapes. Both elements are owned by this call, never a pooled input.
    private static bool SameEncoding(JsonElement before, JsonElement after) =>
        JsonMarshal.GetRawUtf8Value(before).SequenceEqual(JsonMarshal.GetRawUtf8Value(after));

    private static ViewSnapshot NormalizeVirtualWindowReentry(
        ViewSnapshot? previous,
        ViewSnapshot current,
        long expectedBaseSequence)
    {
        var previousVirtualWindows = new Dictionary<string, VirtualCollectionWindow>(StringComparer.Ordinal);
        if (previous is not null &&
            previous.Sequence == expectedBaseSequence &&
            string.Equals(previous.WidgetInstanceId, current.WidgetInstanceId, StringComparison.Ordinal))
            AddVirtualWindows(previous.Root);
        var root = Normalize(current.Root);
        return ReferenceEquals(root, current.Root) ? current : current with { Root = root };

        void AddVirtualWindows(ViewNode node)
        {
            if (node.VirtualCollectionWindow is { } window)
                previousVirtualWindows.Add(node.Id, window);
            foreach (var child in node.Children) AddVirtualWindows(child);
        }

        ViewNode Normalize(ViewNode node)
        {
            ViewNode[]? children = null;
            for (var index = 0; index < node.Children.Count; index++)
            {
                var child = Normalize(node.Children[index]);
                if (children is null && !ReferenceEquals(child, node.Children[index]))
                    children = node.Children.ToArray();
                if (children is not null) children[index] = child;
            }

            var window = node.VirtualCollectionWindow;
            var normalizedWindow = window;
            if (window is { Change: not VirtualCollectionWindowChange.Replace })
            {
                if (!previousVirtualWindows.TryGetValue(node.Id, out var previousWindow) ||
                    (previousWindow.Change is VirtualCollectionWindowChange.Replace &&
                     SameVirtualWindowAuthorityExceptChange(previousWindow, window)))
                    normalizedWindow = window with { Change = VirtualCollectionWindowChange.Replace };
            }
            return children is null && ReferenceEquals(window, normalizedWindow)
                ? node
                : node with
                {
                    VirtualCollectionWindow = normalizedWindow,
                    Children = children ?? node.Children,
                };
        }

        static bool SameVirtualWindowAuthorityExceptChange(
            VirtualCollectionWindow previous,
            VirtualCollectionWindow current) =>
            previous.RequestGeneration == current.RequestGeneration &&
            previous.FirstItemIndex == current.FirstItemIndex &&
            previous.TotalItemCount == current.TotalItemCount &&
            previous.HasBefore == current.HasBefore &&
            previous.HasAfter == current.HasAfter &&
            previous.EstimatedItemExtent == current.EstimatedItemExtent;
    }

    private static bool StableRelationships(ViewNode previous, ViewNode current)
    {
        var previousParents = Parents(previous);
        var currentParents = Parents(current);
        return previousParents.Keys.Intersect(currentParents.Keys, StringComparer.Ordinal)
            .All(id => string.Equals(previousParents[id], currentParents[id], StringComparison.Ordinal));

        static Dictionary<string, string?> Parents(ViewNode root)
        {
            var result = new Dictionary<string, string?>(StringComparer.Ordinal);
            Visit(root, null);
            return result;
            void Visit(ViewNode node, string? parent)
            {
                result[node.Id] = parent;
                foreach (var child in node.Children) Visit(child, node.Id);
            }
        }
    }

    private static void AddDocumentChanges(
        ViewSnapshot previous,
        ViewSnapshot current,
        List<PresentationUpdateOperation> operations)
    {
        var changes = new List<PresentationPropertyChange>();
        Add(PresentationProperty.ActiveInputScopeId, previous.ActiveInputScopeId, current.ActiveInputScopeId);
        Add(PresentationProperty.InitialFocusId, previous.InitialFocusId, current.InitialFocusId);
        Add(PresentationProperty.QuickActions, previous.QuickActions, current.QuickActions);
        if (previous.UnavailableTrayActions is not null || current.UnavailableTrayActions is not null)
            Add(PresentationProperty.UnavailableTrayActions, previous.UnavailableTrayActions, current.UnavailableTrayActions);
        Add(PresentationProperty.Surface, previous.Surface, current.Surface);
        if (changes.Count != 0)
            operations.Add(new()
            {
                Kind = PresentationUpdateOperationKind.SetProperties,
                Properties = changes,
            });

        void Add<T>(PresentationProperty property, T before, T after)
        {
            if (KnownEqual(before, after)) return;
            var beforeJson = PresentationUpdateJson.Value(before);
            var afterJson = PresentationUpdateJson.Value(after);
            if (!SameEncoding(beforeJson, afterJson))
                changes.Add(new(property, afterJson));
        }
    }

    private static void DiffNode(
        ViewNode previous,
        ViewNode current,
        List<PresentationUpdateOperation> operations)
    {
        if (previous.Kind != current.Kind || previous.IndexedCollection != current.IndexedCollection ||
            previous.Drawing?.SliderTrack != current.Drawing?.SliderTrack ||
            previous.PlaybackBinding != current.PlaybackBinding || previous.MediaChrome != current.MediaChrome ||
            previous.DirectionalAnchor != current.DirectionalAnchor ||
            previous.FocusVisualTargetId!=current.FocusVisualTargetId || previous.IsReadingGroup!=current.IsReadingGroup || previous.CollectionBoundaries!=current.CollectionBoundaries || previous.IndexedDirectionalEntry!=current.IndexedDirectionalEntry || previous.IndexedPreferredEntryKey!=current.IndexedPreferredEntryKey ||
            !SameJson(previous.IndexedGroups, current.IndexedGroups) ||
            !SameJson(previous.IndexedOccurrenceKeys, current.IndexedOccurrenceKeys))
        {
            operations.Add(new()
            {
                Kind = PresentationUpdateOperationKind.ReplaceSubtree,
                TargetId = previous.Id,
                Subtree = current,
            });
            return;
        }

        var changes = NodeChanges(previous, current);
        if (changes.Count != 0)
            operations.Add(new()
            {
                Kind = PresentationUpdateOperationKind.SetProperties,
                TargetId = current.Id,
                Properties = changes,
            });

        var previousById = previous.Children.ToDictionary(child => child.Id, StringComparer.Ordinal);
        var currentIds = current.Children.Select(child => child.Id).ToHashSet(StringComparer.Ordinal);
        var working = previous.Children.Select(child => child.Id).ToList();
        for (var index = working.Count - 1; index >= 0; index--)
        {
            if (currentIds.Contains(working[index])) continue;
            operations.Add(new()
            {
                Kind = PresentationUpdateOperationKind.RemoveChild,
                ParentId = current.Id,
                ChildId = working[index],
            });
            working.RemoveAt(index);
        }
        for (var targetIndex = 0; targetIndex < current.Children.Count; targetIndex++)
        {
            var desired = current.Children[targetIndex];
            var currentIndex = working.IndexOf(desired.Id);
            if (currentIndex < 0)
            {
                operations.Add(new()
                {
                    Kind = PresentationUpdateOperationKind.InsertChild,
                    ParentId = current.Id,
                    Index = targetIndex,
                    Subtree = desired,
                });
                working.Insert(targetIndex, desired.Id);
            }
            else if (currentIndex != targetIndex)
            {
                operations.Add(new()
                {
                    Kind = PresentationUpdateOperationKind.MoveChild,
                    ParentId = current.Id,
                    ChildId = desired.Id,
                    Index = targetIndex,
                });
                working.RemoveAt(currentIndex);
                working.Insert(targetIndex, desired.Id);
            }
            if (previousById.TryGetValue(desired.Id, out var previousChild))
                DiffNode(previousChild, desired, operations);
        }
    }

    private static IReadOnlyList<PresentationPropertyChange> NodeChanges(
        ViewNode before,
        ViewNode after)
    {
        var changes = new List<PresentationPropertyChange>();
        Add(PresentationProperty.VisibleWhen, before.VisibleWhen, after.VisibleWhen);
        Add(PresentationProperty.Text, before.Text, after.Text);
        Add(PresentationProperty.AccessibilityLabel, before.AccessibilityLabel, after.AccessibilityLabel);
        Add(PresentationProperty.AccessibilityValue, before.AccessibilityValue, after.AccessibilityValue);
        Add(PresentationProperty.ActionId, before.ActionId, after.ActionId);
        Add(PresentationProperty.Intent, before.Intent, after.Intent);
        Add(PresentationProperty.WebBrowser, before.WebBrowser, after.WebBrowser);
        Add(PresentationProperty.MediaPlayer, before.MediaPlayer, after.MediaPlayer);
        Add(PresentationProperty.CapturedMedia, before.CapturedMedia, after.CapturedMedia);
        Add(PresentationProperty.Drawing, before.Drawing, after.Drawing);
        Add(PresentationProperty.Graph, before.Graph, after.Graph);
        Add(PresentationProperty.ContextActions, before.ContextActions, after.ContextActions);
        Add(PresentationProperty.ContextMenuButton, before.ContextMenuButton, after.ContextMenuButton);
        Add(PresentationProperty.NativeContextMenuOnly, before.NativeContextMenuOnly, after.NativeContextMenuOnly);
        Add(PresentationProperty.SelectOptions, before.SelectOptions, after.SelectOptions);
        Add(PresentationProperty.IsCommandMenu, before.IsCommandMenu, after.IsCommandMenu);
        Add(PresentationProperty.TextEntryValue, before.TextEntryValue, after.TextEntryValue);
        Add(PresentationProperty.TextEntryInputKind, before.TextEntryInputKind, after.TextEntryInputKind);
        Add(PresentationProperty.TextEntrySuggestions, before.TextEntrySuggestions, after.TextEntrySuggestions);
        Add(PresentationProperty.TextEntryPlaceholder, before.TextEntryPlaceholder, after.TextEntryPlaceholder);
        Add(PresentationProperty.TextEntryMaximumLength, before.TextEntryMaximumLength, after.TextEntryMaximumLength);
        Add(PresentationProperty.Value, before.Value, after.Value);
        Add(PresentationProperty.Minimum, before.Minimum, after.Minimum);
        Add(PresentationProperty.Maximum, before.Maximum, after.Maximum);
        Add(PresentationProperty.Step, before.Step, after.Step);
        Add(PresentationProperty.ValueChangedActionId, before.ValueChangedActionId, after.ValueChangedActionId);
        Add(PresentationProperty.SliderInteractionMode, before.SliderInteractionMode, after.SliderInteractionMode);
        Add(PresentationProperty.ImageSource, before.ImageSource, after.ImageSource);
        Add(PresentationProperty.ImageIsPublicMedia, before.ImageIsPublicMedia, after.ImageIsPublicMedia);
        Add(PresentationProperty.ArtworkHandle, before.ArtworkHandle, after.ArtworkHandle);
        Add(PresentationProperty.FocusBackgroundArtworkHandle, before.FocusBackgroundArtworkHandle, after.FocusBackgroundArtworkHandle);
        Add(PresentationProperty.ForegroundBackgroundProcessKey, before.ForegroundBackgroundProcessKey, after.ForegroundBackgroundProcessKey);
        Add(PresentationProperty.MediaSessionId, before.MediaSessionId, after.MediaSessionId);
        Add(PresentationProperty.WindowId, before.WindowId, after.WindowId);
        Add(PresentationProperty.PreviewAspectRatio, before.PreviewAspectRatio, after.PreviewAspectRatio);
        Add(PresentationProperty.ImageFit, before.ImageFit, after.ImageFit);
        Add(PresentationProperty.Glyph, before.Glyph, after.Glyph);
        Add(PresentationProperty.PackageIcon, before.PackageIcon, after.PackageIcon);
        Add(PresentationProperty.IndicatorSize, before.IndicatorSize, after.IndicatorSize);
        Add(PresentationProperty.ControllerPrompt, before.ControllerPrompt, after.ControllerPrompt);
        Add(PresentationProperty.ActionSurfaceOrientation, before.ActionSurfaceOrientation, after.ActionSurfaceOrientation);
        Add(PresentationProperty.ActionSurfacePresentation, before.ActionSurfacePresentation, after.ActionSurfacePresentation);
        Add(PresentationProperty.GridMinimumColumnWidth, before.GridMinimumColumnWidth, after.GridMinimumColumnWidth);
        Add(PresentationProperty.GridLayout, before.GridLayout, after.GridLayout);
        Add(PresentationProperty.GridCell, before.GridCell, after.GridCell);
        Add(PresentationProperty.AnchoredPresentation, before.AnchoredPresentation, after.AnchoredPresentation);
        Add(PresentationProperty.ModalDismissal, before.ModalDismissal, after.ModalDismissal);
        Add(PresentationProperty.ModalFadeOnly, before.ModalFadeOnly, after.ModalFadeOnly);
        Add(PresentationProperty.OverlayModal, before.OverlayModal, after.OverlayModal);
        Add(PresentationProperty.FocusPreview, before.FocusPreview, after.FocusPreview);
        Add(PresentationProperty.FocusPreviewSource, before.FocusPreviewSource, after.FocusPreviewSource);
        Add(PresentationProperty.FocusSelectionMotion, before.FocusSelectionMotion, after.FocusSelectionMotion);
        Add(PresentationProperty.FocusPreviewKey, before.FocusPreviewKey, after.FocusPreviewKey);
        Add(PresentationProperty.GridMaximumColumns, before.GridMaximumColumns, after.GridMaximumColumns);
        Add(PresentationProperty.IsDisabled, before.IsDisabled, after.IsDisabled);
        Add(PresentationProperty.IsSelected, before.IsSelected, after.IsSelected);
        Add(PresentationProperty.IsBusy, before.IsBusy, after.IsBusy);
        Add(PresentationProperty.Disclosure, before.Disclosure, after.Disclosure);
        Add(PresentationProperty.FocusPersistenceId, before.FocusPersistenceId, after.FocusPersistenceId);
        Add(PresentationProperty.Focus, before.Focus, after.Focus);
        Add(PresentationProperty.InputScopeId, before.InputScopeId, after.InputScopeId);
        Add(PresentationProperty.InitialChildFocusId, before.InitialChildFocusId, after.InitialChildFocusId);
        Add(PresentationProperty.UsesFocusedDescendantArtwork, before.UsesFocusedDescendantArtwork, after.UsesFocusedDescendantArtwork);
        Add(PresentationProperty.RetainLastPresentation, before.RetainLastPresentation, after.RetainLastPresentation);
        Add(PresentationProperty.FocusPresentation, before.FocusPresentation, after.FocusPresentation);
        Add(PresentationProperty.DefaultFocusPresentation, before.DefaultFocusPresentation, after.DefaultFocusPresentation);
        Add(PresentationProperty.ScrollAxis, before.ScrollAxis, after.ScrollAxis);
        Add(PresentationProperty.ShowScrollbar, before.ShowScrollbar, after.ShowScrollbar);
        Add(PresentationProperty.Transition, before.Transition, after.Transition);
        Add(PresentationProperty.ScrollNearStartActionId, before.ScrollNearStartActionId, after.ScrollNearStartActionId);
        Add(PresentationProperty.ScrollNearEndActionId, before.ScrollNearEndActionId, after.ScrollNearEndActionId);
        Add(PresentationProperty.ScrollPaginationThreshold, before.ScrollPaginationThreshold, after.ScrollPaginationThreshold);
        Add(PresentationProperty.VirtualCollectionWindow, before.VirtualCollectionWindow, after.VirtualCollectionWindow);
        Add(PresentationProperty.CollectionLayout, before.CollectionLayout, after.CollectionLayout);
        Add(PresentationProperty.CollectionAnchorKey, before.CollectionAnchorKey, after.CollectionAnchorKey);
        Add(PresentationProperty.CollectionStartIndex, before.CollectionStartIndex, after.CollectionStartIndex);
        Add(PresentationProperty.CollectionGeneration, before.CollectionGeneration, after.CollectionGeneration);
        Add(PresentationProperty.CollectionResetGeneration, before.CollectionResetGeneration, after.CollectionResetGeneration);
        Add(PresentationProperty.CollectionNavigation, before.CollectionNavigation, after.CollectionNavigation);
        Add(PresentationProperty.CollectionLoading, before.CollectionLoading, after.CollectionLoading);
        Add(PresentationProperty.CollectionItemKey, before.CollectionItemKey, after.CollectionItemKey);
        Add(PresentationProperty.StyleClasses, before.StyleClasses, after.StyleClasses);
        Add(PresentationProperty.Shortcuts, before.Shortcuts, after.Shortcuts);
        return changes;

        void Add<T>(PresentationProperty property, T previous, T current)
        {
            if (KnownEqual(previous, current)) return;
            var previousJson = PresentationUpdateJson.Value(previous);
            var currentJson = PresentationUpdateJson.Value(current);
            if (!SameEncoding(previousJson, currentJson))
                changes.Add(new(property, currentJson));
        }
    }
}
