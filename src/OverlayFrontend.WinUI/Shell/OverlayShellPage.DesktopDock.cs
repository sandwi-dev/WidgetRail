using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal async Task StartHiddenDesktopDockAsync()
    {
        if (retired || visible || !serviceEnabled || options.Development != null) return;
        try
        {
            await LoadDockAsync();
            // Race the first Guide or keyboard request through the same startup
            // task. Only the catalog is needed here. InitializeStartupCatalogAsync
            // defers the home selection until the overlay actually opens.
            if (!retired && !visible && dock.DesktopDock)
                await (startup ??= StartAsync());
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception error) { Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-startup", error); }
    }

    internal event Action? DesktopDockChanged;
    internal event Action? DesktopContentChanged;
    // The current peer compares presentation requests, not widget activity.
    // An active widget can gain or lose an offer, panel or wide variant.
    private void ObserveDesktopChanges()
    {
        if (!visible && dock.DesktopDock && !retired && !retainingExitPresentation)
            DesktopContentChanged?.Invoke();
    }
    internal bool DesktopDockEnabled => dock.DesktopDock;
    internal bool DesktopPrimaryOnly => dock.DesktopPrimaryOnly;
    internal bool DesktopShortcut => dock.DesktopShortcut;
    internal bool DesktopDockAvailable => !retired && owner != null && !BridgeDisconnected && catalogItems.Count != 0;
    internal string? DesktopDockStatus { get; set; }
    // Host placement selects the display. Only measure its effective space
    // when showing preferences, outside the pointer and status update paths.
    internal PinnedBounds? DesktopDockWorkArea { get; set; }
    private string? DesktopCardHint()
    {
        if (!dock.DesktopDock) return null;
        if (!dock.LiveIcons) return "Turn on live icons in Rail and dock appearance to show live cards.";
        if (ShellChromePalette.Resolve(ShellPalette, Appearance).HighContrast)
            return "High contrast uses widget icons. Your tile choices are saved.";
        var monitor = DesktopDockWorkArea is { } area
            ? PinnedDisplayAreas.Read().FirstOrDefault(m => m.WorkArea == area) : null;
        var width = double.PositiveInfinity;
        var height = double.PositiveInfinity;
        if (monitor != null)
        {
            (width, height, _) = DesktopDockLayout.Available(monitor, Appearance.InterfaceScale);
        }
        return DesktopDockLayout.Limit(width, height, Appearance.TextScale) switch
        {
            DesktopDockLayout.CardLimit.TextSize => "At this text size the dock uses one row. Right-click a widget for controls.",
            DesktopDockLayout.CardLimit.Space => "The dock uses one row to fit this display. Right-click a widget for controls.",
            _ => null
        };
    }

    private string DesktopDockLabel => !dock.DesktopDock ? "Off" : DesktopDockStatus ?? "On";

    internal BridgeWidgetDescriptor? DesktopSettings => catalogItems.FirstOrDefault(x => x.Id == "settings" && !x.IsStopped);
    internal bool HasDesktopExclusions => dock.DesktopExclusions is { Count: > 0 };
    internal bool ExcludesDesktopApplication(string key) => dock.DesktopExclusions?.ContainsKey(key) == true;

    private async Task OpenFromDesktopAsync(string id, bool customize)
    {
        if (!await SelectAsync(id, true, overlayReopen: true) || !customize) return;
        var selection = selectionVersion;
        // A retained Settings surface can commit before AppWindow.Activate.
        await Task.Yield();
        if (!visible || !foreground || retired || switching || selectionVersion != selection ||
            HostChoiceActive || LocalInstallActive || SystemFilePickerOpen || activeWidget != id) return;
        try
        {
            await using var pages = new HostPreferencePages();
            await EditDesktopDockAsync(pages);
        }
        catch (OperationCanceledException) when (retired || !visible) { }
        catch (Exception error) { Diagnostics.FrontendFailureLog.Current.Write("desktop-preferences", error); }
    }

    private async Task EditDesktopExclusionsAsync(HostPreferencePages pages)
    {
        string? focused = null;
        while (visible && !retired && foreground)
        {
            var app = ForegroundApplication?.Invoke();
            var choices = new List<HostDialogChoice>();
            if (app != null && !ExcludesDesktopApplication(app.Key) && (dock.DesktopExclusions?.Count ?? 0) < 64)
                choices.Add(new("add", app.DisplayName, Value: "Exclude"));
            if (dock.DesktopExclusions != null)
                foreach (var pair in dock.DesktopExclusions.OrderBy(p => p.Value, StringComparer.CurrentCultureIgnoreCase))
                    choices.Add(new(pair.Key, pair.Value, Value: "Remove"));
            var answer = await ShowHostPreferenceAsync("Excluded apps",
                "Edge hover stays off while an excluded app is in front. To add an app, bring it forward before opening WidgetRail. Keyboard access still works.",
                choices.Count == 0 ? [new HostDialogChoice("back", "Back")] : choices.ToArray(),
                lifetime.Token, currentChoiceId: focused, closeLabel: "Done", pages: pages);
            if (answer == null || answer == "back") return;
            if (answer == "add")
            {
                if (app == null || ForegroundApplication?.Invoke() != app) continue;
                await ChangeDockAsync(dock.WithDesktopExclusion(app.Key, app.DisplayName), pages: pages);
                focused = app.Key;
            }
            else if (ExcludesDesktopApplication(answer))
            {
                await ChangeDockAsync(dock.WithDesktopExclusion(answer, null), pages: pages);
                focused = null;
            }
        }
    }

    private async Task EditDesktopDockAsync(HostPreferencePages pages)
    {
        string? current = "enable";
        while (!retired && visible && foreground)
        {
            var edge = Appearance.RailAtTop ? "top" : "bottom";
            var choices = new List<HostDialogChoice> { new("enable", "Desktop dock", Value: DesktopDockLabel) };

            if (dock.DesktopDock)
            {
                if (dock.DesktopPrimaryOnly || Microsoft.UI.Windowing.DisplayArea.FindAll().Count > 1)
                    choices.Add(new("display", "Display", Value: dock.DesktopPrimaryOnly ? "Primary only" : "Follow pointer"));
                if (dock.LiveIcons && catalogItems.Count > 0)
                    choices.Add(new("formats", "Widget appearance"));
                choices.Add(new("panels", "Extra widget controls", Value: ConfiguredPanels().Count().ToString()));
                choices.Add(new("exclude", "Excluded apps", Value: (dock.DesktopExclusions?.Count ?? 0).ToString()));
                choices.Add(new("shortcut", "Keyboard access · Ctrl+Alt+F8", Value: dock.DesktopShortcut ? "On" : "Off"));
            }
            var where = dock.DesktopPrimaryOnly ? "primary display" : "display you’re using";
            var guidance = DesktopDockStatus switch
            {
                "Keyboard only" => $"The {edge} edge is in use. Press Ctrl+Alt+F8 or change Rail and dock position in Appearance.",
                "Edge busy" or "Edge busy · Shortcut in use" => $"The {edge} edge is in use. Change Rail and dock position in Appearance.",
                "Shortcut in use" => $"Ctrl+Alt+F8 is in use. Pause at the {edge} edge of the {where}.",
                "Paused" => "Resume the desktop dock from the WidgetRail menu in the Windows notification area.",
                "Display too narrow" => "This display is too narrow for the dock at the current interface scale.",
                _ => $"Pause at the {edge} edge of the {where}, even over the taskbar. " +
                    (DesktopCardHint() ?? "The dock follows your overlay order and grows to fit active cards.")
            };
            current = await ShowHostPreferenceAsync("Desktop dock", guidance,
                choices.ToArray(), lifetime.Token, currentChoiceId: current, closeLabel: "Back", pages: pages);
            if (current == null) return;
            if (current == "formats") { await EditDesktopFormatsAsync(pages); continue; }
            if (current == "exclude") { await EditDesktopExclusionsAsync(pages); continue; }
            if (current == "panels") { await EditDesktopPanelsAsync(pages); continue; }
            var next = current switch
            {
                "enable" => dock with { DesktopDock = !dock.DesktopDock },
                "display" => dock with { DesktopPrimaryOnly = !dock.DesktopPrimaryOnly },
                "shortcut" => dock with { DesktopShortcut = !dock.DesktopShortcut },
                _ => dock
            };
            await ChangeDockAsync(next, pages: pages);
        }
    }

    private static DesktopPanelChoice PanelKey(BridgeWidgetDescriptor item, WidgetDockPanel panel) =>
        new(item.Id, item.PackageId!, item.PublisherId!, panel.LayoutId, false);

    // Publication is the widget's session signal. Audio and live artwork
    // can stop independently (pause, mute) and must never revoke a panel.
    private bool HasPanelContext(BridgeWidgetDescriptor item, WidgetDockPanel panel) =>
        panel.Contextual && PublishedPanel(item, panel) != null;

    private PinnedPresentationLayout? PublishedPanel(BridgeWidgetDescriptor item, WidgetDockPanel panel)
    {
        if (item.IsStopped || !CanOpenDesktopTile(item) ||
            owner?.Session.GetState(item.Id) is not { Failure: null, LastGood: { } frame } ||
            !SameSurfaceOwner(item, frame.Descriptor)) return null;
        var authority = frame.Authority;
        if (!owner.Session.IsHostEffectAuthorityCurrent(new(item.Id, item.InstanceId, item.RuntimeGeneration, authority.SessionGeneration)))
            return null;
        return frame.Snapshot.PinnedLayouts.FirstOrDefault(layout => layout.Id == panel.LayoutId && layout.Root != null);
    }

    // Only persistent pin windows compete with the menu. The dock's own
    // transient selection must never cause its shortcut to disable itself.
    private bool PanelPinned(BridgeWidgetDescriptor item, WidgetDockPanel panel)
    {
        if (pins.Count == 0) return false;
        var independent = owner?.Session.GetState(item.Id)?.LastGood?.Snapshot.PinnedLayouts
            .Any(layout => layout.Id == panel.LayoutId && layout.IndependentSelection) == true;
        return pins.Any(pin => pin.WidgetId == item.Id && pin.Selection is { } selection &&
            (selection.LayoutId == panel.LayoutId || !independent && !selection.Independent));
    }

    private IEnumerable<(BridgeWidgetDescriptor Item, WidgetDockPanel Panel, DockPanelVisibility Mode)> ConfiguredPanels()
    {
        // Extra controls follow the same provider order as the overlay,
        // including providers represented by a collapsed group.
        foreach (var item in catalogItems)
        {
            if (item.DockPanels == null || item.PackageId == null || item.PublisherId == null) continue;
            foreach (var panel in item.DockPanels)
            {
                var mode = dock.PanelOverride(PanelKey(item, panel))?.Mode() ?? panel.DefaultVisibility;
                if (mode != DockPanelVisibility.Off) yield return (item, panel, mode);
            }
        }
    }

    private IEnumerable<(BridgeWidgetDescriptor Item, WidgetDockPanel Panel)> ExtraPanels()
    {
        foreach (var (item, panel, mode) in ConfiguredPanels())
            if (mode == DockPanelVisibility.Always || HasPanelContext(item, panel))
                yield return (item, panel);
    }

    private async Task EditDesktopPanelsAsync(HostPreferencePages pages)
    {
        string? current = null;
        while (visible && !retired && foreground)
        {
            var all = catalogItems.Where(item => item.PackageId != null && item.PublisherId != null)
                .SelectMany(item => (item.DockPanels ?? []).Select(panel =>
                (Key: PanelKey(item,panel), Name: item.Name == panel.Name ? panel.Name : item.Name + " · " + panel.Name, Panel: (WidgetDockPanel?)panel))).ToList();
            var saved = dock.DesktopPanels ?? [];
            foreach (var key in saved)
                if (!all.Any(x => x.Key.Matches(key)))
                    all.Add((key, key.WidgetId + " · Unavailable", null));
            if (all.Count == 0)
            {
                await ShowHostPreferenceAsync("Extra widget controls", "No installed widget offers a desktop panel.",
                    (HostDialogChoice[])[new("close", "Back")], lifetime.Token, pages: pages);
                return;
            }
            static string Label(DockPanelVisibility mode) => mode switch
            {
                DockPanelVisibility.Always => "Always",
                DockPanelVisibility.DuringActivity => "During activity",
                _ => "Off"
            };
            var choices = all.Select((x,i) => new HostDialogChoice(i.ToString(), x.Name,
                Value: dock.PanelOverride(x.Key) is { } key ? Label(key.Mode()) : $"Default · {Label(x.Panel!.DefaultVisibility)}")).ToArray();
            current = await ShowHostPreferenceAsync("Extra widget controls",
                "Add controls to the widget’s card. Grouped widgets get a card beside their group.", choices, lifetime.Token,
                currentChoiceId: current, closeLabel: "Back", pages: pages);
            if (!int.TryParse(current, out var index) || index < 0 || index >= all.Count) return;
            var entry = all[index];
            var existing = dock.PanelOverride(entry.Key);
            var modes = new List<HostDialogChoice>();
            if (entry.Panel is { } panel)
            {
                modes.Add(new("default", "Widget default", Value: Label(panel.DefaultVisibility)));
                modes.Add(new("off", "Off"));
                modes.Add(new("always", "Always"));
                if (panel.Contextual) modes.Add(new("active", "During activity"));
            }
            else modes.Add(new("default", "Remove saved choice"));
            var mode = await ShowHostPreferenceAsync(entry.Name, "Desktop dock only", modes.ToArray(), lifetime.Token,
                currentChoiceId: entry.Panel == null || existing == null ? "default" :
                    existing.Disabled ? "off" : existing.DuringActivity ? "active" : "always", pages: pages);
            if (mode == null) continue;
            if (existing == null && mode != "default" && saved.Length >= 32)
            {
                await ShowHostPreferenceAsync("Extra widget controls", "Return one saved choice to its widget default first.",
                    (HostDialogChoice[])[new("close", "Back")], lifetime.Token, pages: pages);
                continue;
            }
            await ChangeDockAsync(dock.WithPanelOverride(entry.Key, mode switch
            {
                "off" => DockPanelVisibility.Off,
                "always" => DockPanelVisibility.Always,
                "active" => DockPanelVisibility.DuringActivity,
                _ => null
            }), pages: pages);
        }
    }

    private async Task EditDesktopFormatsAsync(HostPreferencePages pages)
    {
        string? current = null;
        while (!retired && visible && foreground)
        {
            var tiles = catalogItems.ToArray();
            if (tiles.Length == 0) return;
            current = await ShowHostPreferenceAsync("Widget appearance", DesktopCardHint() ??
                "Choose how widgets appear on the desktop dock. The overlay rail keeps its own settings.",
                tiles.Select(i => new HostDialogChoice(i.Id, i.Name, Value: DesktopModeLabel(dock.DesktopMode(i.Id)))).ToArray(),
                lifetime.Token, currentChoiceId: current, closeLabel: "Back", pages: pages);
            if (current == null) return;
            if (tiles.FirstOrDefault(x => x.Id == current) is not { } item) continue;
            var modes = DesktopAppearanceChoices(item);
            var saved = dock.DesktopMode(current);
            var mode = await ShowHostPreferenceAsync(item.Name,
                DesktopAppearanceHint,
                modes, lifetime.Token, currentChoiceId: modes.Any(m => m.Id == saved) ? saved : "Automatic",
                closeLabel: "Back", pages: pages, listHeight: 360);
            if (mode == null || !catalogItems.Contains(item)) continue;
            await ChangeDockAsync(dock.WithDesktopMode(current, mode), pages: pages);
        }
    }

    internal async Task DisableDesktopDockAsync()
    {
        if (retired || !preferencesLoaded || !dock.DesktopDock) return;
        var next = dock with { DesktopDock = false };
        try
        {
            await new RailPreferencesStore(new(options.SettingsRoot)).SaveAsync(next, lifetime.Token);
            if (retired) return;
            dock = next;
            DesktopDockChanged?.Invoke();
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception e) { Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-disable", e); }
    }

    internal bool CanOpenDesktopTile(BridgeWidgetDescriptor item) =>
        DesktopDockAvailable && catalogItems.Any(entry => ReferenceEquals(item, entry));

    internal bool HasDisplayLayouts => savedAppearance.DisplayLayouts.Count != 0;
    internal bool DockEdgeForDisplay(string id) => WidgetRail.PlatformSettings.DisplayLayout.ApplyTo(savedAppearance, id).RailAtTop;

    internal DesktopDockStrip CreateDesktopStrip(double available, Action<BridgeWidgetDescriptor> open,
        IReadOnlyList<string>? only = null, double availableHeight = double.PositiveInfinity, bool? top = null)
    {
        var tall = only == null && DesktopDockLayout.FitsTall(available, availableHeight, Appearance.TextScale);
        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
        var extras = only == null ? ExtraPanels().ToArray() : [];
        bool LiveMember(BridgeWidgetDescriptor member)
        {
            if (!dock.LiveIcons || palette.HighContrast || member.IsStopped) return false;
            if (dock.DesktopMode(member.Id) == "App icon") return false;
            return ReplayFill(member.Id).HasValue || HostCaptionFor(member.Id, desktop: true).Title != null ||
                reportedActivities.TryGetValue(member.Id, out var report) && report.Activity.Icon != null &&
                owner?.Session.IsHostEffectAuthorityCurrent(report.Authority) == true;
        }
        // Project extra cards alongside the group without changing saved order,
        // the group's members, or the overlay's navigation/transition identity.
        var rail = only == null ? RailItems.ToArray() : only.Select(id => catalogItems.Single(item => item.Id == id)).ToArray();
        var entries = new List<(BridgeWidgetDescriptor Item, BridgeWidgetDescriptor[] Members, WidgetDockPanel[] Panels, bool Companion)>();
        var grouped = new List<(BridgeWidgetDescriptor Member, bool Live)>();
        void AddWidget(BridgeWidgetDescriptor item, bool companion)
        {
            var panels = extras.Where(x => ReferenceEquals(x.Item, item)).Select(x => x.Panel).ToArray();
            if (companion && panels.Length == 0)
            {
                var live = LiveMember(item);
                grouped.Add((item, live));
                if (!live) return;
            }
            entries.Add((item, [], panels, companion));
        }
        foreach (var item in rail)
        {
            if (dock.FolderFor(item.Id) is not { } folder) { AddWidget(item, false); continue; }
            var members = catalogItems.Where(x => folder.Members.Contains(x.Id)).ToArray();
            entries.Add((item, members, [], false));
            if (only == null)
                foreach (var member in members) AddWidget(member, true);
        }
        DesktopDockLayout.Item Request(int index)
        {
            var (item, members, panels, companion) = entries[index];
            var divider = !companion && dock.Dividers.Contains(item.Id);
            if (members.Length != 0) return new(item.Id, Divider: divider);
            var format = dock.DesktopMode(item.Id);
            var slot = SlotFor(item, format, individual: companion);
            bool rich = tall && !palette.HighContrast && dock.LiveIcons && !item.IsStopped &&
                format is "Interactive" or "Automatic";
            // A temporarily withdrawn transport offer must never turn its
            // button into a different command on an active session.
            var active = rich && (item.DockPanels?.Any(x => HasPanelContext(item, x)) == true ||
                // A live embedded player can be independent of all flyouts.
                // Preserve its command slots while the worker awaits acknowledgement.
                owner?.Session.GetState(item.Id) is { Failure: null, LastGood: { } player } &&
                player.Snapshot.EmbeddedMediaSession?.PendingCommand is { Kind: not
                    (EmbeddedMediaPlaybackCommandKind.Load or EmbeddedMediaPlaybackCommandKind.Cue) } &&
                SameSurfaceOwner(item, player.Descriptor) && mediaOwner?.IsReady(item.Id) == true);
            var interactive = rich && DesktopCommands(item).Any(x => x.Presentation != null && (x.Invoke != null || active));
            var card = rich && reportedActivities.TryGetValue(item.Id, out var report) &&
                owner?.Session.IsHostEffectAuthorityCurrent(report.Authority) == true &&
                report.Activity.Icon?.TallRoot != null ? report.Activity.Icon : null;
            int width = interactive ? Math.Max(slot.Width, 160) : slot.Width;
            if (card != null) width = Math.Max(148, card.WideWidth + (card.ImageNode() != null ? 34 : 0));
            // Compact modes keep the normal icon and the existing split flyout
            // target. A configured shortcut must not silently expand the card.
            if (panels.Length > 0 && format is not ("Compact" or "App icon"))
                width = Math.Max(width, interactive ? 160 + 48 * panels.Length : panels.Length == 1 ? 192 : 248);
            return new DesktopDockLayout.Item(companion ? "member:" + item.Id : item.Id, width,
                slot.Fixed || format == "Interactive", slot.Priority, divider, interactive, panels.Length,
                card?.MinimumHeight ?? 0, card?.PreferredHeight ?? 0, slot.Width);
        }
        var requests = Enumerable.Range(0, entries.Count).Select(Request).ToArray();
        var layout = DesktopDockLayout.Fit(requests, available, availableHeight, dock.Gap, dock.Size,
            Appearance.TextScale, palette.HighContrast);
        var strip = new DesktopDockStrip(layout, palette, dock, top ?? Appearance.RailAtTop, open, PresentDesktopPanel);
        strip.AnimateActions = SystemAnimationsEnabled && Appearance.Motion != MotionPreference.Reduced;
        strip.UseAcrylic = Appearance.AcrylicEffects && Appearance.Transparency == TransparencyPreference.Full;
        strip.PanelHints = PublishedPanel;
        strip.PanelPinned = PanelPinned;
        strip.ResolveIcon = ResolveTrayIconAsync;
        strip.PopupTheme.Attach(strip.Panel);
        strip.PopupTheme.Update(ShellPalette, Appearance);
        for (int i = 0; i < entries.Count; i++)
        {
            var tile = new WidgetCatalogItemContent(ResolveTrayIconAsync, dockSlot: true)
            {
                Desktop = true, PreparedIconFor = PreparedRailIcon,
                ShowLabel = false, ApplyWebAppIcon = ApplyUserWebAppIcon,
                DockTextChanged = QueueWidgetStatusRefresh
            };
            var (item, members, panels, _) = entries[i];
            strip.Add(tile, item, target => DesktopCommands(target), members, panels);
        }
        void UpdateMediaVisibility(bool shown)
        {
            for (int i = 0; i < entries.Count; i++)
                if (layout.Slots[i].Actions)
                    SetDesktopMediaVisible(strip, entries[i].Item, shown && strip.InViewport(i));
        }
        void Refresh()
        {
            if (retired || !strip.Shown) return;
            UpdateMediaVisibility(true);
            // Expiring activity revokes the command immediately, even when
            // the slot stays under the pointer until the next reveal.
            if (desktopPanel is { Definition.Contextual: true } active &&
                !HasPanelContext(active.Item, active.Definition))
                RetireDesktopContext(active);
            strip.RefreshPanelFooters();
            for (int i = 0; i < entries.Count; i++)
                if (strip.InViewport(i))
                {
                    PaintRailTile(strip.Tiles[i], palette, strip.Peak, DockMotion, strip.Buttons[i], entries[i].Companion);
                    strip.RefreshActions(i);
                }
                else strip.ClearLive(i);
        }
        // Only rebuild if layout inputs change. Transport state, progress and
        // artwork refresh in place and cannot move the user's pointer target.
        if (only == null)
            strip.RequiresLayout = () =>
            {
                if (rail.Length != RailItems.Count) return true;
                for (int i = 0; i < rail.Length; i++)
                    if (!ReferenceEquals(rail[i], RailItems[i])) return true;
                foreach (var (member, live) in grouped)
                    if (!CanOpenDesktopTile(member) || LiveMember(member) != live) return true;
                for (int i = 0; i < entries.Count; i++)
                {
                    // Hidden strips have no paint subscription. Use the existing
                    // layout check to retire revoked artwork even when the new
                    // activity would leave the tile at exactly the same size.
                    if (!strip.Shown)
                        strip.Tiles[i].DropStaleDesktopCover(reportedActivities.GetValueOrDefault(entries[i].Item.Id));
                    if (Request(i) != requests[i]) return true;
                }
                return !ExtraPanels().SequenceEqual(extras);
            };
        strip.Refresh = Refresh;
        strip.VisibilityChanged = shown =>
        {
            DesktopTilesChanged -= Refresh;
            if (shown) DesktopTilesChanged += Refresh;
            else UpdateMediaVisibility(false);
        };
        return strip;
    }
}
