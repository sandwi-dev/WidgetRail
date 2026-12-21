using WidgetRail.PlatformBroker;

namespace WidgetRail.WidgetBridge;

public sealed partial class WidgetBridgeServer
{
    private async Task HandleFilePickerAsync(BridgeEnvelope message, CancellationToken token)
    {
        var pending = FilePickerRequests.Pending;
        var (catalog, _) = _registry.CatalogSnapshot();
        var descriptor = pending is null ? null : catalog.Widgets.FirstOrDefault(widget => widget.InstanceId == pending.Widget.InstanceId);
        var configured = descriptor is null ? null : catalog.GetConfigured(descriptor.Id);
        var valid = pending is not null && configured is not null && configured.PackageId == pending.Widget.PackageId &&
            configured.PublisherId == pending.Widget.PublisherId && FilePickerRequests.IsCurrent(pending.Id);
        if (!valid && pending is not null) FilePickerRequests.Complete(pending.Id, []);
        if (message.Type == BridgeMessageTypes.TakeFilePicker)
        {
            var prompt = valid ? new BridgeFilePickerPrompt(pending!.Id, descriptor!.Id, pending.Title, pending.Multiple)
                { CommitLabel = pending.CommitLabel, Filter = pending.Filter, IsWindowChoice = pending.IsWindowChoice, IsButtonChoice = pending.IsButtonChoice, ButtonPrompt = pending.ButtonPrompt } : null;
            await ReplyAsync(message.Type, message.RequestId, new BridgeFilePickerTake(prompt), token).ConfigureAwait(false);
        }
        else if (message.Type == BridgeMessageTypes.CheckFilePicker)
        {
            var reference = BridgeJson.FromElement<BridgeFilePickerReference>(message.Payload);
            await ReplyAsync(message.Type, message.RequestId, new BridgeFilePickerCurrent(valid && pending!.Id == reference.RequestId), token).ConfigureAwait(false);
        }
        else
        {
            var completion = BridgeJson.FromElement<BridgeFilePickerCompletion>(message.Payload);
            var accepted = valid && pending!.Id == completion.RequestId && (pending.IsButtonChoice
                ? IsTrustedControllerMapper(configured!) && completion.Paths is { Count: 0 } && completion.WindowMatch is null &&
                    FilePickerRequests.CompleteButton(completion.RequestId, completion.Button, completion.Output, completion.Desktop, completion.Disable)
                : completion.Button is null && completion.Output is null && completion.Desktop is null && !completion.Disable && (pending.IsWindowChoice
                    ? completion.Paths is { Count: 0 } && FilePickerRequests.CompleteWindow(completion.RequestId, completion.WindowMatch)
                    : completion.WindowMatch == null && FilePickerRequests.Complete(completion.RequestId, completion.Paths)));
            await ReplyAsync(message.Type, message.RequestId, new BridgeFilePickerCurrent(accepted), token).ConfigureAwait(false);
        }
    }
}
