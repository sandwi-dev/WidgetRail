# Widget signing and update identity

Implementation in progress · 18 December 2026 · Preview compatibility break

## Outcome

A user assigns Discord's Voice chat shortcut once. An approved update from the
same trusted publisher keeps the choice, even if the executable, icon or version
changes. Removing that layout makes the choice unavailable. A different publisher
cannot claim it by reusing the same package and layout names.

An unsigned update can leave a shortcut bound to the previous build's
digest even when the new build still declares the same layout.
[ExtraPanels](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs)
correctly rejects the stale reference. The problem originates in
[InstalledWidgetAuthority](../../src/WidgetCatalog/InstalledWidgetAuthority.cs),
which uses a content digest as the authority for unsigned installations.
[Tray favorites](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayFavorites.cs)
already consult [reviewed continuity](../../src/PlatformBroker/ReviewedWidgetPreferences.cs).
A matching display name, manifest publisher or package ID alone is never evidence
of continuity.

## What the user sees

A normal update shows the widget, publisher, versions and permission changes.
A previously accepted signing key requires no repeated key prompt. Keep existing
full-trust review and requests for new capabilities separate. Key continuity
does not imply that every future binary is safe.

For an unexpected key, block before disabling the old widget or moving data.
The dialog should give a safe next action even to someone who never reads a
fingerprint.

> **Couldn't verify this Discord update**
>
> This update uses a different signing key. Your current version and settings
> are unchanged.
>
> Get the update from the catalogue entry you originally installed. If the
> problem continues, contact the publisher before installing anything.
>
> **Open original listing** · **Keep current version** · **View details**

Use the previously trusted listing or recorded release source only. Never use
a link supplied by the rejected package. For an unknown local source, replace
the guidance with “Ask the author for a package signed with the original key.”
Offer **Choose another file** and **Keep current version**. Default focus and
Back or Escape keep the current version. Details show both fingerprints, source,
versions and a copyable diagnostic code. No bypass or automatic uninstall.
Keep any existing revocation block in force if the installed key is unsafe.

Distinguish missing signatures, damaged files, a different valid signer and a
revoked key. Offer a fresh download for damaged files. For a revoked key, stop
launches and point to authenticated recovery instructions. Use the same reason
codes and next steps in Settings, Catalogue and CLI. An unexpected key after
enrollment must never be presented as first-time trust.

## Identity and verification

| Scope | Identifier | Lifetime |
| --- | --- | --- |
| Signer | SHA-256 fingerprint of the canonical public key | Until authorized key rotation |
| Widget owner | Package ID and its locally pinned signing lineage, scoped to the relevant profile and instance | Across approved updates and valid rotations |
| Installed content | Exact version, archive hash and verified tree digest | One immutable build |
| Running commands | Installed authority, worker session, generation and live offer | Current execution only |

Give each verified signing lineage a stable owner ID so authorized rotation
does not rename storage. Keep separate packages from the same signer isolated.
Persist trust outside the widget directory. Preserve the pin while retained
data or versions exist. Forgetting a publisher must not silently grant a later
install access to retained data. Do not treat signing as a sandbox for a
full-trust application that already has ordinary Windows user access.

- **First party.** Ship a trusted root in the host. Authorize specific package
  IDs and release keys with authenticated, versioned metadata. Reserve the
  official namespace. The catalogue service must verify this independently of
  the UI, including for a local file claiming an official ID.
- **Community.** Require signatures for new catalogue publications after
  rollout. Show “Known signing key” separately from a verified publisher
  identity. Pin a community key on first approved install. For sideloads,
  explain the trust decision and show a fingerprint the user can compare
  through an independent channel. Keep unsigned local development available
  in an isolated scope. Never downgrade a signed owner to unsigned.
- **Development.** Keep development and production keys separate. Default to
  isolated development profiles. If a user explicitly links a local key to a
  release widget, scope that authorization to the machine, profile and package.
  Warn which state it exposes. No release key on development machines, no
  blanket trust for developer builds, no silent sharing of credentials.
- **Rotation and loss.** The preview uses a stable offline root and one
  package-scoped authorization per release key and ID. A chain requiring a
  lost or compromised release key to sign its successor was rejected. A
  single root signature lets offline clients skip releases. This covers
  replacement of release keys only. Root replacement, remote revocation
  and independent freshness metadata remain separate security decisions.
  Never fetch trust data during input.

## Package and author workflow

The [author workflow](../developers/widget-signing.md) uses these CLI commands.

```powershell
wrail key generate --name my-studio
wrail pack . --sign my-studio --output ..\MyWidget.wrwidget
wrail verify ..\MyWidget.wrwidget
```

