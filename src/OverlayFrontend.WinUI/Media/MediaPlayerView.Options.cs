using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Core;
using Windows.Media.Playback;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    private MenuFlyout? optionsMenu;
    private NativeMenuNavigator? optionsNavigation;
    private IDisposable? optionsTheme;
    internal bool HasOptionsMenu => optionsMenu is not null;

    private void OpenPlaybackOptions()
    {
        if (!input || disposed || changingPlacement || player is not { } owner || definition is not { } expected ||
            !playbackOptions.IsLoaded || optionsMenu is not null) return;
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        bool Current() => !disposed && active && input && ReferenceEquals(optionsMenu, menu) &&
            ReferenceEquals(player, owner) && definition?.Source == expected.Source && definition.Revision == expected.Revision &&
            currentAuthority?.Invoke() != false;
        MenuFlyoutItem Choice(string id, string label, Action action, bool selected = false)
        {
            var item = new MenuFlyoutItem { Text = label,
                Icon = selected ? new SymbolIcon(Symbol.Accept) : null,
                Command = new RelayCommand(() =>
                {
                    if (!Current()) return;
                    action(); ClosePlaybackOptions(restoreFocus: true);
                }) };
            AutomationProperties.SetAutomationId(item, "MediaPlayer.Options." + id);
            AutomationProperties.SetName(item, selected ? label + ", current" : label);
            return item;
        }
        menu.Items.Add(Choice("restart", "Restart from beginning", Replay));
        var speeds = new MenuFlyoutSubItem { Text = "Playback speed" };
        AutomationProperties.SetAutomationId(speeds, "MediaPlayer.Options.Speed");
        foreach (var rate in new[] { .5, .75, 1, 1.25, 1.5, 2 })
            speeds.Items.Add(Choice("speed." + rate.ToString(System.Globalization.CultureInfo.InvariantCulture),
                rate.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "×", () => SetPlaybackRate(rate),
                Math.Abs(owner.PlaybackSession.PlaybackRate - rate) < .01));
        menu.Items.Add(speeds);
        if (Track is { Ready: true, AudioOnly: false } && owner.Source is MediaPlaybackItem item)
        {
            try { AddTrackChoices(menu, item, Choice); }
            catch (Exception ex) when (TrackUnavailable(ex))
            {
                // A stream can disappear while its optional tracks are enumerated.
                // Leave the normal transport actions available.
                ShowMediaFeedback("Track information unavailable");
            }
        }
        if (CanChangeFullscreenFit)
            menu.Items.Add(Choice("fit", cropFullscreen ? "Fit to screen" : "Fill screen (crop)", ToggleFullscreenFit));
        menu.Items.Add(Choice("loop", owner.IsLoopingEnabled ? "Turn looping off" : "Turn looping on", ToggleLoop));
        optionsMenu = menu;
        optionsNavigation = new(menu, Current);
        optionsTheme = NativePopupTheme.Menu(menu, this);
        Input.GamepadKeyBoundary.ObserveFlyout(menu, playbackOptions);
        menu.Opened += (_, _) => { if (Current()) optionsNavigation?.FocusFirst(); };
        menu.Closed += (_, _) => { if (ReferenceEquals(optionsMenu, menu)) ClosePlaybackOptions(restoreFocus: false); };
        StopMediaChrome();
        menu.ShowAt(playbackOptions);
        InteractionChanged?.Invoke();
    }

    private static bool TrackUnavailable(Exception error) =>
        error is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException;

    private void AddTrackChoices(MenuFlyout menu, MediaPlaybackItem item,
        Func<string, string, Action, bool, MenuFlyoutItem> choice)
    {
        // Embedded track lists can change. Revalidate each choice against the
        // same playback item before touching Windows' current selection.
        void Change(Action change)
        {
            if (player?.Source is not MediaPlaybackItem current || current != item) return;
            try { change(); }
            catch (Exception ex) when (TrackUnavailable(ex))
            {
                ShowMediaFeedback("Track unavailable");
            }
        }
        static string Label(int index, string? language, string? name)
        {
            var detail = string.IsNullOrWhiteSpace(name) ? language : name;
            if (string.IsNullOrWhiteSpace(detail) || detail == "und") return $"Track {index + 1}";
            var label = WidgetRail.WidgetSdk.WidgetPlayerTimeline.Label(detail);
            return label.Length == 0 ? $"Track {index + 1}" : $"{index + 1} · {label}";
        }
        var audio = item.AudioTracks;
        if (audio.Count > 1)
        {
            var tracks = new MenuFlyoutSubItem { Text = "Audio track" };
            for (var i = 0; i < audio.Count; i++)
            {
                var index = i;
                var track = audio[index];
                if (track.SupportInfo.DecoderStatus is not (MediaDecoderStatus.FullySupported or MediaDecoderStatus.Degraded)) continue;
                tracks.Items.Add(choice($"audio.{index}", Label(index, track.Language, track.Name), () => Change(() =>
                {
                    if (index < audio.Count && audio[index] == track) audio.SelectedIndex = index;
                }), index == audio.SelectedIndex));
            }
            if (tracks.Items.Count > 1) menu.Items.Add(tracks);
        }
        var timed = item.TimedMetadataTracks;
        var captions = new MenuFlyoutSubItem { Text = "Subtitles" };
        static bool Caption(TimedMetadataTrack track) => track.TimedMetadataKind is TimedMetadataKind.Caption or TimedMetadataKind.Subtitle;
        void Select(TimedMetadataTrack? selected) => Change(() =>
        {
            if (selected != null && !timed.Contains(selected)) return;
            for (var i = 0; i < timed.Count; i++)
                if (Caption(timed[i]))
                    timed.SetPresentationMode((uint)i, timed[i] == selected
                        ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.Disabled);
        });
        var enabled = false;
        for (var i = 0; i < timed.Count; i++)
        {
            var track = timed[i];
            if (!Caption(track)) continue;
            var active = timed.GetPresentationMode((uint)i) == TimedMetadataTrackPresentationMode.PlatformPresented;
            enabled |= active;
            captions.Items.Add(choice($"caption.{i}", Label(i, track.Language, track.Label), () => Select(track), active));
        }
        if (captions.Items.Count == 0) return;
        captions.Items.Insert(0, choice("caption.off", "Off", () => Select(null), !enabled));
        menu.Items.Add(captions);
    }

    private void ClosePlaybackOptions(bool restoreFocus = false)
    {
        if (optionsMenu is not { } menu) return;
        optionsMenu = null;
        optionsNavigation?.Dispose(); optionsNavigation = null;
        optionsTheme?.Dispose(); optionsTheme = null;
        menu.Hide();
        if (restoreFocus && input && !disposed && playbackOptions.IsLoaded) playbackOptions.Focus(FocusState.Keyboard);
        if (input && !disposed) videoChrome.Reveal();
        InteractionChanged?.Invoke();
    }

    private void SetPlaybackRate(double rate)
    {
        if (!input || player is null) return;
        requestedRate = rate;
        player.PlaybackSession.PlaybackRate = rate;
        Refresh(); InteractionChanged?.Invoke();
    }
}
