using WidgetRail.WidgetProtocol;
namespace WidgetRail.WidgetSdk;

/// <summary>Shared inline native player for packaged files, media URLs, full-trust local files and captures.</summary>
public sealed record MediaPlayerElement : WidgetElement
{
    internal MediaPlayerElement(MediaPlayerDefinition media, string id, string accessibleName) : base(RequireId(id))
    {
        if (!media.IsWellFormed()) throw new ArgumentException("Invalid media source or playback options.", nameof(media));
        ArgumentException.ThrowIfNullOrWhiteSpace(accessibleName);
        Media = media; AccessibleName = accessibleName;
    }
    public MediaPlayerDefinition Media { get; init; }
    public MediaPlayerChrome? Chrome { get; init; }

    /// <summary>Set chrome for this viewport without replacing the shared player.</summary>
    public MediaPlayerElement WithControls(MediaPlayerChrome chrome) => this with { Chrome = chrome };
    /// <summary>Show or fade a custom header together with this player's Overlay transport.</summary>
    public GridLayoutElement VideoOverlay(GridLayoutElement header) =>
        header with { NativeBinding = new(Id, NativeMediaRole.VideoOverlay) };
    /// <summary>Seek to the next or previous timestamp without changing playback state. Requires protocol 165.</summary>
    public ButtonElement CueButton(string id, string label, IReadOnlyList<NativeTextCue> cues, bool forward) =>
        UI.Button(label, "native.transport", id) with
        {
            NativeBinding = new(Id, forward ? NativeMediaRole.NextCue : NativeMediaRole.PreviousCue) { Cues = cues }
        };

    public ButtonElement Back10(string id) =>
        UI.Button("−10 s", "native.transport", id) with { NativeBinding = new(Id, NativeMediaRole.Back10), AccessibilityLabel = "Back 10 seconds" };
    public ButtonElement Forward10(string id) =>
        UI.Button("+10 s", "native.transport", id) with { NativeBinding = new(Id, NativeMediaRole.Forward10), AccessibilityLabel = "Forward 10 seconds" };
    public MediaPlayerElement WithSystemControls(string publicTitle) =>
        this with { Media = Media with { SystemTitle = publicTitle } };

    public ButtonElement PlayPause(string id, WidgetGlyph play = WidgetGlyph.Play, WidgetGlyph pause = WidgetGlyph.Pause) =>
        UI.Button("", "native.transport", id).Icon(play, "Play") with { NativeBinding = new(Id, NativeMediaRole.PlayPause, pause) };
    public ButtonElement Mute(string id, WidgetGlyph volume = WidgetGlyph.Volume, WidgetGlyph muted = WidgetGlyph.Muted) =>
        UI.Button("", "native.transport", id).Icon(volume, "Mute") with { NativeBinding = new(Id, NativeMediaRole.Mute, muted) };
    public ButtonElement PlayPause(string id, WidgetIcon play, WidgetIcon pause) =>
        NativeButton(id, "Play", NativeMediaRole.PlayPause, play, pause);
    public ButtonElement Mute(string id, WidgetIcon volume, WidgetIcon muted) =>
        NativeButton(id, "Mute", NativeMediaRole.Mute, volume, muted);
    private ButtonElement NativeButton(string id, string name, NativeMediaRole role, WidgetIcon primary, WidgetIcon alternate) =>
        UI.Button("", "native.transport", id).Icon(primary, name) with
        {
            NativeBinding = new(Id, role, alternate.FallbackGlyph) { AlternateIcon = alternate.PackageIcon }
        };

