using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Collections;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetUi.State;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    private sealed record SurfaceValue(ViewNode Node, string Scope, WidgetIndexedRow? Row = null);
    private sealed class SurfaceRetention(WidgetIndexedRows owner, IndexedItemsSource<WidgetIndexedRow>.Retention lease,
        PropertyChangedEventHandler changed) : IDisposable
    {
        public WidgetIndexedRows Owner { get; } = owner;
        public IndexedItemsSource<WidgetIndexedRow>.Retention Lease { get; } = lease;
        public void Dispose() { Lease.Slot.PropertyChanged -= changed; Lease.Dispose(); }
    }
    private readonly PresentationSourceCoordinator<SurfaceValue> surfaceSources = new();
    private readonly Dictionary<PresentationSurfaceId, SurfaceRetention> surfaceRetentions = [];
    private bool surfacesQueued;
    private WeakReference<DependencyObject>? artworkFocusTarget;
    private FocusNavigationDirection artworkFocusDirection;

    private bool SameSurfaceOwnership(Declaration incoming, Dictionary<string, Declaration> plan)
    {
        if (incoming.Node.Kind is not (ViewNodeKind.BackgroundSurface or ViewNodeKind.FocusPresentationSurface)) return true;
        return (incoming.Node.FocusPreview?.EnterButton is null) == (declarations[incoming.Node.Id].Node.FocusPreview?.EnterButton is null) &&
            (incoming.Node.FocusSelectionMotion is null) == (declarations[incoming.Node.Id].Node.FocusSelectionMotion is null) &&
            Owners(incoming, plan).SequenceEqual(Owners(declarations[incoming.Node.Id], declarations));

        static IEnumerable<WidgetElementIdentity> Owners(Declaration declaration, Dictionary<string, Declaration> tree)
        {
            for (var parent = declaration.ParentId; parent is not null; parent = tree[parent].ParentId)
                if (tree[parent].Node.Kind is ViewNodeKind.BackgroundSurface or ViewNodeKind.FocusPresentationSurface)
                    yield return tree[parent].Identity;
        }
    }

    private void RetainBackgroundPaint(Dictionary<string, Binding> next, Dictionary<string, Declaration> plan)
    {
        // A transition may recreate a native control for the same declaration.
        // Only identical logical surfaces can inherit paint; never pair siblings
        // by position, count or a shared widget. No leases/resolvers are transferred.
        foreach (var (id, incoming) in next)
        {
            if (bindings.TryGetValue(id, out var old) && old.Element is WidgetPresentationSurface && !SameSurfaceOwnership(plan[id], plan))
                surfaceSources.Forget(new(old.Identity.Scope, id,
                    old.Identity.Kind == ViewNodeKind.BackgroundSurface ? PresentationSurfaceKind.Background : PresentationSurfaceKind.FocusFragment));
            if (incoming.Element is WidgetPresentationSurface surface && plan[id].Node.Kind == ViewNodeKind.BackgroundSurface &&
                plan[id].Node.RetainLastPresentation != false && bindings.TryGetValue(id, out var previous) &&
                !ReferenceEquals(incoming, previous) && incoming.Identity == previous.Identity && SameSurfaceOwnership(plan[id], plan) &&
                previous.Element is WidgetPresentationSurface { ArtworkSource: not null } outgoing)
                surface.RetainArtwork(outgoing);
        }
    }

    private void QueueSurfaceUpdate()
    {
        if (!presentationActive || presentationOnly || disposed || applying || surfacesQueued) return;
        surfacesQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            surfacesQueued = false;
            if (disposed || applying) return;
            try { UpdateSurfaces(); }
            catch (Exception error) { ReportFailure(error); }
        })) surfacesQueued = false;
    }

    private void ClearSurfaceState()
    {
        artworkFocusTarget = null;
        ClearFocusPreview(); ClearDeferredPreviews();
        foreach (var retention in surfaceRetentions.Values) retention.Dispose();
        surfaceRetentions.Clear(); surfaceSources.Clear();
    }

    private void UpdateSurfaces()
    {
        if (!presentationActive || frame is null || presentationOnly) return;
        var surfaces = new List<PresentationSurface<SurfaceValue>>();
        var contributions = new List<PresentationContribution<SurfaceValue>>();
        var surfaceBindings = new Dictionary<PresentationSurfaceId, Binding>();
        foreach (var binding in bindings.Values)
        {
            var node = declarations[binding.Identity.Id].Node;
            if (binding.Element is not WidgetPresentationSurface || node.FocusPreview is not null) continue;
            var kind = node.Kind == ViewNodeKind.BackgroundSurface ? PresentationSurfaceKind.Background : PresentationSurfaceKind.FocusFragment;
            var id = new PresentationSurfaceId(binding.Identity.Scope, node.Id, kind);
            surfaces.Add(new(id, new(kind == PresentationSurfaceKind.Background ? node : node.DefaultFocusPresentation!, binding.Identity.Scope), node.RetainLastPresentation));
            surfaceBindings.Add(id, binding);
        }
        foreach (var id in surfaceRetentions.Keys.ToArray())
        {
            var retention = surfaceRetentions[id];
            if (!surfaceBindings.ContainsKey(id) || !bindings.TryGetValue(retention.Owner.Declaration.Id, out var collection) ||
                collection.Element is not WidgetIndexedCollectionView view || !view.Owns(retention.Owner) ||
                Owner(collection.Identity.Id, id.Kind) != id)
            { retention.Dispose(); surfaceRetentions.Remove(id); }
        }
        PresentationSourceId? focusedSource = null;
        var focused = FocusedBinding();
        if (focused is not null) preparingForegroundReturn = null;
        else focused = PreparedForegroundSource();
        if (focused?.Element is WidgetIndexedCollectionView indexed && indexed.FocusedRow() is { } row)
        {
            focusedSource = RowIdentity(row);
            foreach (var kind in Enum.GetValues<PresentationSurfaceKind>())
                if (Owner(focused.Identity.Id, kind) is { } owner && RowContent(row, kind, ForegroundSurface(owner)) is not null)
                {
                    if (surfaceRetentions.TryGetValue(owner, out var old) && ReferenceEquals(old.Owner, row.Owner) && old.Lease.Slot.Key == row.Item.Key) continue;
                    var retention = indexed.RetainFocusedRow();
                    if (retention is null) continue;
                    PropertyChangedEventHandler changed = (_, _) => QueueSurfaceUpdate();
                    retention.Slot.PropertyChanged += changed;
                    if (surfaceRetentions.Remove(owner, out old)) old.Dispose();
                    surfaceRetentions.Add(owner, new(row.Owner, retention, changed));
                }
        }
        else if (focused is not null)
            focusedSource = StaticIdentity(focused.Identity);

        foreach (var declaration in declarations.Values)
        {
            if (!declaration.Node.IsFocusable) continue;
            if (Owner(declaration.Node.Id, PresentationSurfaceKind.Background) is { } background && BackgroundContent(declaration.Node) is { } backgroundNode)
                contributions.Add(new(StaticIdentity(declaration.Identity), background,
                    new(backgroundNode, declaration.Identity.Scope)));
            if (Owner(declaration.Node.Id, PresentationSurfaceKind.FocusFragment) is { } fragment && declaration.Node.FocusPresentation is { } content)
                contributions.Add(new(StaticIdentity(declaration.Identity), fragment, new(content, declaration.Identity.Scope)));
        }
        foreach (var (id, retention) in surfaceRetentions)
            if (retention.Lease.Slot.Value is { } retained && RowContent(retained, id.Kind, ForegroundSurface(id)) is { } content)
                contributions.Add(new(RowIdentity(retained), id, new(content, retained.Lease.Range.ScopeId, retained)));
        var authority = frame.Authority;
        var revision = new PresentationRevision<SurfaceValue>(new(authority.RuntimeGeneration, authority.WidgetInstanceId,
            authority.PresentationGeneration + ":" + authority.SessionGeneration), surfaces, contributions);
        var selections = surfaceSources.Resolve(revision, focusedSource);
        foreach (var selection in selections)
        {
            var binding = surfaceBindings[selection.Surface];
            var surface = (WidgetPresentationSurface)binding.Element;
            var value = selection.Content;
            var selectedRow = value.Row;
            if (selectedRow is { Lease.IsCurrent: false }) continue; // Keep pixels until the retained logical slot reacquires authority.
            var generation = selectedRow is null ? ArtworkGeneration : selectedRow.Lease.LeaseId + ":" + selectedRow.Item.Key.Length + ":" + selectedRow.Item.Key;
            // Capture the exact source authority. A retiring indexed resolver may
            // return null while its replacement is still queued; that is not an
            // authoritative declaration that the retained background is absent.
            Func<bool>? sourceCurrent = selectedRow is null ? ArtworkAuthorityCurrent : () => selectedRow.Lease.IsCurrent;
            Func<string, CancellationToken, Task<WidgetEncodedArtwork?>>? fallback = selectedRow is null ? ResolveArtworkFallbackAsync
                : async (handle, token) => await selectedRow.Owner.ResolveArtworkAsync(selectedRow, handle, token, allowFileSource: false) as WidgetEncodedArtwork;
            var resolve = selectedRow is null ? ResolveArtworkAsync : async (string handle, CancellationToken token) =>
            {
                try { return await selectedRow.Owner.ResolveArtworkAsync(selectedRow, handle, token); }
                catch (WidgetRail.WidgetPresentationSession.WidgetPresentationSessionException) when (!selectedRow.Lease.IsCurrent) { return null; }
            };
            if (selection.Surface.Kind == PresentationSurfaceKind.Background)
            {
                // Retain decoded paint within this declared surface, not old
                // source authority. Even an empty selection still retires demand.
                surface.SetArtworkRetention(declarations[binding.Identity.Id].Node.RetainLastPresentation != false);
                var movement = selection.Source is not null && selection.Source == focusedSource &&
                    artworkFocusTarget?.TryGetTarget(out var target) == true && XamlRoot is not null &&
                    ReferenceEquals(target, FocusManager.GetFocusedElement(XamlRoot)) ? artworkFocusDirection : FocusNavigationDirection.None;
                var artworkKey = value.Node.ArtworkHandle ?? value.Node.ImageSource;
                surface.SelectBackground(value.Node.ForegroundBackgroundProcessKey, artworkKey);
                UpdateArtwork(binding, value.Node, image => surface.PublishArtwork(image, movement, artworkKey), resolve, generation,
                    sourceCurrent, fallback);
            }
            else if (surface.Fragment is { } fragment)
            {
                if (previewSuspensions.GetValueOrDefault(surface) is { IsCompleted: false }) continue;
                fragment.Session = Session;
                fragment.ResolveArtworkAsync = resolve;
                fragment.ResolveArtworkFallbackAsync = fallback;
                fragment.ArtworkGeneration = generation;
                fragment.ArtworkAuthorityCurrent = sourceCurrent;
                fragment.Failed = ReportFailure;
                _ = fragment.SetPresentationActiveAsync(true);
                surface.ResetReadingPosition(value.Node.Id);
                fragment.ApplyFragment(selectedRow is null ? presentation! : presentation!.WithStyles(selectedRow.Lease.RenderStyles), value.Node, value.Scope);
                if (declarations[binding.Identity.Id].Node.FocusSelectionMotion != null)
                    surface.SelectFragment(selection.Source, presentation!.RenderStyles.GetValueOrDefault(binding.Identity.Id)?.FocusSelectionMotion,
                        Motion.WidgetMotionOptions.From(appearance, systemAnimationsEnabled));
            }
            if (selectedRow is null && surfaceRetentions.Remove(selection.Surface, out var unused)) unused.Dispose();
        }

        UpdateFocusPreview();

        bool ForegroundSurface(PresentationSurfaceId id) => id.Kind == PresentationSurfaceKind.Background &&
            surfaceBindings.TryGetValue(id, out var owner) && declarations[owner.Identity.Id].Node.ForegroundBackgroundProcessKey != null;

        PresentationSurfaceId? Owner(string sourceId, PresentationSurfaceKind kind)
        {
            for (var declaration = declarations.GetValueOrDefault(sourceId); declaration is not null;
                declaration = declaration.ParentId is { } parent ? declarations.GetValueOrDefault(parent) : null)
            {
                var wanted = kind == PresentationSurfaceKind.Background ? ViewNodeKind.BackgroundSurface : ViewNodeKind.FocusPresentationSurface;
                if (declaration.Node.Kind != wanted) continue;
                if (kind == PresentationSurfaceKind.FocusFragment && declaration.Node.FocusPreview is not null) return null;
                // A nested background always owns its subtree, even when it opts
                // out of consuming focus artwork. Never leak into an outer owner.
                if (kind == PresentationSurfaceKind.Background && declaration.Node.UsesFocusedDescendantArtwork != true) return null;
                return new(declaration.Identity.Scope, declaration.Node.Id, kind);
            }
            return null;
        }
    }
    private static PresentationSourceId StaticIdentity(WidgetElementIdentity identity) => new(identity.Scope, identity.Id, identity.Kind.ToString(), identity.ItemPath);
    private static PresentationSourceId RowIdentity(WidgetIndexedRow row) => new(row.Lease.Range.ScopeId, row.Item.Root.Id, row.Item.Root.Kind.ToString(),
        row.Owner.Declaration.Id + ":" + row.Lease.Range.Source.SourceId + ":" + row.Lease.Range.Source.QueryGeneration + ":" + row.Item.Key);
    private static ViewNode? RowContent(WidgetIndexedRow row, PresentationSurfaceKind kind, bool foregroundSurface) => kind == PresentationSurfaceKind.FocusFragment
        ? row.Item.Root.FocusPresentation : BackgroundContent(row.Item.Root) ??
            (foregroundSurface ? new() { Id = row.Item.Root.Id, Kind = ViewNodeKind.Image } : null);
    private static ViewNode? BackgroundContent(ViewNode node) =>
        node.FocusBackgroundArtworkHandle is null && node.ForegroundBackgroundProcessKey is null ? null :
        new() { Id = node.Id, Kind = ViewNodeKind.Image, ArtworkHandle = node.FocusBackgroundArtworkHandle,
            ForegroundBackgroundProcessKey = node.ForegroundBackgroundProcessKey, ImageFit = ImageFit.Cover };
}
