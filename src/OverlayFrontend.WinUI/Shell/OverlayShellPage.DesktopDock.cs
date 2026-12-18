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
        if (!dock.LiveIcons) return "Live icons are off. Turn them on in Customize dock to show live cards.";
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
                    choices.Add(new("formats", "Tile formats"));
                choices.Add(new("panels", "Extra widget controls", Value: (dock.DesktopPanels?.Length ?? 0).ToString()));
                choices.Add(new("exclude", "Excluded apps", Value: (dock.DesktopExclusions?.Count ?? 0).ToString()));
                choices.Add(new("shortcut", "Keyboard access · Ctrl+Alt+F8", Value: dock.DesktopShortcut ? "On" : "Off"));
            }
            var where = dock.DesktopPrimaryOnly ? "primary display" : "display you’re using";
            var guidance = DesktopDockStatus switch
            {
                "Keyboard only" => $"The {edge} edge is in use. Press Ctrl+Alt+F8 or change Rail position in Appearance.",
                "Edge busy" or "Edge busy · Shortcut in use" => $"The {edge} edge is in use. Change Rail position in Appearance.",
                "Shortcut in use" => $"Ctrl+Alt+F8 is in use. Pause at the {edge} edge of the {where}.",
                "Paused" => "Resume the desktop dock from the WidgetRail menu in the Windows notification area.",
                "Display too narrow" => "This display is too narrow for the dock at the current interface scale.",
                _ => $"Pause at the exposed {edge} edge of the {where}. " +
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

    private IEnumerable<(BridgeWidgetDescriptor Item, WidgetDockPanel Panel)> ExtraPanels()
    {
        if (dock.DesktopPanels is not { Length: > 0 } saved) yield break;
        // Extra controls follow the same provider order as the overlay,
        // including providers represented by a collapsed group.
        foreach (var item in catalogItems)
        {
            if (item.DockPanels == null) continue;
            foreach (var panel in item.DockPanels)
            {
                var key = saved.FirstOrDefault(entry => entry.WidgetId == item.Id && entry.PackageId == item.PackageId &&
                    entry.Publisher == item.PublisherId && entry.LayoutId == panel.LayoutId);
                if (key != null && (!key.DuringActivity || HasPanelContext(item, panel))) yield return (item, panel);
            }
        }
    }

    private async Task EditDesktopPanelsAsync(HostPreferencePages pages)
    {
        string? current = null;
        while (visible && !retired && foreground)
        {
            var all = catalogItems.Where(item => item.PackageId != null && item.PublisherId != null)
                .SelectMany(item => (item.DockPanels ?? []).Select(panel =>
                (Key: PanelKey(item,panel), Name: item.Name == panel.Name ? panel.Name : item.Name + " · " + panel.Name, Context: panel.Contextual))).ToList();
            var saved = dock.DesktopPanels ?? [];
            foreach (var key in saved)
                if (!all.Any(x => x.Key == (key with { DuringActivity = false })))
                    all.Add((key with { DuringActivity = false }, key.WidgetId + " · Unavailable", false));
            if (all.Count == 0)
            {
                await ShowHostPreferenceAsync("Extra widget controls", "No installed widget offers a desktop panel.",
                    (HostDialogChoice[])[new("close", "Back")], lifetime.Token, pages: pages);
                return;
            }
            DesktopPanelChoice? Lookup(DesktopPanelChoice key) => saved.FirstOrDefault(x => (x with { DuringActivity = false }) == key);
            var choices = all.Select((x,i) => new HostDialogChoice(i.ToString(), x.Name,
                Value: Lookup(x.Key) is { } key ? key.DuringActivity ? "During activity" : "Always" : "Off")).ToArray();
            current = await ShowHostPreferenceAsync("Extra widget controls",
                "Add controls to the widget’s card. Grouped widgets get a card beside their group.", choices, lifetime.Token,
                currentChoiceId: current, closeLabel: "Back", pages: pages);
            if (!int.TryParse(current, out var index) || index < 0 || index >= all.Count) return;
            var entry = all[index];
            var existing = Lookup(entry.Key);
            var modes = new List<HostDialogChoice> { new("off", "Off"), new("always", "Always") };
            if (entry.Context) modes.Add(new("active", "During activity"));
            var mode = await ShowHostPreferenceAsync(entry.Name, "Desktop dock only", modes.ToArray(), lifetime.Token,
                currentChoiceId: existing == null ? "off" : existing.DuringActivity ? "active" : "always", pages: pages);
            if (mode == null) continue;
            var next = saved.Where(x => x.WidgetId != entry.Key.WidgetId || x.LayoutId != entry.Key.LayoutId).ToList();
            if (mode != "off") next.Add(entry.Key with { DuringActivity = mode == "active" });
            await ChangeDockAsync(dock with { DesktopPanels = next.Count == 0 ? null : next.ToArray() }, pages: pages);
        }
    }

    private async Task EditDesktopFormatsAsync(HostPreferencePages pages)
    {
        string? current = null;
        while (!retired && visible && foreground)
        {
            var tiles = catalogItems.ToArray();
            if (tiles.Length == 0) return;
            current = await ShowHostPreferenceAsync("Tile formats", DesktopCardHint() ??
                "Choose how each widget looks on the desktop. The dock grows to fit available controls and stacks nearby icons automatically.",
                tiles.Select(i => new HostDialogChoice(i.Id, i.Name, Value: dock.DesktopMode(i.Id) switch
                    {
                        "Inherit" => "Follow rail", "App icon" => "Widget icon",
                        var format => format
                    })).ToArray(),
                lifetime.Token, currentChoiceId: current, closeLabel: "Back", pages: pages);
            if (current == null) return;
            if (tiles.FirstOrDefault(x => x.Id == current) is not { } item) continue;
            var modes = new List<HostDialogChoice> {
                new("Inherit", "Follow rail", Value: "Use shared settings"),
                new("App icon", "Widget icon", Value: "Static artwork"),
                new("Compact", "Compact", Value: "Live icon only"),
                new("Automatic", "Automatic", Value: "Fit available space"),
                new("Wide", "Wide", Value: "Details while active") };
            if (item.DockPanels?.Count > 0 || item.AvailableTrayActions.Any(a => a.Dock != null))
                modes.Add(new("Interactive", "Interactive", Value: "Prioritize controls"));
            var mode = await ShowHostPreferenceAsync(item.Name,
                "Widgets without live content show their usual icon. Right-click for available actions.",
                modes.ToArray(), lifetime.Token, currentChoiceId: modes.Any(m => m.Id == dock.DesktopMode(current)) ?
                    dock.DesktopMode(current) : "Inherit", closeLabel: "Back", pages: pages);
            if (mode == null || !catalogItems.Contains(item)) continue;
            var next = new Dictionary<string,string>(dock.DesktopModes ?? [], StringComparer.Ordinal);
            if (mode == "Inherit") next.Remove(current);
            else next[current] = mode;
            await ChangeDockAsync(dock with { DesktopModes = next.Count == 0 ? null : next }, pages: pages);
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

    internal DesktopDockStrip CreateDesktopStrip(double available, Action<BridgeWidgetDescriptor> open,
        IReadOnlyList<string>? only = null, double availableHeight = double.PositiveInfinity)
    {
        var tall = only == null && DesktopDockLayout.FitsTall(available, availableHeight, Appearance.TextScale);
        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
        var extras = only == null ? ExtraPanels().ToArray() : [];
        bool LiveMember(BridgeWidgetDescriptor member)
        {
            if (!dock.LiveIcons || palette.HighContrast || member.IsStopped) return false;
            var format = dock.DesktopMode(member.Id);
            if (format == "App icon" || format == "Inherit" && dock.StaticIcons.Contains(member.Id)) return false;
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
                (format is "Interactive" or "Automatic" ||
                    format == "Inherit" && !dock.StaticIcons.Contains(item.Id) && dock.IconWidth(item.Id) != "Compact");
            // A temporarily withdrawn transport offer must never turn its
            // button into a different command on an active session.
            var active = rich && item.DockPanels?.Any(x => HasPanelContext(item, x)) == true;
            var interactive = rich && DesktopCommands(item).Any(x => x.Presentation != null && (x.Invoke != null || active));
            var card = rich && reportedActivities.TryGetValue(item.Id, out var report) &&
                owner?.Session.IsHostEffectAuthorityCurrent(report.Authority) == true &&
                report.Activity.Icon?.TallRoot != null ? report.Activity.Icon : null;
            int width = interactive ? Math.Max(slot.Width, 160) : slot.Width;
            if (card != null) width = Math.Max(148, card.WideWidth + (card.ImageNode() != null ? 34 : 0));
            if (panels.Length > 0)
                width = Math.Max(width, interactive ? 160 + 48 * panels.Length : panels.Length == 1 ? 192 : 248);
            return new DesktopDockLayout.Item(companion ? "member:" + item.Id : item.Id, width,
                slot.Fixed || format == "Interactive", slot.Priority, divider, interactive, panels.Length,
                card?.MinimumHeight ?? 0, card?.PreferredHeight ?? 0, slot.Width);
        }
        var requests = Enumerable.Range(0, entries.Count).Select(Request).ToArray();
        var layout = DesktopDockLayout.Fit(requests, available, availableHeight, dock.Gap, dock.Size, Appearance.TextScale);
        var strip = new DesktopDockStrip(layout, palette, dock, Appearance.RailAtTop, open, PresentDesktopPanel);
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
            strip.Add(tile, item, () => DesktopCommands(item), members, panels);
        }
        void Refresh()
        {
            if (retired) return;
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
                    if (Request(i) != requests[i]) return true;
                return !ExtraPanels().SequenceEqual(extras);
            };
        strip.Refresh = Refresh;
        strip.VisibilityChanged = shown =>
        {
            DesktopTilesChanged -= Refresh;
            if (shown) DesktopTilesChanged += Refresh;
        };
        return strip;
    }
}
