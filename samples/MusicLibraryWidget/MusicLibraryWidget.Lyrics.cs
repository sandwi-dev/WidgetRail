using System.Text;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private long lyricVersion;
    private long? readingRevision;
    private bool FollowingLyrics => loaded is { Lyrics.Cues.Length: > 0 } session && readingRevision != session.Revision;

    private void ReplaceLyrics(Session session, LyricSheet sheet)
    {
        loaded = session with { Lyrics = sheet };
        lyricVersion++;
        // A new sheet can replace the current one without changing the player
        // revision. The old manual reading position belongs to neither view.
        readingRevision = pinReadingRevision = null;
        // A consumed request can outlive a query change but cannot refer to
        // a collection or a Current line button that is no longer rendered.
        if (navigation.Value.Route != Page.Lyrics) return;
        if (jumpRequest?.GroupId == Scroll(Page.Lyrics) || jumpRequest?.TargetId == "lyrics.follow")
            jumpRequest = null;
        if (jump?.Item?.CollectionId == Scroll(Page.Lyrics) || jump?.Origin == "lyrics.follow")
            jump = null;
    }

    // A stream has no local sibling folder. A listener can attach their own
    // timed or plain text for this session without granting folder access.
    private void ChooseLyrics()
    {
        if (loaded is not { } active) return;
        Operations.RunSingleFlight("lyrics.file", async context =>
        {
            var token = context.CancellationToken;
            IReadOnlyList<WidgetFileReference> files = [];
            try
            {
                files = await HostServices.Files.ChooseAsync(new("Choose lyrics for this song", false)
                { CommitLabel = "Show lyrics" }, token).ConfigureAwait(false);
                if (files.Count == 0) return;
                var file = files.Single();
                if (Path.GetExtension(file.Name).ToLowerInvariant() is not (".lrc" or ".txt") ||
                    file.ByteLength is < 1 or > 131072) throw new InvalidDataException();
                await using var input = await HostServices.Files.OpenReadAsync(file, token).ConfigureAwait(false);
                var data = new byte[file.ByteLength];
                await input.ReadExactlyAsync(data, token).ConfigureAwait(false);
                var lines = new UTF8Encoding(false, true).GetString(data).TrimStart('\ufeff').Split('\n')
                    .Select(line => WidgetPlayerTimeline.Label(line)).Where(line => line.Length != 0).ToArray();
                if (lines.Length is 0 or > 500) throw new InvalidDataException();
                var sheet = LyricSheet.Parse(lines);
                using (EnterState())
                {
                    if (!context.IsCurrent || loaded?.Revision != active.Revision) return;
                    if (sheet.Lines.Length == 0 || !sheet.Fits(durationMs > 0 ? durationMs : active.File.Tags.DurationMs))
                        throw new InvalidDataException();
                    ReplaceLyrics(loaded, sheet);
                    Refresh();
                }
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            {
                using (EnterState()) if (context.IsCurrent && loaded?.Revision == active.Revision)
                    message = "Choose a matching UTF-8 LRC or text file up to 128 KB and 500 lines.";
            }
            finally
            {
                foreach (var file in files) await ReleaseGrantAsync(file, CancellationToken.None).ConfigureAwait(false);
            }
        });
    }

    private void RevealLine()
    {
        if (loaded?.Lyrics is not { Cues.Length: > 0 } sheet) return;
        var position = EstimatedPosition();
        var cue = Math.Max(0, Array.FindLastIndex(sheet.Cues, c => c.StartMilliseconds <= position));
        var list = lists[Page.Lyrics];
        if (cue >= sheet.CueRows.Length || list.Items.Count == 0) return;
        int index = Math.Min(list.Items.Count - 1, sheet.CueRows[cue]);
        readingRevision = loaded.Revision;
        jumpRoute = navigation.Value.Revision;
        jumpRequest = CreateFocusRequest().EnterCollection(list, Scroll(Page.Lyrics),
            list.FocusTarget(Scroll(Page.Lyrics), new(list.Items[index].Key), index));
    }
}
