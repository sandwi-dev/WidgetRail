# WidgetRail documentation

Start with what you want to do. You do not need to understand the renderer or
process architecture to use WidgetRail or write your first widget.

## Use WidgetRail

1. [Install and get started](users/getting-started.md)
2. [Try everyday workflows](users/everyday-workflows.md)
3. [Learn the controls](users/controls.md)
4. [Customization and widget management](users/customization.md)

| Explore | Guide |
| --- | --- |
| See widgets and pinned views | [Screenshot gallery](users/widget-gallery.md) |
| Websites and text entry | [Browse with a controller](users/browsing.md) |
| Your own website shortcuts and sign-ins | [Personal webapps](users/webapps.md) |
| Content beside your game | [Pin video and compact widgets](users/pinning.md) |
| Actions between widgets | [Connected widgets](users/connected-widgets.md) |
| Banners and pending updates | [Notifications](users/notifications.md) |
| Add browser capabilities per profile | [Browser extensions](users/extensions.md) |
| Accounts, keys and companions | [Integration setup and recovery](users/integrations.md) |
| Screenshots, clips and replays | [Capture Library](reference/capture-library.md) |
| Voice chat, screen sharing and Discord pins | [Discord setup and limitations](users/discord.md) |
| What survives hiding, stopping or removal | [Lifecycle and saved data](users/lifecycle.md) |

These guides describe current source behavior. Downloaded releases can lag behind;
check their release notes before expecting a newly documented feature.

Need help? Read [Troubleshooting](users/troubleshooting.md) or
[Compatibility and limitations](users/known-limitations.md).

## Build a widget

Start with [Your first widget](developers/widget-quickstart.md). Then follow the
[authoring guide](developers/widget-authoring-guide.md) at your own pace:

| Learn | You'll understand |
|---|---|
| [Core concepts](developers/concepts.md) | Widgets, views, actions, the host, and packages |
| [State and updates](developers/widget-model.md) | How an action changes what people see |
| [Navigation and scrolling](developers/navigation.md) | Focus IDs, shortcuts, routes, and paged collections |
| [Styling and themes](developers/styling.md) | How your widget fits the user's theme |
| [Loading data and lifecycle](developers/data-and-lifecycle.md) | When to fetch, refresh, and stop background work |
| [Tray quick actions](developers/tray-quick-actions.md) | Offer commands, acknowledge input and report completion |
| [Media and pinned layouts](developers/media-and-pinning.md) | Videos, compact views, and live window previews |
| [Package and share](developers/publishing-and-installation.md) | How to distribute a widget for manual installation |

Explore [SDK Gallery](../samples/SdkGalleryWidget/README.md),
[Playnite](../samples/PlayniteLibraryWidget/README.md),
[Spotify](../samples/SpotifyWidget/README.md),
[YouTube Music](../samples/YtMusicWidget/README.md), and
[YouTube](../samples/YouTubeWidget/README.md) for complete examples.

## Look something up

Use the [reference index](reference/README.md) when you need exact API behavior,
style properties, package fields, or capability permissions. Tutorials introduce
ideas; reference pages document the details.

Common destinations: [UI elements](reference/declarative-ui.md),
[WRSS properties](reference/wrss.md), [capabilities](reference/capabilities.md),
[local companions](reference/community-companion-services.md), and
[SDK compatibility](developers/widget-sdk-compatibility.md),
[intents](reference/widget-intents.md), [browser](reference/widget-web-browser.md),
[media player](reference/widget-media-player.md), and
[capture and Game Help](reference/widget-capture-and-game-help.md).

## Work on the platform

[Contributing](../CONTRIBUTING.md) explains the project layout and review workflow.
Start with [Current platform status](maintainers/current-platform-status.md),
[Building from source](maintainers/building.md), then
[Architecture](maintainers/platform-architecture.md).
Use [Build execution and diagnostics](maintainers/build-execution.md) for restore
requirements and build-log guidance.

Use [documentation maintenance](maintainers/documentation.md) for focused checks
and [demonstrations](maintainers/demonstrations.md) for media provenance.

Maintainers can find [versioning](maintainers/versioning.md),
[release preparation](maintainers/release-checklist.md), and
[security boundaries](maintainers/security-and-trust.md) in their respective guides.