Use the platform cryptography library for ECDSA P-256 with SHA-256. No paid
certificate or WidgetRail account is required for this package format. Keep
private keys encrypted outside the project and output tree. Support protected
CI signing after the source build completes in a separate process. Never
pass private keys to widget build tasks, command arguments or logs. Document
backup, recovery and rotation before asking authors to enroll.

Specify one bounded, versioned signature envelope and an unambiguous binary
encoding. Sign a domain-separated statement containing the format version,
canonical public key and content-tree digest. The signed manifest binds
the package ID and version. The manifest, publisher,
permissions, runtime, DLLs, SVGs, styles and web assets are all covered.
Fix the curve, key encoding and signature encoding in version one. Reject
duplicate or ambiguous paths, malformed or unsupported envelopes, mismatched
IDs, trailing data and altered content. A damaged signature never falls back
to unsigned mode.

Keep the envelope separate from the signed payload to avoid self-reference.
Reserve its archive path and retain the envelope in verified host metadata.
The package cannot supply host integrity metadata. Reuse the existing
[canonical digest pass](../../src/WidgetCatalog/InstalledPackageIntegrity.cs)
and preserve the independent archive checksum. Verify the exact staged bytes
before publication, then revalidate the signature against the recomputed
digest and pinned owner on discovery. Keep the
[launch lease](../../src/WidgetCatalog/InstalledPackageLaunchLease.cs)
and the current exact-file checks. Do not trust a cached success flag from disk.

## Preview cutover without migration

**Decision.** The first signed installation is a fresh owner. No predecessor
allowlist, settings importer, digest alias, data copy, shortcut repair, grace
period or temporary migration reader. This applies equally to official packages,
local candidates and community widgets. Never delete an old profile to make
the new one work. Leave old data inaccessible to the new identity.

| Data | Behavior at cutover |
| --- | --- |
| Appearance, host keyboard preferences, rail order, groups, dividers and controller profiles | Keep existing host-owned stores unchanged. Show entries whose normal identifiers still resolve. |
| Captures and recordings | Leave files in place. Reuse existing host metadata only under normal access rules. A new widget needs its own grants. |
| Private widget state, credentials, browser sessions, grants, replay ownership and app associations | Fresh signed scope. No inheritance or reauthorization by name. Explain sign-in and permission requests. |
| [Pins](../../src/OverlayFrontend.WinUI/Shell/PinnedPreferences.cs), tray shortcuts and [desktop panels](../../src/PlatformSettings/RailPreferences.cs) | Treat unmatched references as unavailable. Let the user reassign them. Do not rewrite or silently retarget a saved choice. |
| Unsigned installations | Keep the host usable. Explain how to install the signed replacement. No normal launch, selection, fallback or rollback to unsigned code after enforcement. Restrict unsigned development to explicit, isolated developer mode. |

Preserve data only if the unchanged store and its normal access checks already
allow it. Verify this with older preview profiles before promising retention.
Do not couple feature configuration to installation trust. In particular,
keeping a group or layout preference must never activate untrusted code.

Before the breaking update show **Widget signing is changing in this preview**.
Explain that users may need to reinstall widgets, sign in again, grant access
and reassign shortcuts. Provide **Review affected widgets**, **Continue update**
and **Later**. Show unavailable packages and a trusted source for replacements.
Declining leaves the current installation untouched. Reinstalling a widget
must never require deleting captures or clearing an entire profile.

**Subsequent signed updates** use the same owner directly. Preserve settings
and eligible consent through normal lookup. Validate current declarations and
user intent, and never execute a stale offer. Check changes to execution trust
and new permissions separately. Retire the unsigned transfer mechanisms from
normal updates, including explicit copies, consent cloning and ownership
receipts. Preserve transactional install recovery and exact-session validation.

## Progress

- [x] Choose a clean preview cutover and document preservation boundaries.
- [x] Implement a signed package fixture, bounded verification and tamper tests.
- [x] Integrate author CLI, key enrollment, install, discovery and same-key updates.
- [x] Verify stable signed storage and dock references. Enforce the clean break and bypass unsigned continuity work in signed builds.
- [x] Test package signing, local review, rejection, rollback, initial package export and catalogue performance in isolated profiles.
- [ ] Before distribution, validate the complete signed desktop build, end-user upgrade messaging, and publisher recovery controls. Obtain a separate security review.

### Implementation checkpoint · 18 December

- The CLI generates encrypted PKCS#8 keys, signs staged directories or
  locally built projects and verifies packages against an optional expected
  fingerprint. Signed manifests carry a required format marker. Strict older
  hosts reject the unknown field. The archive carries a fixed 155-byte
  envelope outside the signed tree. Host metadata schema 2 retains it.
