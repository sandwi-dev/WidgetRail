using WidgetRail.PlatformBroker;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class MediaDockScenarios
{
    // Supply the sealed sample workspace, or the release installation, to
    // exercise the same exact gesture across the real worker and broker.
    internal static async Task RunAsync(string path)
    {
        await CheckAsync(path, grant: true);
        await CheckAsync(path, grant: false);
    }

    private static async Task CheckAsync(string path, bool grant)
    {
        const string id = "media-sessions";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = timeout.Token;
        var catalog = BridgeCatalog.Load(Path.GetFullPath(path));
        var widget = catalog.Widgets.Single(x => x.Id == id);
        var consent = new ConsentStore(Directory.CreateTempSubdirectory("media-dock-consent-").FullName);
        var identity = new BrokerWidgetIdentity(widget.PackageId!, widget.PublisherId!, widget.InstanceId);
        await consent.SetDecisionsAsync(identity,
            [PlatformCapabilities.MediaSessionsReadV1, PlatformCapabilities.MediaSessionsControlV1], ConsentDecision.Grant, token);
        if (!grant)
            await consent.SetDecisionAsync(identity, PlatformCapabilities.MediaSessionsControlV1, ConsentDecision.Deny, token);
        var backend = new SimulatedPlatformBrokerBackend();
        var current = new MediaSessionSummary("player-1", "Browser", "Song", "Artist", MediaPlaybackStatus.Playing,
            30000, 180000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, true, true, true, true, true, true);
        backend.SetMediaSessions([current, current with { IsCurrent = false, SessionId = "player-2" }]);
        var pipe = "media-tray-" + Guid.NewGuid().ToString("N");
        await using var server = new WidgetBridgeServer(pipe, catalog, consentStore: consent, platformBackend: backend);
        var serving = server.RunAsync(TimeSpan.FromSeconds(5), token);
        await using var session = await WidgetPresentationSession.ConnectAsync(pipe, cancellationToken: token);
        _ = await session.ListWidgetsAsync(token);
        var target = session.GetTarget(id);
        var sequence = 0L;
        foreach (var lifecycle in new[] { WidgetLifecycleState.Visible, WidgetLifecycleState.Background })
        {
            _ = await session.EstablishPresentationAsync(target, WidgetLifecycleState.Visible, token);
            await WaitForOffer();
            if (lifecycle == WidgetLifecycleState.Background)
                await session.SetLifecycleAsync(target, lifecycle, token);
            await Task.Delay(100, token);
            var frame = await WaitForOffer();
            var action = frame.Snapshot.QuickActions.Single(x => x.TrayOffer?.Id == "play-pause");
            var result = await session.RunTrayActionAsync(frame, action, ++sequence,
                ControllerInputOrigin.AccessibilityAutomation, token, null);
            if (!grant)
            {
                if (result.Handled || backend.MediaControlCalls != 0 || result.Reason?.Contains("Allow playback control", StringComparison.Ordinal) != true)
                    throw new InvalidOperationException($"Expected actionable consent feedback, got {result.Reason}");
                Console.WriteLine($"PASS {lifecycle} denied without dispatch");
                continue;
            }
            if (!result.Handled || backend.LastControlledMediaSessionId != current.SessionId ||
                backend.LastMediaCommand != MediaSessionCommand.Pause || backend.MediaControlCalls != sequence)
                throw new InvalidOperationException($"{lifecycle} dock command failed ({result.Reason}), calls {backend.MediaControlCalls}.");
            Console.WriteLine($"PASS {lifecycle} exact media gesture completed once");
            // This backend acknowledges without raising a change event, as can
            // happen for a background worker without an active subscription.
            var paused = await WaitForOffer("Play");
            var play = paused.Snapshot.QuickActions.Single(x => x.TrayOffer?.Id == "play-pause");
            var resumed = await session.RunTrayActionAsync(paused, play, ++sequence,
                ControllerInputOrigin.AccessibilityAutomation, token, null);
            if (!resumed.Handled || backend.LastControlledMediaSessionId != current.SessionId ||
                backend.LastMediaCommand != MediaSessionCommand.Play || backend.MediaControlCalls != sequence)
                throw new InvalidOperationException($"{lifecycle} resume failed ({resumed.Reason}).");
            await WaitForOffer("Pause");
            Console.WriteLine($"PASS {lifecycle} resumed without reopening");
        }
        if (grant)
        {
            // The dock exposes only the active direction of a pinned player.
            // Activation must restore the live read before the next gesture.
            var video = current with { SessionId = "video", WidgetPlayerId = "local", IsCurrent = false,
                CanPlay = false, CanPause = true, CanTogglePlayPause = false, CanNext = false, CanPrevious = false };
            backend.SetMediaSessions([video]);
            await session.SetLifecycleAsync(target, WidgetLifecycleState.Visible, token);
            for (int step = 0; step < 6; step++)
            {
                var playing = step % 2 == 0;
                var before = await WaitForOffer(playing ? "Pause" : "Play", video.SessionId);
                var toggle = before.Snapshot.QuickActions.Single(x => x.TrayOffer?.Id == "play-pause");
                if (toggle.DockSelected != playing || before.Authority.WorkerRun == null)
                    throw new InvalidOperationException("Dock lacks the confirmed playback state or live worker.");
                var sent = await session.RunTrayActionAsync(before, toggle, ++sequence,
                    ControllerInputOrigin.AccessibilityAutomation, token, null);
                if (!sent.Handled || backend.MediaControlCalls != sequence || backend.LastControlledMediaSessionId != video.SessionId ||
                    backend.LastMediaCommand != (playing ? MediaSessionCommand.Pause : MediaSessionCommand.Play))
                    throw new InvalidOperationException($"Directional dock action {step} failed ({sent.Reason}).");
                video = video with { PlaybackStatus = playing ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing,
                    CanPlay = playing, CanPause = !playing };
                backend.SetMediaSessions([video, current]);
                backend.Publish(new(PlatformCapabilities.MediaSessionsReadV1, PlatformCapabilities.MediaSessionsChanged,
                    new MediaSessionsChangedEvent([video, current])));
                await WaitForOffer(playing ? "Play" : "Pause", video.SessionId);
                if (step == 2)
                {
                    await session.SetLifecycleAsync(target, WidgetLifecycleState.Background, token);
                    // A different load on the same widget has a new command target.
                    // There is no event to replay when the dock becomes visible again.
                    video = video with { SessionId = "new-load", Title = "New video" };
                    backend.SetMediaSessions([current, video]);
                    await session.SetLifecycleAsync(target, WidgetLifecycleState.Visible, token);
                }
            }
            await session.SetLifecycleAsync(target, WidgetLifecycleState.Background, token);
            Console.WriteLine("PASS directional dock controls follow the selected widget through six changes and a hide/reveal");
        }
        await session.DisposeAsync();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));

        async Task<WidgetPresentationFrame> WaitForOffer(string expected = "Pause", string? player = null)
        {
            for (int i = 0; i < 150; ++i)
            {
                var state = session.GetState(id);
                if (state?.LastGood is { } frame && frame.Snapshot.QuickActions.Any(x => x.TrayOffer is { Id: "play-pause", MediaCommand: { } media } && media.Command == expected && (player == null || media.SessionId == player)))
                    return frame;
                await Task.Delay(50, token);
            }
            throw new TimeoutException($"No {expected} media offer. {session.GetState(id)?.Failure}");
        }
    }
}
