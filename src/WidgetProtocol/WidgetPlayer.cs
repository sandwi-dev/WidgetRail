using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>A single local playback item, owned by the reporting worker. The opaque
/// key changes when the player, account, device or item occurrence is replaced.
/// Only publish public, display-safe text. The broker supplies the application name.</summary>
public sealed record WidgetPlayer(string Key, string Title, string Artist, bool Playing)
{
    public long PositionMilliseconds { get; init; }
    public long DurationMilliseconds { get; init; }
    public bool CanPlay { get; init; }
    public bool CanPause { get; init; }
    public bool CanPrevious { get; init; }
    public bool CanNext { get; init; }
    /// <summary>Local player gain in [0,1]. Omit if independent volume and mute are unavailable.</summary>
    public double? Volume { get; init; }
    public bool Muted { get; init; }

    public bool IsValid() => Key is { Length: > 0 and <= 128 } && !Key.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Title) && Title.Length <= 160 && !Title.Any(char.IsControl) &&
        Artist is { Length: <= 160 } && !Artist.Any(char.IsControl) &&
        DurationMilliseconds is >= 0 and <= 604800000 &&
        PositionMilliseconds >= 0 && PositionMilliseconds <= DurationMilliseconds &&
        (Volume is >= 0 and <= 1 || Volume == null && !Muted);

    public bool Allows(WidgetPlayerRequest request) => Key == request.Key && request.Operation switch
    {
        WidgetPlayerOperation.SetVolume => Volume.HasValue && request.Value is >= 0 and <= 1,
        WidgetPlayerOperation.SetMuted => Volume.HasValue && request.Value is 0 or 1,
        WidgetPlayerOperation.Play => request.Value is null && CanPlay && !Playing,
        WidgetPlayerOperation.Pause => request.Value is null && CanPause && Playing,
        WidgetPlayerOperation.Next => request.Value is null && CanNext,
        WidgetPlayerOperation.Previous => request.Value is null && CanPrevious,
        _ => false,
    };
}

[JsonConverter(typeof(JsonStringEnumConverter<WidgetPlayerOperation>))]
public enum WidgetPlayerOperation { Play, Pause, Previous, Next, SetVolume, SetMuted }

/// <summary>Revalidate Key against the live player before acting. SetMuted uses 1 for mute and 0 for unmute.</summary>
public sealed record WidgetPlayerRequest(string Key, WidgetPlayerOperation Operation, double? Value = null);
