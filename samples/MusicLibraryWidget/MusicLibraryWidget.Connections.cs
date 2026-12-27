using System.Globalization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    internal EclipseMusic Eclipse { get; init; } = new();
    internal Func<string, CancellationToken, ValueTask<MediaPlayerSource>>? PrepareStream { get; init; }
    private readonly MusicSourceStore connections;
    private MusicAddon[] providers = MusicAddon.Defaults(false);
    private MusicAddon? inspecting;
    private string? configuring, setupMessage;
    private bool locked;
    private bool HasPlayers => providers.Any(p => p.Plays);
    private bool CanSearchPlaybackSources => providers.Any(p => p.Plays && p.Supports("search"));

    private MusicAddon[]? ReadSources()
    {
        try { return connections.Load(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static IEnumerable<string> RemovedAudioSources(Library saved, HashSet<string> installed)
    {
        // Stored playback links and metadata still identify the old installation
        // if the process exited between saving the registry and clearing its cache.
        foreach (var song in saved.Songs.Values)
        {
            if (song.Link is { } link && !installed.Contains(link.Installation)) yield return link.Installation;
            if (song.Details?.Match is { } match && !installed.Contains(match.Installation)) yield return match.Installation;
            if (song.Details is { } details && Guid.TryParseExact(details.Provider, "N", out _) &&
                !installed.Contains(details.Provider)) yield return details.Provider;
        }
    }

    private bool CommitSources(MusicAddon[] next, bool shelvesOnly = false, bool preservePlayback = false)
    {
        if (locked) return false;
        try { connections.Save(next); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            setupMessage = "Couldn’t save sources. Check disk space and try again.";
            return false;
        }
        var previous = providers;
        // Before the first playback reorder, metadata may still be using the
        // installation order. Keep that independent order, even across a restart.
        if (writable && !shelvesOnly && previous.Length == next.Length &&
            !previous.Select(p => p.Key).SequenceEqual(next.Select(p => p.Key)))
            library.Preferences = library.Preferences with { Priority = MetadataOrder(includeDisabled:true).ToArray() };
        providers = next;
        mixIds = null;
        // ShelfAction refreshes once after saving. On Discover only the toggle
        // labels change. Home has its own presentation order and page.
        if (shelvesOnly)
        {
            if (shelfRoute == Page.Home)
            {
                SuspendShelfRequests();
                shelfStart = 0;
            }
            return true;
        }
        if (!preservePlayback)
        {
            CancelUpcoming();
            CancelOfflineCopies();
        }
        PauseMetadata();
        foreach (var old in previous.Where(p=>!p.Native && !next.Any(n=>n.Enabled && n.Key==p.Key &&
            n.BaseUrl==p.BaseUrl && n.Options.SequenceEqual(p.Options))))
            Shelves.Configure(library.Preferences.MemoryMiB,remove:old.Key);
        var installed = InstalledSources(next);
        foreach (var removed in previous.Where(p => !p.Native && !installed.Contains(p.Key)))
        {
            artwork.Configure(library.Preferences.ArtworkMiB, removeScope:removed.Key);
            Audio.Configure(library.Preferences.OfflineMiB, removeScope:OfflineAudio.Scope(removed, null));
        }
        // A removed or disabled edition owner may have a second, usable cover.
        // Reordering sources alone does not need a pass through every song.
        if (previous.Any(p => !p.Native && !next.Any(n => n.Key == p.Key && n.Enabled == p.Enabled)))
            RestoreMetadata(installed);
        library.Streaming = next.Single(a => a.Key == "archive").Enabled;
        if (!SearchSources().Any(s => s.Key == searchSource)) searchSource = "Library";
        ResetOnline(preservePlayback);
        if (pendingFile != null && !preservePlayback || loaded != null && !next.Any(p => p.Enabled && p.Key == loaded.File.SourceKey))
        {
            Stop();
            message = "Sources changed. Choose Play to use the new order.";
        }
        Save();
        Refresh();
        return true;
    }

    private void Inspect(string link)
    {
        inspecting = null;
        setupMessage = null;
        Operations.RunLatest("connect", async operation =>
        {
            try
            {
                var addon = await Eclipse.InspectAsync(link, operation.CancellationToken).ConfigureAwait(false);
                using (EnterState())
                {
                    if (!operation.IsCurrent || !settingsOpen) return;
                    if (providers.Any(p => p.BaseUrl == addon.BaseUrl)) setupMessage = "That source is already connected.";
                    else inspecting = addon;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                using (EnterState()) if (operation.IsCurrent)
                    setupMessage = "Couldn’t read an Eclipse music source. Check the private HTTPS install link and its music features.";
            }
        });
    }

    private MusicAddon? pendingRemoval;

    private void UpdatePlaybackSettings(Func<LibraryPreferences, LibraryPreferences> change)
    {
        using var state = EnterState();
        if (!IsActive || !initialized || !CheckAccount() || !settingsOpen || locked || !writable ||
            pendingRemoval != null || pendingUnlink != null || preferencesPage != null ||
            inspecting != null || configuring != null) return;
        setupMessage = null;
        var previous = library.Preferences;
        var next = change(previous);
        library.Preferences = next;
        if (next.VisualizeAudio != previous.VisualizeAudio) PublishIcon();
        if (next.PrepareNext != previous.PrepareNext) ScheduleNext();
        Save();
        Invalidate();
    }

    private void SetupAction(string id, string? value)
    {
        setupMessage = null;
        if (pendingRemoval is { } removing)
        {
            if (id == "settings.back") { pendingRemoval = null; return; }
            if (id == "remove.confirm." + removing.Key && settingsOpen && !locked && !removing.Native &&
                configuring == removing.Key && providers.Any(p => ReferenceEquals(p, removing)))
            {
                if (CommitSources(providers.Where(p => p.Key != removing.Key).ToArray()))
                {
                    pendingRemoval = null;
                    configuring = null;
                    ConfirmSetting("Source removed", removing.Name);
                }
                return;
            }
            if (id is not ("settings.close" or "settings")) return;
            pendingRemoval = null;
        }
        if (id is "settings.close" or "settings.back" or "settings")
        {
            notice.Clear();
            settingsNotice.Clear();
            Operations.Cancel("connect");
            settingsOpen = id == "settings" || id == "settings.back" && (inspecting != null || configuring != null || preferencesPage != null);
            preferencesPage = null;
            confirmClear = confirmAudio = false;
            pendingOfflineLimit = null;
            inspecting = null;
            configuring = null;
        }
        else if (!locked && (preferencesPage != null || id is "prefs.storage" or "prefs.details"))
            PreferencesAction(id);
        else if (!locked && settingsOpen)
        {
            if (id.StartsWith("source.wait.",StringComparison.Ordinal) && writable && inspecting == null && configuring == null &&
                int.TryParse(id.AsSpan(12),out int seconds) && LibraryPreferences.SourceLimits.Contains(seconds))
            {
                library.Preferences = library.Preferences with { SourceSeconds = seconds };
                Save();
            }
            else if (id == "connect" && !string.IsNullOrEmpty(value) && providers.Length < 11) Inspect(value);
            else if (inspecting != null && id == "approve." + inspecting.Key && providers.Length < 11)
            {
                if (CommitSources([.. providers, inspecting]))
                {
                    inspecting = null;
                    ConfirmSetting("Source connected", "Play a song to try it.");
                }
            }
            else if (providers.FirstOrDefault(a => id == "configure." + a.Key) is { } selected) configuring = selected.Key;
            else
            {
                var index = Array.FindIndex(providers, p => p.Key == configuring);
                if (id == "streaming") index = Array.FindIndex(providers, p => p.Key == "archive");
                if (index < 0) return;
                var current = providers[index];
                var next = providers.ToArray();
                if (id == "toggle." + current.Key || id == "streaming")
                    next[index] = current with { Enabled = !current.Enabled };
                else if (id == "raise." + current.Key && index > 0)
                    (next[index - 1], next[index]) = (next[index], next[index - 1]);
                else if (id == "lower." + current.Key && index < next.Length - 1)
                    (next[index + 1], next[index]) = (next[index], next[index + 1]);
                else if (id == "remove." + current.Key && !current.Native)
                {
                    pendingRemoval = current;
                    return;
                }
                else
                {
                    var options = current.Options.ToArray();
                    bool changed = false;
                    for (int i = 0; i < options.Length; ++i)
                    {
                        var option = options[i];
                        foreach (var mobile in option.Cellular == null ? new[] { false } : new[] { false, true })
                        {
                            var field = OptionId(current, i, mobile);
                            string? input = null;
                            if (option.Type == "toggle" && id == field)
                                input = (mobile ? option.Cellular : option.Value) == "true" ? "false" : "true";
                            if (option.Type == "select")
                                for (int j = 0; j < option.Values.Length; j++) if (id == field + "." + j) input = option.Values[j];
                            if (option.Type is "number" or "text" && id == field && value != null &&
                                value.Length <= option.Limit && !value.Any(char.IsControl))
                            {
                                if (option.Type == "number" && (!decimal.TryParse(value, NumberStyles.AllowLeadingSign |
                                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ||
                                    number < option.Min || number > option.Max ||
                                    option.Step is > 0 && number % option.Step != (option.Min ?? 0) % option.Step))
                                { setupMessage = "Enter a number in the supported range."; return; }
                                input = value;
                            }
                            if (input == null || input == (mobile ? option.Cellular : option.Value)) continue;
                            options[i] = mobile ? option with { Cellular = input } : option with { Value = input };
                            changed = true;
                        }
                    }
                    if (!changed) return;
                    next[index] = current with { Options = options };
                    // An edit to the other connection's quality cannot change
                    // the currently requested rendition. Keep its work alive.
                    bool inactiveQuality = options.Where((option,i) => option != current.Options[i])
                        .All(option => option is { Key: "quality", Type: "select", Cellular: not null }) &&
                        Eclipse.ActiveSource(current).Options.SequenceEqual(Eclipse.ActiveSource(next[index]).Options);
                    CommitSources(next, preservePlayback: inactiveQuality);
                    return;
                }
                CommitSources(next);
            }
        }
    }

    private static string OptionId(MusicAddon a, int index, bool mobile) => $"option.{a.Key}.{index}." + (mobile ? "cell" : "default");

    private static ActionSurfaceElement SettingLink(string label, string value, string action, string id) =>
        UI.ActionSurface(action, id, WidgetPlayerTimeline.Label(label + " · " + value), ActionSurfaceOrientation.Horizontal,
            UI.Text(label, id + ".label").Classes("destination-label", "stretch"),
            UI.Text(value, id + ".value").Classes("setting-value"),
            UI.Icon(WidgetGlyph.ChevronRight, id + ".arrow", "Open").Classes("destination-arrow"))
            .Classes("destination");

    private string ProviderValue(MusicAddon item)
    {
        if (!item.Enabled) return "Off";
        if (item.Key == "torbox" && torBox == null) return "Not connected";
        if (!item.Native && !item.Plays) return item.Supports("search") ? "Search" : "Browse";
        var quality = item.Options.FirstOrDefault(o => o is { Key: "quality", Type: "select" });
        if (quality == null) return "On";
        bool cell = quality.Cellular != null && Eclipse.IsCellular();
        int index = Array.IndexOf(quality.Values, cell ? quality.Cellular : quality.Value);
        return index >= 0 && index < quality.Labels.Length
            ? quality.Labels[index] + (quality.Cellular == null ? "" : cell ? " · Cellular" : " · Wi-Fi or wired")
            : "On";
    }

    private WidgetModal SourceSettings()
    {
        List<WidgetElement> fields = [];
        string first = "connect", title = "Music sources";
        if (locked)
        {
            fields.Add(UI.Text("Saved sources could not be unlocked. Restore them using the original Windows account.", "locked"));
            fields.Add(UI.Button("Close", "settings.close", "locked.close"));
            first = "locked.close";
        }
        else if (preferencesPage != null)
        {
            title = preferencesPage == "prefs.storage" ? "Storage & cache" : "Metadata & artwork";
            first = PreferencesFields(fields);
        }
        else if (inspecting is { } addon)
        {
            title = "Connect " + addon.Name + "?";
            fields.Add(UI.Text(new Uri(addon.BaseUrl).IdnHost, "host").Classes("heading"));
            fields.Add(UI.Text(Describe(addon), "features").Classes("dialog-copy"));
            fields.Add(UI.Text("This service can receive your searches and details of songs you browse or play. Playing a song may cache it on your account and use your quota. Only connect a service you trust.", "privacy").Classes("dialog-copy"));
            fields.Add(UI.Button("Connect", "approve." + addon.Key, "approve").Classes("primary"));
            fields.Add(UI.Button("Cancel", "settings.back", "cancel").Classes("secondary"));
            first = "approve";
        }
        else if (pendingRemoval is { } removing)
        {
            title = "Remove source?";
            first = "remove.cancel";
            fields.Add(UI.Text(removing.Name, "remove.name").Classes("heading"));
            fields.Add(UI.Text("This removes the connection, its saved artwork and its offline copies from this device. Your songs and playlists stay in the library.", "remove.help").Classes("dialog-copy"));
            fields.Add(UI.Row("remove.actions",
                UI.Button("Cancel", "settings.back", first).Classes("secondary","stretch"),
                UI.Button("Remove source", "remove.confirm." + removing.Key, "remove.confirm").Classes("secondary","stretch"))
                .Classes("filters"));
        }
        else if (providers.FirstOrDefault(p => p.Key == configuring) is { } current)
        {
            title = current.Name;
            int index = Array.IndexOf(providers, current);
            first = "enabled";
            fields.Add(UI.Switch("Enabled", current.Enabled, "toggle." + current.Key, first));
            fields.Add(UI.Row("priority",
                UI.Button("Move up", "raise." + current.Key, "raise").Disabled(index == 0).Classes("secondary"),
                UI.Button("Move down", "lower." + current.Key, "lower").Disabled(index == providers.Length - 1).Classes("secondary")).Classes("filters"));
            if (!current.Native)
            {
                fields.Add(UI.Text(new Uri(current.BaseUrl).IdnHost + " · " + Describe(current), "features").Classes("dialog-copy"));
                bool activeMobile = current.Options.Any(o => o.Cellular != null) && Eclipse.IsCellular();
                for (int i = 0; i < current.Options.Length; i++)
                {
                    var option = current.Options[i];
                    AddOption(i, option, false);
                    if (option.Cellular != null) AddOption(i, option, true);
                }
                void AddOption(int i, SourceOption option, bool cell)
                {
                    string key = OptionId(current, i, cell), value = cell ? option.Cellular! : option.Value;
                    string label = option.Label + (cell ? " · Cellular" : option.Cellular == null ? "" : " · Wi-Fi or wired");
                    if (option.Cellular != null && cell == activeMobile) label += " (current)";
                    fields.Add(option.Type switch
                    {
                        "select" => UI.Select(label, option.Labels.Select((v, j) => new SelectOption(key + "." + j, v, key + "." + j, option.Values[j] == value)).ToArray(), key),
                        "toggle" => UI.Switch(label, value == "true", key, key),
                        _ => UI.SensitiveTextEntry(label, key, key, option.Limit)
                    });
                }
                fields.Add(UI.Button("Remove source", "remove." + current.Key, "remove").Classes("secondary"));
            }
        }
        else
        {
            title = "Music Library settings";
            var preferences = library.Preferences;
            var firstMetadata = MetadataOrder().FirstOrDefault(preferences.Enabled);
            var metadataName = firstMetadata switch
            {
                null => "Off",
                "musicbrainz" => "MusicBrainz",
                _ => ShortName(providers.First(p => p.Key == firstMetadata).Name)
            };
            fields.Add(SettingLink("Metadata & artwork", metadataName, "prefs.details", "prefs.details").Disabled(!writable));
            fields.Add(SettingLink("Storage & cache", preferences.OfflineMiB == 0 ? "Downloads off" : LimitLabel(preferences.OfflineMiB) + " offline",
                "prefs.storage", "prefs.storage").Disabled(!writable));
            fields.Add(UI.Text("Source order","sources.title").Classes("heading"));
            fields.Add(UI.Text("Playback checks sources in this order. Two add-ons can run at once. The first ready match plays.", "order").Classes("dialog-copy"));
            for (int i = 0; i < providers.Length; i++)
            {
                var item = providers[i];
                fields.Add(SettingLink($"{i + 1}.  {item.Name}", ProviderValue(item),
                    "configure." + item.Key, item.Key == "archive" ? "settings.streaming" : "provider." + item.Key));
            }
            if (providers.Any(p => p.Enabled && p.Shelves.Length > 0))
                fields.Add(UI.Text("Choose Show on Home in Discover. Use Move first on Home to arrange those shelves.", "order.home").Classes("dialog-copy"));
            fields.Add(UI.Text("Playback","playback.title").Classes("heading"));
            fields.Add(UI.Switch("Waveform in pins and flyouts",preferences.WaveformInPins,
                enabled => UpdatePlaybackSettings(p => p with { WaveformInPins = enabled }), "source.waveform").Disabled(!writable));
            fields.Add(UI.Switch("Animate with the music",preferences.VisualizeAudio,
                enabled => UpdatePlaybackSettings(p => p with { VisualizeAudio = enabled }), "source.visualize").Disabled(!writable));
            fields.Add(UI.Switch("Prepare next song",library.Preferences.PrepareNext,
                enabled => UpdatePlaybackSettings(p => p with { PrepareNext = enabled }), "source.ahead").Disabled(!writable));
            fields.Add(UI.Text("Start 90 seconds before the end. Add-ons may cache the next song on your account.", "ahead.help").Classes("dialog-copy"));
            fields.Add(UI.Select("Add-on time limit", LibraryPreferences.SourceLimits.Select(n =>
                new SelectOption("source.wait."+n, n+" seconds", "source.wait."+n, n==library.Preferences.SourceSeconds)).ToArray(),
                "source.wait").Disabled(!writable));
            fields.Add(UI.Text("Choosing a source for a song overrides the order for that song.", "order.override").Classes("dialog-copy"));
            fields.Add(UI.Text("Connections","connections.title").Classes("heading"));
            first = writable ? "prefs.details" : providers[0].Key == "archive" ? "settings.streaming" : "provider." + providers[0].Key;
            fields.Add(UI.SensitiveTextEntry("Paste Eclipse install link", "connect", "connect", 2048)
                .Disabled(providers.Length >= 11 || Operations.IsBusy("connect")));
            if (Operations.IsBusy("connect")) fields.Add(UI.LoadingIndicator("checking"));

            if (torBox != null)
                fields.Add(UI.Button("Refresh TorBox", "settings.sync", "settings.sync").Disabled(Operations.IsBusy("import")).Classes("secondary"));
        }
        if (setupMessage != null) fields.Add(UI.Text(setupMessage, "setup.status").Classes("dialog-copy"));
        if (settingsNotice.Current is { } toast) fields.Add(toast);
        var close = UI.Button("Close","settings.close","prefs.close").Classes("secondary");
        var nested = preferencesPage != null || configuring != null && pendingRemoval == null;
        return new("library.settings", title, UI.Stack("preferences", fields.ToArray()).Classes("preferences"), first, "settings.back")
        {
            HeaderActions = nested ? UI.Row("prefs.navigation",
                UI.Button("Back","settings.back","settings.back").Classes("secondary"), close).Classes("settings-header") : close,
            FadeOnly = true, StyleClass = "music-settings"
        };
    }

    private static string Describe(MusicAddon a) => string.Join(" · ", new[] { a.Supports("search") ? "Search" : null,
        a.Supports("stream") ? "Playback" : null, a.Shelves.Length > 0 ? a.Shelves.Length+" shelves" : null }.OfType<string>());
}
