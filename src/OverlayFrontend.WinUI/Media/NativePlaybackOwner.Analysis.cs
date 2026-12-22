using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;
using WidgetRail.Shared;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class NativePlaybackOwner
{
    // A decode never competes with another widget's waveform generation.
    // Playback itself does not acquire this semaphore.
    private readonly NativeAudioPeakCache peakCache;
    private static readonly SemaphoreSlim analysisSlot = new(1, 1);

    internal sealed partial class Track
    {
        private string peakPackage = "", peakPublisher = "";
        private int peakConsumers;
#if ENABLE_WIDGET_VALIDATION
        internal int VisiblePeakBands => peakConsumers;
        internal int AnalysisAttempts { get; private set; }
        internal string? AnalysisFailure { get; private set; }
#endif
        private CancellationTokenSource? analysis;
        internal DrawingDefinition? Envelope { get; private set; }
        private byte[]? analyzedLevels;
        private DrawingDefinition? contours;
        internal DrawingDefinition? Contours => analyzedLevels is null ? null :
            contours ??= AudioEnvelope.Contours(analyzedLevels);
        internal bool FlatAudio { get; private set; }
        private bool attemptedAnalysis;

        internal void ChangePeakDemand(bool add)
        {
            if (closed) return;
            if (!add)
            {
                if (--peakConsumers == 0) ReleaseAnalysis();
                return;
            }
            ++peakConsumers;
            TryAnalyze();
        }

        private void ReleaseAnalysis()
        {
            var job = analysis;
            analysis = null;
            job?.Cancel();
        }

        private void TryAnalyze()
        {
            if (peakConsumers == 0 || closed || attemptedAnalysis || analysis != null || !AudioOnly ||
                Player == null || !Ready || !owner.Current(this) ||
                Definition.Source.Kind is not (MediaPlayerSourceKind.LocalFile or MediaPlayerSourceKind.PickedFile) ||
                Resolved is not { } resolved || !Uri.TryCreate(resolved.Uri, UriKind.Absolute, out var uri) ||
                !uri.IsFile || uri.IsUnc || uri.Host.Length != 0) return;
            var duration = Player.PlaybackSession.NaturalDuration;
            if (duration <= TimeSpan.Zero || duration > NativeAudioPeaks.MaxDuration) return;
#if ENABLE_WIDGET_VALIDATION
            AnalysisAttempts++;
#endif
            var job = analysis = new CancellationTokenSource();
            _ = AnalyzeAsync(job, uri.LocalPath, duration, selectedFile?.Identity);
        }

        private async Task AnalyzeAsync(CancellationTokenSource job, string path, TimeSpan duration, CaptureFileIdentity? selected)
        {
            var token = job.Token;
            byte[]? levels = null;
            try
            {
                // Keep first paint, play and short-lived track changes ahead of
                // local analysis. A queued job cannot retain a picker stream.
                await Task.Delay(120, token).ConfigureAwait(false);
                await analysisSlot.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    levels = await Task.Run(() =>
                    {
                        if (!NativeAudioPeaks.SupportedPath(path)) return null;
                        using var pin = CapturePinnedFile.Open(path);
                        if (selected != null && selected != pin.Identity) return null;
                        return owner.peakCache.Resolve(peakPackage, peakPublisher, pin, duration, token, NativeAudioPeaks.Analyze);
                    }, token).ConfigureAwait(false);
                }
                finally { analysisSlot.Release(); }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
#if ENABLE_WIDGET_VALIDATION
                AnalysisFailure = e.GetType().Name + " " + e.HResult.ToString("X");
#endif
                // An unsupported local format, sharing violation or missing
                // decoder must leave the authored track and transport usable.
            }
            finally
            {
                if (!owner.dispatcher.TryEnqueue(() =>
                {
                    job.Dispose();
                    if (analysis != job) return;
                    analysis = null;
                    if (closed || peakConsumers == 0 || token.IsCancellationRequested || !owner.Current(this)) return;
                    attemptedAnalysis = true;
                    if (levels is null) return;
                    Envelope = AudioEnvelope.Create(levels);
                    FlatAudio = Envelope == null;
                    if (!FlatAudio) analyzedLevels = levels;
                    foreach (var view in views.Keys.ToArray())
                        if (view.IsLoaded && view.CurrentPlaybackView) view.NativeControlsChanged?.Invoke(view);
                })) job.Dispose();
            }
        }
    }
}
