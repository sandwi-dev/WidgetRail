using System.Net;
using System.Runtime.CompilerServices;
using WidgetRail.RemoteMediaTransport;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private sealed record Candidate(MusicAddon Provider, MusicFile? File = null, AddonTrack? Track = null,
        Uri? Address = null, MediaPlayerSource? Saved = null, PlaybackIssue? Problem = null, CopyRequest? Copy = null, long? ExpiresAt = null,
        string[]? UntriedAddons = null);

    // Recovery is limited to the same file revisions and add-on installations
    // that were still eligible when this player was opened. Never retain URLs,
    // grants or tasks. Recheck the user's current choices on every failure.
    private readonly record struct SourceSlot(string Provider, string? FileId, string? Revision)
    {
        internal static SourceSlot Of((MusicAddon Provider, MusicFile? File) source) =>
            new(source.Provider.Key,source.File?.Id,source.File?.Revision);
        internal static SourceSlot Of(MusicFile file) => file.Addon != null
            ? new(file.SourceKey,null,null) : new(file.SourceKey,file.Id,file.Revision);
    }

    private static SourceSlot[] Alternatives((MusicAddon Provider, MusicFile? File)[] choices,
        Candidate winner)
    {
        if (choices.Length <= 1) return [];
        var selected = SourceSlot.Of(winner.File!);
        // Saved copies are tried before regular resolution. Otherwise the
        // add-ons race as a group at the first add-on's position.
        bool savedFirst = winner.Saved != null && winner.UntriedAddons == null;
        int group = Array.FindIndex(choices,c => c.File == null);
        int position = savedFirst ? -1 : selected.FileId == null ? group :
            Array.FindIndex(choices,c => SourceSlot.Of(c) == selected);
        if (position < 0 && !savedFirst) return [];

        List<SourceSlot> remaining = [];
        for (int i=0; i<choices.Length; ++i)
        {
            var slot = SourceSlot.Of(choices[i]);
            if (slot == selected) continue;
            bool eligible = slot.FileId != null ? i > position :
                winner.UntriedAddons is { } pending ? pending.Contains(slot.Provider) : group > position;
            if (eligible) remaining.Add(slot);
        }
        return remaining.ToArray();
    }

    // Search every eligible local copy before starting any service. In
    // particular an earlier add-on must not race a later cached TorBox file.
    private IEnumerable<Candidate> SavedCandidates(IEnumerable<(MusicAddon Provider, MusicFile? File)> choices,
        Recording song, AddonTrack? known)
    {
        foreach (var (provider,file) in choices)
        {
            if (file?.SourceKey=="local") continue;
            if (file != null)
            {
                var native = new Candidate(provider,file);
                if (Audio.Contains(AudioKey(native))) yield return native;
                continue;
            }
            var link = song.Link?.Installation==provider.Key ? song.Link : null;
            var key = link?.Key ?? (known?.Provider.Key==provider.Key ? known.Key : null);
            if (key == null && song.Link == null && song.Details is { Match: { } metadata } details &&
                metadata.Installation==provider.Key && details.Version==RecordingDetails.Revision(song))
                key = metadata.Key;
            if (key!=null && Audio.Contains(AddonAudioKey(provider,key)))
                yield return new(provider,new MusicFile(key,key,"",song.Tags) { OfflineProvider=provider });
        }
    }

    private bool SavedLocally(Recording song) => library.Preferences.OfflineMiB>0 &&
        SavedCandidates(Choices(song),song,null).Any();

    // Race link lookup only. Never launch multiple offline downloads or create
    // multiple player sessions. Joining the two branches uses one time budget.
    private async IAsyncEnumerable<Candidate> ReadySources(
        (MusicAddon Provider, MusicFile? File)[] choices, Recording song, AddonTrack? cached,
        bool keepAudio, int seconds, Action<string> status,
        CoverHandoff handoff, [EnumeratorCancellation] CancellationToken token)
    {
        if (keepAudio)
            foreach (var saved in SavedCandidates(choices,song,cached))
                if (await Audio.ReadAsync(AudioKey(saved),token).ConfigureAwait(false) is { } source)
                    yield return saved with { Saved=source };

        bool triedAddons=false;
        foreach (var (provider,file) in choices)
        {
            if (token.IsCancellationRequested) yield break;
            if (file != null)
            {
                yield return new(provider,file);
                continue;
            }
            if (triedAddons) continue;
            triedAddons=true;
            var queue=new Queue<MusicAddon>(choices.Where(c=>c.File==null).Select(c=>c.Provider));
            using var window=CancellationTokenSource.CreateLinkedTokenSource(token);
            window.CancelAfter(TimeSpan.FromSeconds(seconds));
            var running=new Dictionary<Task<Candidate>, MusicAddon>(2);
            try
            {
                while (running.Count!=0 || queue.Count!=0)
                {
                    // Consume any ready result before spending another request.
                    while (running.Count < 2 && !window.IsCancellationRequested &&
                        !running.Keys.Any(task => task.IsCompleted) && queue.TryDequeue(out var next))
                        running.Add(Resolve(next,window.Token),next);
                    if (running.Count==0) break;
                    var first=await Task.WhenAny(running.Keys).ConfigureAwait(false);
                    var result=await first.ConfigureAwait(false);
                    if (token.IsCancellationRequested) yield break;
                    if (window.IsCancellationRequested)
                    {
                        // Only name providers that were still in the race. A queued
                        // third add-on may never have received a request.
                        yield return new(result.Provider,Problem:SourceTimeout(running.Values,seconds));
                        break;
                    }
                    running.Remove(first);
                    if (result.File != null)
                    {
                        // The first usable link can win out of priority order. If
                        // decoding fails, a canceled competitor is still eligible.
                        // Remember only installation IDs, never tasks or addresses.
                        var pending = running.Where(pair => !pair.Key.IsCompletedSuccessfully || pair.Key.Result.File != null)
                            .Select(pair => pair.Value.Key);
                        yield return result with { UntriedAddons = [.. pending, .. queue.Select(p => p.Key)] };
                    }
                    else if (result.Problem != null) yield return result;
                }
            }
            finally { window.Cancel(); }
        }

        async Task<Candidate> Resolve(MusicAddon addon,CancellationToken ct)
        {
            var name=ShortName(addon.Name);
            string? matchedKey = null;
            try
            {
                var item=cached?.Provider.Key==addon.Key ? cached.ForPlayback(addon) : await Eclipse.MatchAsync(addon,song,ct,
                    (provider,rows) => RememberCover(handoff,song,provider,rows)).ConfigureAwait(false);
                if (item==null) return new(addon);
                ct.ThrowIfCancellationRequested();
                matchedKey = item.Key;
                var file=new MusicFile(item.Key,item.Key,"",item.Tags) { Stream=item };
                if (keepAudio && await Audio.ReadAsync(AddonAudioKey(addon,item.Key),ct).ConfigureAwait(false) is { } stored)
                    return new(addon,file,item,Saved:stored);
                status(name);
                var link=await Eclipse.ResolveLinkAsync(item,ct).ConfigureAwait(false);
                return new(addon,file,item,link.Address,ExpiresAt:link.ExpiresAt);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                bool matched = matchedKey != null;
                PlaybackIssue problem=error switch
                {
                    PublicMediaException { StatusCode:HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } =>
                        new(matched ? $"{name} refused playback." : $"{name} refused the search.", "Check its access settings."),
                    PublicMediaException { StatusCode:HttpStatusCode.ServiceUnavailable, RetryAfter:not null } when matched =>
                        new($"{name} is still preparing this song.", "Try again later."),
                    PublicMediaException { StatusCode:HttpStatusCode.TooManyRequests } or PublicMediaException { Failure:PublicMediaFailure.Busy } =>
                        new($"{name} is busy.", "Try again later."),
                    PublicMediaException { StatusCode: { } code } when (int)code is >= 500 and < 600 =>
                        matched ? new($"{name} couldn’t return a playback link (HTTP {(int)code}).")
                                : new($"{name} couldn’t search right now (HTTP {(int)code}).", "Try again later."),
                    PublicMediaException { StatusCode:HttpStatusCode.NotFound or HttpStatusCode.Gone } when matched =>
                        new($"{name} matched this song but returned no playable audio.", "Choose another source or try again later."),
                    PublicMediaException { Failure:PublicMediaFailure.Timeout } or OperationCanceledException =>
                        new($"{name} timed out."),
                    _ when matched => new($"{name} matched this song but couldn’t provide playable audio."),
                    _ => new($"Couldn’t search {name}.")
                };
                return new(addon,Problem:problem with { FailedItem = matchedKey });
            }
        }
    }
}
