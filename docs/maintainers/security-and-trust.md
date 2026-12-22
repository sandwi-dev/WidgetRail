# Security and trust

Before installing WidgetRail, verify the installer download. When adding a
widget, check its publisher and the access it requests. A signed widget can
still request full access to your Windows account.

## Before installing WidgetRail

The standard and Bare Windows installers for preview.50 are unsigned.
Windows may show a [SmartScreen warning](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).
Follow [Verify your download](../users/getting-started.md#verify-your-download)
for the exact edition and release. Stop if the checksum is missing or differs.
A matching SHA-256 confirms that you have the bytes listed in the checksum
file. Anyone able to replace both files could also change that checksum.

The host, bridge and Windows providers run with desktop-user authority.
Package checks rely on that installed code. They cannot protect you from
a modified host or another process that already controls your Windows account.

## Who can publish an update?

Starting with preview.50, the official builds require signed widget packages.
Both editions include Settings and WidgetRail Catalogue as host components.
The standard installer also supplies nine optional widgets. Being bundled
does not grant those widgets access to Windows services.

| When | What to expect |
|---|---|
| Installing an official widget | The IDs `widgetrail` and `widgetrail.*` require the publisher root built into the release. A matching display name is insufficient. |
| Installing a community widget for the first time | Compare its root fingerprint with one obtained independently from the publisher. Approve it in Catalogue or Settings, or use [the CLI review flow](../developers/widget-signing.md). Each package ID requires its own decision. |
| Updating | The catalogue checks the pinned root, package identity, publisher and execution trust. New permissions still require consent. Full Windows access requires separate approval. |
| Removing and reinstalling | The catalogue remembers the trusted root and accepted signing generation for that ID. Uninstalling cannot authorize a replacement publisher. |

If a key differs, keep the installed version and contact the original
publisher. Do not delete catalogue state to clear the warning.

A publisher can authorize a release key for a specific widget. Rotation can
change that key while preserving the root. Recovery takes effect when the
catalogue accepts a newer signed generation that excludes older ones. There
is no remote revocation feed. A retained version must still pass selection
checks. Reverting code does not roll back saved data.

See [package verification and rollback](../reference/widget-packaging.md),
[signer checks](../../src/WidgetCatalog/WidgetCatalog.Signing.cs) and
[release preparation](release-checklist.md). Widget signatures establish
control of a key. They do not certify code quality, website content or
the safety of an external service.

## Execution models

| Component | Authority |
|---|---|
| Managed widget (`dotnet-worker`) | The generic worker loads the package assembly inside an AppContainer. |
| Native widget (`native-worker-v1`) | The package executable runs in an AppContainer with the same sandbox requirements. |
| Full-access application (`full-trust-application-v1`) | The approved application runs with the Windows user’s access. Music Library and Media Player are examples. |
| Settings | The host supplies a trusted administration path. An installed manifest cannot request that launch policy. |

Compilation with Native AOT does not determine access. The
[runtime declaration](../reference/widget-packaging.md#worker-runtimes)
and the host’s launch policy do. The rendering process does not load
community widget assemblies. Sandboxed launch requires the designated
AppContainer, Job Object restrictions and authenticated local communication.
Isolation failure stops launch. There is no desktop-token fallback.

**Full Windows access** lets an application use files, the network and other
Windows APIs independently of WidgetRail. Its calls through WidgetRail still
face the broker’s checks. Denying an SDK permission cannot prevent independent
Windows API calls or recall information the application has already read.
Approve these packages only if you trust them as desktop applications.

## Permissions and content

A manifest declaration makes a capability eligible for review. For a brokered
operation the host checks worker identity, declarations, current consent,
lifecycle and request data. A specific user gesture can authorize a supported
operation in a particular context. It cannot confer general background control.
See [capabilities](../reference/capabilities.md) and
[requesting permissions](../reference/widget-permissions.md).

The host validates snapshots, styles and drawing data against bounded schemas.
WRSS supplies styling data. Package icons support a restricted SVG subset.
[Window previews](../reference/window-previews.md) require permission and use
opaque identities. Widgets do not receive the preview pixels.

[Hosted web sessions](../reference/widget-web-browser.md) have navigation,
resource and lifetime policies. The [native media player](../reference/widget-media-player.md)
uses a separate host playback path. A package signature covers packaged
content, not a future stream, website or add-on response.

## What survives an update?

Official builds use `%LOCALAPPDATA%\WidgetRail\signed-widgets`. Development
builds without the release fingerprint default to `widgets`. The
[build policy](../../src/WidgetProtocol/WidgetPackagePolicy.cs) controls signature
enforcement. Selecting another catalogue directory does not switch policies.

- **Upgrading from preview.49 or earlier.** The signed catalogue starts fresh.
  Install missing widgets and review permissions, shortcuts and pins. Keep the
  old catalogue until you have verified the replacements. See the
  [upgrade and cleanup instructions](../releases/0.1.0-preview.50.md#upgrading-from-preview49-or-earlier).
- **Updating a signed widget.** The [installed identity](../../src/WidgetCatalog/InstalledWidgetAuthority.cs)
  uses the package ID and verified publisher root. Compatible settings and
  permission decisions can survive an update. Running requests and file
  access still belong to the specific worker and build.
- **Updating unsigned development packages.** Changing content changes the
  publisher authority used for [companion secrets](../reference/community-companion-services.md#secret-identity-and-persistence).
  Reusing the same publisher label does not restore that access.
- **Removing a widget.** Confirmed package removal clears host-managed widget
  data. Separately stored service credentials, downloaded files and data owned
  by full-access applications may remain. Use the integration’s sign-out or
  data-removal controls first. This also explains why some account sessions
  can survive the signed catalogue change.

Development builds can [prune obsolete unsigned grants](../../src/WidgetCatalog/WidgetCatalog.ConsentMaintenance.cs)
in their own default catalogue. A signed build cannot infer which development
versions are still installed, so it leaves those decisions alone.

Keep tokens and credential-bearing add-on links out of public configuration,
screenshots and logs. [Private widget state](../reference/private-widget-state.md)
is for settings. Use the appropriate credential service for secrets.
Review diagnostic archives before sharing them.

## Reporting a concern

Follow [SECURITY.md](../../SECURITY.md) for private reporting options. The
[release checklist](release-checklist.md) covers distribution checks. This
document describes implemented controls and their limits. It does not certify
third-party packages, drivers or game compatibility.
