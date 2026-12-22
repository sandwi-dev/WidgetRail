using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

public sealed partial class CaptureLibraryStore
{
    internal Func<IReadOnlyList<(BrokerWidgetIdentity Identity, string Name)>>? CaptureManagers { get; init; }

    public async Task<CaptureLibraryFolders> FoldersAsync(CaptureLibraryFoldersRequest request, CancellationToken token)
    {
        DemandQuery(request.Query, request.Revision);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var ownership = Own();
            var revision = DemandRevision(request.Revision);
            LoadSources(reload: request.IncludeInventory);
            var (where, parameters) = QueryWhere(request.Query with { SourceId = null });
            using var command = Command("SELECT coalesce(json_extract(data,'$.Item.SourceId'),'') AS source,count(*) FROM captures " +
                where + " GROUP BY source", parameters);
            using var reader = command.ExecuteReader();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            while (reader.Read()) { token.ThrowIfCancellationRequested(); counts.Add(reader.GetString(0), reader.GetInt32(1)); }
            reader.Close();
            var sources = sourceGrants.Values.Where(SourceEnabled).OrderBy(s => s.Label, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id, StringComparer.Ordinal).ToArray();
            var labels = sources.ToDictionary(s => s.Id, s => FolderLabel(s, sources), StringComparer.Ordinal);
            var items = new List<CaptureLibraryFolder> { new("", "WidgetRail captures", counts.GetValueOrDefault("")) };
            var totals = new Dictionary<string, (int Unavailable, int Hidden)>(StringComparer.Ordinal);
            bool inventory = request.IncludeInventory;
            if (inventory && request.Query != new CaptureLibraryQuery()) throw Error("invalid_payload");
            var managers = inventory ? CaptureManagers?.Invoke() : null;
            if (inventory)
            {
                DemandHiddenState();
                using var totalsCommand = Command("""
                    SELECT json_extract(data,'$.Item.SourceId') AS source,
                        SUM(CASE WHEN available=0 AND h.id IS NULL THEN 1 ELSE 0 END), count(h.id)
                    FROM captures AS c LEFT JOIN userstate.hidden AS h ON h.id=c.id
                    WHERE json_extract(data,'$.Item.SourceId') IS NOT NULL GROUP BY source
                    """);
                using var group = totalsCommand.ExecuteReader();
                while (group.Read()) totals[group.GetString(0)] = (group.GetInt32(1), group.GetInt32(2));
            }
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                var label = labels[source.Id];
                // Even identical leaf/parent names remain distinct without disclosing an absolute provider path.
                if (labels.Values.Count(value => value.Equals(label, StringComparison.OrdinalIgnoreCase)) > 1)
                    label += " · " + source.Id[..8];
                var manager = managers?.FirstOrDefault(candidate => HasSourceAccess(source, candidate.Identity));
                var owner = manager?.Identity ?? source.Manager ?? source.Owner;
                var (unavailable, hidden) = totals.GetValueOrDefault(source.Id);
                items.Add(new(source.Id, label, counts.GetValueOrDefault(source.Id))
                {
                    Summary = inventory ? new(owner.PackageId, owner.PublisherId.StartsWith("unsigned.", StringComparison.Ordinal),
                        Directory.Exists(source.Directory), unavailable, hidden) { ManagerName = manager?.Name } : null
                });
            }
            return new(items.ToArray(), revision);
        }
        finally { gate.Release(); }
    }

    private static string FolderLabel(SourceGrant source, SourceGrant[] sources)
    {
        var label = source.Label;
        if (label == "Capture folder")
        {
            var name = Path.GetFileName(source.Directory);
            if (CaptureLibrarySourceLimits.ValidLabel(name)) label = name;
        }
        if (sources.Count(s => s.Label.Equals(source.Label, StringComparison.OrdinalIgnoreCase)) < 2) return label;
        if (source.Label == "Capture folder") return label;
        // Expose only a short display qualifier; source-management paths stay owner scoped.
        var leaf = Path.GetFileName(source.Directory);
        var parent = Path.GetFileName(Path.GetDirectoryName(source.Directory));
        var qualifier = string.IsNullOrEmpty(parent) ? leaf : parent + "/" + leaf;
        if (qualifier.Length > 96) qualifier = "…" + qualifier[^95..];
        return label + " · " + qualifier;
    }
}
