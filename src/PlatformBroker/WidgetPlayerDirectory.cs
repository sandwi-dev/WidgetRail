using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

/// <summary>One local player per live worker. Physical sessions never change
/// ownership. A player row goes back to its declaring worker, never to Windows.</summary>
internal sealed class WidgetPlayerDirectory(Action<BrokerPlatformEvent> publish)
{
    private const string Prefix = "wrp-";
    private const int MaximumPlayers = 16;
    private readonly object gate = new();
    private readonly Dictionary<string, Player> players = new(StringComparer.Ordinal);
    private bool publishing, audioPending, mediaPending;
    private long nextVersion, audioVersion, mediaVersion;
    // Assign before awaiting the provider. A late read cannot replace a newer
    // read or an event that has already retired a Windows session.
    internal long BeginRead() => Interlocked.Increment(ref nextVersion);
    private IReadOnlyList<AudioSessionSummary>? nativeAudio;
    private IReadOnlyList<MediaSessionSummary>? nativeMedia;

    internal static bool Owns(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    internal sealed class Player(WidgetPlayerDirectory directory, string name,
        Func<WidgetPlayerRequest, CancellationToken, Task<bool>> send) : IDisposable
    {
        internal string Name { get; } = name;
        internal string? Source;
        internal string? Id;
        internal WidgetPlayer? State;
        internal MediaSessionSummary? MediaRow;
        internal bool Retired;
        internal bool Busy;
        internal Task<bool> Send(WidgetPlayerRequest request, CancellationToken token) => send(request, token);
        internal void Report(WidgetPlayer? next) => directory.Change(this, next, false);
        public void Dispose() => directory.Change(this, null, true);
    }

    internal Player Attach(string name, Func<WidgetPlayerRequest, CancellationToken, Task<bool>> send)
    {
        ContractValidation.DisplayName(name);
        var label = name.Length <= 80 ? name : name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)];
        return new(this, label, send);
    }

    private void Change(Player owner, WidgetPlayer? next, bool retire)
    {
        if (next?.IsValid() == false) throw new BrokerException("invalid_payload", "Invalid player.");
        lock (gate)
        {
            if (owner.Retired) return;
            owner.Retired = retire;
            var old = owner.State;
            if (old == next) return;
            if (old is null && players.Count >= MaximumPlayers) return;
            if (old?.Key != next?.Key)
            {
                if (owner.Id != null) players.Remove(owner.Id);
                owner.Id = next == null ? null : Prefix + Guid.NewGuid().ToString("N");
                if (owner.Id != null) players.Add(owner.Id, owner);
            }
            if (next == null) owner.Source = null;
            else owner.Source ??= Guid.NewGuid().ToString("N");
            owner.State = next;
            // A gain change is not a new timeline observation. Re-anchoring
            // an unchanged position would rewind the visible player on each click.
            if (next == null || old == null || next with { Volume = old.Volume, Muted = old.Muted } != old)
            {
                owner.MediaRow = next == null ? null : new(owner.Id!, owner.Name, next.Title,
                    string.IsNullOrWhiteSpace(next.Artist) ? "Unknown artist" : next.Artist,
                    next.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused,
                    next.PositionMilliseconds, next.DurationMilliseconds, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1,
                    false, next.CanPlay, next.CanPause, false, next.CanPrevious, next.CanNext) { WidgetPlayerId = owner.Source };
                mediaPending |= nativeMedia != null;
            }
            if (nativeAudio != null && (old?.Volume != null || next?.Volume != null) &&
                (old?.Key != next?.Key || old?.Volume != next?.Volume || old?.Muted != next?.Muted || old?.Playing != next?.Playing))
                audioPending = true;
            if (!BeginPublishLocked()) return;
        }
        DrainChanges();
    }

    internal void NativeChanged(AudioSessionsChangedEvent change)
    {
        lock (gate)
        {
            audioVersion = BeginRead();
            nativeAudio = change.IsAvailable ? change.Sessions : null;
            audioPending = true;
            if (!BeginPublishLocked()) return;
        }
        DrainChanges();
    }

    internal void NativeChanged(MediaSessionsChangedEvent change)
    {
        lock (gate)
        {
            mediaVersion = BeginRead();
            nativeMedia = change.Sessions;
            mediaPending = true;
            if (!BeginPublishLocked()) return;
        }
        DrainChanges();
    }

    private bool BeginPublishLocked()
    {
        if (publishing || !(audioPending || mediaPending)) return false;
        return publishing = true;
    }

    private void DrainChanges()
    {
        // Subscribers can read or retire a player synchronously. Never invoke
        // them under the directory lock or enqueue a backlog of stale snapshots.
        try
        {
            while (true)
            {
                BrokerPlatformEvent change;
                lock (gate)
                {
                    if (audioPending)
                    {
                        audioPending = false;
                        change = new(PlatformCapabilities.AudioSessionsReadV1, PlatformCapabilities.AudioSessionsChanged,
                            nativeAudio == null ? new AudioSessionsChangedEvent([], false) :
                                new AudioSessionsChangedEvent(AudioRows(nativeAudio)));
                    }
                    else if (mediaPending && nativeMedia != null)
                    {
                        mediaPending = false;
                        change = new(PlatformCapabilities.MediaSessionsReadV1, PlatformCapabilities.MediaSessionsChanged,
                            new MediaSessionsChangedEvent(MediaRows(nativeMedia)));
                    }
                    else
                    {
                        publishing = audioPending = mediaPending = false;
                        return;
                    }
                }
                publish(change);
            }
        }
        catch
        {
            lock (gate) publishing = false;
            throw;
        }
    }

    internal IReadOnlyList<AudioSessionSummary> Audio(IReadOnlyList<AudioSessionSummary> native, long version)
    {
        lock (gate)
        {
            if (version > audioVersion)
            {
                audioVersion = version;
                nativeAudio = native;
            }
            if (nativeAudio == null)
                throw new BrokerException("platform_unavailable", "Windows audio sessions are unavailable.");
            return AudioRows(nativeAudio);
        }
    }

    internal IReadOnlyList<MediaSessionSummary> Media(IReadOnlyList<MediaSessionSummary> native, long version)
    {
        lock (gate)
        {
            if (version > mediaVersion || nativeMedia == null)
            {
                mediaVersion = version;
                nativeMedia = native;
            }
            return MediaRows(nativeMedia);
        }
    }

    private IReadOnlyList<AudioSessionSummary> AudioRows(IReadOnlyList<AudioSessionSummary> native)
    {
        if (players.Count == 0 || native.Count >= BrokerJson.MaximumArrayItems) return native;
        List<AudioSessionSummary> rows = [.. native];
        foreach (var (id, player) in players)
        {
            if (rows.Count == BrokerJson.MaximumArrayItems) break;
            if (player.State is { Volume: { } gain } state)
                rows.Add(new(id, player.Name + " · Player", gain, state.Muted, state.Playing));
        }
        return rows;
    }

    private IReadOnlyList<MediaSessionSummary> MediaRows(IReadOnlyList<MediaSessionSummary> native)
    {
        if (players.Count == 0 || native.Count >= 32) return native;
        List<MediaSessionSummary> rows = [.. native];
        foreach (var player in players.Values)
        {
            if (rows.Count == 32) break;
            rows.Add(player.MediaRow!);
        }
        return rows;
    }

    internal Task ControlAsync(string id, MediaSessionCommand command, CancellationToken token) =>
        SendAsync(id, command switch
        {
            MediaSessionCommand.Play => WidgetPlayerOperation.Play,
            MediaSessionCommand.Pause => WidgetPlayerOperation.Pause,
            MediaSessionCommand.Previous => WidgetPlayerOperation.Previous,
            MediaSessionCommand.Next => WidgetPlayerOperation.Next,
            _ => throw new BrokerException("not_supported", "Use an explicit playback action.")
        }, null, token);

    internal async Task SendAsync(string id, WidgetPlayerOperation operation, double? value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Player owner;
        WidgetPlayerRequest request;
        lock (gate)
        {
            if (!players.TryGetValue(id, out owner!) || owner.State is not { } current)
                throw new BrokerException("resource_not_found", "The player was replaced.");
            request = new(current.Key, operation, value);
            if (!current.Allows(request)) throw new BrokerException("not_supported", "That player action is unavailable.");
            if (owner.Busy) throw new BrokerException("player_busy", "The player is busy.");
            owner.Busy = true;
        }
        try
        {
            if (!await owner.Send(request, token).ConfigureAwait(false))
                throw new BrokerException("not_supported", "The player declined the action.");
        }
        catch (Exception e) when (e is not (BrokerException or OperationCanceledException or OutOfMemoryException))
        {
            throw new BrokerException("platform_unavailable", "Could not confirm the player action.");
        }
        finally { lock (gate) owner.Busy = false; }
    }
}
