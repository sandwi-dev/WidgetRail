using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Browser;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private NotificationCenter? notificationCenter;
    private readonly object hostNoticeOwner = new();

    // Resident input can become active before the first overlay opening.
    // Reuse this center when the lazy browser and widget services start.
    private NotificationCenter EnsureNotificationCenter()
    {
        if (notificationCenter is null)
        {
            notificationCenter = new(options.SettingsRoot);
            notificationCenter.BannerRequested += QueueNotificationBanner;
        }
        return notificationCenter;
    }

    internal void NotifyExclusiveControlPaused(bool recoveryRequired) =>
        _ = ShowHostNoticeAsync(recoveryRequired
            ? "Open Settings → Controllers → Exclusive control to restore controller access."
            : "Normal input restored. Retry in Settings → Controllers when ready.",
            "controller-paused", "Exclusive control paused");

    internal void NotifyExclusiveControlActive() =>
        _ = ShowHostNoticeAsync("Double input in a running game? Reconnect the controller or restart the game.",
            "controller-active", "Exclusive control active");

    internal void NotifyAutomaticLayout(string? layout, string app, Func<bool> current) =>
        _ = ShowHostNoticeAsync(layout is null ? app : $"{layout} · {app}", "automatic-layout",
            layout is null ? "Default controls restored" : "Controller layout active",
            widgetId: "controller-mapper", current: current);

    private async Task ShowHostNoticeAsync(string text, string id, string title,
        WidgetNotificationRetention retention = WidgetNotificationRetention.BannerOnly, string widgetId = "settings",
        Func<bool>? current = null)
    {
        if (retired) return;
        try
        {
            var center = EnsureNotificationCenter();
            await center.Ready;
            bool Available() => !retired && ReferenceEquals(notificationCenter, center) && (current?.Invoke() ?? true);
            if (!Available()) return;
            center.Publish(widgetId, hostNoticeOwner, new(id, new WidgetNotification(id, title)
            {
                Body = text,
                Visibility = WidgetNotificationVisibility.Always,
                Interaction = WidgetNotificationInteraction.Informational,
                Retention = retention,
            }), Available);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!retired) Diagnostics.FrontendFailureLog.Current.Write("host-notice", error);
        }
    }

    private void InitializeNotifications()
    {
        owner!.Session.NotificationReceived += ReceiveWidgetNotification;
        owner.Session.ActivityReceived += ReceiveWidgetActivity;
        owner.Session.AppUpdateChanged += ReceiveAppUpdate;
        startupUpdateCheck = CheckAppUpdatesAfterStartupAsync();
        browserOwner!.Notifications.Changed += RefreshWebappStatus;
    }
    private async Task ShowNotificationPreferencesAsync(BridgeWidgetDescriptor widget, string? categoryId = null)
    {
        if (notificationCenter is not { } center || HostChoiceActive) return;
        var preferences = center.Preferences;
        var selection = selectionVersion;
        var sourcePin = PinnedInputActive ? pinned : null;
        bool Current() => !retired && visible && selectionVersion == selection &&
            (sourcePin is null ? foreground : ReferenceEquals(pinned, sourcePin) && sourcePin.IsCurrent && sourcePin.HasForeground) && catalogItems.Any(item => item.Id == widget.Id && item.RuntimeGeneration == widget.RuntimeGeneration);
        try
        {
            await center.Ready;
            await preferences.EnsureCategoriesAsync(widget.Id, widget.NotificationCategories, lifetime.Token);
            await using var pages = new HostPreferencePages();
            string? returnCategory = null;
            while (Current())
            {
                var category = categoryId;
                if (category is null)
                {
                    var options = new List<HostDialogChoice> { new("$master", $"All notifications · {NotificationModeLabel(preferences.Get(widget.Id))}"),
                        new("general", $"General · {NotificationModeLabel(preferences.Category(widget.Id, "general").Mode)}") };
                    options.AddRange(widget.NotificationCategories.Select(item => new HostDialogChoice(item.Id,
                        $"{item.Name} · {NotificationModeLabel(preferences.Category(widget.Id, item.Id).Mode, item.Retention == WidgetRail.WidgetProtocol.WidgetNotificationRetention.BannerOnly)}")));
                    category = await ShowHostPreferenceAsync("Notification preferences", widget.Name, options.ToArray(), lifetime.Token, pinnedOwner: sourcePin, pages: pages, currentChoiceId: returnCategory, closeLabel: "Done");
                    if (category is null || !Current()) return;
                    returnCategory = category;
                }
                if (category is null or "$master")
                {
                    var mode = await ChooseNotificationModeAsync(widget.Name, preferences.Get(widget.Id), sourcePin, pages);
                    if (mode is not null && Current()) await preferences.SetAsync(widget.Id, mode.Value, lifetime.Token);
                }
                else
                {
                    var declaration = widget.NotificationCategories.FirstOrDefault(item => item.Id == category);
                    if (category != "general" && declaration is null) return;
                    var name = declaration?.Name ?? "General";
                    var bannerOnly = declaration?.Retention == WidgetRail.WidgetProtocol.WidgetNotificationRetention.BannerOnly;
                    string? returnOption = null;
                    while (Current())
                    {
                        var value = preferences.Category(widget.Id, category);
                        var master = preferences.Get(widget.Id);
                        var detail = declaration?.Description ?? "Notifications without a specific category.";
                        if (master != NotificationPresentation.BannerAndList) detail += $"\nAll notifications: {NotificationModeLabel(master)}. This setting takes priority.";
                        var choice = await ShowHostPreferenceAsync(name, detail,
                            (HostDialogChoice[])[new("mode", $"{(bannerOnly ? "Banners" : "Delivery")} · {NotificationModeLabel(value.Mode, bannerOnly)}"),
                                new("opacity", $"Banner opacity · {(value.Opacity is { } opacity ? opacity + "%" : "Widget default")}")], lifetime.Token, pinnedOwner: sourcePin, pages: pages, currentChoiceId: returnOption, closeLabel: categoryId is null ? "Back" : "Done");
                        if (choice is null || !Current()) break;
                        returnOption = choice;
                        if (choice == "mode")
                        {
                            var mode = await ChooseNotificationModeAsync(name, value.Mode, sourcePin, pages, bannerOnly);
                            if (mode is not null && Current()) await preferences.SetCategoryAsync(widget.Id, category, value with { Mode = mode.Value }, lifetime.Token);
                        }
                        else
                        {
                            var choices = Enumerable.Range(0, 13).Select(index => 100 - index * 5)
                                .Append(value.Opacity ?? 100).Distinct().OrderByDescending(opacity => opacity)
                                .Select(opacity => new HostDialogChoice(opacity.ToString(CultureInfo.InvariantCulture), opacity + "%")).ToArray();
                            var selected = await ShowHostPreferenceAsync("Banner opacity", $"{name} · Current: {value.Opacity ?? 100}%", choices, lifetime.Token, pinnedOwner: sourcePin, pages: pages, currentChoiceId: (value.Opacity ?? 100).ToString(CultureInfo.InvariantCulture));
                            if (int.TryParse(selected, out var selectedOpacity) && Current())
                                await preferences.SetCategoryAsync(widget.Id, category, value with { Opacity = selectedOpacity }, lifetime.Token);
                        }
                        HideChangedNotificationBanner(widget.Id);
                    }
                }
                HideChangedNotificationBanner(widget.Id);
                if (categoryId is not null) return;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { if (Current()) await ShowHostChoiceAsync("Could not save notification preferences", "Your previous preference is still active. Try again.", [], lifetime.Token, pinnedOwner: sourcePin); }
    }
    private async Task<NotificationPresentation?> ChooseNotificationModeAsync(string name, NotificationPresentation current, PinnedSurface? sourcePin, HostPreferencePages? pages = null, bool bannerOnly = false)
    {
        var choices = bannerOnly ? (HostDialogChoice[])[new("banner", "On"), new("off", "Off")]
            : (HostDialogChoice[])[new("banner", "Banner + list"), new("list", "List only"), new("off", "Off")];
        var currentId = current == NotificationPresentation.BannerAndList ? "banner" : !bannerOnly && current == NotificationPresentation.ListOnly ? "list" : "off";
        var description = bannerOnly ? "Brief banners only; these notifications do not enter the list." : "List only keeps pending notifications and suppresses banners.";
        var choice = await ShowHostPreferenceAsync(bannerOnly ? "Banners" : "Notification delivery", $"{name}\n{description}",
            choices, lifetime.Token, pinnedOwner: sourcePin, pages: pages, currentChoiceId: currentId);
        return choice switch { "banner" => NotificationPresentation.BannerAndList, "list" => NotificationPresentation.ListOnly, "off" => NotificationPresentation.Off, _ => null };
    }
    private void HideChangedNotificationBanner(string widget)
    {
        notificationBannerState.RemoveWidget(widget);
        PumpNotificationBanners();
    }
    private static string NotificationModeLabel(NotificationPresentation mode, bool bannerOnly = false) => bannerOnly
        ? mode == NotificationPresentation.BannerAndList ? "On" : "Off"
        : mode switch
    { NotificationPresentation.BannerAndList => "Banner + list", NotificationPresentation.ListOnly => "List only", _ => "Off" };

    private Task ShowNotificationsAsync() => ShowNotificationsAsync(null);

    private Task ShowNotificationsAsync(string? status)
    {
        FocusUtility(ShellUtility.Notifications);
        if (status is not null) utilityPanel?.SetStatus(status);
        return Task.CompletedTask;
    }
    private async Task OpenUtilityNotificationAsync(string selected)
    {
        if (browserOwner is not { } browsers) return;
        var inbox = browsers.Notifications;
        if (!long.TryParse(selected, out var id) || retired) return;
        var opened = await inbox.OpenWithDispositionAsync(id, async entry =>
        {
            if (ReferenceEquals(entry.Owner, appUpdateNotificationOwner) && owner is { } updateOwner)
                return Disposition(await InvokeIntentCoreAsync(prepareNotification: updateOwner.Session.PrepareAppUpdateIntentAsync));
            if (entry.Available && entry.Owner is WidgetRail.WidgetPresentationSession.WidgetPresentationNotification { IntentToken: not null } notification && owner is { } current)
                return Disposition(await InvokeIntentCoreAsync(prepareNotification: token => current.Session.PrepareNotificationIntentAsync(notification, token)));
            if (owner is { } nativeOwner && browsers.TryGetNativeNotificationIntent(entry, out var nativeIntent))
            {
                bool Current() => browsers.TryGetNativeNotificationIntent(entry, out var currentIntent) && currentIntent == nativeIntent;
                if (await InvokeIntentCoreAsync(prepareNotification: token => nativeOwner.Session.PrepareWebNotificationIntentAsync(entry.Widget, nativeIntent!, token),
                    notificationCurrent: Current)) return NotificationActivationDisposition.Handled;
                if (!Current()) return NotificationActivationDisposition.Unavailable;
            }
            if (!entry.Available || entry.Owner is not BrowserSurface source || retired) return NotificationActivationDisposition.Unavailable;
            if (source.XamlRoot is { } root && pins.FirstOrDefault(pin=>pin.WidgetId==entry.Widget && pin.IsCurrent &&
                ReferenceEquals(root,pin.Window.AutomationRoot.XamlRoot)) is { } target)
            {
                if(!ReferenceEquals(pinned,target))ExitPinnedInteraction(restoreMain:false);
                pinned=target;
                await EnterPinnedAsync();
                return Disposition(PinnedInputActive && await browsers.FocusNotificationSourceAsync(source));
            }
            await SelectAsync(entry.Widget, enterWidget: true);
            return Disposition(!retired && foreground && await browsers.FocusNotificationSourceAsync(source));
        }, async entry =>
        {
            if (retired || !visible || !catalogItems.Any(widget => widget.Id == entry.Widget)) { inbox.Dismiss(entry.Id); return false; }
            await SelectAsync(entry.Widget, enterWidget: true);
            return !retired && activeWidget == entry.Widget && !RecoveryVisible;
        });
        if (!opened && !retired && visible && !HostChoiceActive)
            await ShowNotificationsAsync(inbox.Find(id) is null ? "This notification is no longer available." : "Couldn't open the widget. You can try again later.");
        static NotificationActivationDisposition Disposition(bool activated) => activated
            ? NotificationActivationDisposition.SourceActivated : NotificationActivationDisposition.Unavailable;
    }
    private HostDialogChoice NotificationChoice(NotificationEntry entry)
    {
        var name = catalogItems.FirstOrDefault(widget => widget.Id == entry.Widget)?.Name ?? entry.Widget;
        return new(entry.Id.ToString(CultureInfo.InvariantCulture), $"{name}{(entry.Available ? "" : " · Session ended")}\n{entry.Title}\n{entry.Body}\n{entry.Content?.Metadata}", entry.ContentRevision);
    }
}
