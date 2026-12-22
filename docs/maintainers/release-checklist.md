# Prepare a public release

WidgetRail ships through per-user Inno Setup with an unpackaged WinUI frontend.
Application MSIX packaging and its signing/trust prerequisite have been removed.
See the [installer contract](../../eng/installer/README.md) for deployment details.

Use this checklist for the exact commit and artifacts being offered to users.
The project has accepted local installers, version stamping, and initial
branding. Publishing those artifacts is a separate step.

## Signed widget cutover

For preview.51, start from the [local release draft](../releases/0.1.0-preview.51.md).
Keep the upgrade warning and link to the [preview.50 File Explorer cleanup instructions](../releases/0.1.0-preview.50.md)
for users coming from preview.49 or earlier. Preserve the folder names
and the warning about unsigned builds. Remove the draft notice only when
preparing the approved release body and after checking the assets below.

Build and test the entire signed distribution with the same publisher root.
Use disposable keys in public examples and test reports. Keep operator
names, machine paths, backup locations, cloud account identifiers, signing
endpoints and issuance records in a separate, access-controlled runbook.
Check screenshots, logs and release attachments for these details before
sharing them.

1. Run `scripts/Test-WidgetSigning.ps1` and `scripts/Test-WidgetKeyRotation.ps1`
   under PowerShell 7 with disposable test fixtures. Review the
   [signing plan](widget-signing-plan.md) gates. Keep the development and
   signed builds in separate MSBuild artifact directories. A separate publish
   destination alone still shares project-reference binaries with other builds.
2. Check the public `WidgetRailOfficialPublisherFingerprint` in
   `eng/WidgetRailRelease.props` against the independently recorded SHA-256
   fingerprint of the publisher root SPKI. The release script passes it as
   `WidgetRailReleaseKey` to the host, bridge, workers, verifier and CLI.
   Direct development builds stay isolated. A conflicting override fails.
   ReleaseVerifier checks the embedded publisher metadata in the actual
   frontend, bridge, worker, Settings and CLI copies of WidgetProtocol.dll.
   Treat a mismatch as a failed build. Regenerate the affected payload in a
   fresh directory and verify both editions before distribution.
