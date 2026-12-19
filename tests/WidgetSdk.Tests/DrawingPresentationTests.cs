using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class DrawingPresentationTests
{
    internal static Task Contract()
    {
        var commands = new DrawingCommand[] { new(DrawingVerb.Move, 2, 6), new(DrawingVerb.Cubic, 94, 10, 28, 14, 40, 15),
            new(DrawingVerb.Line, 94, 18), new(DrawingVerb.Close) };
        var path = new DrawingLayer("curve", DrawingShape.Path, DrawingPaint.Foreground, Commands: commands);
        var layers = new DrawingLayer[] { path, new("dot", DrawingShape.Ellipse, DrawingPaint.Text, Width: 3, Height: 3) };
        var element = UI.Drawing(new(100, 20, layers), "drawing");
        layers[0] = null!;
        commands[0] = null!;
        var before = new WidgetView(element).CreateSnapshot("drawing-test", 1);
        var node = before.Root;
        var drawing = node.Drawing!;
        Check(before.ProtocolVersion == ProtocolConstants.DrawingVersion && !node.IsFocusable &&
            WinUiPresentationContract.Validate(before).Count == 0, "Version, aliasing or focus");
        var saved = SnapshotJson.Serialize(before);
        Check(SnapshotJson.Deserialize(saved).Root.Drawing!.Layers[0].Commands![0].Verb == DrawingVerb.Move, "Move lost");
        Check(ViewSnapshotValidator.Validate(before with { ProtocolVersion = before.ProtocolVersion - 1 })
            .Any(e => e.Code == "feature_requires_version"), "Old protocol accepted a drawing");
        Check(Invalid(node with { ActionId = "act" }) && Invalid(node with { Kind = ViewNodeKind.Spacer }) &&
            Invalid(node with { Children = [new() { Id = "child", Kind = ViewNodeKind.Spacer }] }), "Passive owner");
        path = drawing.Layers[0];
        var after = before with { Sequence = 2, Root = node with {
            Drawing = drawing with { Layers = [path with { X = 3, Opacity = .6 }] } } };
        var generation = new string('f', 32);
        var batch = WidgetPresentationDiff.Create(before, after, generation, 1, PresentationUpdateCapabilities.Current,
            WidgetPresentationTransactionKind.IncrementalUpdate).Update!;
        var roundtrip = PresentationUpdateJson.Deserialize(PresentationUpdateJson.Serialize(batch));
        Check(SnapshotJson.Serialize(PresentationUpdateMaterializer.Apply(before, roundtrip, generation))
            .SequenceEqual(SnapshotJson.Serialize(after)), "Drawing diff diverged");
        Check(PresentationPropertyMetadata.Impact(PresentationProperty.Drawing) == PresentationPropertyImpact.Paint, "Unexpected layout");
        var bad = new DrawingDefinition[]
        {
            drawing with { Width = 0 }, drawing with { Height = double.NaN }, drawing with { Horizontal = GridCellAlignment.Stretch },
            drawing with { Layers = [path, path] }, drawing with { Layers = [path with { X = double.PositiveInfinity }] },
            drawing with { Layers = [path with { X = 201 }] }, drawing with { Layers = [path with { Stroke = (DrawingPaint)99 }] },
            drawing with { Layers = [path with { Shape = (DrawingShape)99 }] },
            drawing with { Layers = [path with { Commands = [new(DrawingVerb.Line)] }] },
            drawing with { Layers = [path with { Commands = [new(DrawingVerb.Move), new(DrawingVerb.Close)] }] },
            drawing with { Layers = [path with { Commands = [new(DrawingVerb.Move), new(DrawingVerb.Line), new(DrawingVerb.Close), new(DrawingVerb.Line)] }] },
            drawing with { Layers = [path with { Commands = [new(DrawingVerb.Move), new((DrawingVerb)77)] }] },
            drawing with { Layers = [path with { Commands = [new(DrawingVerb.Move), new(DrawingVerb.Cubic, X1: double.NaN)] }] },
            drawing with { Stretch = (DrawingStretch)99 }, Many(2049)
        };
        foreach (var entry in bad)
        {
            var invalidNode = node with { Drawing = entry };
            Check(Invalid(invalidNode), "Invalid drawing admitted");
            Check(PresentationUpdateValidator.Validate(roundtrip with { Operations = [
                new() { Kind = PresentationUpdateOperationKind.ReplaceSubtree, TargetId = node.Id, Subtree = invalidNode }
            ] }).Any(e => e.Code == "invalid_drawing"), "Invalid subtree update admitted");
        }
        var op = roundtrip.Operations.Single();
        var invalid = roundtrip with { Operations = [op with { Properties = [
            new(PresentationProperty.Drawing, JsonSerializer.SerializeToElement(bad[3], JsonSerializerOptions.Web))] }] };
        try { PresentationUpdateMaterializer.Apply(before, invalid, generation); throw new Exception("Invalid update accepted"); }
        catch (ProtocolValidationException) { }
        Check(saved.SequenceEqual(SnapshotJson.Serialize(before)), "Rejected update mutated presentation");
        Check(!Invalid(node with { Drawing = Many(512) }), "Original scene rejected");
        foreach (var stretch in Enum.GetValues<DrawingStretch>())
        {
            var fitted = new WidgetView(UI.Drawing(drawing with { Stretch = stretch, FixedStroke = true }, "scene"))
                .CreateSnapshot("fit", 1);
            Check(fitted.ProtocolVersion == 158 && fitted.Root.Drawing!.Stretch == stretch &&
                fitted.Root.Drawing.FixedStroke && !fitted.Root.IsFocusable, "Responsive scene contract");
        }
        var seek = UI.Scrubber(TimeSpan.FromSeconds(4), TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1),
            "seek", "position", "Position");
        var ink = element.AsSliderTrack(seek.SliderId);
        var view = new WidgetView(UI.Stack("player", ink, seek)).CreateSnapshot("track", 1);
        var decoded = SnapshotJson.Deserialize(SnapshotJson.Serialize(view));
        Check(view.ProtocolVersion == 158 && decoded.Root.Children[0].Drawing?.SliderTrack == new DrawingSliderTrack(seek.SliderId) &&
            ViewSnapshotValidator.Validate(decoded).Count == 0, "Track binding and version");
        Check(ViewSnapshotValidator.Validate(view with { ProtocolVersion = 157 }).Any(e => e.Code == "feature_requires_version"),
            "Track without responsive drawing support");
        Check(!new RailIcon(view.Root.Children[0], "Seek").IsValid(), "Rail admitted a slider reference");
        foreach (var id in new[] { "absent", "position", "drawing" })
        {
            var wrong = node with { Drawing = drawing with { SliderTrack = new(id) } };
            Check(ViewSnapshotValidator.Validate(view with { Root = view.Root with { Children = [wrong, view.Root.Children[1]] } })
                .Any(e => e.Code == "invalid_slider_track"), "Invalid target " + id);
        }
        var scoped = view.Root.Children[1] with { InputScopeId = "another" };
        Check(ViewSnapshotValidator.Validate(view with { Root = view.Root with { Children = [view.Root.Children[0], scoped] } })
            .Any(e => e.Code == "invalid_slider_track"), "Cross-scope binding");
        var progress = new WidgetView(UI.Stack("player", element.AsSliderTrack(seek.SliderId),
            UI.Scrubber(TimeSpan.FromSeconds(6), TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1),
                "seek", "position", "Position"))).CreateSnapshot("track", 2);
        var delta = WidgetPresentationDiff.Create(view, progress, generation, 1, PresentationUpdateCapabilities.Current,
            WidgetPresentationTransactionKind.IncrementalUpdate).Update!;
        Check(!System.Text.Encoding.UTF8.GetString(PresentationUpdateJson.Serialize(delta)).Contains("curve") &&
            SnapshotJson.Serialize(PresentationUpdateMaterializer.Apply(view, delta, generation)).SequenceEqual(SnapshotJson.Serialize(progress)),
            "Position ticks should not send drawing geometry");
        var large = new WidgetView(UI.Drawing(Many(2048), "large")).CreateSnapshot("test", 1);
        Check(large.ProtocolVersion == 158 && Many(2049).ValidationError()!.Contains("2049"), "Large scene or diagnostic");
        var repeated = new WidgetView(UI.Stack("all", Enumerable.Range(0, 8)
            .Select(i => UI.Drawing(Many(2048), "plot." + i)).ToArray())).CreateSnapshot("test", 1);
        Check(repeated.ProtocolVersion == 158, "Extended command count");
        Check(ViewSnapshotValidator.Validate(repeated with { Root = repeated.Root with
            { Children = [.. repeated.Root.Children, node with { Id = "extra", Drawing = Many(2) }] } })
            .Any(e => e.Code == "invalid_drawing" && e.Message.Contains("16384")), "Aggregate bypass");
        var fragmented = Many(2048) with { Layers = [path with { Commands = Enumerable.Range(0, 2048)
            .Select(i => new DrawingCommand(i % 2 == 0 ? DrawingVerb.Move : DrawingVerb.Line, 1, 1)).ToArray() }] };
        Check(ViewSnapshotValidator.Validate(repeated with { Root = repeated.Root with { Children = repeated.Root.Children
            .Take(3).Select(n => n with { Drawing = fragmented }).ToArray() } }).Any(e => e.Message.Contains("path runs")), "Path fragmentation");
        var crowded = drawing with { Layers = Enumerable.Range(0, 64).Select(i => path with { Id = "layer" + i }).ToArray() };
        Check(crowded.IsWellFormed() && !(crowded with { Layers = [.. crowded.Layers, path with { Id = "extra" }] }).IsWellFormed(), "Layer limit");
        var rail = new RailIcon(node with { Drawing = Many(512) }, "Load") { WideRoot = node with { Id = "wide", Drawing = Many(512) }, WideWidth = 150 };
        Check(rail.IsValid() && !(rail with { Root = node with { Drawing = Many(513) } }).IsValid(), "Rail bounds");
        Check(!(rail with { TallRoot = node with { Id = "tall" }, MinimumHeight = 50, PreferredHeight = 60 }).IsValid(), "Tall bypass");
        return Task.CompletedTask;

        bool Invalid(ViewNode root) => ViewSnapshotValidator.Validate(before with { Root = root, ActiveInputScopeId = root.Id }).Count > 0;
        DrawingDefinition Many(int count) => new(100, 20, [path with { Commands =
            [new(DrawingVerb.Move), .. Enumerable.Repeat(new DrawingCommand(DrawingVerb.Line, 10, 10), count - 1)] }]);
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
