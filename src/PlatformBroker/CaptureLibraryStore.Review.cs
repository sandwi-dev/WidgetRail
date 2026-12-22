using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

public sealed partial class CaptureLibraryStore
{
    private const int ReviewBatch = 64;

    // Only the trusted host sees paths. No catalog or library lock is held while a person reviews.
    internal async Task<CaptureSourceReviewResult> ReviewSourceAsync(BrokerWidgetIdentity caller,
        CaptureSourceReviewRequest request, CancellationToken token)
    {
        caller.Validate();
        DemandId(request.SourceId);
        if (request.Action is not ("repair" or "disconnect" or "cleanup")) throw Error("invalid_payload");
        SourceGrant original;
        (ulong, ulong, ulong)? directory = null;
        var missing = new Dictionary<string, CaptureLibraryMutationReference>(StringComparer.Ordinal);
        var rows = new List<HostMissingCapture>();
        int count, skipped = 0;
        bool more = false;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own();
            original = ReadSource(request.SourceId, reload: true);
            if (!SourceEnabled(original)) throw Error("capture_library_source_unavailable");
            if (request.Action != "disconnect")
            {
                PlainPath(original.Directory);
                if (!Directory.Exists(original.Directory)) throw Error("capture_library_source_unavailable");
                directory = CapturePinnedFile.DirectoryIdentity(original.Directory);
            }
            using var total = Command("SELECT count(*) FROM captures WHERE json_extract(data,'$.Item.SourceId')=$id", ("$id", original.Id));
            count = Convert.ToInt32(total.ExecuteScalar());
            if (request.Action == "cleanup")
            {
                DemandHiddenState();
                for (int offset = 0; !more; offset += ReviewBatch)
                {
                    var batch = IndexRows("WHERE available=0 AND json_extract(data,'$.Item.SourceId')=$id " +
                        "AND NOT EXISTS (SELECT 1 FROM userstate.hidden h WHERE h.id=captures.id) ORDER BY id LIMIT 64 OFFSET $offset",
                        ("$id", original.Id), ("$offset", offset));
                    foreach (var saved in batch)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!CanForget(saved, original.Id)) { skipped++; continue; }
                        if (rows.Count == ReviewBatch) { more = true; break; }
                        var item = saved.Item;
                        missing.Add(item.Id, new(item.Id, item.Revision, item.MetadataRevision));
                        rows.Add(new(item.Id, saved.RelativePath ?? item.Id));
                    }
                    if (batch.Length < ReviewBatch) break;
                }
            }
        }
        finally { gate.Release(); }

        var review = new HostSourceReview(request.Action, original.Directory, (original.Manager ?? original.Owner).PackageId,
            count, rows, skipped, more);
        var approval = await CaptureLibrarySourceRequests.ReviewAsync(caller, review, token).ConfigureAwait(false);
        if (approval is null) return new(false);
        var selected = approval.Selected.Distinct(StringComparer.Ordinal).ToArray();
        if (selected.Any(id => !missing.ContainsKey(id)) ||
            (request.Action == "repair") != (approval.Recipient is not null)) throw Error("invalid_payload");
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own();
            var current = ReadSource(original.Id, reload: true);
            if (current != original || !SourceEnabled(original)) throw Error("capture_library_source_unavailable");
            if (directory is not null)
            {
                PlainPath(original.Directory);
                if (directory != CapturePinnedFile.DirectoryIdentity(original.Directory))
                    throw Error("capture_library_source_unavailable");
            }
            if (!await approval.StillAllowed(token).ConfigureAwait(false)) throw Error("permission_denied");
            token.ThrowIfCancellationRequested();
            if (approval.Recipient is { } recipient)
            {
                recipient.Validate();
                if (!recipient.PublisherId.StartsWith("signed.", StringComparison.Ordinal)) throw Error("permission_denied");
                WriteSource(original with { Manager = recipient });
                NotifyChanged();
                return new(true);
            }
            if (request.Action == "disconnect")
            {
                DisconnectSource(original, token);
                return new(true);
            }

            DemandHiddenState();
            int removed = 0, failed = 0;
            foreach (var id in selected)
            {
                token.ThrowIfCancellationRequested();
                if (!await approval.StillAllowed(token).ConfigureAwait(false)) throw Error("permission_denied");
                try
                {
                    RefreshEntry(id, forceMetadata: true);
                    var saved = IndexRows("WHERE id=$id", ("$id", id)).SingleOrDefault();
                    if (saved is null || !CanForget(saved, original.Id) ||
                        directory != CapturePinnedFile.DirectoryIdentity(original.Directory)) { skipped++; continue; }
                    ForgetMissing(saved, missing[id], token);
                    removed++;
                }
                catch (BrokerException error) when (error.Code == "capture_library_metadata_conflict") { skipped++; }
                catch (Exception error) when (error is BrokerException or UnauthorizedAccessException or IOException) { failed++; }
            }
            return new(true, removed, skipped, failed);
        }
        finally { gate.Release(); }
    }

    private bool CanForget(Saved saved, string sourceId)
    {
        if (!saved.MetadataValid || saved.Item.Available || saved.Item.SourceId != sourceId || HiddenRecord(saved.Item.Id).Exists)
            return false;
        try { DemandMissingFile(saved); return true; }
        catch (Exception error) when (error is BrokerException or UnauthorizedAccessException or IOException) { return false; }
    }
}
