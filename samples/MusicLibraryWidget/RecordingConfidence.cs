using System.Text;
using WidgetRail.Samples.Shared;

namespace WidgetRail.Samples.MusicLibrary;

// Only for ranking remote search candidates. Never merge library rows, replace
// a manual choice, or infer playback rights from a similarity score.
internal static class RecordingConfidence
{
    internal const int Threshold = 95;
    private const int Margin = 3;

    private static string Words(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (char c in Library.Normal(value))
        {
            if (char.IsLetterOrDigit(c)) text.Append(c);
            else if (c is not ('\'' or '’') && text.Length > 0 && text[^1]!=' ') text.Append(' ');
        }
        return text.ToString().TrimEnd();
    }

    // A single small spelling difference is plausible on a long word. Do not
    // erase qualifiers, distinct numbered editions, or short names.
    private static int Similarity(string a, string b)
    {
        if (a==b) return 100;
        if (a.Length<10 || b.Length<10 || Math.Abs(a.Length-b.Length)>1) return 0;
        var left = a.Split(' ');
        var right = b.Split(' ');
        if (left.Length!=right.Length) return 0;
        bool changed=false;
        for (int i=0;i<left.Length;i++)
        {
            var x=left[i]; var y=right[i];
            if (x==y) continue;
            if (changed || Math.Min(x.Length,y.Length)<7 || x.Any(char.IsDigit) || y.Any(char.IsDigit)) return 0;
            changed=true;
            int p=0;
            while (p<Math.Min(x.Length,y.Length) && x[p]==y[p]) ++p;
            if (!x.AsSpan(p+(x.Length>=y.Length?1:0)).SequenceEqual(y.AsSpan(p+(y.Length>=x.Length?1:0)))) return 0;
        }
        return 90;
    }

    private static (string Title,string Credit) SplitCredit(string title)
    {
        foreach (var marker in new[]{" FEAT "," FEATURING "," FT "})
        {
            var i=title.LastIndexOf(marker,StringComparison.Ordinal);
            if (i>0) return (title[..i],title[(i+marker.Length)..]);
        }
        return (title,"");
    }

    // Services can repeat the same guest in both the title and artist list.
    // Only fold the repeated credit when the complete, ordered credit agrees.
    // Do not turn an arbitrary second artist or a remix label into a match.
    private static bool CreditsAgree(Tags a, Tags b, ref string left, ref string right)
    {
        var artistA=Words(a.Artist);
        var artistB=Words(b.Artist);
        if (artistA.Length==0 || artistB.Length==0) return false;
        if (artistA==artistB) return true;
        var first=SplitCredit(left);
        var second=SplitCredit(right);
        if (first.Title!=second.Title ||
            first.Credit!="" && second.Credit!="" && first.Credit!=second.Credit) return false;
        if (!(first.Credit!="" && artistB==artistA+" "+first.Credit ||
              second.Credit!="" && artistA==artistB+" "+second.Credit)) return false;
        left=first.Title;
        right=second.Title;
        return true;
    }

    private static bool Compatible(Recording song, AddonTrack row) => row.Kind=="track" &&
        (song.Explicit==null || row.Explicit==null || song.Explicit==row.Explicit);

    internal static int Score(Recording song, AddonTrack row)
    {
        if (!Compatible(song,row)) return 0;
        // An explicit source limits the candidates, but a listener may have
        // chosen another edition just to hear it. Never infer tag equivalence.
        if (song.Link is {Manual:true} pick && pick.Key!=row.Key) return 0;
        var a=song.Tags; var b=row.Tags;
        var exact=Library.CompareRecording(a,b);
        if (exact==Library.RecordingMatch.Identifier) return 100;
        if (exact is Library.RecordingMatch.Duration or Library.RecordingMatch.ConflictingId ||
            a.Year!="" && b.Year!="" && a.Year!=b.Year || !b.Tagged ||
            a.DurationMs<=0 || b.DurationMs<=0 || a.Album=="" || b.Album=="") return 0;
        if (exact==Library.RecordingMatch.Metadata) return 100;
        var title=Words(a.Title);
        var other=Words(b.Title);
        var album=Words(Library.AlbumName(a.Album));
        if (title.Length==0 || album.Length==0 || !CreditsAgree(a,b,ref title,ref other)) return 0;
        var trackScore=Similarity(title,other);
        var albumScore=Similarity(album,Words(Library.AlbumName(b.Album)));
        if (trackScore==0 || albumScore==0) return 0;
        return 30 + 40*trackScore/100 + 20*albumScore/100 + (Math.Abs(a.DurationMs-b.DurationMs)<=500 ? 10 : 8);
    }

    // A provider can repeat a guest in both the title and the artist list.
    // Require the lead and complete guest credit in the other catalogue.
    // An alternate spelling in an uncased script is playback evidence only,
    // never a translation rule or a verified metadata match.
    private static int FeaturedCredit(Tags list, string title, Tags featured, string other)
    {
        var (baseTitle, guest) = SplitCredit(other);
        if (title.Length == 0 || title != baseTitle || guest.Length == 0) return 0;
        static string[] Artists(string text) => text.Split([',', ';', '、', '，'], StringSplitOptions.TrimEntries);
        if (Artists(list.Artist) is not [var lead, var second] || Words(second) != guest ||
            Artists(featured.Artist) is not [var main, var alias] ||
            Words(lead).Length == 0 || Words(lead) != Words(main)) return 0;
        alias = Words(alias);
        if (guest == alias) return 89;
        static bool Latin(string text) => text.Length > 0 && text.All(c => c == ' ' || char.IsAsciiLetter(c));
        static bool Uncased(string text) => text.Length > 0 && text.All(c => c == ' ' ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.OtherLetter);
        return Latin(guest) && Uncased(alias) || Uncased(guest) && Latin(alias) ? 84 : 0;
    }