3. Run `./scripts/Build-Release.ps1 -PrepareSigning` from a clean checkout.
   Keep the original directory printed by this command as `$signingInputs`.
   Review the resulting directories for Production's optional widgets.
   The [native package list](../../eng/native-workers.json) selects the
   sandboxed native workers. Their Windows linker output can differ across
   rebuilds, even from the same source revision. Keep the exact native files
   until both editions and the Catalogue have been verified.
   Add the remaining Catalogue packages from their source builders as
   separate unsigned directories. For Playnite, follow the
   [integration version checks](../../samples/PlayniteLibraryWidget/DEVELOPMENT.md#playnite-integration-versioning)
   before signing. Bump the add-on version for changes that installed Playnite
   integrations need. Use a new widget package version for every
   changed payload and keep Settings and Catalogue on their host-owned path.
   Use [delegated batch signing](../developers/widget-signing.md) with the
   current grants. Confirm IDs, release key, generation and rollback floor
   against the protected issuance record. Use a protected signer and test
   root restoration before the first release.
4. Return only the verified archives named `<package-id>.wrwidget` to the
   release builder. Supply their directory with `-SignedPackages` and the
   original local `-SigningInputs` from the same clean revision. The sealer
   verifies signatures over the original staged native files or the rebuilt
   managed payload and rejects any mismatch. Use the exact Production seeds
   for Catalogue assets shared between editions. Widget package signing
   leaves the Windows installer and Authenticode policy unchanged.
5. Test both editions, new and previous-preview profiles, failed installs,
   a changed signer, recovery, offline operation and new capability requests.
   Confirm an old shortcut cannot invoke a freshly installed widget. Explain
   reinstallation, sign-in and reassigning shortcuts before users update.
   Do not publish until trust provisioning and the remaining gates in the
   plan have been reviewed.

## Prepare the public repository

- Review the README, user guides, and product screenshots in `docs/images`.
  For preview.51, the two remaining Performance Monitor images and Catalogue
  screenshot URL updates are non-blocking follow-ups (DOC05d).
- Check the MIT license and third-party license/branding notices.
- Review the Git history being published for secrets and personal information. Deleting old notes from the current tree does not erase history.
- Verify the private reporting channel described in [SECURITY.md](../../SECURITY.md).
  Check that a signed-in contributor without write access can see **Report a
  vulnerability** on GitHub’s Security page, or publish a monitored private
  contact. A security policy file alone does not enable private reports.
  For preview.51, setting up the private channel is a non-blocking follow-up (DOC07b).
- Run CI on the exact proposed main commit after an authorized push.

## Check documentation for this build

- Run the focused [documentation check](documentation.md#run-the-check). It checks
  relative links/images, public learning paths and selected source contracts;
  it does not require running the application suite.
- Review changed user flows alongside their implementation: exact Settings labels,
  default opening shortcut, startup behavior, permission prompts and installation
  enablement. Check Bare/Production against `eng/release-content.json`.
- Reconcile app-update behavior with the initiating release as well as the target
  installer. An older installed updater does not acquire the new flow in advance.
- Check each listed integration's actual setup, connection verification and
  credential-removal action. A packaged add-on is not proof of service access.
- Review the screenshot/demo [inventory](demonstrations.md) against the candidate.
  Record exact app/widget versions, commit and tested configuration for new media;
  identify older illustrative captures rather than implying current validation.
- Keep one detailed explanation per topic, and update its summary links. Retire
  completed plans and superseded candidate logs to Git history after preserving
  current contracts, reusable fixture commands and relevant acceptance coverage.

Check the worker response deadline with a delayed tray action. Verify admission,
completion feedback and queue continuity independently. Exercise opening and
closing the overlay while playback is changing. Record any worker retirement
with its reason and the original action.

For captures, qualify HDR-to-SDR highlights on real hardware, application audio,
low disk space, permission loss, review and cancellation. Check Playnite
linking with GameActivity missing and with an ended game session. Verify Discord
voice reconnection, screen sharing and pin recovery with consenting test accounts.
Record live checks separately from synthetic fixture results.

## Build the editions

Build Bare (Settings and Catalogue) and Production (the generally useful starting
selection declared in `eng/release-content.json`). Both include identical host
capabilities, shared runtimes and CLI. Developer edition is no longer shipped;
source samples remain usable with the SDK. Bundle choice must not limit later
widget installation.

From a clean committed checkout with the [development tools](building.md):

```powershell
pwsh -NoProfile -File .\scripts\Build-Release.ps1 -SignedPackages $signedPackages -SigningInputs $signingInputs
pwsh -NoProfile -File .\scripts\Get-InstallerCompiler.ps1
pwsh -NoProfile -File .\scripts\Build-Installer.ps1 `
  -ReleaseRoot .\artifacts\releases\0.1.0-preview.50 `
  -CompilerPath .\artifacts\tools\installer-compiler\package\tools\ISCC.exe
```

Use the actual version from the build output when it changes. Existing release
destinations are not overwritten. The build records source and packaging revisions
and validates the catalogs and file inventory for both editions.
The builder compiles WinUI plus the shared native platform/preview boundaries;
it does not build the retired native renderer or require Rust/Taffy.

Read the [installer contract](../../eng/installer/README.md) for runtime provisioning,
startup ownership, uninstall behavior, and the supported GameInput minimum.

## Check the user journey

- Fresh installation on supported Windows without developer tools.
- Missing-runtime prompts, cancellation, failure messages, and retry after restart.
- Upgrade and edition switch with settings and add-ons preserved.
- Startup enabled/disabled, including a Windows Startup Apps override.
- Widget installation, permission review, manual update, and removal.
- Uninstall with data kept and with explicit data deletion.
- Representative controllers, display scales, media, window previews, and games.

Include browser page/pin transfers, permission cancellation, webapp removal and
clear-data/update preservation; notification suppression and stale entries;
capture with optional application audio; and representative performance-monitor
providers (unavailable readings must not look like zero). For service integrations,
verify each account/profile separately, including PoE1/PoE2 trade sign-in and
Playnite's installed/portable, running/stopped and missing-Bridge cases. Exercise
multiple display scales and actual controllers on the exact release candidate.
Historical implementation checklists do not qualify a new release automatically.

Full-access add-ons may save data outside the host's directories, including
credentials in Windows Credential Manager. The host uninstaller does not
generically erase arbitrary add-on-owned stores. Review and document those
cleanup boundaries before describing uninstall as removing every possible sign-in.

## Publish deliberately

Lead both the checked-in release notes and the rendered GitHub release with
**Download WidgetRail for Windows x64**. Link the standard installer directly,
state what comes with it and direct add-on users to Catalogue. Follow with the
Bare installer, verification instructions and SHA256SUMS.txt. Keep upgrade
warnings immediately visible. Use absolute links in the GitHub release body.

- Match both installer links to the actual tagged assets under
  `releases/download/v<VERSION>/`. The standard filename is
  `WidgetRail-<VERSION>-win-x64-setup.exe` and Bare adds `Bare-` before the version.
  Never combine a moving latest tag with a versioned filename.
- Check Authenticode status for each build and update the SmartScreen wording
  accordingly. Compare both SHA-256 values with the matching entries before
  release and check that a different file fails verification.
- Keep public README and Getting started downloads on the last published build
  until the new assets are public. Once authorized and live, test both direct
  links signed out, then update those pages, the checksum link and the example
  filenames together. Check the rendered links, hashes and edition labels again.

Publish every Catalogue-listed widget as a package, including widgets preinstalled
by Production. SDK Gallery, Clock, Embedded Media Sample and Full Application
Reference remain buildable source examples; they do not need Catalogue listings
or release assets. Discord, Game Help, Display Controls, Twitch and MapGenie remain
separate downloads. Build their release assets separately:

```powershell
./samples/DiscordWebViewWidget/Build-CommunityPackage.ps1
./samples/GameHelpWidget/Build-CommunityPackage.ps1
./samples/DisplayProfilesWidget/Build-CommunityPackage.ps1
./samples/TwitchWidget/Build-CommunityPackage.ps1
./samples/MapGenieWidget/Build-CommunityPackage.ps1
```

Discord uses the common archive validation/packing flow with its own backend
composition step. The older `samples/DiscordWidget` is a source-only webapp.
For local-only testing, supply the Discord archive beside the installers and
install it through Settings; do not publish a release or invent a download URL.
The full-access package has a different identity from the old sandboxed webapp,
so the user reviews a new installation and signs in rather than changing trust
through an ordinary update. Keep the Terms of Service warning in the listing and
user guide. User acceptance for continued testing is not exhaustive hardware or
performance certification.

After building the editions, assemble the signed Catalogue locally. Set
`$productionRoot` to the verified Production edition, `$signedPackages` to
the signed batch, and `$assets` to a new directory. The exporter verifies
the publisher and listing identities and creates versioned archives and
checksums. Publish only the final signed set after approval.

```powershell
./scripts/Export-SignedWidgetCatalogue.ps1 -ProductionRoot $productionRoot `
  -SignedPackages $signedPackages -OutputDirectory $assets
```

The common builder also prepares development packages for first-party
widgets and Browser. Keep its unsigned outputs separate from release assets.

```powershell
foreach ($widget in @('AudioMixer','CaptureLibrary','PerformanceMonitor','MediaSessions',
    'GamesApps','NetworkControls','Power','Browser')) {
    ./scripts/Build-MarketplacePackage.ps1 -Widget $widget -OutputDirectory ./artifacts/catalogue-addons/release
}
```

Controller Mapper needs the exact archive seeded by Production. Both editions
pin the verified content digest to authorize controller mapping. After building
the editions, export that package with
`./scripts/Build-MarketplacePackage.ps1 -Widget ControllerMapper -OutputDirectory ./artifacts/catalogue-addons/release`.
For a custom release path, pass the Production edition folder as `-ProductionRoot`.
Verify that an enabled installation works with both editions and that a mismatched
archive cannot use the controller service.

PoB, Spotify, YouTube Music and Playnite retain their package builders because their
payloads have additional requirements. Check Catalogue inventory against actual
published assets; do not publish a new listing without its validated package.

Publish the resulting immutable `.wrwidget` archives alongside the release. GitHub's asset digests are supported; when publishing a checksum manifest, combine the generated `SHA256SUMS.txt` entries into one release-wide file with each asset listed once. A shared `-OutputDirectory` accumulates that file automatically. Individual `.sha256` sidecars are also generated for manual verification. The Catalogue selects compatible published assets; a catalog entry alone is not a downloadable package. Review installation/enablement and permission requests with a fresh widget catalog before release.

Choose the executable-signing and distribution policy. Application signing is
optional for this installer path. Test the download/install experience
on a normal user account, including the warnings an unsigned preview may show.
Review third-party redistribution terms for the actual bundle and retain notices.

Advance versions according to [Versioning](versioning.md), publish immutable
artifacts with checksums and release notes, and describe remaining compatibility
limits. Clean-machine coverage and signing are release work, not something a
documentation pass can certify.
