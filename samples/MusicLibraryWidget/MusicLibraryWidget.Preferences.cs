using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private string? preferencesPage;
    private bool playlistScope;
    private bool confirmClear, confirmAudio;
    private int? pendingOfflineLimit;

    private static string LimitLabel(int mib) => mib switch
    {
        0 => "Off",
        >= 1024 when mib % 1024 == 0 => $"{mib / 1024} GiB",
        _ => $"{mib} MiB"
    };

    private void PreferencesAction(string id)
    {
        if (!settingsOpen || !writable) return;
        var p = library.Preferences;
        var before = p;
        bool audioCleared = false;
        var pending = pendingOfflineLimit;
        pendingOfflineLimit = null;
        confirmClear = id == "cache.confirm" && confirmClear;
        confirmAudio = id == "audio.confirm" && confirmAudio;
        if (id is "prefs.storage" or "prefs.details")
        {
            preferencesPage = id;
            playlistScope = SelectedList != null && navigation.Value.Route == Page.List;
            return;
        }
        if (preferencesPage == "prefs.storage")
        {
            switch (id)
            {
                case "audio.clear": confirmAudio = true; return;
                case "audio.confirm" when confirmAudio:
                    confirmAudio=false;
                    audioCleared=true;
                    Audio.Configure(p.OfflineMiB,clear:true);
                    if (!Audio.CleanupPending) ConfirmSetting("Offline cache cleared", "Library entries and original files are unchanged.");
                    break;
                case "cache.links":
                    p = p with { ReuseLinks = !p.ReuseLinks };
                    if (torBox is TorBoxProvider tor) tor.ConfigureLinks(p.ReuseLinks);
                    break;
                case "cache.clear":
                    Eclipse.ClearResponses();
                    Shelves.Configure(p.MemoryMiB,clear:true);
                    if (torBox is TorBoxProvider provider) provider.ConfigureLinks(p.ReuseLinks);
                    ConfirmSetting("Cache cleared", "Saved shelves, temporary responses and playback links removed.");
                    break;
                case "cache.art": confirmClear = true; return;
                case "cache.confirm" when confirmClear:
                    confirmClear = false;
                    PauseMetadata();
                    Operations.Cancel("cover.lookup");
                    artwork.Configure(p.ArtworkMiB,clear:true);
                    playbackCover = null;
                    editions.Clear();
                    covers.Clear();
                    direct.Clear();
                    releaseImages.Clear();
                    if (artwork.Bytes == 0) ConfirmSetting("Artwork cleared", "Saved covers removed.");
                    else setupMessage = "Some covers are still in use.";
                    break;
                default:
                    var accepted = pending is int choice && id == "audio.reduce." + choice;
                    var quota = accepted ? pending!.Value :
                        id.StartsWith("audio.", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out var value) ? value : -1;
                    if (quota != p.OfflineMiB && LibraryPreferences.OfflineLimits.Contains(quota))
                    {
                        if (!accepted && quota < p.OfflineMiB && Audio.Bytes > OfflineAudio.LimitBytes(quota))
                        {
                            pendingOfflineLimit = quota;
                            return;
                        }
                        p = p with { OfflineMiB = quota };
                        Audio.Configure(quota);
                    }
                    if (id.StartsWith("memory.") && int.TryParse(id.AsSpan(7),out var size) && size is 0 or 1 or 4 or 8)
                    {
                        p = p with { MemoryMiB = size };
                        Eclipse.SetMemoryBudget(size * 1048576);
                        Shelves.Configure(size);
                    }
                    if (id.StartsWith("disk.") && int.TryParse(id.AsSpan(5),out var disk) && disk is 0 or 32 or 128 or 512)
                    {
                        PauseMetadata();
                        p = p with { ArtworkMiB = disk };
                        artwork.Configure(disk);
                    }
                    break;
            }
        }
        else if (preferencesPage == "prefs.details")
        {
            switch (id)
            {
                case "enrich.scope": playlistScope = !playlistScope; return;
                case "enrich.auto": p = p with { AfterImport = !p.AfterImport }; break;
                case "enrich.pause": PauseMetadata(); return;
                case "enrich.cancel": PauseMetadata(true); return;
                case "enrich.resume" when library.Job is { Paused:true }: RunMetadata(); Save(); return;
                case "enrich.missing" or "enrich.all" or "enrich.artwork":
                    if (playlistScope && SelectedList == null) return;
                    BeginMetadata(id switch { "enrich.all" => MetadataMode.All, "enrich.artwork" => MetadataMode.Artwork,
                        _ => MetadataMode.Missing }, playlistScope ? SelectedList!.Entries : library.Saved.Select(s=>s.Id));
                    return;
                default:
                    var keys = MetadataOrder().ToList();
                    var index = keys.FindIndex(k=>id == "enrich.toggle."+k || id == "enrich.up."+k);
                    if (index < 0 || library.Job != null) return;
                    var key = keys[index];
                    if (id == "enrich.toggle."+key)
                        p = p with { Disabled = keys.Where(k => k == key ? p.Enabled(k) : !p.Enabled(k)).ToArray() };
                    else if (index > 0)
                    {
                        (keys[index-1],keys[index]) = (keys[index],keys[index-1]);
                        p = p with { Priority = keys.ToArray() };
                    }
                    coverDemand = null;
                    Operations.Cancel("cover.lookup");
                    break;
            }
        }
        if (p != before) { library.Preferences = p; Save(); }
        if (p.OfflineMiB < before.OfflineMiB || audioCleared)
        {
            CancelOfflineCopies();
            CancelUpcoming();
            // Clearing the cache must not immediately refill it.
            if (audioCleared) suppressAheadRevision = revision;
            else { suppressAheadRevision = -1; ScheduleNext(); }
        }
    }

    private string PreferencesFields(List<WidgetElement> fields)
    {
        var p = library.Preferences;
        void Line(string text,string id) => fields.Add(UI.Text(text,id).Classes("dialog-copy"));
        void Button(string text,string id,bool primary=false) => fields.Add(UI.Button(text,id,id).Classes(primary?"primary":"secondary"));
        if (preferencesPage == "prefs.storage")
        {
            WidgetElement Size(string label,string id,int value,int[] values) => UI.Select(label,
                values.Select(n => new SelectOption(id+"."+n,LimitLabel(n),id+"."+n,n==value)).ToArray(),id);
            var used = Audio.Bytes;
            var storage = used >= 1073741824L ? $"{used / 1073741824d:N1} GiB" : $"{used / 1048576d:N1} MiB";
            var limit = p.OfflineMiB > 0 ? " of " + LimitLabel(p.OfflineMiB) : "";
            Line($"Offline music · {storage}{limit} used","audio.size");
            fields.Add(Size("Keep played songs offline","audio",p.OfflineMiB,LibraryPreferences.OfflineLimits));
            if (pendingOfflineLimit is int requested)
            {
                Line(requested == 0 ? "Turning this off removes all offline copies. Your library stays intact." :
                    $"Reducing storage to {LimitLabel(requested)} removes the least recently played copies first.", "audio.warning");
                fields.Add(UI.Row("audio.choice",
                    UI.Button("Cancel","audio.keep","audio.keep").Classes("secondary","stretch"),
                    UI.Button(requested == 0 ? "Turn off and clear" : "Reduce limit", "audio.reduce."+requested,
                        "audio.reduce").Classes("secondary","stretch")).Classes("filters"));
            }
            Line("Save only music you have permission to keep. Playback starts immediately. Files over 96 MiB stream only. When full, the cache removes the least recently played copies first.","audio.help");
            if (Audio.CleanupPending)
                Line("Some offline files couldn’t be removed. Stop playback and try again.", "audio.pending");
            if (confirmAudio)
                fields.Add(UI.Row("audio.choice",UI.Button("Keep music","audio.keep","audio.keep").Classes("secondary","stretch"),
                    UI.Button("Clear offline music","audio.confirm","audio.confirm").Classes("secondary","stretch")).Classes("filters"));
            else if (pendingOfflineLimit == null && used > 0) Button("Clear offline music","audio.clear");
            Line($"Browsing · {Eclipse.CachedBytes / 1048576d:N2} MiB in memory · {Shelves.Bytes / 1048576d:N2} MiB on disk","cache.size");
            fields.Add(Size("Browsing cache","memory",p.MemoryMiB,[0,1,4,8]));
            Line("This limit applies separately to temporary responses in memory and saved shelves on disk. Off clears both. Music and album covers stay saved.","cache.hint");
            if (torBox is TorBoxProvider tor)
                fields.Add(UI.Switch($"Reuse TorBox links ({tor.LinkCount} saved for up to 15 minutes)",p.ReuseLinks,"cache.links","cache.links"));
            Button("Clear temporary cache","cache.clear");
            Line($"Saved covers · {artwork.Bytes / 1048576d:N2} MiB on disk","cache.artsize");
            fields.Add(Size("Artwork storage","disk",p.ArtworkMiB,[0,32,128,512]));
            Line("A smaller limit removes older covers. Clearing saved artwork makes those covers unavailable offline. Your music and saved details stay intact.","cache.help");
            if (confirmClear)
                fields.Add(UI.Row("cache.choice",UI.Button("Keep covers","cache.keep","cache.keep").Classes("secondary","stretch"),
                    UI.Button("Clear saved artwork","cache.confirm","cache.confirm").Classes("secondary","stretch")).Classes("filters"));
            else Button("Clear saved artwork","cache.art");
        }
        else
        {
            if (library.Job is { } job)
            {
                Line((job.Paused ? "Paused · " : "Checking · ") + job.Report,"enrich.progress");
                Button(job.Paused?"Resume":"Pause",job.Paused?"enrich.resume":"enrich.pause",true);
                Button("Cancel refresh","enrich.cancel");
            }
            else
            {
                if (metadataReport != null) Line(metadataReport,"enrich.report");
                if (navigation.Value.Route == Page.List && SelectedList != null)
                    fields.Add(UI.Switch("Only this playlist",playlistScope,"enrich.scope","enrich.scope"));
                Line(playlistScope ? SelectedList?.Name ?? "Playlist unavailable" : "Entire library","enrich.target");
                if (MetadataOrder().Any(p.Enabled))
                {
                    Button("Fill missing details","enrich.missing",true);
                    Button("Refresh all metadata","enrich.all");
                }
                else Line("Enable a source below to check for missing details.", "enrich.none");
                if (CoverProviders().Length > 0 && p.ArtworkMiB > 0)
                    Button("Refresh artwork","enrich.artwork");
                else Line(p.ArtworkMiB == 0 ? "Turn on artwork storage to save covers." :
                    "Enable an add-on with search to retrieve covers.", "enrich.noart");
            }
            fields.Add(UI.Switch("Fill missing details after import",p.AfterImport,"enrich.auto","enrich.auto"));
            Line("Enabled sources receive song or album details when needed. Local tags and embedded covers come first. Playback order stays separate.","enrich.help");
            int index = 0;
            foreach (var key in MetadataOrder())
            {
                var name = key == "musicbrainz" ? "MusicBrainz" : ShortName(providers.Single(a=>a.Key==key).Name);
                var toggle = "enrich.toggle." + key;
                var up = "enrich.up." + key;
                var enabled = UI.Switch($"{++index}. {name}",p.Enabled(key),toggle,toggle).Disabled(library.Job!=null).Classes("stretch");
                fields.Add(index == 1 ? enabled : UI.Row("enrich.row."+key, enabled,
                    UI.Button("Move up",up,up).Disabled(library.Job!=null).Classes("secondary")).Classes("filters"));
            }
        }
        return preferencesPage == "prefs.storage" ? "audio" : library.Job == null ?
            MetadataOrder().Any(p.Enabled) ? "enrich.missing" : "enrich.auto" :
            library.Job.Paused ? "enrich.resume" : "enrich.pause";
    }
}
