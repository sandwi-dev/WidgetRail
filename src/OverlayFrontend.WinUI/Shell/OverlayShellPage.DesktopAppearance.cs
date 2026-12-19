using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private const string DesktopAppearanceHint =
        "Desktop dock only. Widgets without live content show their usual icon. Set extra controls separately.";

    // Keep the existing on-disk values separate from the user-facing names.
    private static string DesktopModeLabel(string mode) => mode switch
    {
        "App icon" => "Icon only",
        "Compact" => "Live icon",
        "Wide" => "Detailed card",
        "Interactive" => "Interactive card",
        _ => "Automatic"
    };

    private IReadOnlyList<HostDialogChoice> DesktopAppearanceChoices(BridgeWidgetDescriptor item)
    {
        var commands = item.AvailableTrayActions.Where(a => a.Dock != null).OrderBy(a => a.Dock!.Order).ToArray();
        var actions = commands.Select(a => a.Dock!).ToArray();
        bool playback = actions.Any(a => a.Glyph == WidgetGlyph.Play && a.PlayingGlyph == WidgetGlyph.Pause);
        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
        // Borrow only already admitted images. Previews never start workers,
        // attach live presenters, resolve commands or request an artwork load.
        var tile = statusTiles.FirstOrDefault(t => ReferenceEquals(t.Descriptor, item));
        var icon = tile?.CatalogIcon?.Content switch
        {
            Image image => image.Source,
            ImageIcon image => image.Source,
            _ => null
        };
        var art = !item.IsStopped && reportedActivities.TryGetValue(item.Id, out var report) &&
            owner?.Session.IsHostEffectAuthorityCurrent(report.Authority) == true &&
            report.Authority.WidgetInstanceId == item.InstanceId && report.Authority.RuntimeGeneration == item.RuntimeGeneration
            ? statusTiles.FirstOrDefault(t => t.Descriptor?.Id == item.Id)?.BorrowLiveCover(report) : null;
        HostDialogChoice Choice(string mode, string description) => new(mode,
            DesktopModeLabel(mode), Value: description)
        {
            Preview = () => DesktopExample(mode, item.Icon, icon, art, playback, actions, palette)
        };
        var choices = new List<HostDialogChoice>
        {
            Choice("Automatic", "Adapt to activity and available space"),
            Choice("App icon", "Always show the widget icon"),
            Choice("Compact", playback ? "Album art without track details" : "Live updates in a single icon"),
            Choice("Wide", playback ? "Track details without playback buttons" : "Show details without action buttons")
        };
        if (actions.Length != 0)
            choices.Add(Choice("Interactive", playback ? "Track details and playback controls" :
                actions.Length == 1 ? $"Include the {commands[0].Label} button" :
                "Keep available action buttons on the card"));
        return choices;
    }

    private static FrameworkElement DesktopExample(string mode, WidgetGlyph fallback, ImageSource? icon,
        ImageSource? art, bool playback, DockActionPresentation[] actions, ShellChromePalette palette)
    {
        FontIcon Glyph(WidgetGlyph glyph, double size)
        {
            var symbol = new FontIcon();
            WidgetGlyphs.Apply(symbol, new() { Id = "preview", Kind = ViewNodeKind.Icon, Glyph = glyph }, false);
            symbol.FontSize = size;
            return symbol;
        }

        var image = mode == "App icon" ? icon : art;
        bool showArtwork = mode != "App icon" && playback;
        if (!showArtwork) image ??= icon;
        bool wide = mode is "Automatic" or "Wide" or "Interactive";
        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        body.Children.Add(image != null ? new Image { Source = image, Width = 22, Height = 22, Stretch = Stretch.Uniform } :
            showArtwork ? new SymbolIcon(Symbol.Pictures) : Glyph(fallback, 20));
        if (wide)
        {
            var lines = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            foreach (int width in new[] { 32, 21 })
                lines.Children.Add(new Border { Width = width, Height = 3, CornerRadius = new(2),
                    HorizontalAlignment = HorizontalAlignment.Left, Background = ShellChromePalette.Brush(palette.Text),
                    Opacity = width == 32 ? .9 : .55 });
            body.Children.Add(lines);
        }
        var content = new StackPanel { Spacing = 4, Children = { body } };
        if (mode == "Interactive")
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var action in actions.Take(3)) buttons.Children.Add(Glyph(action.Glyph, 11));
            content.Children.Add(buttons);
        }
        var card = new Border { Child = content, Padding = new(6, 4, 6, 4), CornerRadius = new(7),
            Background = ShellChromePalette.Brush(palette.HighContrast ? palette.Surface :
                ShellChromePalette.Blend(palette.Surface, palette.Text, .09)), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        var sample = new Grid { Width = 94, Children = { card } };
        if (mode == "Automatic")
            sample.Children.Add(new TextBlock { Text = "↔", FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        return sample;
    }
}
