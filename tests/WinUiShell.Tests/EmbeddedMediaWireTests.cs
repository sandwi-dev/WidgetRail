using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.WidgetProtocol;

namespace WinUiShell.Tests;

[TestClass]
public sealed class EmbeddedMediaWireTests
{
    [TestMethod]
    public void ResumeRequiresTheSamePreviouslyPlayingPausedDocumentAndConsumesStaleRequests()
    {
        var transport = new EmbeddedMediaTransport("session");
        using var initialize = JsonDocument.Parse(transport.Initialize());
        var message = new JsonObject
        {
            ["type"] = "ready", ["eventSequence"] = 1, ["commandSequence"] = 0,
            ["commandId"] = initialize.RootElement.GetProperty("commandId").GetInt64(),
            ["focus"] = "main", ["playing"] = false,
            ["bounds"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = 80, ["height"] = 80 },
        };
        foreach (var key in new[] { "environmentGeneration", "surfaceGeneration", "sessionGeneration", "controllerGeneration", "documentGeneration" })
            message[key] = initialize.RootElement.GetProperty(key).GetInt64();
        Assert.IsTrue(transport.TryAccept(message.ToJsonString(), out _));
        void Observe(int revision, string state, string item = "song")
        {
            message["type"] = "media";
            message["commandId"] = 0;
            message["commandSequence"] = 0;
            if (item != transport.MediaKey)
            {
                using var cue = JsonDocument.Parse(transport.Dispatch(new EmbeddedMediaPlaybackCommand
                    { Kind = EmbeddedMediaPlaybackCommandKind.Cue, Sequence = revision * 10, MediaKey = item })!);
                message["commandId"] = cue.RootElement.GetProperty("commandId").GetInt64();
                message["commandSequence"] = revision * 10;
            }
            message["eventSequence"] = revision;
            message["playing"] = state == "playing";
            message["mediaKey"] = item;
            message["playbackState"] = state;
            message["positionSeconds"] = 1;
            message["durationSeconds"] = 200;
            message["volume"] = .5;
            Assert.IsTrue(transport.TryAccept(message.ToJsonString(), out _));
        }
        string? Resume(long sequence, string item = "song") => transport.Dispatch(new EmbeddedMediaPlaybackCommand
            { Kind = EmbeddedMediaPlaybackCommandKind.Resume, Sequence = sequence, MediaKey = item });
        Observe(2, "paused");
        Assert.IsNull(Resume(21));
        Observe(3, "playing");
        Assert.IsNull(Resume(22));
        Observe(4, "paused", "another");
        Assert.IsNull(Resume(41, "another"));
        Observe(5, "playing");
        Observe(6, "paused");
        Assert.IsNull(Resume(50));
        Assert.IsNull(Resume(51, "another"));
        using var command = JsonDocument.Parse(Resume(52)!);
        Assert.AreEqual("resume", command.RootElement.GetProperty("command").GetString());
    }

    [TestMethod]
    public void NativeJsonPreservesAuthorityNumbersAndOmitsAbsentPlaybackFields()
    {
        var transport = new EmbeddedMediaTransport("session");
        using var initialize = JsonDocument.Parse(transport.Initialize());
        Assert.AreEqual("initialize", initialize.RootElement.GetProperty("command").GetString());
        Assert.IsFalse(initialize.RootElement.TryGetProperty("mediaKey", out _));
        var ready = new JsonObject
        {
            ["type"] = "ready", ["eventSequence"] = 1, ["commandSequence"] = 0,
            ["commandId"] = initialize.RootElement.GetProperty("commandId").GetInt64(),
            ["focus"] = "main", ["playing"] = false,
            ["bounds"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = 40, ["height"] = 40 },
        };
        foreach (var key in new[] { "environmentGeneration", "surfaceGeneration", "sessionGeneration", "controllerGeneration", "documentGeneration" })
            ready[key] = initialize.RootElement.GetProperty(key).GetInt64();
        Assert.IsTrue(transport.TryAccept(ready.ToJsonString(), out _));
        const long sequence = 9007199254740991;
        var command = transport.Dispatch(new EmbeddedMediaPlaybackCommand
            { Kind = EmbeddedMediaPlaybackCommandKind.SetVolume, Sequence = sequence, MediaKey = "song", Volume = .375 });
        Assert.IsNotNull(command);
        using var encoded = JsonDocument.Parse(command);
        var root = encoded.RootElement;
        Assert.AreEqual("volume", root.GetProperty("command").GetString());
        Assert.AreEqual(sequence, root.GetProperty("commandSequence").GetInt64());
        Assert.AreEqual(.375, root.GetProperty("volume").GetDouble());
        Assert.AreEqual(JsonValueKind.Number, root.GetProperty("volume").ValueKind);
        Assert.IsFalse(root.TryGetProperty("positionSeconds", out _));
        Assert.IsFalse(root.TryGetProperty("muted", out _));
        Assert.IsNull(transport.Dispatch(EmbeddedMediaCommand.Activate));
    }
}
