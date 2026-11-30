using System.Buffers.Binary;
using WidgetRail.WidgetSdk;
using WidgetRail.Samples.PlayniteLibrary;

namespace PlayniteLibraryCommunityApplication.Tests;

public sealed partial class PackageRuntimeTests
{
    [TestMethod]
    public async Task TransparentWordmarkIsSizedToVisiblePixelsWithoutChangingTheSource()
    {
        using var directory = new TestDirectory();
        var original = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAIAAAABACAYAAADS1n9/AAAAYElEQVR4nO3S0QnAQAhEQU3/PZsO8hW4w50pQGR5VQAAAAAAAAAAAMAGXUvMzPx5r7vXbPPlOf0AZwkgnADCCSCcAMIJIJwAwgkgnAAAAAAAAAAAAAAAAAAAAAAAAOpWL/C3BBR4uHQXAAAAAElFTkSuQmCC");
        var path = Path.Combine(directory.Path, "Logo.png");
        await File.WriteAllBytesAsync(path, original);
        var client = new FakeLibraryClient(3) { SupportsLocalGameMedia = true };
        await using var service = Service(directory.Path, client);
        var query = await service.CaptureQueryAsync(AllGames, new(PlayniteLibraryQueryScope.Home), true, default);
        var row = query.ReadRange(0, 1)[0];
        var id = row.Item.Value.SavedId;
        var logo = new WidgetArtworkHandle(row.Item.Presentation.Artwork.Find(WidgetAppLibraryArtworkRole.Logo)!.Handle);
        var calls = client.ResolveCalls;
        client.GameResolveHandler = (requested, _) => ValueTask.FromResult<PlayniteBridgeGame?>(client.Games.Single(g => g.Id == requested)
            with { LocalMedia = requested == id ? new(path, null, null, "abc-10") : null });
        Assert.AreEqual(0, calls, "Listing posters should never fetch game details for logos.");
        var resolve = client.GameResolveHandler!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GameResolveHandler = async (requested, token) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
            return await resolve(requested, token);
        };
        var read = query.ResolveArtworkSourceAsync(row, logo, default).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsFalse(read.IsCompleted, "Pending metadata must not complete the artwork demand as missing.");
        release.SetResult();
        var result = await read;
        Assert.AreEqual(calls + 1, client.ResolveCalls);
        Assert.IsNotNull(await query.ResolveArtworkSourceAsync(row, logo, default));
        Assert.AreEqual(calls + 1, client.ResolveCalls, "Revisiting the game reuses its bounded artwork cache.");
        if (query.Count > 1)
        {
            var other = query.ReadRange(1, 1)[0];
            Assert.IsNull(await query.ResolveArtworkSourceAsync(other, logo, default), "Each row owns only its own logo");
            var otherLogo = other.Item.Presentation.Artwork.Find(WidgetAppLibraryArtworkRole.Logo)!;
            Assert.IsNull(await query.ResolveArtworkSourceAsync(other, new(otherLogo.Handle), default), "Confirmed missing logo");
        }
        var details = await service.GetGameDetailsAsync(id, default);
        var detailLogo = details!.Item.Presentation.Artwork.Find(WidgetAppLibraryArtworkRole.Logo)!;
        Assert.IsNotNull(await service.ResolveArtworkSourceAsync(new(detailLogo.Handle), default));
        var missing = await service.GetGameDetailsAsync(client.Games.First(g => g.Id != id).Id, default);
        Assert.IsNull(missing!.Item.Presentation.Artwork.Find(WidgetAppLibraryArtworkRole.Logo));
        await service.ResetConnectionCacheAsync();
        Assert.IsNull(await query.ResolveArtworkSourceAsync(row, logo, default));
        Assert.IsInstanceOfType<WidgetEncodedArtwork>(result);
        var png = ((WidgetEncodedArtwork)result!).Bytes;
        Assert.AreEqual(22, BinaryPrimitives.ReadInt32BigEndian(png.Span[16..]));
        Assert.AreEqual(12, BinaryPrimitives.ReadInt32BigEndian(png.Span[20..]));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
    }
}