    // The same studio track can appear on compilations. Only treat an album
    // difference as a conflicting recording when the release name is the same
    // apart from a delimited version label. "Live and Learn" is an album title.
    private static bool DifferentCut(string left, string right)
    {
        static (string Release,string Label,string Year) Cut(string name)
        {
            int at = name.LastIndexOfAny(['(', '[', '-', '–', '—']);
            if (at <= 0) return (name,"","");
            var label = name[(at+1)..].TrimEnd(')',']').Trim();
            static bool Year(ReadOnlySpan<char> word) => word.Length == 4 && !word.ContainsAnyExceptInRange('0','9');
            string year = "";
            if (label.Length > 5 && label[4] == ' ' && Year(label.AsSpan(0,4)))
                (year,label) = (label[..4],label[5..]);
            else if (label.Length > 5 && label[^5] == ' ' && Year(label.AsSpan(^4)))
                (year,label) = (label[^4..],label[..^5]);
            label = label switch
            {
                "REMASTERED" => "REMASTER",
                "EXTENDED MIX" or "EXTENDED VERSION" => "EXTENDED",
                _ => label
            };
            return label is "LIVE" or "ACOUSTIC" or "COVER" or "CLEAN" or "EXPLICIT" or
                "INSTRUMENTAL" or "RADIO EDIT" or "EXTENDED" or "REMIX" or "REMASTER"
                ? (name[..at].TrimEnd(),label,year) : (name,"","");
        }
        var first = Cut(left);
        var second = Cut(right);
        return first.Release == second.Release && (first.Label != second.Label ||
            first.Year != "" && second.Year != "" && first.Year != second.Year);
    }

    // Playback may prefer a different release when there is no exact edition.
    // Keep the stricter Best() for artwork and durable metadata.
    internal static int PlaybackScore(Recording song, AddonTrack row)
    {
        if (song.Link is { Manual:true } pick)
            return pick.Key==row.Key && Compatible(song,row) ? 100 : 0;
        var score = Score(song,row);
        if (score > 0) return score;
        var a = song.Tags;
        var b = row.Tags;
        if (!Compatible(song,row) || !b.Tagged ||
            a.Isrc != null && b.Isrc != null && a.Isrc != b.Isrc) return 0;
        var title = Words(a.Title);
        var other = Words(b.Title);
        var timed = a.DurationMs > 0 && b.DurationMs > 0;
        var gap = Math.Abs(a.DurationMs - b.DurationMs);
        if (timed && gap > 5000) return 0;
        var album = Library.AlbumName(a.Album);
        var otherAlbum = Library.AlbumName(b.Album);
        var sameAlbum = album.Length > 0 && Words(album) == Words(otherAlbum);
        if (!sameAlbum && album.Length > 0 && otherAlbum.Length > 0 && DifferentCut(album,otherAlbum)) return 0;
        if (title.Length == 0 || !CreditsAgree(a,b,ref title,ref other) || title != other)
        {
            if (!sameAlbum || !timed || gap > 1500 ||
                a.Year != "" && b.Year != "" && a.Year != b.Year) return 0;
            return Math.Max(FeaturedCredit(a,title,b,other), FeaturedCredit(b,other,a,title));
        }
        return 65 + (sameAlbum ? 15 : 0) + (timed ? gap <= 500 ? 10 : gap <= 1500 ? 8 : 4 : 0);
    }

    // Both a complete text match and a compatible ISRC match can score 100.
    // A code supplied by the provider alone is not corroborating evidence.
    private static bool ConfirmsCode(Recording song, AddonTrack candidate) =>
        song.Tags.Isrc is { Length: > 0 } code && candidate.Tags.Isrc == code;

    internal static AddonTrack? ForPlayback(Recording song, IEnumerable<AddonTrack> rows)
    {
        int best = 0;
        AddonTrack? selected = null;
        foreach (var row in rows)
        {
            int score = PlaybackScore(song,row);
            if (score == 0 || score < best) continue;
            if (score == best && (ConfirmsCode(song,selected!) || !ConfirmsCode(song,row))) continue;
            selected = row;
            best = score;
            if (best == 100 && (song.Tags.Isrc == null || ConfirmsCode(song,row))) break;
        }
        return selected;
    }

    internal static AddonTrack? Best(Recording song, IEnumerable<AddonTrack> rows)
    {
        var ranked=rows.Select(row=>(Row:row,Score:Score(song,row)))
            .Where(x=>x.Score>Threshold-Margin).OrderByDescending(x=>x.Score).ToArray();
        if (ranked.Length==0 || ranked[0].Score<Threshold) return null;
        var close=ranked.TakeWhile(x=>ranked[0].Score-x.Score<Margin).Select(x=>x.Row).ToArray();
        if (song.Tags.Isrc != null && ranked.Any(x => x.Score == ranked[0].Score && ConfirmsCode(song,x.Row)))
            close = close.Where(row => ConfirmsCode(song,row)).ToArray();
        return EclipseMusic.UniqueRecording(close);
    }
}
