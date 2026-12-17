using WidgetRail.Samples.DiscordWebView.Domain;
using WidgetRail.WidgetSdk;
using WidgetRail.Widgets;

namespace WidgetRail.Samples.DiscordWebView;

public sealed partial class DiscordWebViewWidget
{
    private (string Session, string Account, string Channel, string Name, string Detail)? lastCallTile;

    // Invoked under the same serialization boundary as the existing call summary.
    // Speaking changes have no effect on this presentation.
    private void PublishCallTile(DiscordState? data)
    {
        if (data is not { Ready: true, ChannelId: { } channel } || client?.Reference is not { } session)
        {
            if (lastCallTile != null) _ = LiveRailTile.UpdateAsync(HostServices);
            lastCallTile = null;
            return;
        }
        var count = data.Participants.Length;
        var title = string.IsNullOrWhiteSpace(data.ChannelName) ? "Voice call" : data.ChannelName;
        var state = data.VoiceConnection switch
        {
            "connecting" => "Connecting",
            "reconnecting" => "Reconnecting",
            _ when data.Deafened => "Deafened",
            _ when data.Muted => "Muted",
            _ => "Mic on"
        };
        var detail = $"{count} in call · {state}";
        var next = (session.Id, data.Account, channel, title, detail);
        if (lastCallTile == next) return;
        lastCallTile = next;
        var mic = data.Muted || data.Deafened ? DiscordIcons.Muted : DiscordIcons.Microphone;
        var compact = UI.Grid("call.icon", [GridTrack.Star(), GridTrack.Pixel(16)], [GridTrack.Star()],
            UI.Icon(mic, "call.mic", state).Classes("call-tile-mic"),
            UI.Text(count.ToString(), "call.count").Classes("call-tile-count").InGrid(1));
        _ = LiveRailTile.UpdateAsync(HostServices, compact, title, detail, UI.Icon(DiscordIcons.Mark, "call.brand", "Discord"));
    }
}