- The catalogue verifies signatures before approval, against staged files,
  and on discovery. A first community install enrolls an explicitly reviewed
  signer. Pins persist across uninstall. Install, update, discovery, rollback
  and enabled-only admission check the root and key history. The selected
  version and new signing generation commit together on reviewed updates.
- A host built with the public MSBuild property `WidgetRailReleaseKey` uses
  a fresh `signed-widgets` directory and requires signatures. It reserves
  `widgetrail.*` for that key. Builds without this property still support
  development fixtures in `widgets`. No live installation was converted.
- Stable owner and instance IDs preserve signed references. Worker revision,
  content checks, approval checks and update leases are independent. Preserve
  the CLI and bridge preparation callbacks since they also retire workers and
  recheck the reviewed selection. Only the copy inside the helper is redundant.
- [Browser profile naming](../../src/OverlayFrontend.WinUI/Browser/BrowserProfileIdentity.cs)
  used a widget ID alone for some cookies and bookmarks. The signed scope
  includes the verified publisher. Hosted media and ordinary browser owners
  use it. Signed builds also keep separate browser cleanup receipts.
  The signed install, update, rollback and uninstall test leaves unsigned
  catalogue and browser ownership sentinels unchanged. No cookie or
  bookmark import.
- [Signing instructions](../developers/widget-signing.md) cover local and
  staged signing. Full desktop rollout is separate. A development build
  without the release fingerprint still accepts unsigned packages.
- [Release packaging](../../scripts/ReleasePackaging.psm1) exports the
  verified envelope and excludes host metadata. The offline signing test
  also rejects a payload changed after approval. Controller Mapper still
  requires the release-pinned content digest for privileged routing.
- The native contract parity check exposed earlier dock changes missing
  from the generated header. Regenerated it using the existing parity tool.
  Signing does not change presentation protocol 154.

### Release key operations and consumer review

[Operational instructions](../developers/widget-signing.md) cover local
signing, detached signing, recovery and backup verification.
[Delegated signatures](../reference/widget-packaging.md) keep the existing
ownership model. In the previous design a release key change would look
like a publisher takeover. The catalogue now verifies both signatures
before exposing the root identity. Key state belongs to the catalogue,
never a widget. Unsigned installations do not migrate.

| Consumer | Disposition |
| --- | --- |
| Protocol, package installer, installed integrity and discovery | Updated to check the grant, release signature and root identity. Inventory snapshots compare signing history. |
| Catalogue and Settings catalogue reviews | Both use the shared installation dialog. Show the full verified root fingerprint and package ID on first community install. Cancel is the default. Bind the explicit approval to the current review and repeat admission under the catalogue lock. |
| CLI and Settings local file review | Existing first-install approval remains in place. The same catalogue pin applies across install paths. |
| Batch updates, theme commands and ordinary widgets | No enrollment. Reject a publisher decision outside a single reviewed installation. Batch updates retain rotation and recovery notices. |
| Offline CLI packing and bundled sealer | Updated. A disposable official build accepts delegated packages and rejects an unauthorized direct signer with the same release key. |
| Widget SDK, samples, first-party widgets, templates and examples | No widget-owned key logic required. Existing staged payloads use the common packer. Host-owned utilities retain their existing distribution policy. |
| Bindings, grants, settings and worker leases | Reuse the stable package owner and exact runtime content identity. Catalogue tests confirm private state, grants, denials and unchanged rail preferences after rotation and recovery. Native end-to-end widget update checks remain a release gate. |
| Detached signing | A restricted signing identity passed a challenge and failed administrative read checks. The isolated signed release rehearsal passed. Keep clean-machine qualification separate. |

The [bridge](../../src/WidgetBridge/BridgeWidgetMarketplace.cs) previously
rejected unfamiliar keys before the Catalogue review could open. The private
management protocol now carries the verified publisher fingerprint in the
review and requires the same fingerprint in the approval. A plain install
command cannot enroll a publisher. The bridge retains the package and review
token, checks full access independently and passes the reviewed fingerprint
to the existing installer. The publisher decision never changes the official
namespace policy or grants a new widget capability.

The [native review fixture](../../src/OverlayFrontend.WinUI/Validation/WidgetStylesValidationPage.Marketplace.cs)
uses disposable listings. Export the MarketplaceWidget.Tests snapshots with
`--export-native` and run the validation frontend with `--validate-styles`,
`--marketplace-fixtures=<directory>` and `--publisher-review-only`. Check
both widths and both trust modes, including initial focus, cancellation,
directional movement and explicit approval.

