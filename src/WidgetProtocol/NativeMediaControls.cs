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
    internal bool Valid => Enum.IsDefined(Layout) && Enum.IsDefined(Fit) && Enum.IsDefined(Visibility);
}

public enum NativeMediaRole { PlayPause, Mute, Timeline, Volume, Position, Duration }

/// <summary>References a persistent viewport in the same surface. Never resolves across a pin boundary.</summary>
public sealed record NativeMediaBinding(string PlayerId, NativeMediaRole Role, WidgetGlyph? AlternateGlyph = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WidgetPackageIcon? AlternateIcon { get; init; }

    internal bool Valid(ViewNode node) =>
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
            NativeMediaRole.Position or NativeMediaRole.Duration => node.Kind == ViewNodeKind.Text && AlternateGlyph == null,
            _ => false
        };
}
