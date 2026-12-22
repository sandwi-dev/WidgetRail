using Microsoft.UI.Xaml;
using Windows.Media.Playback;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    private void BindNativeControls()
    {
        // Only bind to the co-declared viewport in this presenter. A different
        // pin, modal or preview has its own scope and command admission.
        foreach (var binding in bindings.Values)
        {
            // An inactive presenter can receive its first snapshot before
            // SessionOwner is assigned. Subscribe now so activation can wake it.
            if (binding.Element is not MediaPlayerView media) continue;
            media.NativeControlsChanged = null;
            if (declarations[binding.Identity.Id].Node.MediaPlayer is not { Presentation: MediaPlayerPresentation.Persistent } mediaDefinition) continue;
            var targets = bindings.Values.Where(candidate => candidate.Identity.Scope == binding.Identity.Scope &&
                declarations[candidate.Identity.Id].Node.PlaybackBinding?.PlayerId == binding.Identity.Id).ToArray();
            media.SetTransportOverlay(targets.FirstOrDefault(t =>
                declarations[t.Identity.Id].Node.PlaybackBinding?.Role == NativeMediaRole.VideoOverlay)?.Element);
            if (targets.Length == 0) continue;
            bool? wasPlaying = null, wasMuted = null, wasOpening = null;
            media.NativeControlsChanged = Update;
            Update(media);

            void Update(MediaPlayerView source)
            {
                if (disposed || bindings.GetValueOrDefault(binding.Identity.Id) != binding) return;
                var ready = source.HasNativeTrack;
                var playing = ready && source.IsPlaying;
                // Binding defaults are placeholders, not transport events. During
                // handoff paint the incoming preference and play intent. Keep
                // controls disabled until this viewport owns a usable track.
                var opening = source.Track is { } track && (!ready || track.Starting);
                var showPause = playing || opening && mediaDefinition.Options.AutoPlay;
                var muted = ready ? source.NativeMuted : source.Track?.OpeningMuted ?? mediaDefinition.Options.Muted;
                foreach (var target in targets)
                {
                    if (bindings.GetValueOrDefault(target.Identity.Id) != target ||
                        declarations[target.Identity.Id].Node is not { PlaybackBinding: { } part } node) continue;
                    switch (target.Element)
                    {
                        case WidgetDrawing waveform when part.Role == NativeMediaRole.AudioEnvelope:
                            var showingEnvelope = waveform.HasEnvelope;
                            waveform.BindEnvelope(ready ? source.Track : null, MotionOptions.Reduced);
                            if (elementAnimations?.TryGetValue(target, out var loop) == true &&
                                (showingEnvelope != waveform.HasEnvelope || loop.PlaybackPaused == playing))
                                RefreshElementAnimation(target, loop);
                            break;
                        case WidgetDrawing reactive when part.Role == NativeMediaRole.DrawingMotion:
                            if (node.Drawing?.UsesAudio == true)
                                reactive.BindSignals(ready ? source.Track : null, motionSuspended || MotionOptions.Reduced || IsModalBackdrop(node.Id));
                            if (elementAnimations?.TryGetValue(target, out var animation) == true &&
                                animation.PlaybackPaused == playing)
                                animation.Refresh(MotionOptions, presentationActive && !motionSuspended &&
                                    !IsModalBackdrop(target.Identity.Id), playing);
                            break;
                        case Button cue when part.Role is NativeMediaRole.PreviousCue or NativeMediaRole.NextCue:
                            cue.IsEnabled = ready && node.IsDisabled != true && source.CuePosition(part) != null;
                            break;
                        case Button skip when part.Role is NativeMediaRole.Back10 or NativeMediaRole.Forward10:
                            skip.IsEnabled = ready && source.NativeSeekable && node.IsDisabled != true;
                            break;
                        case Button button:
                            var pause = part.Role == NativeMediaRole.PlayPause;
                            var enabled = ready && (!pause || !opening) && node.IsDisabled != true;
                            // Disabling the focused transport while a new decoder opens
                            // otherwise moves A to a different action, often Next.
                            button.AllowFocusWhenDisabled = pause && !enabled && node.IsDisabled != true &&
                                (opening || applying || !source.CurrentPlaybackView) && button.FocusState != FocusState.Unfocused;
                            button.IsEnabled = enabled;
                            var alternate = pause ? showPause : muted;
                            if ((pause ? wasPlaying : wasMuted) == alternate && (!pause || wasOpening == opening)) break;
                            var label = pause ? opening ? "Loading" : alternate ? "Pause" : "Play" : alternate ? "Unmute" : "Mute";
                            UpdateButtonContent(target, button, alternate
                                ? node with { Glyph = part.AlternateGlyph, PackageIcon = part.AlternateIcon }
                                : node);
                            AutomationProperties.SetName(button, label);
                            NativePopupTheme.SetToolTip(button, label);
                            break;
                        case Slider slider:
                            bool seek = part.Role == NativeMediaRole.Timeline;
                            slider.IsEnabled = ready && node.IsDisabled != true && (!seek || source.NativeSeekable);
                            if (!ready || !Input.PointerCaptureLifetime.HasCaptureWithin(slider))
                                SetSliderValue(slider, seek ? ready ? source.NativeProgress : 0 :
                                    ready ? source.NativeVolume : (source.Track?.OpeningVolume ?? mediaDefinition.Options.Volume) * 100);
                            break;
                        case TextBlock text:
                            var time = !ready ? node.Text ?? "" : part.Role == NativeMediaRole.TimedText
                                ? part.TextAt(source.NativePositionMilliseconds) ?? node.Text ?? ""
                                : source.NativeTime(part.Role == NativeMediaRole.Duration);
                            if (text.Text == time) break;
                            WidgetTextStyleAdapter.SetSource(text, time);
                            AutomationProperties.SetName(text, time);
                            break;
                    }
                }
                wasPlaying = showPause;
                wasOpening = opening;
                wasMuted = muted;
            }
        }
    }

    // The custom player can be a sibling of a very long list. Offer the same X
    // gesture as the native transport only when the local target is unambiguous.
    // Do not steal a declared shortcut, a context menu, or an adjustment gesture.
    private MediaPlayerView? PlaybackShortcut(IReadOnlyList<ViewNode> path)
    {
        if (path.Count == 0 || adjustingSlider != null || previewOwner != null ||
            presentation is not { } current || !IsBindingCurrent(current) ||
            ControllerShortcutResolver.ResolvePath(path, ControllerButton.X, ControllerEventPhase.Pressed).Status
                != ControllerShortcutResolutionStatus.NoMatch) return null;
        MediaPlayerView? match = null;
        foreach (var binding in bindings.Values)
        {
            if (binding.Identity.Scope != activeScope || binding.Element is not Button { IsEnabled: true } ||
                !declarations.TryGetValue(binding.Identity.Id, out var declared) ||
                declared.Node.PlaybackBinding is not { Role: NativeMediaRole.PlayPause } command ||
                bindings.GetValueOrDefault(command.PlayerId) is not { Element: MediaPlayerView media } owner ||
                owner.Identity.Scope != activeScope || !media.HasNativeTrack || !media.AcceptsPlaybackInput || !Eligible(binding)) continue;
            if (match != null && match != media) return null;
            match = media;
        }
        return match;
    }

    // Native playback can change a row's status while its refreshed input
    // lease is pending. The old declaration may veto a shortcut, never grant
    // it. The collection rechecks its exact occurrence before calling back.
    private bool WaitForPlaybackShortcut()
    {
        if (presentation is not { Selection: null } displayed ||
            NativePlayback?.StatePublication(displayed.Frame.Authority) is not { } publication ||
            FocusedBinding() is not { Element: WidgetIndexedCollectionView rows } focused || !Eligible(focused) ||
            rows.FocusedRow() is not { } row || row.Lease.IsCurrent ||
            row.Item.Root.ContextMenuButton == ControllerButton.X) return false;
        var path = BindingPath(focused);
        path.Add(row.Item.Root);
        if (PlaybackShortcut(path) is not { Track: { } track } player || !track.AcceptsCommand) return false;
        var state = track.Player?.PlaybackSession.PlaybackState;
        if (state is not (MediaPlaybackState.Playing or MediaPlaybackState.Paused)) return false;
        return rows.DeferPlaybackShortcut(row, publication, () =>
        {
            if (!IsBindingCurrent(displayed) || HasTransientControl || previewEntered ||
                FocusedBinding() != focused || FindContextTarget(ControllerButton.X) != null ||
                PlaybackShortcut(ControllerFocusPath()) != player ||
                player.Track != track || track.Player?.PlaybackSession.PlaybackState != state) return;
            player.ExecuteControl(NativeMediaRole.PlayPause);
        });
    }

    private MediaPlayerView? NativeControlOwner(WidgetElementIdentity identity, NativeMediaBinding control)
    {
        if (presentation is not { } current || !IsBindingCurrent(current) || identity.Scope != activeScope ||
            bindings.GetValueOrDefault(control.PlayerId) is not { Element: MediaPlayerView media } owner ||
            owner.Identity.Scope != identity.Scope || !media.CurrentPlaybackView) return null;
        return media;
    }

    internal static bool SameNativeCommand(NativeMediaBinding original, NativeMediaBinding? current)
    {
        // A seek acknowledgement can republish while the next press is being
        // admitted. JSON creates a fresh cue array even for the same lyrics.
        // Compare every cue and every other binding field. The caller must
        // independently verify the original view, track and selection.
        return original == current ||
            (original.Role is NativeMediaRole.PreviousCue or NativeMediaRole.NextCue &&
             original.Cues is { } cues && current?.Cues is { } next &&
             original == (current with { Cues = cues }) && cues.SequenceEqual(next));
    }

    private void InvokeNativeControl(WidgetElementIdentity identity, NativeMediaBinding control, double? value = null)
    {
        var player = NativeControlOwner(identity, control);
        if (player == null) return;
        if (control.Role is NativeMediaRole.NextCue or NativeMediaRole.PreviousCue)
            player.SeekCue(control);
        else player.ExecuteControl(control.Role, value);
    }
}
