using System.Collections.ObjectModel;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

namespace WidgetRail.WidgetBridge;

internal sealed record BridgeMotionPreferences(string? Section, string? Page)
{
    internal static readonly BridgeMotionPreferences Default = new("wrail.slide", "wrail.slide");
}

internal static class BridgeRenderStyleResolver
{
    public static IReadOnlyDictionary<string, BridgeNodeRenderStyles> Resolve(
        ViewSnapshot snapshot,
        WrssTheme? theme, BridgeMotionPreferences? appearance = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return ResolveRoots(EnumerateRoots(), theme, appearance);

        IEnumerable<(ViewNode Root, string Prefix)> EnumerateRoots()
        {
            yield return (snapshot.Root, string.Empty);
            foreach (var layout in snapshot.PinnedLayouts)
                if (layout.Root is { } root) yield return (root, layout.Id + "/");
        }
    }

    internal static IReadOnlyDictionary<string, BridgeNodeRenderStyles> ResolveRange(
        IndexedCollectionRange range, WrssTheme? theme, BridgeMotionPreferences? appearance = null)
    {
        ArgumentNullException.ThrowIfNull(range);
        return ResolveRoots(range.Items.Select(item => (item.Root, string.Empty)), theme, appearance);
    }

    private static IReadOnlyDictionary<string, BridgeNodeRenderStyles> ResolveRoots(
        IEnumerable<(ViewNode Root, string Prefix)> roots, WrssTheme? theme, BridgeMotionPreferences? appearance)
    {
        var nodes = new SortedDictionary<string, BridgeNodeRenderStyles>(StringComparer.Ordinal);
        var totalProperties = 0;
        foreach (var (root, prefix) in roots) Visit(root, prefix);
        return new ReadOnlyDictionary<string, BridgeNodeRenderStyles>(nodes);

        void Visit(ViewNode node, string prefix)
        {
            if (nodes.Count >= BridgeRenderStyleLimits.MaximumNodes)
                throw new BridgeProtocolException(
                    $"Computed style map exceeds {BridgeRenderStyleLimits.MaximumNodes} nodes.");
            var classes = new HashSet<string>(node.StyleClasses, StringComparer.Ordinal);
            var baseStates = SemanticStates(node);
            var focusedStates = new HashSet<WrssPseudoState>(baseStates)
            {
                WrssPseudoState.Focused,
            };
            var pressedStates = new HashSet<WrssPseudoState>(focusedStates)
            {
                WrssPseudoState.Pressed,
            };
            var baseStyle = ResolveState(node, classes, baseStates);
            var focusedStyle = ResolveState(node, classes, focusedStates);
            var pressedStyle = ResolveState(node, classes, pressedStates);
            // Time and player readiness stay local to the native player. Send
            // a disabled cascade once, and only when it changes the appearance.
            IReadOnlyDictionary<string, BridgeComputedStyleValue>? playbackDisabled = null;
            if (theme != null && node.PlaybackBinding != null && node.IsDisabled != true &&
                node.Kind is ViewNodeKind.Button or ViewNodeKind.Slider)
            {
                var unavailable = ResolveState(node, classes, new HashSet<WrssPseudoState>(baseStates) { WrssPseudoState.Disabled });
                if (!baseStyle.SequenceEqual(unavailable)) playbackDisabled = unavailable;
            }
            var headerStyle = node.Kind == ViewNodeKind.IndexedCollection && node.IndexedGroups is not null
                ? ResolveState(new ViewNode { Id = node.Id + ".group-header", Kind = ViewNodeKind.Text },
                    new HashSet<string>(["wrail-section-header__title"], StringComparer.Ordinal), new HashSet<WrssPseudoState>()) : null;
            IReadOnlyDictionary<string, BridgeComputedStyleValue>? PlayerPart(string role)
            {
                if (node.MediaPlayer?.Presentation != MediaPlayerPresentation.Persistent || theme == null) return null;
                var part = ResolveState(node, classes, baseStates, role);
                totalProperties += part.Count;
                return part.Count > 0 ? part : null;
            }
            var partMediaTransport = PlayerPart("media-transport");
            var partMediaPlay = PlayerPart("media-play-button");
            var partMediaTimeline = PlayerPart("media-timeline");
            var ownsPreview = theme is not null && node.Kind == ViewNodeKind.FocusPresentationSurface && node.FocusPreview is not null;
            var previewFrame = ownsPreview ? ResolveState(node, classes, baseStates, "preview") : null;
            var previewFooter = ownsPreview ? ResolveState(node, classes, baseStates, "preview-footer") : null;
            totalProperties += baseStyle.Count + focusedStyle.Count + pressedStyle.Count + (playbackDisabled?.Count ?? 0) + (headerStyle?.Count ?? 0) +
                (previewFrame?.Count ?? 0) + (previewFooter?.Count ?? 0);
            if (totalProperties > BridgeRenderStyleLimits.MaximumTotalProperties)
                throw new BridgeProtocolException(
                    $"Computed style map exceeds {BridgeRenderStyleLimits.MaximumTotalProperties} properties.");
            nodes.Add(prefix + node.Id, new BridgeNodeRenderStyles
            {
                Base = baseStyle,
                Focused = focusedStyle,
                Pressed = pressedStyle,
                PlaybackDisabled = playbackDisabled,
                GroupHeader = headerStyle,
                PreviewFrame = previewFrame,
                MediaTransport = partMediaTransport,
                MediaPlay = partMediaPlay,
                MediaTimeline = partMediaTimeline,
                PreviewFooter = previewFooter,
                Animation = baseStyle.GetValueOrDefault("animation")?.Text.Split(' ')[0] is { } name && name != "none"
                    ? theme?.Motions.GetValueOrDefault(name) : null,
                FocusSelectionMotion = node.FocusSelectionMotion is { } selection ? theme?.Motions.GetValueOrDefault(selection) : null,
                IncomingMotion = node.Transition is { } transition ? MotionFor(transition) : null,
                OutgoingMotion = node.Transition?.Motion?.Outgoing is { } outgoing ? theme?.Motions.GetValueOrDefault(outgoing) : null,
            });
            if (node.FocusPresentation is { } focusPresentation)
                Visit(focusPresentation, prefix);
            if (node.DefaultFocusPresentation is { } defaultFocusPresentation)
                Visit(defaultFocusPresentation, prefix);
            foreach (var child in node.Children) Visit(child, prefix);
        }

        WrssMotionRecipe? MotionFor(WidgetTransition transition)
        {
            if (theme == null) return null;
            if (transition.Motion is { } named && theme.Motions.TryGetValue(named.Incoming, out var authored))
                return authored;
            var settings = appearance ?? BridgeMotionPreferences.Default;
            var name = transition.Kind switch
            {
                WidgetTransitionKind.Layout => "wrail.layout",
                WidgetTransitionKind.Selection => "wrail.selection",
                WidgetTransitionKind.Page when transition.Navigation == WidgetNavigationOperation.Replace => "wrail.fade",
                WidgetTransitionKind.Page => settings.Page,
                _ => settings.Section,
            };
            return name == null ? null : theme.Motions.GetValueOrDefault(name);
        }

        static HashSet<WrssPseudoState> SemanticStates(ViewNode node)
        {
            var states = new HashSet<WrssPseudoState>();
            if (node.IsSelected is true) states.Add(WrssPseudoState.Selected);
            if (node.IsDisabled is true) states.Add(WrssPseudoState.Disabled);
            if (node.IsBusy is true) states.Add(WrssPseudoState.Busy);
            return states;
        }

        IReadOnlyDictionary<string, BridgeComputedStyleValue> ResolveState(
            ViewNode node,
            IReadOnlySet<string> classes,
            IReadOnlySet<WrssPseudoState> states, string? part = null)
        {
            if (theme is null)
                return new ReadOnlyDictionary<string, BridgeComputedStyleValue>(
                    new SortedDictionary<string, BridgeComputedStyleValue>(StringComparer.Ordinal));
            var element = new WrssElement(part ?? RoleFor(node.Kind), node.Id, classes, states);
            var resolved = part is null ? theme.Resolve(element) : theme.ResolvePart(element);
            if (resolved.Properties.Count > BridgeRenderStyleLimits.MaximumPropertiesPerState)
                throw new BridgeProtocolException(
                    $"Node '{node.Id}' has too many computed style properties.");
            var values = new SortedDictionary<string, BridgeComputedStyleValue>(StringComparer.Ordinal);
            foreach (var (property, value) in resolved.Properties)
            {
                if (property.Length == 0 || property.Length > BridgeRenderStyleLimits.MaximumPropertyNameLength ||
                    value.Text.Length > BridgeRenderStyleLimits.MaximumValueTextLength ||
                    value.Unit is { Length: > 16 } ||
                    value.Number is { } number && !double.IsFinite(number))
                    throw new BridgeProtocolException($"Node '{node.Id}' produced an invalid computed style value.");
                values.Add(property, new BridgeComputedStyleValue
                {
                    Kind = value.Kind,
                    Text = value.Text,
                    Number = value.Number,
                    Unit = value.Unit,
                });
            }
            return new ReadOnlyDictionary<string, BridgeComputedStyleValue>(values);
        }
    }