    public SliderElement Timeline(string id) =>
        UI.Slider(0, 0, 100, 0.1, "native.transport", id, "Playback position") with { NativeBinding = new(Id, NativeMediaRole.Timeline) };
    public SliderElement Volume(string id) =>
        UI.Slider(0, 0, 100, 1, "native.transport", id, "Volume") with { NativeBinding = new(Id, NativeMediaRole.Volume) };
    public TextElement Position(string id) => UI.Text("0:00", id) with { NativeBinding = new(Id, NativeMediaRole.Position) };
    /// <summary>Bind plain text to the player's clock. Use up to 500 strictly increasing cues,
    /// 256 characters per line, 32,000 in total. The host handles seeking, pausing and resuming.</summary>
    public TextElement TimedText(string id, IReadOnlyList<NativeTextCue> cues, string fallback) =>
        UI.Text(fallback, id) with { NativeBinding = new(Id, NativeMediaRole.TimedText) { Cues = cues } };
    public TextElement Duration(string id) => UI.Text("–:––", id) with { NativeBinding = new(Id, NativeMediaRole.Duration) };
    public string AccessibleName { get; init; }
    public DirectionalScrollAnchor? ThumbnailAnchor { get; private init; }
    private FocusNeighbors? ThumbnailExits { get; init; }
    /// <summary>Sets the Down destination when an inline gallery thumbnail has focus.</summary>
    public MediaPlayerElement FocusDown(string id) => this with { ThumbnailExits = (ThumbnailExits ?? new()) with { Down = RequireId(id) } };
    /// <summary>Sets the Left destination at the first inline gallery thumbnail.</summary>
    public MediaPlayerElement FocusLeft(string id) => this with { ThumbnailExits = (ThumbnailExits ?? new()) with { Left = RequireId(id) } };
    /// <summary>Sets the Right destination at the last inline gallery thumbnail.</summary>
    public MediaPlayerElement FocusRight(string id) => this with { ThumbnailExits = (ThumbnailExits ?? new()) with { Right = RequireId(id) } };
    /// <summary>Sets the Up destination when the gallery has no internal control above the strip.</summary>
    public MediaPlayerElement FocusUp(string id) => this with { ThumbnailExits = (ThumbnailExits ?? new()) with { Up = RequireId(id) } };
    public MediaPlayerElement WithThumbnailAnchor(FocusAnchorPoint itemPoint, int viewportPercent)
    {
        if (Media.Gallery is not { Count: > 0 } gallery || gallery[0].PublicThumbnail is null)
            throw new InvalidOperationException("A thumbnail anchor requires a gallery with thumbnails.");
        var anchor = new DirectionalScrollAnchor(itemPoint, viewportPercent);
        if (!anchor.IsValid()) throw new ArgumentException("Specify a defined anchor point and a percentage from 0 to 100.");
        return this with { ThumbnailAnchor = anchor };
    }
    /// <summary>Optional scoped artwork shown by the native player while media loads.</summary>
    public WidgetArtworkHandle? Poster { get; init; }
    public string? PosterSource { get; init; }
    public MediaPlayerElement WithPoster(WidgetArtworkHandle artwork) => this with { Poster = artwork, PosterSource = null };
    /// <summary>Native loading artwork using the same bounded image-source contract as UI.Image.</summary>
    public MediaPlayerElement WithPosterSource(string imageSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageSource);
        return this with { PosterSource=imageSource,Poster=null };
    }
    internal override ViewNode ToProtocolNode() => new()
    { Id = Id, Kind = ViewNodeKind.MediaPlayer, MediaPlayer = Media, MediaChrome = Chrome, AccessibilityLabel = AccessibleName, StyleClasses = StyleClasses,
        DirectionalAnchor = ThumbnailAnchor, Focus = ThumbnailExits,
        ArtworkHandle = Poster?.Value,ImageSource=PosterSource, ImageIsPublicMedia = PosterSource is not null && Media.Source.IsPublicMedia,
        ImageFit = Poster is null && PosterSource is null ? null : WidgetProtocol.ImageFit.Contain };
}
public static partial class UI
{
    /// <summary>Poster-first video loaded only after explicit Play. The host suspends it when its presentation leaves view.</summary>
    public static MediaPlayerElement InlineVideo(MediaPlayerSource source, string id, string accessibleName = "Video",
        MediaPlayerOptions? options = null, long revision = 1) => new(
            new(source, options ?? new(Muted: true), revision) { Presentation = MediaPlayerPresentation.Inline }, id, accessibleName);
    /// <summary>Bounded anonymous HTTPS artwork. Redirects must remain on the source origin; private destinations are rejected.</summary>
    public static ImageElement PublicImage(string source, string id, string accessibilityLabel, ImageFit fit = ImageFit.Cover)
    {
        if (!MediaPlayerSource.IsPublicMediaLocation(source)) throw new ArgumentException("Invalid public image source.", nameof(source));
        return Image(source, id, accessibilityLabel, fit) with { IsPublicMedia = true };
    }
    /// <summary>A decorative animation acquired through anonymous, bounded, same-origin HTTPS transport.</summary>
    public static MediaPlayerElement PublicAnimation(string url, string id, string accessibleName = "Animation") => new(
        new(MediaPlayerSource.PublicFile(url), new(AutoPlay: true, Loop: true, Muted: true) { IsAnimation = true })
            { Presentation = MediaPlayerPresentation.Animation }, id, accessibleName);
    /// <summary>A noninteractive, silent looping HTTPS animation. The host owns visible-only playback and reduced-motion fallback.
    /// Use an ordinary interactive media/gallery viewer for explicit playback controls.</summary>
    public static MediaPlayerElement Animation(string url,string id,string accessibleName="Animation")=>new(
        new(MediaPlayerSource.WebUrl(url),new(AutoPlay:true,Loop:true,Muted:true){IsAnimation=true}){Presentation=MediaPlayerPresentation.Animation},id,accessibleName);
    /// <summary>One native viewer with host-owned selection and resource lifetime for all supplied items.</summary>
    public static MediaPlayerElement MediaGallery(IReadOnlyList<MediaPlayerGalleryItem> items, string id,
        string accessibleName = "Media gallery", MediaPlayerOptions? options = null, long revision = 1)
        => MediaGallery(items, id, inlineCarousel: false, accessibleName, options, revision);

    /// <summary>Opt into an inline carousel with adjacent still previews around one active player.</summary>
    public static MediaPlayerElement MediaGallery(IReadOnlyList<MediaPlayerGalleryItem> items, string id,
        bool inlineCarousel, string accessibleName = "Media gallery", MediaPlayerOptions? options = null, long revision = 1)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count is < 1 or > MediaPlayerDefinition.MaximumGalleryItems)
            throw new ArgumentOutOfRangeException(nameof(items));
        var snapshot = Array.AsReadOnly(items.ToArray());
        if (snapshot.Any(item => item is null)) throw new ArgumentException("Gallery items cannot be null.", nameof(items));
        return new(new(snapshot[0].Source, options ?? new(), revision) { Gallery = snapshot, InlineCarousel = inlineCarousel }, id, accessibleName);
    }
    /// <summary>One native player shared by the main widget and matching pin. Keep the
    /// definition stable across renders. Change revision to replay the same source
    /// as a new occurrence. Removing it from the main view retires playback.</summary>
    public static MediaPlayerElement PersistentMediaPlayer(MediaPlayerSource source, string id, string accessibleName = "Media player",
        MediaPlayerOptions? options = null, long revision = 1) => new(
            new(source, options ?? new(), revision) { Presentation = MediaPlayerPresentation.Persistent }, id, accessibleName);

    public static MediaPlayerElement MediaPlayer(MediaPlayerSource source, string id, string accessibleName = "Media player",
        MediaPlayerOptions? options = null, long revision = 1) => new(new(source, options ?? new(), revision), id, accessibleName);
}
