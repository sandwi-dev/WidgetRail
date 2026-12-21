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
        "read" when command.Page == 0 => command == new ControllerMappingCommand("read"),
        "read" => command.Page is > 0 and < ControllerMappingSnapshot.PageCountLimit &&
            command.Revision != Guid.Empty && command == new ControllerMappingCommand("read", command.Revision) { Page = command.Page },
        "delete" => command.ProfileId != Guid.Empty && command == new ControllerMappingCommand(
            "delete", command.Revision, command.ProfileId),
        "mode" => command.Mode is { } mode && Enum.IsDefined(mode) &&
            command == new ControllerMappingCommand("mode", command.Revision) { Mode = mode },
        "assign" => command.TargetTicket.HasValue != command.AssignmentId.HasValue &&
            command.TargetTicket != Guid.Empty && command.AssignmentId != Guid.Empty &&
            command == new ControllerMappingCommand("assign", command.Revision, command.ProfileId,
                TargetTicket: command.TargetTicket) { AssignmentId = command.AssignmentId },
        "save" => command.Page == 0 && command.Name is { Length: > 0 and <= 64 } name && name.Trim() == name && !name.Any(char.IsControl) &&
            command.Bindings is { Count: 12 } bindings && ControllerLayout.Buttons.All(source =>
                bindings.TryGetValue(source, out var output) && (!output.HasValue || ControllerLayout.Buttons.Contains(output.Value))) &&
            (command.Controls is null || command.Controls.Matches(bindings)) &&
            !command.DesktopSession && command.Mode is null && command.AssignmentId is null && !command.ClearAssociation &&
            command.TargetTicket != Guid.Empty && command.ReplaceAutomatic != Guid.Empty &&
            (command.TargetTicket.HasValue ? command.ProfileId == Guid.Empty && command.Automatic : !command.ReplaceAutomatic.HasValue),
        // Old apply commands cannot silently acquire persisted mode or app authority.
        _ => false
    };
}
