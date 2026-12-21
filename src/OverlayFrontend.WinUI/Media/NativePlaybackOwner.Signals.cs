using Microsoft.UI.Dispatching;
using Windows.Media.Playback;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class NativePlaybackOwner
{
    // The passive dock never receives a media owner or a command route.
    internal Track? SignalTrack(WidgetPresentationActivity? report)
    {
        if (report?.WorkerRun == null || !tracks.TryGetValue(report.Authority.WidgetId, out var track) ||
            !track.Definition.Options.EnableAudioSignals) return null;
        var a = track.Authority;
        var b = report.Authority;
        return a.WorkerRun == report.WorkerRun && a.WidgetInstanceId == b.WidgetInstanceId &&
            a.RuntimeGeneration == b.RuntimeGeneration && a.SessionGeneration == b.SessionGeneration &&
            Current(track) ? track : null;
    }

    internal sealed partial class Track
    {
        private NativeAudioSignals? signals;
        private DispatcherQueueTimer? signalTimer;
        private event Action<Track?>? signalChanged;
        private AudioLevels levels;
        private readonly float[] history = new float[32];
        private long lastSignalTicks = -1;
        private bool signalActive;
#if ENABLE_WIDGET_VALIDATION
        internal bool Analyzing => signalActive;
        internal bool UpdatingSignals => signalTimer?.IsRunning == true;
        internal int SignalFrames { get; private set; }
        internal float MaximumEnergy { get; private set; }
        internal int SignalGaps { get; private set; }
#endif

        internal void Listen(Action<Track?> callback, bool add)
        {
            if (closed) return;
            if (add) signalChanged += callback;
            else signalChanged -= callback;
            UpdateSignalDemand();
        }

        private void UpdateSignalDemand()
        {
            bool needed = signalChanged != null && signals != null && !closed;
            if (needed != signalActive)
            {
                signalActive = needed;
                signals?.SetActive(needed);
                ResetLevels();
            }
            if (!needed || Player?.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
            {
                signalTimer?.Stop();
                return;
            }
            if (signalTimer == null)
            {
                signalTimer = owner.dispatcher.CreateTimer();
                signalTimer.Interval = TimeSpan.FromMilliseconds(33);
                signalTimer.Tick += SignalTick;
            }
            if (!signalTimer.IsRunning) signalTimer.Start();
        }

        private void ResetLevels()
        {
            levels = default;
            Array.Clear(history);
            lastSignalTicks = -1;
        }

        private void SignalTick(DispatcherQueueTimer sender, object args)
        {
            if (!signalActive || closed || signals == null || Player == null) return;
            var clock = Player.PlaybackSession;
            if (clock.PlaybackState != MediaPlaybackState.Playing) { sender.Stop(); return; }
            var position = clock.Position;
            if (position.Ticks == lastSignalTicks) return;
            if (!signals.TryRead(position, out var sample))
            {
                if (lastSignalTicks >= 0)
                {
                    ResetLevels();
#if ENABLE_WIDGET_VALIDATION
                    SignalGaps++;
#endif
                    signalChanged?.Invoke(null);
                }
                return;
            }
            if (position.Ticks < lastSignalTicks || position.Ticks - lastSignalTicks > 2000000) ResetLevels();
            lastSignalTicks = position.Ticks;
            levels = sample;
#if ENABLE_WIDGET_VALIDATION
            ++SignalFrames;
            MaximumEnergy = Math.Max(MaximumEnergy, sample.Rms);
#endif
            Array.Copy(history, 0, history, 1, history.Length - 1);
            history[0] = Energy(sample.Rms);
            signalChanged?.Invoke(this);
        }

        private static float Energy(float value) => MathF.Min(1, MathF.Sqrt(2 * value));

        internal float SignalValue(AudioDrawingBinding binding)
        {
            float Band(int start, int end)
            {
                float sum = 0;
                for (var i=start; i<end; ++i) sum += levels.Bands[i] * levels.Bands[i];
                return Energy(MathF.Sqrt(sum));
            }
            return binding.Signal switch
            {
                AudioSignal.Peak => levels.Peak,
                AudioSignal.Energy => Energy(levels.Rms),
                AudioSignal.Bass => Band(0,5),
                AudioSignal.Mid => Band(5,11),
                AudioSignal.Treble => Band(11,16),
                AudioSignal.Band when (uint)binding.Index < 16 => Energy(levels.Bands[binding.Index]),
                AudioSignal.History when (uint)binding.Index < 32 => history[binding.Index],
                _ => 0
            };
        }

        private void CloseSignals()
        {
            signalTimer?.Stop();
            if (signalTimer != null) signalTimer.Tick -= SignalTick;
            signalTimer = null;
            signals?.Dispose();
            signals = null;
            signalActive = false;
            signalChanged?.Invoke(null);
            signalChanged = null;
        }
    }
}
