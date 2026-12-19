using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.Samples.YouTubeWidget;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.YouTubeWidget.Tests;

public sealed partial class YouTubeWidgetTests
{
    [TestMethod]
    public async Task PublishedVideoTargetsOneConfirmedLoadAcrossPauseMuteAndReload()
    {
        var reports = new ConcurrentQueue<WidgetActivity>();
        var widget = WidgetTestHost.Attach(new YouTubeVideoWidget(new FakeApplicationService()),
            new WidgetTestHostServicesBuilder().WithHandler(WidgetActivityCapabilities.Report, (value, _) =>
            { reports.Enqueue(value); return ValueTask.FromResult(new WidgetActivityReceipt(true)); }).Build());
        long snapshot = 0;
        EmbeddedMediaPlaybackCommand? Pending() =>
            widget.RenderSnapshot("youtube-player", ++snapshot).EmbeddedMediaSession?.PendingCommand;
        ValueTask<bool> Send(string key, WidgetPlayerOperation operation, double? value = null) =>
            WidgetTestHost.InvokePlayerCommandAsync(widget, new(key, operation, value));
        async Task WaitFor(Func<WidgetPlayer?, bool> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (reports.LastOrDefault() is not { } latest || !condition(latest.Player))
                await Task.Delay(10, timeout.Token);
        }
        try
        {
            var configured = NextInvalidation(widget);
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
            await configured;
            await widget.OnActionAsync(new("youtube.link.open", "youtube.link.open"));
            await CommitAsync(widget, $"https://youtu.be/{VideoId}");
            var load = Pending()!;
            await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Paused, 1, duration: 100);
            Assert.IsFalse(await Send(load.Sequence.ToString(), WidgetPlayerOperation.Play),
                "An initially paused load has never played.");
            // Subsequent native observations have no pending command correlation.
            await ObserveAsync(widget, load with { Sequence = 0 }, EmbeddedMediaPlaybackState.Playing, 2, 12, 100, .7);
            await WaitFor(p => p is { Playing: true, CanPause: true });
            var published = reports.Last().Player!;
            Assert.AreEqual("YouTube video", published.Title);
            Assert.AreEqual(12000L, published.PositionMilliseconds);
            Assert.AreEqual(100000L, published.DurationMilliseconds);
            Assert.AreEqual(.7, published.Volume);
            Assert.IsFalse(await Send(published.Key, WidgetPlayerOperation.Next));
            Assert.IsFalse(await Send(published.Key, WidgetPlayerOperation.Play));
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            Assert.IsTrue(await Send(published.Key, WidgetPlayerOperation.Pause));
            var pause = Pending()!;
            Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Pause, pause.Kind);
            Assert.IsFalse(await Send(published.Key, WidgetPlayerOperation.SetVolume, .9));
            Assert.AreEqual(pause, Pending(), "A second action cannot replace a pending transport command.");
            await ObserveAsync(widget, pause, EmbeddedMediaPlaybackState.Paused, 3, 13, 100, .7);
            await WaitFor(p => p is { CanPlay: true, Playing: false } && p.Key == published.Key);
            Assert.IsFalse(await Send(published.Key, WidgetPlayerOperation.Pause));
            Assert.IsTrue(await Send(published.Key, WidgetPlayerOperation.SetMuted, 1));
            var mute = Pending()!;
            Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.SetMuted, mute.Kind);
            Assert.AreEqual(true, mute.Muted);
            await ObserveAsync(widget, mute, EmbeddedMediaPlaybackState.Paused, 4, 13, 100, .7, muted: true);
            await WaitFor(p => p is { Muted: true, Volume: .7 });
            Assert.IsTrue(await Send(published.Key, WidgetPlayerOperation.SetVolume, .25));
            var volume = Pending()!;
            Assert.AreEqual(.25, volume.Volume);
            await ObserveAsync(widget, volume, EmbeddedMediaPlaybackState.Paused, 5, 13, 100, .25, muted: true);
            await WaitFor(p => p is { Muted: true, Volume: .25 });
            Assert.IsTrue(await Send(published.Key, WidgetPlayerOperation.Play));
            var resume = Pending()!;
            Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Resume, resume.Kind);
            var beforeResume = reports.Count;
            // Buffering is an unsolicited observation. Only Playing completes Resume.
            await ObserveAsync(widget, resume with { Sequence = 0 }, EmbeddedMediaPlaybackState.Loading, 6, 13, 100, .25, muted: true);
            await ObserveAsync(widget, resume, EmbeddedMediaPlaybackState.Playing, 7, 13, 100, .25, muted: true);
            await WaitFor(p => p is { Playing: true, Muted: true });
            Assert.IsTrue(reports.Skip(beforeResume).All(r => r.Player?.Key == published.Key),
                "Buffering temporarily removed the published player.");

            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
            await CommitAsync(widget, $"https://youtu.be/{VideoId}");
            var replacement = Pending()!;
            Assert.AreEqual(load.MediaKey, replacement.MediaKey);
            await WaitFor(p => p == null);
            await ObserveAsync(widget, replacement, EmbeddedMediaPlaybackState.Playing, 8, 0, 100, .25);
            await WaitFor(p => p != null && p.Key != published.Key);
            var second = reports.Last().Player!;
            Assert.IsFalse(await Send(published.Key, WidgetPlayerOperation.Pause));
            Assert.IsNull(Pending());
            await ObserveAsync(widget, replacement with { Sequence = 0 }, EmbeddedMediaPlaybackState.Ended, 9, 100, 100);
            await WaitFor(p => p == null);
            Assert.IsFalse(await Send(second.Key, WidgetPlayerOperation.Play));
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
}