    private static string RoleFor(ViewNodeKind kind) => kind switch
    {
        ViewNodeKind.Stack => "stack",
        ViewNodeKind.Row => "row",
        ViewNodeKind.Scroll or ViewNodeKind.IndexedCollection => "scroll",
        ViewNodeKind.Text => "text",
        ViewNodeKind.RichText => "text",
        ViewNodeKind.Button => "button",
        ViewNodeKind.Progress => "progress",
        ViewNodeKind.Drawing => "drawing",
        ViewNodeKind.LineGraph => "lineGraph",
        ViewNodeKind.Slider => "slider",
        ViewNodeKind.Spacer => "spacer",
        ViewNodeKind.Image => "image",
        ViewNodeKind.Icon => "icon",
        ViewNodeKind.ModalLayer => "modalLayer",
        ViewNodeKind.ControllerGlyph => "controllerGlyph",
        ViewNodeKind.LoadingIndicator => "loadingIndicator",
        ViewNodeKind.ActionSurface => "actionSurface",
        ViewNodeKind.Grid => "grid",
        ViewNodeKind.TextEntry => "textEntry",
        ViewNodeKind.MediaViewport => "mediaViewport",
        ViewNodeKind.WebBrowser => "webBrowser",
        ViewNodeKind.CapturedMedia => "capturedMedia",
        ViewNodeKind.MediaPlayer => "mediaPlayer",
        ViewNodeKind.BackgroundSurface => "backgroundSurface",
        ViewNodeKind.FocusPresentationSurface => "focusPresentationSurface",
        ViewNodeKind.Select => "select",
        ViewNodeKind.WindowPreview => "windowPreview",
        _ => throw new BridgeProtocolException($"Unsupported view node kind '{kind}'."),
    };
}
