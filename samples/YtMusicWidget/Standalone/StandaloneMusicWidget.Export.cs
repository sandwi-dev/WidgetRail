using System.Text.Json;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class StandaloneMusicWidget
{
    private MusicExportPanel? _musicExport;

    public override ValueTask<WidgetIntentResult> OnIntentAsync(WidgetIntentRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_service is not IMusicExportSource source) return ValueTask.FromResult(WidgetIntentResult.Rejected);
        _musicExport ??= new(MusicTransfer.YouTube, Operations, Invalidate, source);
        return ValueTask.FromResult(_musicExport.Open(request) ? WidgetIntentResult.InteractionRequired : WidgetIntentResult.Rejected);
    }

    private WidgetView ExportView(WidgetView view) => _musicExport?.Present(view) ?? view;

    public override ValueTask<JsonElement?> OnPrepareIntentAsync(string key, WidgetIntentRequest request,
        CancellationToken cancellationToken = default) =>
        _musicExport?.PrepareAsync(HostServices.Files,key,request,cancellationToken) ??
            base.OnPrepareIntentAsync(key,request,cancellationToken);

    public override ValueTask<bool> OnIntentCompletedAsync(WidgetIntentFeedback feedback, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_musicExport?.Completed(feedback) == true);
}
