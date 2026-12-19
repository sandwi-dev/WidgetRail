using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Turns player observations into a stable publication. Emits transport,
/// item and capability changes immediately. An advancing position by itself only
/// changes the publication on a discontinuity. Creates no timer or subscription.</summary>
public sealed class WidgetPlayerTimeline
{
    private readonly object gate = new();
    private WidgetPlayer? last;
    private long when;

    public WidgetPlayer? Observe(WidgetPlayer? player)
    {
        lock (gate)
        {
            var now = Environment.TickCount64;
            if (player is not null && last is { Playing: true } old &&
                player with { PositionMilliseconds = old.PositionMilliseconds } == old &&
                Math.Abs(Math.Min(old.DurationMilliseconds, old.PositionMilliseconds + now - when) -
                    player.PositionMilliseconds) < 1500)
                return old;
            when = now;
            return last = player;
        }
    }

    /// <summary>Keep player metadata on one line and within the broker text limit.</summary>
    public static string Label(string? value, string fallback = "")
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var line = value.Any(char.IsControl) ? new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim() : value.Trim();
        if (line.Length == 0) return fallback;
        return line.Length <= 160 ? line : line[..(char.IsHighSurrogate(line[158]) ? 158 : 159)] + "…";
    }
}
