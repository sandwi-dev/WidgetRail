using WidgetRail.PlatformBroker;

namespace WidgetRail.WidgetBridge;

public sealed partial class WidgetBridgeServer
{
    private const string SourceRead = PlatformCapabilities.CaptureLibraryReadV1;
    private const string SourceManage = PlatformCapabilities.CaptureLibraryManageV1;

    // Inventory is read from verified installation metadata. No candidate worker has to run.
    internal static BridgeSourceRecipient? DescribeRecipient(ConfiguredWidget widget, ConsentDocument consent)
    {
        if (widget.ContentLeaseFactory is null || !widget.PublisherId.StartsWith("signed.", StringComparison.Ordinal) ||
            widget.PackageContentDigest.Length != 64 ||
            !widget.DeclaredCapabilities.Contains(SourceRead) || !widget.DeclaredCapabilities.Contains(SourceManage)) return null;
        var identity = new BrokerWidgetIdentity(widget.PackageId, widget.PublisherId, widget.InstanceId);
        ConsentDecision? State(string capability) => consent.Entries.FirstOrDefault(entry =>
            entry.PackageId == identity.PackageId && entry.PublisherId == identity.PublisherId && entry.CapabilityId == capability)?.Decision;
        var read = State(SourceRead);
        var manage = State(SourceManage);
        return new(widget.Id, widget.Name, identity, widget.PackageContentDigest, read is null, manage is null,
            read == ConsentDecision.Deny || manage == ConsentDecision.Deny);
    }

    private async Task<BridgeSourceRecipient[]> SourceRecipientsAsync(CancellationToken token)
    {
        if (_consentStore is null) return [];
        var consent = await _consentStore.LoadAsync(token).ConfigureAwait(false);
        var (catalog, _) = _registry.CatalogSnapshot();
        return catalog.Widgets.Select(item => DescribeRecipient(catalog.GetConfigured(item.Id), consent))
            .OfType<BridgeSourceRecipient>().ToArray();
    }

    private async Task<bool> SourceDecisionAllowedAsync(BrokerWidgetIdentity caller, BridgeSourceRecipient? selected, CancellationToken token)
    {
        if (_consentStore is null || !await CaptureAllowedAsync(caller, token, SourceManage).ConfigureAwait(false) ||
            !await CaptureAllowedAsync(caller, token, SourceRead).ConfigureAwait(false)) return false;
        if (selected is null) return true;
        if (selected.Denied) return false;
        var consent = await _consentStore.LoadAsync(token).ConfigureAwait(false);
        var (catalog, _) = _registry.CatalogSnapshot();
        if (!catalog.Widgets.Any(w => w.Id == selected.WidgetId)) return false;
        var widget = catalog.GetConfigured(selected.WidgetId);
        if (DescribeRecipient(widget, consent) != selected) return false;
        if (selected.NeedsRead || selected.NeedsManage)
        {
            var approved = new List<string>();
            if (selected.NeedsRead) approved.Add(SourceRead);
            if (selected.NeedsManage) approved.Add(SourceManage);
            consent = await _consentStore.GrantReviewedMissingAsync(selected.Identity, approved, token).ConfigureAwait(false);
        }
        var (fresh, _) = _registry.CatalogSnapshot();
        return fresh.Widgets.Any(w => w.Id == selected.WidgetId) &&
            DescribeRecipient(fresh.GetConfigured(selected.WidgetId), consent) ==
                (selected with { NeedsRead = false, NeedsManage = false });
    }
}
