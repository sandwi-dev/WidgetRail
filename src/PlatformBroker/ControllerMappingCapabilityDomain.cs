using System.Text.Json;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

internal sealed class ControllerMappingCapabilityDomain(BrokerWidgetIdentity identity,
    Func<ControllerMappingCommand, CancellationToken, ValueTask<ControllerMappingSnapshot>>? execute)
{
    internal async Task<JsonElement> ExecuteAsync(string operation, JsonElement payload, CancellationToken token)
    {
        if (execute is null)
            throw new BrokerException("mapper_unavailable", "Controller profiles are unavailable.");
        if (operation == "profiles.identify")
        {
            var prompt = BrokerJson.ParsePayload<ControllerButtonPrompt>(payload);
            if (prompt is null || prompt.Source is { } source && (!prompt.Remap || !ControllerLayout.Inputs.Contains(source)))
                throw new BrokerException("invalid_payload", "Choose an editable controller button.");
            return BrokerJson.ToElement(await FilePickerRequests.ChooseButtonAsync(identity, prompt, token).ConfigureAwait(false));
        }
        var command = BrokerJson.ParsePayload<ControllerMappingCommand>(payload);
        if (command is null || operation != "profiles." + command.Action || !Valid(command))
            throw new BrokerException("invalid_payload", "Invalid controller profile request.");
        return BrokerJson.ToElement(await execute(command, token).ConfigureAwait(false));
    }

    private static bool Valid(ControllerMappingCommand command) => command.Action switch
    {
        "read" => command == new ControllerMappingCommand("read"),
        "delete" => command.ProfileId != Guid.Empty && command == new ControllerMappingCommand(
            "delete", command.Revision, command.ProfileId),
        "apply" when command.DesktopSession => command == new ControllerMappingCommand(
            "apply", command.Revision, command.ProfileId, DesktopSession: true),
        "apply" => command.TargetTicket is { } ticket && ticket != Guid.Empty &&
            command == new ControllerMappingCommand("apply", command.Revision, command.ProfileId, TargetTicket: ticket),
        "save" => command.Name is { Length: > 0 and <= 64 } && command.Bindings is { Count: 12 } &&
            !command.DesktopSession && (command.Controls is null || command.Controls.Matches(command.Bindings)) &&
            command.TargetTicket != Guid.Empty && command.ReplaceAutomatic != Guid.Empty &&
            !(command.ClearAssociation && command.TargetTicket.HasValue) &&
            (command.ReplaceAutomatic is null || command.Automatic),
        _ => false
    };
}
