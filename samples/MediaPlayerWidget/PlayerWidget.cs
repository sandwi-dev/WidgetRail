using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MediaPlayer;

public sealed partial class PlayerWidget : Widget
{
    private enum Panel { None, Sources, Samples }
    private sealed record Item(MediaPlayerSource Source, string Title, string Origin, bool Audio,
        WidgetFileReference? File = null, string? Artwork = null)
    {
        internal Shared.PickedAudioCover? Cover { get; } = Audio && File != null ? new(File) : null;
    }
    private sealed record State(Item? Current = null, long Revision = 0, Panel Panel = Panel.None, string? Error = null,
        FocusGroupEntryRequest? Focus = null, string? ReturnId = null);

    private static readonly Item Video = new(MediaPlayerSource.PackageAsset("payload/demo.mp4"),
        "Motion study", "Video sample", false);
    private static readonly Item Audio = new(MediaPlayerSource.PackageAsset("payload/demo.wav"),
        "Morning light", "WidgetRail · Piano study", true);
    private const string Picker = "player.choose";
    private readonly WidgetModel<State> model;

    public PlayerWidget() => model = CreateModel(new State());

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsActive) return ValueTask.CompletedTask;
        var state = model.Value;
        switch (action.ActionId)
        {
            case "jump.header" or "jump.transport" when state.Current != null && state.Panel == Panel.None:
                var target = action.ActionId == "jump.header" ? "open" : state.Current.Audio ? "play" : "main.player";
                var returning = action.FocusedElementId == target && state.ReturnId != null;
                model.Update(s => s with { Focus = CreateFocusRequest().FocusElement("main", returning ? state.ReturnId! : target),
                    ReturnId = returning ? null : action.FocusedElementId });
                break;
            case "dismiss" when state.Panel != Panel.None:
                Show(Panel.None);
                break;
        }
        return ValueTask.CompletedTask;
    }

    private void OpenSources()
    {
        if (model.Value is { Current: not null, Panel: Panel.None }) Show(Panel.Sources);
    }

    private void OpenSamples()
    {
        if (model.Value is { Current: null, Panel: Panel.None }) Show(Panel.Samples);
    }

    private void PickFile()
    {
        var state = model.Value;
        if (CanOpen(state)) Operations.RunLatest(Picker, operation => ChooseAsync(state, operation));
    }

    private ValueTask PlayAudio(CancellationToken _) =>
        model.Value.Panel != Panel.None ? SelectAsync(Audio) : ValueTask.CompletedTask;

    private ValueTask PlayVideo(CancellationToken _) =>
        model.Value.Panel != Panel.None ? SelectAsync(Video) : ValueTask.CompletedTask;

    private ValueTask StopPlayback(CancellationToken _) =>
        model.Value.Panel == Panel.Sources ? SelectAsync(null) : ValueTask.CompletedTask;

    private static bool CanOpen(State state) => state.Panel == Panel.Sources ||
        state is { Current: null, Panel: Panel.None };

    private void Show(Panel panel)
    {
        Operations.Cancel(Picker);
        model.Update(s => s with { Panel = panel, Error = null, Focus = null, ReturnId = null });
    }

    private ValueTask OpenLinkAsync(string input, CancellationToken token)
    {
        var state = model.Value;
        return !token.IsCancellationRequested && CanOpen(state) ? OpenAsync(state, input) : ValueTask.CompletedTask;
    }

    private async ValueTask OpenAsync(State origin, string input)
    {
        var text = input.Trim().Trim('"');
        if (text.Length == 0) return;
        if (MediaPlayerSource.IsLocalPath(text))
        {
            // Typed paths bypass the picker. Opening a placeholder or a mapped
            // drive can block, so use the same replaceable operation as Open file.
            Operations.RunLatest(Picker, async operation =>
            {
                var error = await Task.Run(() => CheckLocalFile(text), operation.CancellationToken).ConfigureAwait(false);
                if (error != null) SelectionError(origin, operation, error);
                else await CommitSelectionAsync(origin, operation, new(MediaPlayerSource.LocalFile(text), TitleFor(text), "Local file", IsAudio(text)));
            });
            return;
        }
        if (!MediaPlayerSource.IsPublicMediaLocation(text) || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.IsLoopback || uri.Query.Length != 0)
        {
            Reject("Use a direct public HTTPS link without credentials, query parameters or a fragment.");
            return;
        }
        var path = uri.AbsolutePath;
        var dash = path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase);
        if (!dash && !IsAudio(path) && !IsVideo(path))
        {
            Reject("Link to an audio or video file or a DASH manifest (.mpd). Web pages cannot play here.");
            return;
        }
        await SelectAsync(new(dash ? MediaPlayerSource.PublicDash(text) : MediaPlayerSource.PublicFile(text),
            TitleFor(Uri.UnescapeDataString(path)), uri.IdnHost, IsAudio(path)));

        void Reject(string message)
        {
            Operations.Cancel(Picker);
            model.Update(s => s with { Error = message });
        }
    }

    private static string? CheckLocalFile(string text)
    {
        if (!IsAudio(text) && !IsVideo(text)) return "Choose an audio or video file.";
        try
        {
            // A successful metadata query does not imply read access. Close the
            // probe before committing. The host opens the source independently.
            using var file = File.OpenHandle(text, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return RandomAccess.GetLength(file) == 0 ? "Choose a nonempty audio or video file." : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return "File not found. Choose it again with Open file.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "Couldn’t read this file. Check access or choose another file.";
        }
    }

    private void SelectionError(State origin, WidgetOperationContext operation, string message) =>
        model.UpdateIfCurrent(operation, s => ReferenceEquals(s, origin) ? s with { Error = message } : s);

    private async ValueTask<bool> CommitSelectionAsync(State origin, WidgetOperationContext operation, Item item)
    {
        // Stop, dismissal or a newer selection may win while the file opens.
        var update = model.UpdateIfCurrent(operation, s => ReferenceEquals(s, origin)
            ? new State(item, s.Revision + 1) : s);
        if (!update.Changed) return false;
        await RetireAsync(update.Previous.Current);
        return true;
    }

    private async ValueTask ChooseAsync(State origin, WidgetOperationContext operation)
    {
        WidgetFileReference? file = null;
        try
        {
            var files = await HostServices.Files.ChooseAsync(new("Open audio or video", Multiple: false)
            {
                CommitLabel = "Open", Filter = WidgetFileFilter.Media
            }, operation.CancellationToken);
            if (files.Count == 0) return;
            file = files[0];
            if (!operation.IsCurrent) return;
            if (file.ExpiresAtUnixMilliseconds <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            {
                Error("The file selection expired. Choose the file again.");
                return;
            }
            var audio = file.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
            var video = file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
            if (file.ContentType == "application/octet-stream")
            {
                audio = IsAudio(file.Name);
                video = IsVideo(file.Name);
            }
            if (file.ByteLength == 0 || !audio && !video)
            {
                Error("Choose a nonempty audio or video file.");
                return;
            }

            var item = new Item(MediaPlayerSource.PickedFile(file), TitleFor(file.Name), "Local file", audio, file);
            if (audio)
            {
                try
                {
                    await using var input = await HostServices.Files.OpenReadAsync(file, operation.CancellationToken);
                    var (tags, _) = await Shared.AudioTags.ReadAsync(input, file.Name, false, operation.CancellationToken);
                    var credit = string.Join(" · ", new[] { tags.Artist, tags.Album }.Where(t => t.Length > 0));
                    item = item with
                    {
                        Title = tags.Title,
                        Origin = WidgetPlayerTimeline.Label(credit, item.Origin),
                        Artwork = tags.HasArt ? "cover." + Guid.NewGuid().ToString("N") : null
                    };
                }
                catch (Exception e) when (OptionalMetadataFailure(e)) { }
                operation.CancellationToken.ThrowIfCancellationRequested();
            }
            if (await CommitSelectionAsync(origin, operation, item)) file = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException
            or InvalidDataException or NotSupportedException or IOException)
        {
            Error("Couldn’t open this file. Choose it again or open a direct link.");
        }
        finally
        {
            if (file != null && model.Value.Current?.File?.Id != file.Id)
                await ReleaseAsync(file, CancellationToken.None);
        }

        void Error(string message) => SelectionError(origin, operation, message);
    }

    private static bool OptionalMetadataFailure(Exception error) => error is WidgetCapabilityException
        or WidgetCapabilityUnavailableException or IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or NotSupportedException;

    public override async ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(WidgetArtworkHandle handle,
        CancellationToken cancellationToken = default)
    {
        if (model.Value.Current is not { Cover: { } selected, Artwork: { } key } || handle.Value != key) return null;
        try
        {
            var cover = await selected.GetAsync(HostServices.Files, cancellationToken);
            return model.Value.Current?.Artwork == key ? cover : null;
        }
        catch (Exception e) when (OptionalMetadataFailure(e)) { return null; }
    }

    private ValueTask SelectAsync(Item? item)
    {
        Operations.Cancel(Picker);
        var change = model.Update(s => new State(item, s.Revision + 1));
        return RetireAsync(change.Previous.Current);
    }

    private ValueTask RetireAsync(Item? item)
    {
        if (item?.File is not { } file || model.Value.Current?.File?.Id == file.Id) return ValueTask.CompletedTask;
        return QueueReleaseAsync("player.release", token => ReleaseAsync(file, token));
    }

    private async ValueTask ReleaseAsync(WidgetFileReference file, CancellationToken token)
    {
        try { await HostServices.Files.ReleaseAsync(file, token); }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException
            or NotSupportedException or OperationCanceledException or IOException) { }
        // The broker also retires all outstanding references on worker teardown.
    }

    private static string TitleFor(string name) =>
        WidgetPlayerTimeline.Label(Path.GetFileNameWithoutExtension(name), "Media");

    private static bool IsAudio(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".opus" or ".wma";

    private static bool IsVideo(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".mp4" or ".m4v" or ".mkv" or ".mov" or ".avi" or ".mpeg" or ".mpg" or ".wmv" or ".webm" or ".ts";
}
