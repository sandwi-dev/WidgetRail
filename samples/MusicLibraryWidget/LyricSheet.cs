using System.Globalization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

// Parse once when opening a sidecar. The host owns the clock and the view
// can still browse the original order, including untimed lines.
internal sealed record LyricSheet(string[] Lines, NativeTextCue[] Cues)
{
    // Reuse the native clock for context. Compute the two bounded projections
    // once, even when the same sheet is rendered in many snapshots.
    internal NativeTextCue[] Previous { get; } = Neighbors(Cues, -1);
    internal NativeTextCue[] Next { get; } = Neighbors(Cues, 1);

    private static NativeTextCue[] Neighbors(NativeTextCue[] cues, int offset)
    {
        var result = new NativeTextCue[cues.Length];
        for (int i = 0; i < cues.Length; i++)
        {
            var index = i + offset;
            var text = index >= 0 && index < cues.Length ? cues[index].Text : "";
            result[i] = new(cues[i].StartMilliseconds, text == cues[i].Text ? "" : text);
        }
        return result;
    }

    internal int[] CueRows { get; init; } = [];
    internal static LyricSheet Empty { get; } = new([], []);
    internal bool Fits(long durationMs) =>
        durationMs <= 0 || Cues.Length == 0 || Cues[^1].StartMilliseconds <= durationMs + 2000;

    internal static LyricSheet Parse(string[] input, Tags? sidecarFor = null)
    {
        List<string> lines = [];
        var timed = new List<(long Time,string Text,int Row)>();
        int offset = 0;
        bool overflow = false;
        foreach (string line in input)
        {
            var rest = line.AsSpan().Trim();
            if (rest.StartsWith("[offset:",StringComparison.OrdinalIgnoreCase) && rest.EndsWith("]") &&
                int.TryParse(rest[8..^1],NumberStyles.Integer,CultureInfo.InvariantCulture,out var adjustment))
            {
                offset = adjustment;
                continue;
            }
            // LRC credit tags are metadata, not lyric rows. Only use tagged
            // recording identity to reject an automatically discovered sibling.
            if (rest.StartsWith("[") && rest.EndsWith("]") && rest.IndexOf(']') == rest.Length - 1 &&
                rest.IndexOf(':') is > 1 and var separator)
            {
                var tag = rest[1..separator];
                if (tag.Equals("ti", StringComparison.OrdinalIgnoreCase) ||
                    tag.Equals("ar", StringComparison.OrdinalIgnoreCase))
                {
                    var credit = rest[(separator + 1)..^1].Trim();
                    if (!credit.IsEmpty && sidecarFor is { Tagged: true })
                    {
                        var expected = tag.Equals("ti", StringComparison.OrdinalIgnoreCase)
                            ? sidecarFor.Title : sidecarFor.Artist;
                        if (expected.Length > 0 && Library.Normal(credit.ToString()) != Library.Normal(expected))
                            return Empty;
                    }
                    continue;
                }
                if (tag.Equals("al", StringComparison.OrdinalIgnoreCase) || tag.Equals("by", StringComparison.OrdinalIgnoreCase) ||
                    tag.Equals("re", StringComparison.OrdinalIgnoreCase) || tag.Equals("ve", StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            var begin = timed.Count;
            while (rest.StartsWith("[") && rest.IndexOf(']') is > 0 and var end &&
                Timestamp(rest[1..end],out long time))
            {
                if (timed.Count >= 500) { overflow = true; break; }
                timed.Add((time,"",lines.Count));
                rest = rest[(end+1)..].TrimStart();
            }
            if (overflow) break;
            var text = WidgetPlayerTimeline.Label(rest.ToString());
            if (text.Length != 0) lines.Add(text);
            for (int index = begin; index < timed.Count; index++) timed[index] = (timed[index].Time,text,timed[index].Row);
        }
        if (overflow) return new(input,[]);
        if (lines.Count == 0) return Empty;
        if (timed.Count == 0) return new(lines.ToArray(), []);
        // A positive LRC offset displays the text earlier. Coalesce simultaneous
        // translations without letting a pathological group truncate the lyrics.
        var cues = new List<NativeTextCue>();
        List<int> rows = [];
        int remaining = 32000;
        foreach (var group in timed.GroupBy(r => Math.Max(0,r.Time - offset)).OrderBy(g => g.Key))
        {
            var label = string.Join("  ·  ",group.Select(t => t.Text).Where(text => text.Length > 0).Distinct());
            if (label.Length > 256 || group.Key > 604800000 || (remaining -= label.Length) < 0) return new(input,[]);
            cues.Add(new(group.Key,label));
            rows.Add(group.First().Row);
        }
        var sheet = new LyricSheet(lines.ToArray(),cues.ToArray()) { CueRows=rows.ToArray() };
        return sheet.Fits(sidecarFor?.DurationMs ?? 0) ? sheet : Empty;
    }

    private static bool Timestamp(ReadOnlySpan<char> value,out long ms)
    {
        ms = 0;
        var colon = value.IndexOf(':');
        if (colon < 1 || !int.TryParse(value[..colon],NumberStyles.None,CultureInfo.InvariantCulture,out int minutes)) return false;
        var secs = value[(colon + 1)..];
        if (secs.Length is not (2 or 4 or 5 or 6) ||
            !int.TryParse(secs[..2],NumberStyles.None,CultureInfo.InvariantCulture,out int seconds) || seconds >= 60) return false;
        int millis = 0;
        if (secs.Length > 2)
        {
            if (secs[2] != '.' || !int.TryParse(secs[3..],NumberStyles.None,CultureInfo.InvariantCulture,out var fraction)) return false;
            millis = fraction * (secs.Length == 4 ? 100 : secs.Length == 5 ? 10 : 1);
        }
        ms = 60000L * minutes + 1000 * seconds + millis;
        return ms <= 604800000;
    }
}