[Test-WidgetKeyRotation.ps1](../../scripts/Test-WidgetKeyRotation.ps1)
exercises two IDs, mixed-key rejection, local and detached signing,
backup verification, loss of the release key, rejection of partial batches,
retired releases and rollback. [Catalogue tests](../../tests/WidgetCatalog.Tests/Program.cs)
cover invalid grants, skipped generations, direct signing, interrupted
selection, restart and uninstall. A higher generation cannot override
version ordering, full-trust review, or a changed publisher.

The root holder must protect a current issuance record. A stale grant
directory can fork authorizations. A new catalogue has no history of
retired keys and an offline device learns about recovery only through an
accepted update. Before distribution, validate a clean-machine release,
review anti-replay policy and plan for root loss or compromise separately.

### Release and upgrade consumers

| Consumer | Signed release behavior |
| --- | --- |
| Release builder and verifier | Check the configured public root, reproduce seed content, require matching signatures and stamp both inventories. |
| Installer and update tests | Reject mismatched release metadata. Use `Test-InstalledUpdate.ps1 -Phase Run -PreviousReleaseRoot` with both older edition folders to exercise the cutover. Check original unsigned file hashes and the signed seed selection. Run the separate Bare optional-package case for retained signed state. |
| Catalogue package builders | Supply staged payloads to the same signer. The export step verifies the full listing and reuses exact seed archives. |
| Developer builds, SDK templates and third-party authors | No official private inputs or automatic enrollment. Development fixtures retain their existing isolated build policy. |

### Local cutover rehearsal

The preview.50 rehearsal signed and verified all 20 catalogue packages.
Production and Bare both upgraded from preview.49 in isolated installer
registrations with startup enabled, disabled and pointing elsewhere. Each
case verified a hidden relaunch and preserved the unsigned catalogue.
An interrupted Production startup resumed seeding and reached all nine
defaults. A separate profile loaded the nine defaults plus eight optional
packages.

The signed-to-signed Bare test used a staged baseline with the same signed
payload. Performance Monitor kept its six files, version and enabled state,
opened in the installed UI and stayed removed after uninstall and restart.
This checks host upgrade continuity. It does not exercise an independently
published newer version of that widget or a clean Windows installation.

### Verification and release boundaries

- [Test-WidgetSigning.ps1](../../scripts/Test-WidgetSigning.ps1) creates three
  throwaway keys, runs both CLI modes, verifies offline handoff, rejects
  unsigned and impostor packages, tests community approval, verifies a seed
  archive and exercises rotation and rollback. The test removes private keys.
- Catalogue tests cover missing, damaged, renamed, added and removed files,
  wrong keys, downgrade, tampered installed proofs, first install and rollback.
  A persisted desktop shortcut still resolves after an update without editing
  the rail file. Grants, denials and private state keep the same owner.
- The bridge review test accepts, declines and rejects unexpected keys. A
  separate same-version reissue test verifies that old content cannot launch
  with the new bytes. The app keeps its owner while the worker fingerprint changes.
- Offline verification with a second implementation independently recomputed
  the canonical tree and checked the signature with Node's crypto API.
- The original idea of bypassing the entire settings callback was rejected.
  Code inspection found worker fencing and reviewed-version validation there.
  Signed installs keep these checks and bypass only legacy state transfer.
  Recovery of unsigned replay transfers and cleanup of the other catalogue's
  grants are disabled in signed builds.
- Keep release work distinct from test signing. Store key custody details
  and issuance records outside the repository. The public-key build requires
  the signed packages described in the [release checklist](release-checklist.md).

### Local verification record

Catalogue 58/58, bridge 270/270, CLI 86/86 with the package group
rerun separately (45/45), shell 456/456, platform settings 37/37,
Settings widget 103/103, Controller Mapper 650 checks, SDK 205/205
and SDK compatibility 17/17. The release packaging self-test, signing
script, contract parity generator and documentation checks passed. These
runs cover different layers and include isolated fixtures. They do not
certify a public build, live account behavior or the complete upgrade UI.

## Delivery sequence and consumers

