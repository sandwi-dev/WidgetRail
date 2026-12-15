using WidgetRail.Samples.PlayniteLibrary;
using WidgetRail.WidgetSdk;

namespace PlayniteLibraryCommunityApplication.Tests;

[TestClass]
public sealed class PackageStateTests
{
    [TestMethod]
    public async Task OrganizationStateIsRevisionedRestartSafeAndConflictBounded()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "organization.json");
        var gameId = "00000000-0000-0000-0000-000000000001";
        var first = new PlayniteLibraryStateFileStore(path);
        var expected = PlayniteLibraryPrivateState.Empty with
        {
            Items = [new(gameId, "Game", "Playnite")],
            ProvenSources = ["Playnite"],
        };

        var mutation = await first.WriteAsync(expected, 0, CancellationToken.None);
        Assert.AreEqual(1L, mutation.Revision);

        var restarted = new PlayniteLibraryStateFileStore(path);
        var actual = await restarted.ReadAsync(CancellationToken.None);
        Assert.IsTrue(actual.Exists);
        Assert.AreEqual(1L, actual.Revision);
        Assert.AreEqual(gameId, actual.Value!.Items.Single().SavedId);
        Assert.AreEqual("Playnite", actual.Value.ProvenSources.Single());

        var conflict = await Assert.ThrowsExactlyAsync<WidgetCapabilityException>(
            async () => await restarted.WriteAsync(
                PlayniteLibraryPrivateState.Empty, 0, CancellationToken.None));
        Assert.AreEqual("state_conflict", conflict.ErrorCode);
    }

    [TestMethod]
    public async Task RetiredTrailerSettingDoesNotBlockChangesToPlayingCards()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "organization.json");
        var store = new PlayniteLibraryStateFileStore(path);
        await File.WriteAllTextAsync(path, """
            {"schemaVersion":1,"revision":2703,"state":{"version":5,"items":[],
              "playTrailerPreviews":true,"nextActivityCount":1,"hiddenPlayingCards":10,
              "provenSources":["Steam"],"experienceId":"retired"}}
            """);
        var original = await store.ReadAsync(default);
        Assert.AreEqual(2703L, original.Revision);
        Assert.AreEqual(1, original.Value!.NextActivityCount);
        await store.WriteAsync(original.Value with { NextActivityCount = 0, HideTrailers = true, DisableTrailerAutoplay = true }, original.Revision, default);
        var saved = await new PlayniteLibraryStateFileStore(path).ReadAsync(default);
        Assert.AreEqual(2704L, saved.Revision);
        Assert.AreEqual(0, saved.Value!.NextActivityCount);
        Assert.IsTrue(saved.Value.HideTrailers);
        Assert.IsTrue(saved.Value.DisableTrailerAutoplay);
        Assert.AreEqual((PlayingCardKind)10, saved.Value.HiddenPlayingCards);
        Assert.AreEqual("Steam", saved.Value.ProvenSources.Single());
        var json = await File.ReadAllTextAsync(path);
        Assert.IsFalse(json.Contains("playTrailerPreviews", StringComparison.Ordinal));
        await File.WriteAllTextAsync(path, json.Replace("nextActivityCount", "futurePreference", StringComparison.Ordinal));
        await Assert.ThrowsExactlyAsync<System.Text.Json.JsonException>(async () => await store.ReadAsync(default));
    }

    [TestMethod]
    public void ApplicationPathsOwnOnlyPackageOrganizationState()
    {
        var properties = typeof(PlayniteLibraryApplicationPaths).GetProperties()
            .Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "Root", "StateFile" }, properties);
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "samples",
            "PlayniteLibraryWidget", "Application", "PlayniteLibraryApplicationPaths.cs"));
        Assert.IsFalse(source.Contains("PlatformSettings", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("sources.json", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("saved-id.key", StringComparison.Ordinal));
    }

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null &&
               !(File.Exists(Path.Combine(current.FullName, "README.md")) &&
                 File.Exists(Path.Combine(current.FullName, "docs", "README.md")) &&
                 File.Exists(Path.Combine(current.FullName, "global.json"))))
            current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException(
            "Repository root is unavailable.");
    }

    private sealed class TestDirectory : IDisposable
    {
        internal TestDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "wrail-playnite-library-app-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
