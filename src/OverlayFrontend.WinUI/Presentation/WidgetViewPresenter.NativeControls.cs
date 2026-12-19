using Microsoft.UI.Xaml;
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
            if (declarations[binding.Identity.Id].Node.MediaPlayer?.Presentation != MediaPlayerPresentation.Persistent) continue;
            var targets = bindings.Values.Where(candidate => candidate.Identity.Scope == binding.Identity.Scope &&
                declarations[candidate.Identity.Id].Node.PlaybackBinding?.PlayerId == binding.Identity.Id).ToArray();
            if (targets.Length == 0) continue;
            bool? wasPlaying = null, wasMuted = null;
            media.NativeControlsChanged = Update;
            Update(media);

            void Update(MediaPlayerView source)
            {
                if (disposed || bindings.GetValueOrDefault(binding.Identity.Id) != binding) return;
                var ready = source.HasNativeTrack;
                var playing = ready && source.IsPlaying;
                var muted = ready && source.NativeMuted;
                foreach (var target in targets)
                {
                    if (bindings.GetValueOrDefault(target.Identity.Id) != target ||
                        declarations[target.Identity.Id].Node is not { PlaybackBinding: { } part } node) continue;
                    switch (target.Element)
                    {
                        case Button button:
                            button.IsEnabled = ready && node.IsDisabled != true;
                            var pause = part.Role == NativeMediaRole.PlayPause;
                            var alternate = pause ? playing : muted;
                            if ((pause ? wasPlaying : wasMuted) == alternate) break;
                            var label = pause ? alternate ? "Pause" : "Play" : alternate ? "Unmute" : "Mute";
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
                                SetSliderValue(slider, !ready ? 0 : seek ? source.NativeProgress : source.NativeVolume);
                            break;
                        case TextBlock text:
                            var time = ready ? source.NativeTime(part.Role == NativeMediaRole.Duration) : node.Text ?? "";
                            if (text.Text == time) break;
                            WidgetTextStyleAdapter.SetSource(text, time);
                            AutomationProperties.SetName(text, time);
                            break;
                    }
                }
                wasPlaying = playing;
                wasMuted = muted;
            }
        }
    }

    private void InvokeNativeControl(WidgetElementIdentity identity, NativeMediaBinding control, double? value = null)
    {
        if (presentation is not { } current || !IsBindingCurrent(current) || identity.Scope != activeScope ||
            bindings.GetValueOrDefault(control.PlayerId) is not { Element: MediaPlayerView media } owner ||
            owner.Identity.Scope != identity.Scope || !media.CurrentPlaybackView) return;
        media.ExecuteControl(control.Role, value);
    }
}
