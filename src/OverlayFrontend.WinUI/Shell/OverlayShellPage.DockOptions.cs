using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Collections.ObjectModel;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private ObservableCollection<BridgeWidgetDescriptor> RailItems =>
        Tray.ItemsSource as ObservableCollection<BridgeWidgetDescriptor> ?? catalogItems;
    private readonly Dictionary<string,string> lastFolderItem = new(StringComparer.Ordinal);
    private BridgeWidgetDescriptor? RailRepresentative(string? id)
    {
        if (id == null) return null;
        var folder = dock.FolderFor(id);
        return RailItems.FirstOrDefault(x => folder == null ? x.Id == id : folder.Members.Contains(x.Id));
    }

    // Keep the full catalogue as the source for the wheel, worker ownership,
    // commands and task switching. Folders only change the visible rail.
    private void ProjectDock()
    {
        if (dock.Folders.Length == 0) Tray.ItemsSource = catalogItems;
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var items = catalogItems.Where(d => dock.FolderFor(d.Id) is not { } group || seen.Add(group.Name)).ToArray();
            if (ReferenceEquals(RailItems, catalogItems) || !RailItems.SequenceEqual(items))
                Tray.ItemsSource = new ObservableCollection<BridgeWidgetDescriptor>(items);
        }
        foreach (var name in lastFolderItem.Keys.Where(name => !dock.Folders.Any(f => f.Name == name)).ToArray())
            lastFolderItem.Remove(name);
        Tray.SelectedItem = RailRepresentative(requestedWidget);
        if (shellViewport.Width > 0) ConfigureRail(Math.Max(1, shellViewport.Width - 48 / Appearance.InterfaceScale));
        QueueWidgetStatusRefresh();
        DesktopDockChanged?.Invoke();
    }

    private void CommitRailOrder()
    {
        if (!ReferenceEquals(RailItems, catalogItems))
        {
            var ordered = RailItems.SelectMany(entry => dock.FolderFor(entry.Id) is { } folder
                ? catalogItems.Where(w => folder.Members.Contains(w.Id)) : Enumerable.Repeat(entry, 1)).ToArray();
            if (ordered.Length != catalogItems.Count || !ordered.ToHashSet().SetEquals(catalogItems))
            { ProjectDock(); return; }
            for (int i = 0; i < ordered.Length; i++)
                if (ordered[i] != catalogItems[i]) catalogItems.Move(catalogItems.IndexOf(ordered[i]), i);
        }
        RememberRailOrder();
    }

    private async Task ChangeDockAsync(RailPreferences next, string? focus = null, HostPreferencePages? pages = null)
    {
        if (retired || !visible || !preferencesLoaded) return;
        try
        {
            await new RailPreferencesStore(new(options.SettingsRoot)).SaveAsync(next, lifetime.Token);
            if (retired) return;
            focus ??= FocusedTrayWidget()?.Id;
            if (dock.DesktopShortcut != next.DesktopShortcut || dock.DesktopDock != next.DesktopDock)
                DesktopDockStatus = null;
            dock = next;
            ProjectDock();
            if (!HostChoiceActive && !interactive && !RadialOpen && focus != null && RailRepresentative(focus) is { } item) RequestTrayFocus(item);
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformSettingsException)
        {
            if (pages is not null) await pages.CloseAsync();
            await ShowHostNoticeAsync("Couldn’t save the rail and dock layout.", "dock", "Rail and dock");
        }
    }

    private async Task EditDockAsync()
    {
        await using var pages = new HostPreferencePages();
        string? current = null;
        while (!retired && visible && foreground)
        {
            var items = new HostDialogChoice[]
            {
                new("style", "Appearance", Value: dock.Style),
                new("size", "Icon size", Value: dock.Size + " px"),
                new("spacing", "Spacing", Value: dock.Gap + " px"),
                new("zoom", "Magnification", Value: dock.Magnification == 0 ? "Off" : "+" + dock.Magnification + "%"),
                new("center", "Keep selection centered", Value: dock.CenterSelection ? "On" : "Off"),
                new("live", "Live icons on rail and desktop", Value: dock.LiveIcons ? "On" : "Off"),
            };
            current = await ShowHostPreferenceAsync("Rail and dock appearance", "These settings apply to both the overlay rail and the desktop dock.",
                items, lifetime.Token, currentChoiceId: current, closeLabel: "Done", pages: pages);
            if (current is null) return;
            async Task<string?> Pick(string title, string value, params string[] choices) =>
                await ShowHostPreferenceAsync(title, "", choices.Select(s => new HostDialogChoice(s, s)).ToArray(),
                    lifetime.Token, currentChoiceId: value, pages: pages);
            RailPreferences? next = current switch
            {
                "style" when await Pick("Appearance", dock.Style, "Floating", "Minimal", "Solid") is { } style =>
                    dock with { Style = style },
                "size" when int.TryParse(await Pick("Icon size", dock.Size.ToString(), "28","34","40","44","48"), out int pixels) =>
                    dock with { Size = pixels },
                "spacing" when int.TryParse(await Pick("Spacing", dock.Gap.ToString(), "6","10","14","18","24"), out int gap) =>
                    dock with { Gap = gap },
                "zoom" when await Pick("Magnification", dock.Magnification == 0 ? "Off" : dock.Magnification + "%",
                    "Off","20%","30%","40%","50%") is { } strength =>
                    dock with { Magnification = int.TryParse(strength.TrimEnd('%'), out int percent) ? percent : 0 },
                "center" => dock with { CenterSelection = !dock.CenterSelection },
                "live" => dock with { LiveIcons = !dock.LiveIcons },
                _ => null
            };
            if (next is not null) await ChangeDockAsync(next, pages: pages);
        }
    }

    private async Task ChooseIconWidthAsync(BridgeWidgetDescriptor item)
    {
        var original = dock;
        var choice = await ShowHostPreferenceAsync("Rail icon width · " + item.Name, "Applies only to the overlay rail.",
            (HostDialogChoice[])[new("Automatic", "Automatic", Value: "When space allows"),
             new("Compact", "Compact", Value: "Square icon"),
             new("Wide", "Wide", Value: "Expand whenever live")],
            lifetime.Token, currentChoiceId: original.IconWidth(item.Id));
        if (choice != null && original == dock && catalogItems.Contains(item))
            await ChangeDockAsync(dock.WithIconWidth(item.Id, choice), item.Id);
    }

    private async Task AssignFolderAsync(BridgeWidgetDescriptor item)
    {
        var choices = dock.Folders.Select((f,i) => new HostDialogChoice(i.ToString(), f.Name)).ToList();
        if (dock.Folders.Length < 32) choices.Add(new("new", "New group…"));
        if (dock.FolderFor(item.Id) != null) choices.Add(new("none", "Remove from group"));
        var original = dock;
        var choice = await ShowHostPreferenceAsync("Group · " + item.Name, "", choices, lifetime.Token);
        if (choice is null) return;
        var group = choice == "new" ? await FolderNameAsync("") : int.TryParse(choice, out var index)
            ? original.Folders[index].Name : null;
        if (choice != "none" && group == null || original != dock || !catalogItems.Contains(item)) return;
        await ChangeDockAsync(dock.Assign(item.Id, group), item.Id);
    }

    private async Task<string?> FolderNameAsync(string initial)
    {
        var name = (await ComposeHostTextAsync("dock.group", "Group name", initial, 32, "Save",
            "Choose a unique name for this group."))?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (name.Any(char.IsControl) || dock.Folders.Any(f => f.Name != initial &&
            string.Equals(name, f.Name, StringComparison.OrdinalIgnoreCase)))
        {
            await ShowHostNoticeAsync("Choose a different group name.", "dock", "Rail and dock");
            return null;
        }
        return name;
    }

    private static string[] ToggleDockItem(string[] source, string id) =>
        source.Contains(id) ? source.Where(x => x != id).ToArray() : [..source, id];

    private bool TryOpenFolder(BridgeWidgetDescriptor descriptor)
    {
        if (RadialOpen || dock.FolderFor(descriptor.Id) is null) return false;
        _ = ShowTrayMenuAsync(descriptor, folderOnly:true);
        return true;
    }
}
