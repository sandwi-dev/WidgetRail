using WidgetRail.WidgetProtocol;

internal static partial class GalleryTests
{
    internal static async Task SourceReviewInventory()
    {
        await using var fixture = new GalleryFixture();
        await fixture.Start();
        var id = new string('d',32);
        fixture.SharedFolders.Add(new(id, "Screenshots", 405)
        {
            Summary = new("widgetrail.test.photos", true, true, 379, 4)
        });
        fixture.SharedFolders.Add(new(new string('e',32), "Game clips", 0)
        {
            Summary = new("widgetrail.test.video", false, false, 0, 0)
        });
        await fixture.Action("capture-library.sources.open");
        await fixture.Until(() => !fixture.Busy && fixture.Node($"capture-library.sources.{id}.repair") != null);
        Check(ViewSnapshotValidator.Validate(fixture.View()).Count == 0,"Invalid shared inventory");
        Check(fixture.Node($"capture-library.sources.{id}.catalogue")?.Intent?.Payload.GetProperty("packageId").GetString() == "widgetrail.test.photos",
            "Missing manager does not offer its matching catalogue entry");
        Check(fixture.Node($"capture-library.sources.{id}.path")?.Text == "Screenshots", "Friendly name missing");
        Check(fixture.Node($"capture-library.sources.{id}.status")?.Text == "26 available · 379 unavailable · 4 hidden",
            "Summary double-counted hidden records");
        Check(fixture.Node("capture-library.sources." + new string('e',32) + ".repair")?.IsDisabled == true,
            "Offline link can be transferred");
        foreach (var verb in new[] {"repair","cleanup","disconnect"})
        {
            await fixture.Action($"capture-library.sources.{verb}.{id}");
            await fixture.Until(() => !fixture.Busy && fixture.FolderReviews.LastOrDefault()?.Action == verb);
            Check(fixture.FolderReviews.Last().SourceId == id && fixture.SourceRemovals == 0, "Foreign source changed without approval");
        }
    }
}
