using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetCatalog;

public sealed partial class WidgetCatalog
{
    private static WidgetPackageException WrongKey() => new("widget_signer_changed",
        "This update uses a different signing key. Keep the current version and get the update from the original publisher.");

    private static bool IsOfficialId(string id) =>
        id == "widgetrail" || id.StartsWith("widgetrail.", StringComparison.Ordinal);

    private void CheckDistribution(string id, string? signer)
    {
        if (_options.ReleaseFingerprint != null && signer == null)
            throw new WidgetPackageException("unsigned_widget",
                "This version of WidgetRail requires signed widgets. Get a signed package from the publisher.");
        if (signer != null && IsOfficialId(id) && signer != _options.ReleaseFingerprint)
            throw new WidgetPackageException("official_signer_required",
                "This package ID needs a trusted WidgetRail release key.");
    }

    private void CheckInstalledSigner(CatalogState state, InstalledWidgetVersion version)
    {
        CheckDistribution(version.Id, version.SignerFingerprint);
        if (state.SignerPins?.GetValueOrDefault(version.Id) != version.SignerFingerprint)
            throw WrongKey();
    }

    private static WidgetPackageException RetiredKey() => new("retired_signer",
        "This release key is no longer authorized. Get the latest signed package from the original publisher.");

    private static void CheckNextKey(CatalogState state, string id, SigningIdentity? next)
    {
        if (state.SigningHeads?.GetValueOrDefault(id) is not { } head) return;
        var current = head.Current;
        if (next == current) return;
        if (next == null || next.Root != current.Root || next.Generation <= current.Generation ||
            next.Floor < current.Floor || next.Leaf == current.Leaf)
            throw RetiredKey();
    }

    // Rollback can select an exact previously accepted build from a planned
    // rotation. It cannot authorize any further publication under that key.
    private static void CheckSelection(CatalogState state, InstalledWidgetVersion selected)
    {
        if (state.SigningHeads?.GetValueOrDefault(selected.Id) is not { } head)
        {
            if (selected.SigningGeneration != 0) throw RetiredKey();
            return;
        }
        if (selected.Signing == head.Current) return;
        if (selected.SigningGeneration < head.Current.Floor ||
            selected.SigningGeneration >= head.Current.Generation ||
            head.RetainedDigest != selected.ContentDigest) throw RetiredKey();
    }

    private static CatalogState AdvanceKey(CatalogState state, InstalledWidgetVersion incoming,
        InstalledWidgetVersion? previous)
    {
        CheckNextKey(state, incoming.Id, incoming.Signing);
        if (incoming.Signing is not { Generation: > 0 } next) return state;
        var heads = new Dictionary<string, SigningHead>(state.SigningHeads ?? [], StringComparer.Ordinal);
        if (heads.GetValueOrDefault(incoming.Id)?.Current == next) return state;
        string? retained = previous != null && previous.SigningGeneration >= next.Floor
            ? previous.ContentDigest : null;
        heads[incoming.Id] = new(next, retained);
        return state with { SigningHeads = heads };
    }

    internal static string? SigningChangeNotice(InstalledWidgetVersion? previous, WidgetPackageInspection next)
    {
        if (previous == null || next.Signing is not { } key || key.Generation <= previous.SigningGeneration)
            return null;
        return key.Floor > previous.SigningGeneration
            ? "The publisher replaced a retired key. You cannot roll back to the current version after updating."
            : "The publisher authorized a new release key under the same identity.";
    }

    // Before showing any approval prompt, check against the reviewed owner.
    // All writes repeat these checks under the catalogue lock.
    internal static void CheckReviewedSigner(InstalledWidgetVersion? installed, WidgetPackageInspection incoming)
    {
        if (installed == null || installed.SignerFingerprint == incoming.SignerFingerprint) return;
        if (installed.SignerFingerprint != null) throw WrongKey();
        throw new WidgetPackageException("widget_owner_changed",
            "The unsigned widget cannot be upgraded in place. Install the signed widget as a fresh copy.");
    }

    internal async Task<bool> NeedsSignerApprovalAsync(WidgetPackageInspection incoming, CancellationToken token)
    {
        CheckDistribution(incoming.Id, incoming.SignerFingerprint);
        var state = await _stateStore.LoadAsync(token).ConfigureAwait(false);
        CheckNextKey(state, incoming.Id, incoming.Signing);
        var pinned = state.SignerPins?.GetValueOrDefault(incoming.Id);
        if (pinned != null && pinned != incoming.SignerFingerprint) throw WrongKey();
        return pinned == null && incoming.SignerFingerprint != null && !IsOfficialId(incoming.Id);
    }

    private void CheckIncomingSigner(CatalogState state, WidgetPackageInspection inspection,
        IReadOnlyList<InstalledWidgetVersion> existing, string? approved)
    {
        string? incoming = inspection.SignerFingerprint;
        CheckDistribution(inspection.Id, incoming);
        CheckNextKey(state, inspection.Id, inspection.Signing);
        var pinned = state.SignerPins?.GetValueOrDefault(inspection.Id);
        if (approved != null && !string.Equals(incoming, approved, StringComparison.OrdinalIgnoreCase))
            throw WrongKey();
        if (pinned != null && pinned != incoming) throw WrongKey();
        foreach (var version in existing)
        {
            CheckInstalledSigner(state, version);
            CheckReviewedSigner(version, inspection);
            if (incoming != null && (inspection.Manifest.Publisher != version.Manifest.Publisher ||
                WidgetManifestTrust.Resolve(inspection.Manifest) != WidgetManifestTrust.Resolve(version.Manifest)))
                throw new WidgetPackageException("update_trust_changed", "The publisher or execution trust changed.");
        }
        if (incoming == null || pinned != null) return;
        if (IsOfficialId(inspection.Id)) return; // Checked against the embedded release key above.
        if (approved == null)
            throw new WidgetPackageException("widget_signer_approval_required",
                $"Confirm the original publisher's SHA-256 key fingerprint before installing {inspection.Id}. Presented key: {incoming}");
    }

    private async Task PrepareInstallAsync(InstalledWidgetVersion version, CancellationToken token)
    {
        await PrepareRetentionAsync(version, token).ConfigureAwait(false);
        if (version.SignerFingerprint is not { } signer) return;
        // Record trust before the atomic package move. Interrupted publication
        // may leave an approved pin, never an executable unpinned installation.
        await _stateStore.MutateAsync(state =>
        {
            if (state.SignerPins?.GetValueOrDefault(version.Id) is { } pinned && pinned != signer) throw WrongKey();
            var pins = new Dictionary<string, string>(state.SignerPins ?? [], StringComparer.Ordinal)
                { [version.Id] = signer };
            return AdvanceKey(state with { SignerPins = pins }, version, null);
        }, token).ConfigureAwait(false);
    }
}
