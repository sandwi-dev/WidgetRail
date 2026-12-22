using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.CaptureLibrary;

public sealed partial class CaptureLibraryWidget
{
    private sealed record FolderInventory(IReadOnlyList<CaptureLibrarySource> Managed, IReadOnlyList<CaptureLibraryFolder> Folders);
    private bool showSources;
    private readonly WidgetResource<FolderInventory> captureSources;
    private IReadOnlyList<CaptureLibrarySource>? linkedSources => captureSources.Snapshot.Value?.Managed;
    private IReadOnlyList<CaptureLibraryFolder>? allFolders => captureSources.Snapshot.Value?.Folders;
    private CaptureLibrarySource? pendingSourceRemoval;

    private WidgetResource<FolderInventory> CreateSourcesResource() => CreateResource<FolderInventory>(
        "capture-library.sources.data",new()
        {
            Load = async token =>
            {
                var library = HostServices.CaptureLibrary;
                var managed = await library.GetSourcesAsync(token);
                var inventory = await library.FolderInventoryAsync(token);
                return new(managed, inventory.Items);
            },
            Lifetime = WidgetOperationLifetime.Widget,
            MapError = error => error is WidgetCapabilityException capability ? new(capability.ErrorCode,Explain(capability.ErrorCode)) :
                new("capture_sources_unavailable","Capture folders could not be read. Refresh to try again."),
        });

    private bool HandleSourceAction(WidgetActionEvent action)
    {
        if (action.ActionId == "capture-library.sources.close" && showSources)
        {
            showSources = false; pendingSourceRemoval = null;
            captureSources.Cancel();
            Operations.Cancel("capture-library.work");
            model.Update(state => state with { Busy = false }); Invalidate(); return true;
        }
        if (model.Value.Busy) return false;
        if (action.ActionId == "capture-library.sources.open")
        {
            showSources = true; pendingSourceRemoval = null;
            Work(LoadSourcesAsync); return true;
        }
        if (!showSources && action.ActionId != "capture-library.sources.windows") return false;
        if (action.ActionId == "capture-library.sources.refresh")
        {
            if (AccessBlocked(captureSources.Snapshot.Error?.Code))
                RecoverReadAccess(() => showSources && AccessBlocked(captureSources.Snapshot.Error?.Code));
            else Work(LoadSourcesAsync);
            return true;
        }
        if (action.ActionId is "capture-library.sources.add" or "capture-library.sources.windows")
        {
            Work(async token =>
            {
                await RequirePermissionsAsync([WidgetCaptureLibraryCapabilities.ReadPermission,WidgetCaptureLibraryCapabilities.ManagePermission],token);
                var source = action.ActionId == "capture-library.sources.windows"
                    ? await HostServices.CaptureLibrary.ChooseKnownSourceAsync(CaptureLibraryKnownLocation.WindowsGameCaptures, "Windows captures", token)
                    : await HostServices.CaptureLibrary.ChooseSourceAsync("Capture folder",token);
                token.ThrowIfCancellationRequested();
                await LoadSourcesAsync(token);
                if (source is not null) UpdateFeedback(state => state with { Message = "Folder connected. Supported captures will appear as it is scanned." });
                QueueGalleryRefresh();
            }); return true;
        }
        if (allFolders is { } folders)
        {
            foreach (var operation in new[] { "repair", "disconnect", "cleanup" })
            {
                var folder = folders.FirstOrDefault(f => f.SourceId.Length != 0 &&
                    action.ActionId == $"capture-library.sources.{operation}.{f.SourceId}");
                if (folder is null) continue;
                Work(async token =>
                {
                    await RequirePermissionsAsync([WidgetCaptureLibraryCapabilities.ReadPermission, WidgetCaptureLibraryCapabilities.ManagePermission], token);
                    var result = await HostServices.CaptureLibrary.ReviewSourceAsync(folder.SourceId, operation, token);
                    token.ThrowIfCancellationRequested();
                    if (!result.Completed) return;
                    await LoadSourcesAsync(token);
                    QueueGalleryRefresh();
                    UpdateFeedback(s => s with { Message = operation switch
                    {
                        "repair" => "Connection repaired. Capture history was kept.",
                        "disconnect" => "Folder disconnected. Original files were kept.",
                        _ => $"Removed {result.Removed:N0} entries · {result.Skipped:N0} skipped · {result.Failed:N0} failed."
                    }});
                });
                return true;
            }
        }
        if (action.ActionId == "capture-library.sources.cancel-remove")
        { pendingSourceRemoval = null; Invalidate(); return true; }
        if (action.ActionId == "capture-library.sources.confirm-remove" && pendingSourceRemoval is { } selected)
        {
            Work(async token =>
            {
                await RequirePermissionsAsync([WidgetCaptureLibraryCapabilities.ManagePermission],token);
                await HostServices.CaptureLibrary.RemoveSourceAsync(selected.Id,token);
                token.ThrowIfCancellationRequested(); pendingSourceRemoval = null;
                await LoadSourcesAsync(token); await RefreshGalleryAsync(token);
                UpdateFeedback(state => state with { Message = "Folder disconnected. Its original files were kept." });
            }); return true;
        }
        if (linkedSources?.FirstOrDefault(source => action.ActionId == "capture-library.sources.remove." + source.Id) is { } removal)
        { pendingSourceRemoval = removal; Invalidate(); return true; }
        return false;
    }

