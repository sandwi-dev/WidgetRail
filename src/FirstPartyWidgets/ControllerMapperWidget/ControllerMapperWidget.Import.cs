using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

public sealed partial class ControllerMapperWidget
{
    private void Import(ControllerMappingSnapshot data, Draft editor)
    {
        var operation = Operations.RunLatest("mapper.operation", async context =>
        {
            model.Set(new(data, editor, Busy: true));
            var token = context.CancellationToken;
            ImportReview? review = null;
            string? message = null;
            try
            {
                var files = await HostServices.Files.ChooseAsync(new("Import PadForge profile", false)
                    { CommitLabel = "Import" }, token);
                if (files.Count == 0) return;
                var file = files[0];
                try
                {
                    if (!file.Name.EndsWith(".pfprofile", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    await using var stream = await HostServices.Files.OpenReadAsync(file, token);
                    review = await PadForgeImport.ReadAsync(stream, token);
                }
                finally
                {
                    try { await HostServices.Files.ReleaseAsync(file, CancellationToken.None); }
                    catch (WidgetCapabilityException) { }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                review = null;
                message = error is NotSupportedException
                    ? "Older PadForge layouts are unsupported. Export a new .pfprofile."
                    : "Couldn’t read this file. Choose a valid .pfprofile up to 8 MiB.";
            }
            finally
            {
                // Publish one interactive result after custody ends. A visible slot list while
                // Busy is still true drops the user's first selection.
                model.UpdateIfCurrent(context, s => s with
                    {
                        Busy = false, Message = message, Import = review,
                        Panel = review is null ? Panel.None : review.Slots.Length == 1 ? Panel.Import : Panel.Slots
                    });
            }
        });
        if (!operation.IsAccepted && IsActive)
            model.Update(s => s with { Message = "Couldn’t start this action. Try again." });
    }

    private bool HandleImport(State state, string id)
    {
        var review = state.Import!;
        if (state.Panel == Panel.Slots && id.StartsWith("slot.", StringComparison.Ordinal) &&
            int.TryParse(id[5..], out var slot) && (uint)slot < review.Slots.Length)
            model.Set(state with { Import = review with { Selected = slot }, Panel = Panel.Import, InputIndex = 0 });
        else if (state.Panel == Panel.Import && id.StartsWith("input.", StringComparison.Ordinal) &&
            int.TryParse(id[6..], out var index) && (uint)index < review.Slot.Inputs.Length)
            model.Set(state with { InputIndex = index, Panel = Panel.Inputs });
        else if (state.Panel == Panel.Inputs && id == "import.identify") Identify();
        else if (state.Panel == Panel.Inputs && id.StartsWith("physical.", StringComparison.Ordinal))
        {
            ControllerButton? key = null;
            if (id != "physical.skip")
            {
                if (!TryButton(id[9..], out var selected) ||
                    ControllerLayout.IsTrigger(selected) && review.Slot.Inputs[state.InputIndex].Desktop is null ||
                    review.Slot.Inputs.Any(i => i.Source == selected)) return true;
                key = selected;
            }
            model.Set(state with { Import = review.Identify(state.InputIndex, key), Panel = Panel.Import, Message = null });
        }
        else if (state.Panel == Panel.Import && id == "accept" && review.Slot.CanImport)
        {
            var data = state.Data!;
            var name = Reserved(review.Name) || data.Profiles.Any(p => string.Equals(p.Name, review.Name, StringComparison.OrdinalIgnoreCase))
                ? NextName(data) : review.Name;
            model.Set(new(data, Draft.Copy(review.Slot.Layout(), name), Panel.Edit));
        }
        else return false;
        return true;
    }

    private static WidgetModal ImportDialog(State state, ControllerMappingSnapshot data)
    {
        var review = state.Import!;
        var rows = new List<WidgetElement>();
        string title;
        if (state.Panel == Panel.Slots)
        {
            title = "Choose one controller";
            for (var i = 0; i < review.Slots.Length; ++i)
            {
                var slot = review.Slots[i];
                rows.Add(UI.Button($"Slot {slot.Number}  ·  {slot.Inputs.Length + slot.StickCount} compatible inputs", "slot." + i, "slot." + i));
            }
        }
        else if (state.Panel == Panel.Inputs)
        {
            title = "Identify " + review.Slot.Inputs[state.InputIndex].Description;
            if (state.Message is { } message) rows.Add(UI.Text(message, "input.warning").Classes("mapper-danger"));
            rows.Add(UI.Button("Press a button", "import.identify", "import.identify"));
            var choices = review.Slot.Inputs[state.InputIndex].Desktop.HasValue ? ControllerLayout.Inputs : ControllerLayout.Buttons;
            foreach (var key in choices.Where(b => !review.Slot.Inputs.Any(input => input.Source == b)))
                rows.Add(UI.Button(Name(key, data), "physical." + key, "physical." + key));
            rows.Add(UI.Button("Skip this binding", "physical.skip", "physical.skip"));
        }
        else
        {
            title = review.Name;
            rows.Add(UI.Text("Review detected controls and identify numbered inputs. Unmatched controls stay unchanged.", "mapping.intro"));
            if (review.Slot.Left != StickAction.Controller)
                rows.Add(UI.Text("Left stick  →  " + review.Slot.Left, "mapping.left"));
            if (review.Slot.Right != StickAction.Controller)
                rows.Add(UI.Text("Right stick  →  " + review.Slot.Right, "mapping.right"));
            foreach (var warning in review.Slot.Warnings)
                rows.Add(UI.Text(warning, "warning." + rows.Count).Classes("mapper-muted"));
            if (review.Slot.CanImport)
                rows.Add(UI.Button("Create draft", "accept", "import.accept").Classes("map-primary"));
            else if (review.Slot.Inputs.Length == 0)
                rows.Add(UI.Text("No compatible assignments.", "mapping.empty"));
            for (var i = 0; i < review.Slot.Inputs.Length; ++i)
            {
                var item = review.Slot.Inputs[i];
                var source = item.Source is null ? "Identify" : Name(item.Source, data);
                if (!item.Description.StartsWith("Gamepad ", StringComparison.Ordinal) || item.Source is null)
                    source = item.Description + "  ·  " + source;
                rows.Add(UI.Button(source + "  →  " + (item.Desktop?.Label ?? Name(item.Output, data)), "input." + i, "input." + i));
            }
        }
        var canGoBack = state.Panel == Panel.Inputs || state.Panel == Panel.Import && review.Slots.Length > 1;
        rows.Add(UI.Button(canGoBack ? "Back" : "Cancel", "dismiss", "import.cancel"));
        var first = state.Panel switch
        {
            Panel.Slots => "slot." + review.Selected,
            Panel.Import when review.Slot.Inputs.Length > 0 => "input." + state.InputIndex,
            _ => rows.OfType<ButtonElement>().First().Id
        };
        // Each slot has its own focus history. A slot with no compatible inputs
        // focuses Back, which must not override another slot's first binding.
        var id = state.Panel switch
        {
            Panel.Slots => "dialog.slots",
            Panel.Inputs => $"dialog.inputs.{review.Slot.Number}.{state.InputIndex}",
            _ => $"dialog.import.{review.Slot.Number}"
        };
        return new(id, title, UI.Stack(id + ".body", rows.ToArray()).Classes("map-options"),
            first, "dismiss") { StyleClass = "map-dialog" };
    }
}
