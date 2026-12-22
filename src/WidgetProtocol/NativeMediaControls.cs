namespace WidgetRail.WidgetProtocol;

public enum MediaControlLayout { Standard, Compact, Minimal, Overlay, None }
public enum MediaControlVisibility { Automatic, Always }
public enum MediaVideoFit { Uniform, Fill, UniformToFill, None }

/// <summary>Per-viewport settings. A pin can use different chrome on the same session.</summary>
public sealed record MediaPlayerChrome(MediaControlLayout Layout = MediaControlLayout.Standard,
    MediaVideoFit Fit = MediaVideoFit.Uniform, MediaControlVisibility Visibility = MediaControlVisibility.Automatic,
    bool ShowPlay = true, bool ShowTimeline = true, bool ShowMute = true, bool ShowVolume = true,
    bool ShowOptions = true, bool ShowExpand = true)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowSkipButtons { get; init; }
    internal bool Valid => Enum.IsDefined(Layout) && Enum.IsDefined(Fit) && Enum.IsDefined(Visibility);
}

public enum NativeMediaRole { PlayPause, Mute, Timeline, Volume, Position, Duration, DrawingMotion, Back10, Forward10, VideoOverlay, TimedText, AudioEnvelope, PreviousCue, NextCue }

/// <summary>Plain text shown from the given playback position until the next cue.</summary>
public sealed record NativeTextCue(long StartMilliseconds, string Text);

/// <summary>References a persistent viewport in the same surface. Never resolves across a pin boundary.</summary>
public sealed record NativeMediaBinding(string PlayerId, NativeMediaRole Role, WidgetGlyph? AlternateGlyph = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WidgetPackageIcon? AlternateIcon { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<NativeTextCue>? Cues { get; init; }

    private bool ValidCues()
    {
        if (Cues is not { Count: > 0 and <= 500 }) return false;
        long previous = -1;
        int remaining = 32000;
        foreach (var cue in Cues)
        {
            if (cue == null || cue.StartMilliseconds <= previous || cue.StartMilliseconds > 604800000 ||
                cue.Text is not { Length: <= 256 } || cue.Text.Any(char.IsControl) ||
                (remaining -= cue.Text.Length) < 0) return false;
            previous = cue.StartMilliseconds;
        }
        return true;
    }

    /// <summary>Returns the current line, or null before the first cue. Supports backward seeks.</summary>
    public string? TextAt(long positionMilliseconds)
    {
        if (Cues is not { } cues) return null;
        int next = NextIndex(cues, positionMilliseconds);
        return next == 0 ? null : cues[next - 1].Text;
    }

    /// <summary>Navigate relative to the active cue. Do not wrap at either boundary.</summary>
    public long? CueTarget(long positionMilliseconds)
    {
        if (Cues is not { } cues || Role is not (NativeMediaRole.PreviousCue or NativeMediaRole.NextCue)) return null;
        int next = NextIndex(cues, positionMilliseconds);
        int index = Role == NativeMediaRole.PreviousCue ? next - 2 : next;
        return (uint)index < (uint)cues.Count ? cues[index].StartMilliseconds : null;
    }

    private static int NextIndex(IReadOnlyList<NativeTextCue> cues, long positionMilliseconds)
    {
        int left = 0, right = cues.Count;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            if (cues[middle].StartMilliseconds <= positionMilliseconds) left = middle + 1;
            else right = middle;
        }
        return left;
    }

    internal bool Valid(ViewNode node) =>
        (Role is NativeMediaRole.TimedText or NativeMediaRole.PreviousCue or NativeMediaRole.NextCue || Cues == null) &&
        AlternateIcon?.Catalog == null && (AlternateIcon == null || node.Kind == ViewNodeKind.Button) &&
        !string.IsNullOrEmpty(PlayerId) && PlayerId.Length <= ProtocolValidationIdentifierContext.MaximumIdentifierLength &&
        node.Intent == null && node.Disclosure == null && node.Shortcuts is { Count: 0 } &&
        node.ContextActions is { Count: 0 } && Role switch
        {
            NativeMediaRole.PlayPause or NativeMediaRole.Mute =>
                node.Kind == ViewNodeKind.Button && node.Glyph != null && AlternateGlyph is { } glyph &&
                Enum.IsDefined(glyph) && node.PackageIcon?.Catalog == null && node.ActionId == "native.transport",
            NativeMediaRole.Timeline or NativeMediaRole.Volume =>
                node.Kind == ViewNodeKind.Slider && node.Minimum == 0 && node.Maximum == 100 &&
                node.ActionId == null && AlternateGlyph == null && node.ValueChangedActionId == "native.transport",
            NativeMediaRole.AudioEnvelope => node.Kind == ViewNodeKind.Drawing && node.Drawing?.SliderTrack != null && AlternateGlyph == null,
            NativeMediaRole.DrawingMotion => node.Kind == ViewNodeKind.Drawing && AlternateGlyph == null,
            NativeMediaRole.PreviousCue or NativeMediaRole.NextCue => node.Kind == ViewNodeKind.Button &&
                node.ActionId == "native.transport" && AlternateGlyph == null && AlternateIcon == null && ValidCues(),
            NativeMediaRole.Back10 or NativeMediaRole.Forward10 => node.Kind == ViewNodeKind.Button &&
                node.ActionId == "native.transport" && AlternateGlyph == null && AlternateIcon == null,
            NativeMediaRole.VideoOverlay => node.Kind == ViewNodeKind.Grid && node.GridLayout != null && AlternateGlyph == null,
            NativeMediaRole.Position or NativeMediaRole.Duration => node.Kind == ViewNodeKind.Text && AlternateGlyph == null,
            NativeMediaRole.TimedText => node.Kind == ViewNodeKind.Text && AlternateGlyph == null && ValidCues(),
            _ => false
        };
}
