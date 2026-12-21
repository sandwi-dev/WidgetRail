using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.Shared;

internal sealed record ExportChoice(string Id, string Label, string? Snapshot = null, int? Total = null);
internal sealed record ExportMenu(string Account, ExportChoice[] Choices, string? Warning = null);
internal interface IMusicExportSource
{
    Task<ExportMenu> CollectionsAsync(CancellationToken token);
    Task<MusicTransfer> ReadCollectionAsync(ExportMenu menu, ExportChoice choice, CancellationToken token);
    Task<bool> IsExportAccountAsync(string account, CancellationToken token);
}
internal sealed class TransferProblem(string message) : Exception(message);

// Hosted by the account owner. No account data is sent when the dialog opens.
// A separate, foreground user action prepares exactly one reviewed collection.
internal sealed class MusicExportPanel(string provider, WidgetOperations operations, Action invalidate, IMusicExportSource source)
{
    private const string Lane = "collection.export";
    private const int PageSize = 4;
    private readonly object gate = new();
    private ExportMenu? menu;
    private string? message, ready, ticket, account;
    private byte[]? encoded;
    private int offset;
    private string filter = "";
    private ExportChoice[] choices = [];
    private long revision;
    private bool open, loading;
    private string Key(string id) => "transfer." + revision + "." + id;
    internal bool Open(WidgetIntentRequest request)
    {
        if (!MusicTransfer.Accepts(request, MusicTransfer.Choose(provider))) return false;
        lock (gate)
        {
            if (open) return false;
            open = true;
            Start(null);
        }
        return true;
    }

    internal void Close()
    {
        lock (gate)
        {
            open = false;
            Clear();
            operations.Cancel(Lane);
        }
    }

    private void Clear()
    {
        revision++;
        menu = null;
        filter = "";
        choices = [];
        ready = message = ticket = account = null;
        encoded = null;
        offset = 0;
        loading = false;
    }