    private async Task LoadSourcesAsync(CancellationToken token)
    {
        var result = await captureSources.Refresh().Completion.WaitAsync(token);
        if (result.Exception is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        token.ThrowIfCancellationRequested();
    }

    private WidgetView WithSources(WidgetView view, State state) => !showSources ? view : view.WithModal(SourceModal(state));

    private WidgetModal SourceModal(State state)
    {
        if (pendingSourceRemoval is { } removal)
            return new("capture-library.sources.confirm", "Disconnect capture folder?",
                UI.Stack("capture-library.sources.confirm.content",
                    UI.Text(removal.CanonicalFolderPath,"capture-library.sources.confirm.path").Classes("capture-help"),
                    UI.Text("Its linked entries will be removed from this library. Original files stay in the folder.","capture-library.sources.confirm.help"),
                    UI.Row("capture-library.sources.confirm.actions",
                        UI.Button("Cancel","capture-library.sources.cancel-remove","capture-library.sources.cancel-remove").Busy(state.Busy),
                        UI.Button("Disconnect","capture-library.sources.confirm-remove","capture-library.sources.confirm-remove").Busy(state.Busy))),
                "capture-library.sources.cancel-remove","capture-library.sources.cancel-remove");
        var items = new List<WidgetElement>
        {
            UI.Text("Link capture folders to browse their files here without moving or copying the originals.","capture-library.sources.help").Classes("capture-help"),
            UI.Row("capture-library.sources.actions",
                UI.Button("Add folder…","capture-library.sources.add","capture-library.sources.add").Disabled(allFolders?.Count > CaptureLibrarySourceLimits.MaximumSources).Busy(state.Busy),
                UI.Button("Link Windows captures…","capture-library.sources.windows","capture-library.sources.windows").Disabled(allFolders?.Count > CaptureLibrarySourceLimits.MaximumSources).Busy(state.Busy),
                UI.Button(AccessBlocked(captureSources.Snapshot.Error?.Code) ? "Allow library access" : "Refresh","capture-library.sources.refresh","capture-library.sources.refresh").Busy(state.Busy)),
        };
        if (allFolders is not { } folders || linkedSources is not { } managed)
            items.Add(UI.Text(state.Busy ? "Loading folders…" : "Folders could not be loaded.","capture-library.sources.loading"));
        else
        {
            var owned = folders.FirstOrDefault(f => f.SourceId.Length == 0);
            if (owned is not null)
                items.Add(UI.Text($"{owned.Label} · {owned.Count:N0} entries", "capture-library.sources.owned").Classes("capture-heading"));
            if (!folders.Any(f => f.SourceId.Length != 0))
                items.Add(UI.Text("No external folders linked yet.", "capture-library.sources.empty").Classes("capture-help"));
            foreach (var folder in folders.Where(f => f.SourceId.Length != 0))
            {
                var local = managed.FirstOrDefault(source => source.Id == folder.SourceId);
                var id = "capture-library.sources." + folder.SourceId;
                var summary = folder.Summary;
                var count = local?.LinkedCount ?? folder.Count;
                var status = summary is null ? $"{count:N0} captures" :
                    $"{folder.Count - summary.Unavailable:N0} available · {summary.Unavailable:N0} unavailable · {summary.Hidden:N0} hidden";
                if (local is { UnsupportedCount: > 0 }) status += $" · {local.UnsupportedCount:N0} unsupported files";
                var offline = summary?.Reachable == false || local?.Available == false;
                if (offline) status = "Folder offline · " + status;
                var controls = new List<WidgetElement>();
                WidgetElement Action(string name, string verb) =>
                    UI.Button(name, $"capture-library.sources.{verb}.{folder.SourceId}", id+"."+verb)
                        .Disabled(offline && verb != "disconnect" && verb != "remove").Busy(state.Busy);
                if (local is null)
                    controls.Add(Action("Repair connection", "repair"));
                if (summary is { Unavailable: > 0 })
                    controls.Add(Action("Clean up missing entries", "cleanup"));
                controls.Add(Action("Disconnect", local is null ? "disconnect" : "remove"));
                var owner = local is not null ? "Managed here" : summary is null ? "Linked folder" :
                    summary.ManagerName is { } manager ? "Managed in " + manager :
                    (summary.Legacy ? "Earlier installation · " : "Connected by · ") + summary.PackageId;
                WidgetElement heading = UI.Text(local?.CanonicalFolderPath ?? folder.Label,id+".path").Classes("capture-heading");
                if (local is null && summary is { ManagerName: null, PackageId.Length: >= 3 and <= 128 })
                {
                    var payload = System.Text.Json.JsonSerializer.SerializeToElement(new PackagePayload(summary.PackageId), CaptureJson.Default.PackagePayload);
                    heading = UI.Row(id+".heading", heading,
                        UI.Button("View in Catalogue", "unused", id+".catalogue")
                            .OpenIntent(WidgetIntentContracts.MarketplaceListing, payload, WidgetIntentPresentation.OpenWidget)
                            .WithIntentFeedback().Busy(state.Busy)).Classes("capture-header-tools");
                }
                items.Add(UI.Stack(id, heading,
                    UI.Text(owner,id+".owner").Classes("capture-help"),
                    UI.Text(status,id+".status").Classes("capture-help"),
                    UI.Row(id+".actions", controls.ToArray()).Classes("capture-header-tools")).Classes("capture-settings-section"));
            }
        }
        if (state.PermissionRequired && state.Message is { } message) items.Add(UI.Text(message,"capture-library.sources.status").Classes("capture-help"));
        else if (captureSources.Snapshot.Error is { } error) items.Add(UI.Text(error.Message,"capture-library.sources.status").Classes("capture-help"));
        if (AccessBlocked(captureSources.Snapshot.Error?.Code)) items.Add(PermissionsButton("capture-library.sources.permissions"));
        return new("capture-library-sources","Capture folders",UI.Stack("capture-library.sources.content",items.ToArray()),
            "capture-library-sources.close","capture-library.sources.close");
    }
}
