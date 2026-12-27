using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Outcome of an explicit user action that could not continue through consent.</summary>
public enum WidgetPermissionIssue { Cancelled, Denied, Unavailable, CheckFailed, Inactive }

public static class WidgetPermissionFeedback
{
    public static string DefaultMessage(this WidgetPermissionIssue issue) => issue switch
    {
        WidgetPermissionIssue.Cancelled => "Permission request cancelled. Nothing was changed.",
        WidgetPermissionIssue.Denied => "Access was not allowed. Select the action again to request access.",
        WidgetPermissionIssue.CheckFailed => "Access could not be checked. Try again or review this widget's permissions in Settings.",
        WidgetPermissionIssue.Inactive => "Open the widget and try the action again.",
        _ => "Permission approval is unavailable. Try again from the open widget or review its permissions in Settings.",
    };
}

public abstract partial class Widget
{
    private const string PermissionOperation = "permissions.action";

    /// <summary>True while a consent request or its continuation is in progress.</summary>
    protected bool PermissionRequestPending => Operations.IsBusy(PermissionOperation);

    /// <summary>
    /// Call only for a deliberate action. A prompt runs outside the input queue.
    /// For a changing target, pass an eligibility check and revalidate domain identity
    /// inside the action itself. The broker still authorizes every capability call.
    /// </summary>
    protected async ValueTask RunPermissionActionAsync(
        IReadOnlyList<string> capabilities,
        Func<CancellationToken, ValueTask> action,
        Action<WidgetPermissionIssue> feedback,
        CancellationToken cancellationToken = default,
        Action? granted = null,
        IReadOnlyList<string>? requestCapabilities = null,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(feedback);
        cancellationToken.ThrowIfCancellationRequested();
        if (isCurrent?.Invoke() == false) return;
        if (capabilities.Count == 0) { await action(cancellationToken); return; }
        if (PermissionRequestPending) return;
        if (!IsActive) { feedback(WidgetPermissionIssue.Inactive); return; }

        var active = ActiveCancellationToken;
        var permissions = HostServices.Permissions;
        var required = capabilities.ToArray();
        var requested = requestCapabilities?.ToArray() ?? required;
        if (requestCapabilities != null &&
            (!new WidgetPermissionQuery(requested).IsWellFormed() ||
             required.Any(id => !requested.Contains(id, StringComparer.Ordinal))))
            throw new ArgumentException("The consent request must include every required capability.", nameof(requestCapabilities));
        bool Current() => !active.IsCancellationRequested && !cancellationToken.IsCancellationRequested &&
            isCurrent?.Invoke() != false;

        IReadOnlyList<WidgetPermissionStatus> states;
        try { states = await permissions.CheckAsync(required, cancellationToken).ConfigureAwait(false); }
        catch (WidgetCapabilityException)
        {
            if (Current()) feedback(WidgetPermissionIssue.CheckFailed);
            return;
        }
        if (!Current()) return;
        if (states.All(state => state.State == WidgetPermissionState.Granted))
        {
            await action(cancellationToken).ConfigureAwait(false);
            return;
        }

        var operation = Operations.RunSingleFlight(PermissionOperation, async context =>
        {
            if (!Current()) return;
            WidgetPermissionOutcome outcome;
            try { outcome = await permissions.RequestAsync(requested, context.CancellationToken).ConfigureAwait(false); }
            catch (WidgetCapabilityException)
            {
                if (Current()) feedback(WidgetPermissionIssue.CheckFailed);
                return;
            }
            if (!context.IsCurrent || !Current()) return;
            if (outcome == WidgetPermissionOutcome.Granted)
            {
                granted?.Invoke();
                if (Current()) await action(context.CancellationToken).ConfigureAwait(false);
                return;
            }
            feedback(outcome switch
            {
                WidgetPermissionOutcome.Cancelled => WidgetPermissionIssue.Cancelled,
                WidgetPermissionOutcome.Denied => WidgetPermissionIssue.Denied,
                _ => WidgetPermissionIssue.Unavailable
            });
        });
        if (!operation.IsAccepted && Current()) feedback(WidgetPermissionIssue.Unavailable);
    }
}
