using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class MusicService
{
    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(MusicPage))]
    [JsonSerializable(typeof(PlaybackSnapshot))]
    [JsonSerializable(typeof(PlayerState))]
    private sealed partial class MusicWireJson : JsonSerializerContext;

    // Only catalogue metadata crosses restarts. Neither a resolved audio URL
    // nor a WebView generation is valid evidence of a playable selection.
    private sealed record SavedSong(string Id, string Title, string Subtitle, string Artwork);
    private sealed record PlaybackSnapshot(SavedSong[] Songs, int[]? OriginalOrder, int Index,
        string Repeat, double Position, double Duration);

    private bool _checkpointEnabled, _closing;
    private string? _restoredSession;
    private MusicState? _lastCheckpoint;
    private Task? _checkpointWriter;
    private long _checkpointRevision;

    private static string Cover(string? value) =>
        value is { Length: > 0 and <= 1024 } && !value.Any(char.IsControl) &&
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.UserInfo.Length == 0 && url.IsDefaultPort &&
        (url.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase) ||
         url.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
         url.Host.EndsWith(".ggpht.com", StringComparison.OrdinalIgnoreCase)) ? value : "";

    private static string Label(string? value, int limit, string fallback = "") =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(char.IsControl) ? value : fallback;

    private void RestorePlaybackLocked(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || _state.Queue.Count != 0 ||
            !value.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array ||
            songs.GetArrayLength() is < 1 or > MusicQueue.MaximumItems) return;
        try
        {
            if (value.Deserialize(MusicWireJson.Default.PlaybackSnapshot) is not { Songs: { } saved } snapshot) return;
            var valid = new List<(int Slot, MusicItem Song)>();
            for (var slot = 0; slot < saved.Length; slot++)
            {
                var s = saved[slot];
                if (s?.Id is not { Length: 11 } id || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) continue;
                valid.Add((slot, new(id, "song", Label(s.Title, 160, "Unknown song"), Label(s.Subtitle, 180), Cover(s.Artwork))));
            }
            if (valid.Count == 0) return;
            var queue = valid.Select(entry => entry.Song).ToArray();
            var index = valid.FindIndex(entry => entry.Slot == snapshot.Index);
            var duration = index >= 0 && snapshot.Duration is > 0 and <= 86400 ? snapshot.Duration : 0;
            var position = snapshot.Position > 0 && snapshot.Position < duration - 1 ? snapshot.Position : 0;
            if (index < 0 && snapshot.Index != -1) index = 0;
            var order = snapshot.OriginalOrder;
            var shuffle = order is not null && order.Length == saved.Length &&
                order.All(slot => (uint)slot < saved.Length) && order.Distinct().Count() == saved.Length;
            // Reuse the exact objects so Remove and unshuffle distinguish duplicates.
            _originalQueue = shuffle ? valid.OrderBy(entry => order![entry.Slot]).Select(entry => entry.Song).ToArray() : queue;
            _state = _state with
            {
                Queue = queue, Index = index, Shuffle = shuffle,
                Repeat = snapshot.Repeat is "one" or "all" ? snapshot.Repeat : "off",
                Player = new(index < 0 ? "" : queue[index].Id, Position: position, Duration: duration, Volume: _preferredVolume)
            };
            _restoredSession = index >= 0 ? Guid.NewGuid().ToString("N") : null;
            _lastCheckpoint = _state;
            ++_queueRevision;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        { /* A corrupt or incompatible snapshot is a cache miss. */ }
    }

    private static PlaybackSnapshot? Snapshot(MusicState state, MusicItem[] original)
    {
        if (state.Queue.Count == 0) return null;
        int[]? order = null;
        if (state.Shuffle)
        {
            var slots = new Dictionary<MusicItem, int>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < original.Length; i++) slots[original[i]] = i;
            order = state.Queue.Select(song => slots[song]).ToArray();
        }
        var songs = state.Queue.Select(song => new SavedSong(song.Id, Label(song.Title, 160, "Unknown song"),
            Label(song.Subtitle, 180), Cover(song.Artwork))).ToArray();
        var player = state.Player;
        var duration = player.TrackId == state.Current?.Id && player.Duration is > 0 and <= 86400 ? player.Duration : 0;
        return new(songs, order, state.Index, state.Repeat, player.Position > 0 && player.Position < duration ? player.Position : 0, duration);
    }

    private void PlaybackChanged()
    {
        lock (_gate) ScheduleCheckpointLocked();
        Changed?.Invoke();
    }

    private void ScheduleCheckpointLocked(bool flush = false)
    {
        if (!_checkpointEnabled || _ratingAccountChanging || _closing || _backend is null) return;
        var old = _lastCheckpoint;
        if (old is null && _state.Queue.Count == 0) return;
        if (old is not null && ReferenceEquals(old.Queue, _state.Queue) && old.Index == _state.Index &&
            old.Repeat == _state.Repeat && old.Player.Playing == _state.Player.Playing &&
            Math.Abs(old.Player.Position - _state.Player.Position) < (flush || !_state.Player.Playing ? .01 : 30)) return;
        _lastCheckpoint = _state;
        ++_checkpointRevision;
        _checkpointWriter ??= Task.Run(WriteCheckpointsAsync);
    }

    private async Task WriteCheckpointsAsync()
    {
        while (true)
        {
            // Coalesce skips and edits. Sample the latest position after the delay.
            await Task.Delay(250).ConfigureAwait(false);
            MusicState state;
            MusicItem[] original;
            long account, revision;
            lock (_gate)
            {
                if (_ratingAccountChanging || _lastCheckpoint is null) { _checkpointWriter = null; return; }
                state = _state;
                original = _originalQueue;
                account = _providerAccountGeneration;
                revision = _checkpointRevision;
            }
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _backend!.CallAsync("save_playback", new JsonObject
                {
                    ["accountGeneration"] = account,
                    ["revision"] = revision,
                    ["playback"] = JsonSerializer.SerializeToNode(Snapshot(state, original), MusicWireJson.Default.PlaybackSnapshot)
                }, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or JsonException or ArgumentException)
            { /* A checkpoint failure must not interrupt playback or shutdown. */ }
            lock (_gate)
            {
                if (revision != _checkpointRevision) continue;
                _checkpointWriter = null;
                return;
            }
        }
    }
}