    private void Start(ExportChoice? choice)
    {
        var selected = menu;
        Clear();
        var expected = revision;
        loading = true;
        operations.RunLatest(Lane, async context =>
        {
            ExportMenu? result = null;
            string? summary = null, error = null;
            byte[]? bytes = null;
            try
            {
                if (choice == null) result = await source.CollectionsAsync(context.CancellationToken).ConfigureAwait(false);
                else
                {
                    var list = await source.ReadCollectionAsync(selected!,choice,context.CancellationToken).ConfigureAwait(false);
                    if (list.Account != selected!.Account || list.Collection != choice.Id) throw new InvalidDataException();
                    bytes = list.Encode();
                    summary = list.Incomplete
                        ? $"{list.Name}  ·  {list.Tracks.Length:N0} of {list.ReportedCount:N0} entries returned. Review a separate partial copy or retry."
                        : $"{list.Name}  ·  {list.Tracks.Length:N0} entries";
                }
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { return; }
            catch (TransferProblem e) { error = e.Message; }
            catch (InvalidDataException) { error = "This list is incomplete or too large. Try a smaller list or import an account export."; }
            catch (Exception e) when (e is not OutOfMemoryException)
            { error = "Could not read this collection. Check your connection and account access, then retry."; }
            lock (gate)
            {
                if (!context.IsCurrent || !open || expected != revision) return;
                loading = false;
                menu = result;
                choices = result?.Choices ?? [];
                ready = summary;
                encoded = bytes;
                message = error;
                if (encoded != null) { ticket = Guid.NewGuid().ToString("N"); account = selected!.Account; }
            }
            invalidate();
        }, WidgetOperationLifetime.Widget);
    }

    internal bool Action(WidgetActionEvent action)
    {
        if (!action.ActionId.StartsWith("transfer.", StringComparison.Ordinal)) return false;
        if (action.Phase != ControllerEventPhase.Pressed) return true;
        lock (gate)
        {
            if (!open) return true;
            var id = action.ActionId;
            if (id == "transfer.close") Close();
            else if (id == Key("back")) Start(null);
            else if (menu != null)
            {
                if (id == Key("filter"))
                {
                    filter = WidgetPlayerTimeline.Label(action.CommittedText);
                    choices = filter.Length == 0 ? menu.Choices :
                        menu.Choices.Where(c => c.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                    offset = 0;
                    revision++;
                }
                else if (id == Key("prev") && offset > 0) offset -= PageSize;
                else if (id == Key("next") && offset + PageSize < choices.Length) offset += PageSize;
                else
                {
                    for (int i = offset; i < Math.Min(choices.Length,offset+PageSize); i++)
                        if (id == Key("select." + i)) { Start(choices[i]); break; }
                }
            }
        }
        invalidate();
        return true;
    }

    internal WidgetView Present(WidgetView view)
    {
        lock (gate)
        {
            if (!open) return view;
            List<WidgetElement> rows = [];
            var focus = "transfer.close";
            if (loading) rows.Add(UI.LoadingIndicator("transfer.loading"));
            else if (menu is { } current)
            {
                rows.Add(UI.Text("Choose one collection. Only song details are shared.", "transfer.hint"));
                if (current.Warning != null) rows.Add(UI.Text(current.Warning, "transfer.note"));
                if (current.Choices.Length > PageSize)
                {
                    rows.Add(UI.TextEntry(filter,"Filter collections",Key("filter"),"transfer.filter",160));
                    if (choices.Length == 0)
                    {
                        rows.Add(UI.Text("No matching collections. Clear the filter to see all.", "transfer.empty"));
                        focus = "transfer.filter";
                    }
                }
                if (choices.Length > PageSize)
                    rows.Add(UI.Row("transfer.pages", UI.Button("Previous", Key("prev"), "transfer.prev").Disabled(offset == 0),
                        UI.Text($"{offset / PageSize + 1} / {(choices.Length + PageSize - 1) / PageSize}", "transfer.page"),
                        UI.Button("Next", Key("next"), "transfer.next").Disabled(offset + PageSize >= choices.Length)));
                for (int i = offset; i < Math.Min(choices.Length,offset+PageSize); i++)
                {
                    var item = choices[i];
                    var key = Key("select." + i);
                    if (i == offset) focus = key;
                    var type = provider == MusicTransfer.YouTube && item.Id.StartsWith("album.",StringComparison.Ordinal) ?
                        "Album · " : item.Snapshot != null || item.Id.StartsWith("playlist.",StringComparison.Ordinal) ? "Playlist · " : "";
                    rows.Add(UI.Button(WidgetPlayerTimeline.Label(type + item.Label), key, key));
                }
            }
            else
            {
                if (message != null) rows.Add(UI.Text(message, "transfer.error"));
                if (ready != null && ticket != null)
                {
                    rows.Add(UI.Text(ready, "transfer.summary"));
                    rows.Add(UI.Text("Review matches in Music Library before saving. Your original playlist and queue stay unchanged.", "transfer.hint"));
                    focus = "transfer.send";
                    rows.Add(UI.Button("Review in Music Library", "transfer.send", focus)
                        .OpenIntent(WidgetIntentContracts.AddressedFiles, MusicTransfer.Address(provider, new string('0', 32)),
                            WidgetIntentPresentation.OpenWidget).PrepareIntent(ticket).WithIntentFeedback());
                }
                rows.Add(UI.Button(ready == null ? "Retry" : "Choose another", Key("back"), "transfer.back"));
            }
            return view.WithModal(new("transfer", "Import to Music Library", UI.Stack("transfer.items", rows.ToArray()),
                focus,"transfer.close"));
        }
    }

    internal async ValueTask<JsonElement?> PrepareAsync(WidgetFileService files,string key,WidgetIntentRequest request,CancellationToken token)
    {
        byte[] bytes;
        string scope;
        lock (gate)
        {
            if (!open || ticket != key || encoded == null || !MusicTransfer.Accepts(request, WidgetIntentContracts.AddressedFiles))
                return null;
            bytes = encoded;
            scope = account!;
        }
        if (!await source.IsExportAccountAsync(scope, token).ConfigureAwait(false))
        {
            lock (gate)
                if (ticket == key) { Clear(); message = "The account changed. Select a collection again."; }
            invalidate();
            return null;
        }
        var offer = await MusicTransfer.OfferAsync(files,bytes,token).ConfigureAwait(false);
        lock(gate)
            if (open && ticket == key && !token.IsCancellationRequested)
                return MusicTransfer.Address(provider,offer.Id);
        await files.CancelShareOfferAsync(offer.Id,CancellationToken.None).ConfigureAwait(false);
        return null;
    }

    internal bool Completed(WidgetIntentFeedback feedback)
    {
        lock (gate)
        {
            if (feedback.Request.ContractId != WidgetIntentContracts.FileShare || feedback.Request.PreparationKey != ticket || !open)
                return false;
            if (feedback.Status == WidgetIntentStatus.Accepted) Close();
            else message = "Transfer did not finish. Make sure Music Library is installed and enabled.";
        }
        invalidate();
        return true;
    }
}
