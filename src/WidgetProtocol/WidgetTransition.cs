using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>Presentation-only behavior coordinated by a section or page identity.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WidgetTransitionKind>))]
public enum WidgetTransitionKind
{
    Content,
    Layout,
    Selection,
    Page,
}

[JsonConverter(typeof(JsonStringEnumConverter<WidgetNavigationOperation>))]
public enum WidgetNavigationOperation { Forward, Back, Replace }

/// <summary>
/// Elements with the same GroupId share one host timeline. Key changes start a
/// transition; ordinary snapshots with the same key do not. Section Order selects direction;
/// pages declare a Navigation operation.
/// The declaration does not create another input scope or retain actionable nodes.
/// </summary>
public sealed record WidgetTransition([property: JsonRequired] string GroupId,
    [property: JsonRequired] string Key, [property: JsonRequired] int Order,
    [property: JsonRequired] WidgetTransitionKind Kind = WidgetTransitionKind.Content,
    WidgetNavigationOperation? Navigation = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetTransitionMotion? Motion { get; init; }
}

/// <summary>Names reference recipes in the widget's resolved WRSS theme.</summary>
public sealed record WidgetTransitionMotion(string Incoming, string? Outgoing = null, bool ReverseOnBack = false)
{
    public bool IsWellFormed() => Name(Incoming) && (Outgoing == null || Name(Outgoing));
    private static bool Name(string? value) => value is { Length: >= 1 and <= 64 } && value[0] is >= 'a' and <= 'z' &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.');
}
