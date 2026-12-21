using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.MusicLibrary;

/// <summary>Read-only access to the current library. All IDs are non-secret and scoped to the account.</summary>
public interface ITorBoxLibrary
{
    string? AccountId { get; }
    Task<TorBoxPage> ListAsync(string? cursor, CancellationToken token);
    Task<MediaPlayerSource> ResolveAsync(TorBoxFile file, bool renew, CancellationToken token);
}

public sealed record TorBoxPage(IReadOnlyList<TorBoxFile> Files, string? NextCursor);

/// <summary>Name is a display filename. Do not include credentials, URLs or account data in the metadata.</summary>
public sealed record TorBoxFile(string AccountId, string Id, string Revision, string Name, long Size,
    string? Album = null, string? Artist = null, string? Title = null, string? Isrc = null, long? DurationMs = null);
