using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>Package declarations only. These do not authorize delivery or grant platform capabilities.</summary>
public sealed record WidgetIntentDeclarations
{
    public IReadOnlyList<WidgetIntentContract> Requests { get; init; } = [];
    public IReadOnlyList<WidgetIntentHandler> Handles { get; init; } = [];
}

public record WidgetIntentContract(string Id, int Version, JsonElement PayloadSchema);

/// <summary>Receiver policy for one contract/version mapping, not for the widget as a whole.</summary>
public sealed record WidgetIntentHandler : WidgetIntentContract
{
    [JsonConstructor]
    public WidgetIntentHandler(string id, int version, JsonElement payloadSchema)
        : base(id, version, payloadSchema) { }

    public WidgetIntentHandler(WidgetIntentContract contract)
        : this(contract.Id, contract.Version, contract.PayloadSchema) { }

    /// <summary>Allows host-validated delivery into an existing passive surface without taking focus.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SupportsPassiveDelivery { get; init; }

    /// <summary>Accepts user-invoked actions while the caller retains focus, including a cold worker start.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SupportsBackgroundDelivery { get; init; }

    /// <summary>Query this handler's current readiness before presenting or delivering an intent.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasDynamicAvailability { get; init; }
}

public static class WidgetIntentContracts
{
    public const int MaximumDeclarations = 16;
    public const string OpenWebPage = "widgetrail.web.open";
    public const string OpenWebNotification = "widgetrail.web.notification.open";
    /// <summary>Host-only activation from a live owned web-session notification; delivery is restricted to that same widget.</summary>
    public static WidgetIntentContract WebNotification { get; } = new(OpenWebNotification, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "sessionId":{"type":"string","minLength":32,"maxLength":32},
          "tag":{"type":"string","minLength":1,"maxLength":256}
        },"required":["sessionId","tag"]}
        """));

    public const string OpenVideo = "widgetrail.video.open";
    public const string AskGameHelp = "widgetrail.game.help";
    public const string SearchVideo = "widgetrail.video.search";
    public const string OpenWidgetSettings = "widgetrail.settings.widget.open";
    public const string OpenWidgetPermissions = "widgetrail.settings.permissions.open";
    public const string OpenMarketplaceListing = "widgetrail.marketplace.listing.open";
    public const string OpenMarketplace = "widgetrail.marketplace.open";
    public const string OpenAppUpdates = "widgetrail.settings.updates.open";
    public const string OpenExclusiveControl = "widgetrail.settings.exclusive-control.open";
    public const string OpenAppearance = "widgetrail.settings.appearance.open";
    public const string OpenCaptureLibrary = "widgetrail.captures.browse";
    public const string OpenRelatedItem = "widgetrail.related-item.open";
    public const string AssociateCaptures = "widgetrail.captures.associate";
    /// <summary>Ask a receiver to let the user choose a related item. Saved capture IDs grant no library access.</summary>
    public static WidgetIntentContract CaptureAssociation { get; } = new(AssociateCaptures, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "captures":{"type":"array","minItems":1,"maxItems":64,"items":{"type":"object","additionalProperties":false,
            "properties":{"id":{"type":"string","minLength":32,"maxLength":32},
            "revision":{"type":"integer","minimum":0,"maximum":9223372036854775807}},"required":["id","revision"]}}
        },"required":["captures"]}
        """));
    public const string FileShare = "widgetrail.files.share";
    public const string InvokeSummaryAction = "widgetrail.summary.action";
    public const string OpenSummaryProvider = "widgetrail.summary.open";
    public static WidgetIntentContract SummaryProvider { get; } = new(OpenSummaryProvider, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{"packageId":{"type":"string","minLength":3,"maxLength":128}},"required":["packageId"]}
        """));
    /// <summary>The Bridge restricts this action to the publisher that supplied the invoking widget's addressed summary.</summary>
    public static WidgetIntentContract SummaryAction { get; } = new(InvokeSummaryAction, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{"token":{"type":"string","minLength":32,"maxLength":32},"reader":{"type":"string","minLength":32,"maxLength":32},"pin":{"type":"boolean"}},"required":["token","reader","pin"]}
        """));
    /// <summary>The action declares whether it can request a microphone decision over the calling widget.</summary>
    public static WidgetIntentContract SummaryActionV2 { get; } = new(InvokeSummaryAction, 2, Schema("""
        {"type":"object","additionalProperties":false,"properties":{"token":{"type":"string","minLength":32,"maxLength":32},"reader":{"type":"string","minLength":32,"maxLength":32},"pin":{"type":"boolean"},"microphone":{"type":"boolean"}},"required":["token","reader","pin","microphone"]}
        """));
    /// <summary>A host-authorized offer ID, never a filesystem path or permission declaration.</summary>
    public static WidgetIntentContract Files { get; } = new(FileShare, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "offerId":{"type":"string","minLength":32,"maxLength":32}
        },"required":["offerId"]}
        """));
    /// <summary>Explicit transfer of generated documents to a named package. Both endpoints are checked by the bridge.</summary>
    public static WidgetIntentContract AddressedFiles { get; } = new(FileShare, 2, Schema("""
          {"type":"object","additionalProperties":false,"properties":{
            "offerId":{"type":"string","minLength":32,"maxLength":32},
            "sourcePackageId":{"type":"string","minLength":3,"maxLength":128},
            "packageId":{"type":"string","minLength":3,"maxLength":128}
          },"required":["offerId","sourcePackageId","packageId"]}
          """));
    public static WidgetIntentContract CaptureLibrary { get; } = new(OpenCaptureLibrary, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "originPackageId":{"type":"string","minLength":3,"maxLength":128},
          "referenceKind":{"type":"string","minLength":1,"maxLength":48},
          "referenceId":{"type":"string","minLength":1,"maxLength":256}
        },"required":["originPackageId","referenceKind","referenceId"]}
        """));
    /// <summary>Related-capture browsing with a presentation label; matching still uses the opaque reference.</summary>
    public static WidgetIntentContract CaptureLibraryV2 { get; } = new(OpenCaptureLibrary, 2, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "originPackageId":{"type":"string","minLength":3,"maxLength":128},
          "referenceKind":{"type":"string","minLength":1,"maxLength":48},
          "referenceId":{"type":"string","minLength":1,"maxLength":256},
          "referenceLabel":{"type":"string","minLength":1,"maxLength":256}
        },"required":["originPackageId","referenceKind","referenceId","referenceLabel"]}
        """));
    public static WidgetIntentContract RelatedItem { get; } = new(OpenRelatedItem, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "packageId":{"type":"string","minLength":3,"maxLength":128},
          "kind":{"type":"string","minLength":1,"maxLength":48},
          "id":{"type":"string","minLength":1,"maxLength":256}
        },"required":["packageId","kind","id"]}
        """));
    /// <summary>Navigate to controller setup. This never changes device ownership.</summary>
    public static WidgetIntentContract ExclusiveControl { get; } = new(OpenExclusiveControl, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{}}
        """));
    public static WidgetIntentContract Appearance { get; } = new(OpenAppearance, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{}}
        """));
    public static WidgetIntentContract AppUpdates { get; } = new(OpenAppUpdates, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{}}
        """));
    public static WidgetIntentContract Marketplace { get; } = new(OpenMarketplace,1,Schema("""
        {"type":"object","additionalProperties":false,"properties":{}}
        """));

    public static WidgetIntentContract WidgetSettings { get; } = new(OpenWidgetSettings, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "packageId":{"type":"string","minLength":3,"maxLength":128}
        },"required":["packageId"]}
        """));
    public static WidgetIntentContract MarketplaceListing { get; } = new(OpenMarketplaceListing, 1, WidgetSettings.PayloadSchema);
    public static WidgetIntentContract WidgetPermissions { get; } = new(OpenWidgetPermissions, 1, WidgetSettings.PayloadSchema);

    public static WidgetIntentContract GameHelp { get; } = new(AskGameHelp, 1, Schema("""{"type":"object","additionalProperties":false,"properties":{"gameName":{"type":"string","minLength":1,"maxLength":256}},"required":["gameName"]}"""));
    public static WidgetIntentContract VideoSearch { get; } = new(SearchVideo, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "provider":{"type":"string","minLength":1,"maxLength":64},
          "query":{"type":"string","minLength":1,"maxLength":240}
        },"required":["provider","query"]}
        """));

    public static WidgetIntentContract Web { get; } = new(OpenWebPage, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "url":{"type":"string","minLength":1,"maxLength":2048}
        },"required":["url"]}
        """));
    /// <summary>Version 2 preserves long generated links such as weighted trade searches. Version 1 remains unchanged.</summary>
    public static WidgetIntentContract WebV2 { get; } = new(OpenWebPage, 2, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "url":{"type":"string","minLength":1,"maxLength":8192}
        },"required":["url"]}
        """));
    public static WidgetIntentContract ForWebUrl(string url) => url.Length > 2048 ? WebV2 : Web;

    public static WidgetIntentContract Video { get; } = new(OpenVideo, 1, Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "provider":{"type":"string","minLength":1,"maxLength":64},
          "videoId":{"type":"string","minLength":1,"maxLength":256},
          "startTimeSeconds":{"type":"number","minimum":0,"maximum":604800}
        },"required":["provider","videoId"]}
        """));

    public static bool IsValidId(string? value) => value is { Length: >= 3 and <= 128 } &&
        value.Contains('.') && value.Split('.').All(part => part.Length > 0 &&
            part[0] is >= 'a' and <= 'z' &&
            part.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'));

    public static void ValidateDeclarations(WidgetIntentDeclarations? declarations,
        Action<string, string, string> add)
    {
        if (declarations is null) return;
        if (declarations.Requests is null || declarations.Handles is null)
        {
            add("$.intents", "required", "Intent request and handler lists cannot be null.");
            return;
        }
        if ((long)declarations.Requests.Count + declarations.Handles.Count > MaximumDeclarations)
        {
            add("$.intents", "too_many_intents", "Too many intent declarations.");
            return;
        }
        var contracts = new Dictionary<(string, int), string>();
        Check(declarations.Requests, "requests");
        Check(declarations.Handles, "handles");

        void Check(IReadOnlyList<WidgetIntentContract> entries, string kind)
        {
            var seen = new HashSet<(string, int)>();
            for (var i = 0; i < entries.Count; i++)
            {
                var path = $"$.intents.{kind}[{i}]";
                try
                {
                    var compiled = CompiledWidgetIntentContract.Create(entries[i]);
                    var key = (compiled.Id, compiled.Version);
                    if (!seen.Add(key)) add(path, "duplicate_intent", "Intent is declared more than once.");
                    if (contracts.TryGetValue(key, out var digest) && digest != compiled.SchemaDigest)
                        add(path, "conflicting_intent", "The same intent version has conflicting schemas.");
                    contracts[key] = compiled.SchemaDigest;
                    if (kind == "requests" && compiled.Id == OpenWebNotification)
                        add(path, "host_origin_intent", "Native web notification activation may be handled but cannot be requested by a widget.");
                    var standard = compiled.Id switch { OpenWebPage => compiled.Version == 2 ? WebV2 : Web, OpenWebNotification => WebNotification, OpenVideo => Video, SearchVideo => VideoSearch, AskGameHelp => GameHelp,
                        OpenWidgetSettings => WidgetSettings, OpenWidgetPermissions => WidgetPermissions, OpenMarketplace => Marketplace, OpenMarketplaceListing => MarketplaceListing, OpenAppUpdates => AppUpdates, OpenAppearance => Appearance,
                        OpenExclusiveControl => ExclusiveControl,
                        OpenCaptureLibrary => compiled.Version == 2 ? CaptureLibraryV2 : CaptureLibrary, OpenRelatedItem => RelatedItem,
                        AssociateCaptures => CaptureAssociation, FileShare => compiled.Version == 2 ? AddressedFiles : Files, InvokeSummaryAction => compiled.Version == 2 ? SummaryActionV2 : SummaryAction,
                        OpenSummaryProvider => SummaryProvider, _ => null };
                    if (compiled.Id.StartsWith("widgetrail.", StringComparison.Ordinal) &&
                        (standard is null || compiled.Version != standard.Version ||
                         compiled.SchemaDigest != CompiledWidgetIntentContract.Create(standard).SchemaDigest))
                        add(path, "reserved_intent", "This host-owned contract is unknown or differs from its definition.");
                }
                catch (ArgumentException)
                {
                    add(path, "invalid_intent", "Intent identity or bounded payload schema is invalid.");
                }
            }
        }
    }

    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
