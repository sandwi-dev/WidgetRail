using System.Globalization;
using System.Text.Json;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record ArtistEntry(string Id, string Name, string Description, string Label, bool Album = false);

internal sealed partial class EclipseMusic
{
    // An explicit, name-only search followed by a user-selected artist ID.
    // Never choose between namesakes by popularity, order or fuzzy score.
    internal async Task<ArtistEntry[]> ArtistCreditsAsync(string name, Guid? artist, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || name.Any(char.IsControl))
            throw new InvalidDataException();
        // MusicBrainz uses quoted Lucene phrases. JSON escaping would turn
        // non-ASCII artist names into literal backslash-u sequences.
        var phrase = name.Replace("\\","\\\\").Replace("\"","\\\"");
        var uri = new Uri("https://musicbrainz.org/ws/2/artist/" + (artist is Guid id
            ? $"{id:D}?inc=release-groups+artist-rels&type=album&fmt=json"
            : "?fmt=json&limit=15&query=" + Uri.EscapeDataString("artist:\"" + phrase + "\"")));
        var response = await ReadAsync(uri,true,token,0,artist:true).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(response.Bytes,new() { MaxDepth=32 });
            var root = doc.RootElement;
            if (artist is Guid selected)
            {
                if (!Guid.TryParseExact(Text(root,"id"),"D",out var actual) || selected != actual ||
                    Library.Normal(Text(root,"name")) != Library.Normal(name)) throw new InvalidDataException();
                return Credits(root);
            }
            return Artists(root,name);
        }
        catch
        {
            RejectResponse(uri,response,artist:true);
            throw;
        }
    }

    private static JsonElement.ArrayEnumerator RequiredList(JsonElement root,string key) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key,out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray() : throw new InvalidDataException();

    private static ArtistEntry[] Artists(JsonElement root,string name)
    {
        var output = new List<ArtistEntry>();
        foreach (var row in RequiredList(root,"artists").Take(15))
        {
            var credit = Text(row,"name");
            if (Library.Normal(credit) != Library.Normal(name) || !Guid.TryParseExact(Text(row,"id"),"D",out var id)) continue;
            var detail = string.Join(" · ",new[] { Text(row,"disambiguation"), Text(row,"type"), Text(row,"country",2) }
                .Where(v=>v.Length>0));
            output.Add(new(id.ToString("N"),credit,detail,"Releases and credits"));
        }
        var unique = output.DistinctBy(i=>i.Id).ToArray();
        // Preserve separately addressable identities even if the provider has no description.
        return unique.Select((i,n)=>unique.Count(j=>j.Description==i.Description)>1
            ? i with { Description = $"Artist {n+1} · {i.Description}".TrimEnd(' ','·') } : i).ToArray();
    }

    private static ArtistEntry[] Credits(JsonElement root)
    {
        var albums = new List<ArtistEntry>();
        foreach (var row in RequiredList(root,"release-groups").Take(50))
        {
            if (Text(row,"primary-type")!="Album" || !Guid.TryParseExact(Text(row,"id"),"D",out var id) ||
                Text(row,"title") is not { Length: >0 } title) continue;
            var date = Text(row,"first-release-date",10);
            if (!DateOnly.TryParseExact(date,["yyyy-MM-dd","yyyy-MM","yyyy"],CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out _)) continue;
            albums.Add(new(id.ToString("N"),title,"Album · First released",date,true));
        }
        var people = new List<ArtistEntry>();
        foreach (var row in RequiredList(root,"relations").Take(512))
        {
            var type = Text(row,"type");
            var role = (type,Text(row,"direction")) switch
            {
                ("member of band","backward") => "Band member",
                ("member of band","forward") => "Group",
                ("vocal supporting musician","backward") => "Supporting vocalist",
                ("instrumental supporting musician","backward") => "Supporting musician",
                ("collaboration", "forward" or "backward") => "Collaborator",
                _ => null
            };
            if (role == null || !row.TryGetProperty("artist",out var artist) ||
                !Guid.TryParseExact(Text(artist,"id"),"D",out var id) || Text(artist,"name") is not {Length: >0} name) continue;
            people.Add(new(id.ToString("N"),name,role,"Artist"));
        }
        return [..albums.DistinctBy(i=>i.Id).OrderByDescending(i=>i.Label,StringComparer.Ordinal),
            ..people.DistinctBy(i=>i.Id).OrderBy(i=>i.Name,StringComparer.OrdinalIgnoreCase).Take(50)];
    }
}
