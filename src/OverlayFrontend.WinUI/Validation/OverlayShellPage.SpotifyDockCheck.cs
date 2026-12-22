using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private async Task VerifySpotifyPanelAsync(ServiceDockProbe test)
    {
        const string player = "spotify.player.pinned-up-next.";
        const string toggle = player + "play-toggle";
        IEnumerable<ViewNode> MainNodes() => test.Main.CurrentBinding is { } binding ? ServiceNodes(binding.View.Root) : [];
        IEnumerable<ViewNode> PanelNodes() => test.Panel.CurrentBinding is { } binding ? ServiceNodes(binding.View.Root) : [];
        ViewNode[] Rows() => PanelNodes().Where(node =>
            node.ActionId?.StartsWith("spotify.queue.play.", StringComparison.Ordinal) == true).ToArray();
        FrameworkElement? SearchTab() => MainNodes().Where(n => n.ActionId == "spotify.nav.search")
            .Select(n => test.Main.PlayerElementForValidation(n.Id)).FirstOrDefault(element => element != null);
        bool InSearch() => MainNodes().Any(n => n.ActionId == "spotify.nav.search" && n.IsSelected == true) &&
            test.Main.PlayerElementForValidation("spotify.search.query") != null;

        bool PlayerReady(string current, WidgetGlyph glyph) =>
            PanelNodes().Any(n => n.Id == player + "title" && n.Text == current) &&
            PanelNodes().Any(n => n.Id == toggle && n.Glyph == glyph && n.IsBusy != true) &&
            test.Panel.PlayerControlForValidation(toggle) is { IsEnabled: true };
        async Task Preview(string current, int first, WidgetGlyph glyph)
        {
            await test.Wait($"Spotify {current}, first upcoming {first}", () =>
                PlayerReady(current, glyph) && Rows() is { Length: 10 } rows &&
                rows[0].AccessibilityLabel == $"Play Track {first} by Fixture artist" &&
                test.Panel.PlayerElementForValidation(rows[^1].Id) != null);
            test.Check(Rows().Select(row => row.Id).Distinct().Count() == 10,
                $"{current} retained ten distinct queue positions starting at Track {first}");
        }

        // Leave the main view on a non-default page with no queue demand.
        await test.Wait("Spotify connected", () => SearchTab() != null &&
            MainNodes().Any(n => n.Id == "spotify.track-title" && n.Text == "Track 0"));
        var tab = SearchTab()!;
        await NativeContextProbeInput.LeftClickAsync(tab, new(tab.ActualWidth / 2, tab.ActualHeight / 2));
        await test.Wait("Spotify search active", InSearch);
        await test.Hide();
        await test.Reveal();
        await test.Open();
        await Preview("Track 0", 1, WidgetGlyph.Pause);

        await test.WheelToEnd(test.Panel.PlayerControlForValidation(toggle)!);
        var rows = Rows();
        test.Check(rows[1].AccessibilityLabel == rows[^1].AccessibilityLabel && rows[1].ActionId != rows[^1].ActionId,
            "Two matching tracks offer distinct actions");
        await test.Click(test.Panel.PlayerElementForValidation(rows[^1].Id)!);
        // The test service accepts only the suffix starting at position ten.
        await Preview("Track 2", 11, WidgetGlyph.Pause);
        await test.Click(test.Panel.PlayerControlForValidation(toggle)!);
        await Preview("Track 2", 11, WidgetGlyph.Play);
        await test.Click(test.Panel.PlayerControlForValidation(toggle)!);
        await Preview("Track 2", 11, WidgetGlyph.Pause);
        await test.Click(test.Panel.PlayerControlForValidation(player + "next")!);
        await Preview("Track 11", 12, WidgetGlyph.Pause);

        await test.Dismiss();
        await test.Reveal();
        await test.Open();
        await Preview("Track 11", 12, WidgetGlyph.Pause);
        await test.KeyboardRows(Rows().Select(row => row.Id).ToArray());
        await test.Return();
        await test.Wait("Spotify playback and search restored", () => InSearch() &&
            MainNodes().Any(n => n.Id == "spotify.track-title" && n.Text == "Track 11"));
        test.Check(MainNodes().Any(n => n.Id == "spotify.play-toggle" && n.Glyph == WidgetGlyph.Pause),
            "Main stayed on Search and reflected playback beyond the original preview");
    }
}