| Stage | Owner and scope | Required evidence |
| --- | --- | --- |
| 1 · Medium | CLI and catalogue. Specify the package format, key tools, verification API and cross-platform test vectors. | Independent verification of valid and malformed packages, tampered assets and failed builds. No private key in artifacts. |
| 2 · High | Catalogue, distribution and bridge. Centralize enrollment, pins and policy in [catalogue mutations](../../src/WidgetCatalog/WidgetCatalogService.cs). Cover local, GitHub, marketplace, CLI, reseed, repair, version selection and rollback. | Missing or wrong key, downgrade, revoked key, replayed metadata, race between review and apply, full-trust change and old clients. Prevent older hosts from silently accepting a signed package as unsigned. |
| 3 · High | Broker, settings and host. Separate durable ownership from build and command authority. Audit [settings transfer](../../src/WidgetCatalog/WidgetSettingsTransfer.cs), consent cleanup, uninstall, app associations, capture access, replay receipts, pins, tray, keyboard bindings and desktop panels. | Run the cutover and signed-update matrix below. No ad hoc rewriting of user files. Preserve worker leases, broker authentication, stale-action rejection and exact first-party privileges. |
| 4 · High | Settings, Catalogue and CLI. Add original-source recovery, signing details, first-key review and safe defaults. | Native keyboard, controller and mouse checks for review, Back, failed verification, focus return and retry. Never open a URL from a rejected package. |
| 5 · High | Release engineering and maintainers. Sign official packages, isolate CI secrets, publish authors' guide and cutover notice. | Offline recovery drill, clean machine, skipped releases, unsigned rollback rejection, performance gates and independent security review before enabling trust inheritance. |
| 6 · Medium | Maintainers. Verify the clean preview cutover. | Test fresh, unsigned-only, mixed and signed profiles. No legacy import code. Document the remaining unsigned development path. |

| Representative consumer | Checks |
| --- | --- |
| Discord, Spotify, YouTube Music and Audio Mixer | Reject an unsigned binding. Assign once to a signed widget, update twice under the same signer, then rotate. Preserve Off, Always and During activity. Reject wrong key, removed panel and changed action. |
| Capture Library, Playnite and app associations | Verify ownership, user stop and deletion during update, rollback and concurrent edits. Old worker commands must fail. |
| Controller Mapper, bundled Settings and Marketplace | Preserve separate host-managed provenance checks. A community signature grants no privileged access. |
| Browser, web apps, full-trust widgets and companion services | Review sandbox and data boundaries individually. Never import unsigned secrets. |
| Other shipped samples, SDK examples and new templates | Sign during packaging. No widget runtime signing API or per-widget identity migration. Verify unsigned developer builds remain isolated. |

## Performance budget and verification

The bridge already reads the installed content during catalogue verification.
Use that digest. Do not add a second payload read, a network call on launch,
or any signing work in rendering, scrolling, audio callbacks, hover, shortcut
dispatch or controller input. Pass an immutable verified owner to consumers.
Recheck current authorization when invoking commands.

Local exploratory measurements on 18 December 2026, .NET 8.0.30 Release,
101 timed batches after 12 warmups, 17 synthetic P-256 keys and signed
32-byte digests. Each iteration calculated a public-key fingerprint, compared
it to the expected value and verified a signature.

| 17 signatures | Median | 95th percentile |
| --- | ---: | ---: |
| Import each public key inside the batch | 11.86 ms | 12.76 ms |
| Keys imported before timing | 3.07 ms | 3.46 ms |

The microbenchmark excludes I/O, parsing, key policy, cold startup and
cutover. It does not establish end-to-end overhead.

Verify every package separately and dispose its key after verification. Do not cache trust
decisions across catalogue changes. Measure before adding a longer-lived
cache. Investigate repeated catalogue passes independently of signing.

### Catalogue benchmark

Run `dotnet run -c Release --project tests/WidgetCatalog.Tests -- --profile-signed-admission`.
On this machine, 41 paired warm passes over 17 synthetic 1 MiB payloads
after four warmups produced the following timings. The test alternates
which catalogue runs first. It exercises enabled discovery, file reads,
integrity and key checks. It excludes launching a worker and showing UI.

| Catalogue | Median | 95th percentile |
| --- | ---: | ---: |
| Unsigned | 143.65 ms | 163.50 ms |
| Signed | 146.35 ms | 166.34 ms |
| Difference | 2.70 ms | 2.84 ms |

The measured increase is below the 20 ms gate. Keep per-package key imports
until a measured need justifies caching. No persistent verification cache.

Proposed acceptance gates for this machine

- At most 20 ms additional p95 per 17-package verification pass versus the
  equivalent unsigned run. Measure total startup separately, including repeat
  discovery. No increase to the widget service timeout.
- Compare cold and warm runs at 1, 17 and 100 packages, mixed signers, large
  files, retained versions and corrupted signatures. Record median and p95,
  CPU, allocation, handles, file bytes read and time to first usable widget.
- Require zero signature checks during ordinary dock and overlay interactions
  with an unchanged catalogue. Verify teardown and cancellation release all
  key handles. Revisit the design if performance requires weakening verification.
