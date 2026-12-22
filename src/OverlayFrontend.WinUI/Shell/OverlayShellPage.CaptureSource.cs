using WidgetRail.PlatformBroker;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private async Task ChooseCaptureSourceAsync(HostCaptureSourceRequest request, string? widgetId)
    {
        string? directory = null;
        BridgeSourceDecision? decision = null;
        bool openCatalogue = false;
        var selection = selectionVersion;
        try
        {
            if (activeWidget != widgetId) return;
            async Task<bool> Current(CancellationToken token) => !retired && visible && activeWidget == widgetId && selection == selectionVersion &&
                await owner!.Session.IsCaptureSourceCurrentAsync(request.Id, token) && !retired && visible && activeWidget == widgetId && selection == selectionVersion;
            if (request.Review is { } review)
            {
                if (!foreground || !await Current(lifetime.Token)) return;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(115));
                var recipients = review.Action == "repair"
                    ? await owner!.Session.CaptureSourceRecipientsAsync(request.Id, deadline.Token) : null;
                var response = await ReviewConnectionAsync(review, recipients, deadline.Token);
                if (await Current(deadline.Token) && foreground)
                    (decision, openCatalogue) = response;
                return;
            }
            directory = request.KnownLocation is { } location
                ? await ChooseKnownCaptureSourceAsync(location, Current, lifetime.Token)
                : await PickCaptureCopyDestinationAsync(Current, lifetime.Token, "Link this folder");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!retired) Diagnostics.FrontendFailureLog.Current.Write("capture-source-picker", error); }
        finally
        {
            try
            {
                if (!retired)
                {
                    if (decision is not null)
                        await owner!.Session.CompleteCaptureReviewAsync(request.Id, decision, lifetime.Token);
                    else
                        await owner!.Session.CompleteCaptureSourceAsync(request.Id, directory, lifetime.Token);
                    if (openCatalogue && foreground && visible && selection == selectionVersion && activeWidget == widgetId)
                        await SelectAsync("marketplace");
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { if (!retired) Diagnostics.FrontendFailureLog.Current.Write("capture-source-completion", error); }
        }
    }

    private async Task<(BridgeSourceDecision? Decision, bool Catalogue)> ReviewConnectionAsync(
        HostSourceReview review, BridgeSourceRecipient[]? candidates, CancellationToken token)
    {
        string folder = $"{review.Path}\n{review.Count:N0} entries · {review.PreviousPackageId}";
        async Task<bool> Confirm(string title, string message, string label) =>
            await ShowHostChoiceAsync(title, message,
                (HostDialogChoice[])[new("confirm", label)], token, directDecisionButtons: true) == "confirm";
        switch (review.Action)
        {
            case "repair":
                if (candidates is null) return (null, false);
                var choices = candidates.OrderByDescending(c => c.Identity.PackageId == review.PreviousPackageId)
                    .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(c => new HostDialogChoice("select." + c.WidgetId, c.Name, Value: c.Identity.PackageId))
                    .ToList();
                if (catalogItems.Any(c => c.Id == "marketplace"))
                    choices.Add(new("catalogue", "Open Catalogue", Value: "Return here after installation"));
                var choice = await ShowHostChoiceAsync("Choose a widget",
                    $"{folder}\nSelect an installed widget to manage this folder. If it’s missing, install or enable it first.",
                    choices, token);
                if (choice == "catalogue") return (null, true);
                var target = candidates.SingleOrDefault(c => choice == "select." + c.WidgetId);
                if (target is null) return (null, false);
                var recipient = $"{target.Name} ({target.Identity.PackageId})\nPublisher key · {target.Identity.PublisherId["signed.".Length..]}";
                if (target.Denied)
                {
                    await ShowHostChoiceAsync("Permission denied",
                        $"Review capture library access for {target.Name} under Settings → Widgets → Permissions & configuration.",
                        Array.Empty<HostDialogChoice>(), token);
                    return (null, false);
                }
                if (target.NeedsRead || target.NeedsManage)
                {
                    var access = target.NeedsRead && target.NeedsManage ? "read and manage" : target.NeedsRead ? "read" : "manage";
                    if (!await Confirm("Allow widget access?",
                        $"{recipient}\n\nAllow this widget to {access} your capture library? This permission applies to the entire library. It is saved only if you confirm repair.",
                        "Allow")) return (null, false);
                }
                if (!await Confirm("Repair connection?",
                    $"{folder}\n\nGive folder management access to {recipient}?\n\nThis replaces the previous manager and keeps history, favorites and game links. Missing files stay missing.",
                    "Repair connection")) return (null, false);
                return (new(target, []), false);

            case "disconnect":
                if (!await Confirm("Disconnect capture folder?",
                    $"{folder}\n\nStop indexing and remove this folder’s entries, titles, favorites and game links from the library. Original files stay in place.",
                    "Disconnect")) return (null, false);
                return (new(null, []), false);

            case "cleanup":
                var info = $"{review.Path}\n{review.Skipped:N0} skipped because a file occupies the path or its absence could not be verified. Hidden entries stay untouched.";
                if (review.Missing.Count == 0)
                {
                    await ShowHostChoiceAsync("No missing entries to remove", info,
                        Array.Empty<HostDialogChoice>(), token);
                    return (null, false);
                }
                var selected = new HashSet<string>(StringComparer.Ordinal);
                HostDialogChoice Row(HostMissingCapture item) =>
                    new(item.Id, item.Name, Value: selected.Contains(item.Id) ? "Selected" : "Select");
                HostDialogChoice Next() => new("review", $"Review selected ({selected.Count})");
                var rows = new List<HostDialogChoice> { Next(), new("all", "Select all shown") };
                rows.AddRange(review.Missing.Select(Row));
                if (review.HasMore) info += $"\nShowing the first {review.Missing.Count} missing entries. Run cleanup again for the rest.";
                var result = await ShowHostChoiceAsync("Clean up missing entries", info, rows, token,
                    configure: dialog =>
                    {
                        dialog.ConfigurePreferenceList(closeLabel: "Cancel");
                        dialog.KeepOpenOnChoice = id =>
                        {
                            if (id == "review") return selected.Count == 0;
                            if (id == "all")
                            {
                                if (selected.Count == review.Missing.Count) selected.Clear();
                                else selected.UnionWith(review.Missing.Select(i => i.Id));
                                foreach (var item in review.Missing) dialog.UpdateChoice(Row(item));
                            }
                            else
                            {
                                if (!selected.Add(id)) selected.Remove(id);
                                dialog.UpdateChoice(Row(review.Missing.Single(m => m.Id == id)));
                            }
                            dialog.UpdateChoice(new("all", selected.Count == review.Missing.Count ? "Clear selection" : "Select all shown"));
                            dialog.UpdateChoice(Next());
                            return true;
                        };
                    });
                if (result != "review" || selected.Count == 0 || !await Confirm("Remove missing entries?",
                    $"{review.Path}\n\nRemove {selected.Count:N0} selected entries? Their titles, favorites and game links may be lost even if the files return. No files will be deleted.",
                    "Remove entries")) return (null, false);
                return (new(null, selected.ToArray()), false);

            default: return (null, false);
        }
    }
}
