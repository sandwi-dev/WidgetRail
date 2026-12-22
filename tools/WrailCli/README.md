# wrail developer CLI

For an end-to-end walkthrough, see the repository
[widget quickstart](../../docs/developers/widget-quickstart.md). For package and trust
limitations, see [publishing and installation](../../docs/developers/publishing-and-installation.md).
Official builds require signed widget packages. See [Sign and verify a widget](../../docs/developers/widget-signing.md)
for `wrail key`, `pack --sign`, `verify` and first-install publisher approval.
The unsigned pack/install example below assumes a development build.
Global-theme authors should use [theme packaging and
distribution](../../docs/developers/theme-packaging.md).

The CLI supports widget scaffolding, validation, packaging, installation and
preview through the WinUI frontend. Its managed runtime must accompany the tool.
The complete build output is one portable local artifact: copy `wrail.exe`, its
sibling runtime/assembly files, and `templates\ControllerWidget` together. A
copied output can scaffold and package an external widget without this checkout;
copying only the executable is unsupported.

```text
wrail doctor
wrail releases example/widgets
wrail doctor .\\VolumeControl --json
wrail new widget VolumeControl --id dev.example.volume-control --template basic
wrail new widget Discord --template webapp --url https://discord.com/app
dotnet build .\\VolumeControl\\VolumeControl.csproj -c Release
dotnet run --project .\\VolumeControl\\tests\\VolumeControl.Tests.csproj -c Release
wrail validate .\\VolumeControl
wrail dev .\\VolumeControl
wrail dev .\\VolumeControl --log development.log
wrail dev .\\VolumeControl --inspect
wrail preview .\\VolumeControl
wrail preview .\\VolumeControl --scenario ready --output .\\VolumeControl\\fixtures\\ready.scenario.json
wrail preview .\\VolumeControl --scenario ready --pinned-layout compact
wrail preview .\\VolumeControl --scenario ready --pinned-layout @all
wrail render .\\VolumeControl\\fixtures\\ready.snapshot.json --output snapshot.json
wrail replay .\\VolumeControl\\fixtures\\ready.snapshot.json .\\VolumeControl\\replays\\smoke.json
wrail pack .\\VolumeControl --configuration Release --output .\\VolumeControl-1.0.0.wrwidget
wrail install .\\VolumeControl-1.0.0.wrwidget
wrail inspect .\\VolumeControl-1.0.0.wrwidget --json
wrail install github:example/widgets@v1.0.0/volume-control.wrwidget --sha256 <64-hex-digest>
wrail update dev.example.volume-control
wrail theme update dev.example.ocean-night
wrail list
wrail disable dev.example.volume-control
wrail version list dev.example.volume-control
wrail version select dev.example.volume-control 1.0.0
wrail version rollback dev.example.volume-control
wrail enable dev.example.volume-control
wrail disable dev.example.volume-control
wrail uninstall dev.example.volume-control

wrail authority-recovery list
wrail authority-recovery retry <confirmation-token>

wrail theme new "Ocean Night" --id dev.example.ocean-night --publisher dev.example
wrail theme validate .\OceanNight
wrail theme preview .\OceanNight
wrail theme pack .\OceanNight --output .\dev.example.ocean-night-1.0.0.wrtheme
wrail theme inspect .\dev.example.ocean-night-1.0.0.wrtheme
wrail theme install .\dev.example.ocean-night-1.0.0.wrtheme
wrail theme list

wrail launcher-theme new "Deep Space" --id dev.example.deep-space --publisher dev.example
wrail launcher-theme validate .\DeepSpace
wrail launcher-theme preview .\DeepSpace --output .\deep-space.preview.json
wrail launcher-theme pack .\DeepSpace --output .\dev.example.deep-space-1.0.0.wrlauncher
wrail launcher-theme inspect .\dev.example.deep-space-1.0.0.wrlauncher
wrail launcher-theme install .\dev.example.deep-space-1.0.0.wrlauncher
wrail launcher-theme list
wrail launcher-theme remove dev.example.deep-space 1.0.0
```

## Commands

- `releases <owner/repository>` groups widget/theme packages from public GitHub
  releases by tag, showing readable sizes and a copyable install command for each
  package. Use `--page` (20 releases per page), `--include-prerelease`, `--tag`,
  or `--json` for SHA-256 hashes and exact byte sizes. No authentication, package
  downloads, source cloning or background polling occurs during discovery.
- `update <widget-id>` and `theme update <theme-id>` validate a candidate and
  print a review plus an exact apply command. `--repo` supplies a source for
  older/local installs; `--tag` and `--asset` select an explicit candidate.
  `--apply` requires the reviewed tag, asset and SHA-256. Widget updates require
  a disabled widget and preserve previous versions; theme updates preserve the
  appearance selection. See [manual updates](../../docs/reference/cli-packages.md#review-and-apply-an-update).
- `doctor [project-directory|widget.csproj]` checks the selected .NET SDK, CLI/SDK
  release pairing and WinUI executable discovery without building or launching a
  widget. Use `--host` for an explicit host and `--json` for a versioned report.
  Missing prerequisites produce actionable messages and exit code 1. This is
  a development prerequisite check, not a hardware or runtime health test.
- `inspect <file.wrwidget>` validates and hashes the same locked package stream
  without installation or code execution. It reports permissions, execution
  model, host API requirements, architectures, pinned support and package size.
  Add `--json` for versioned metadata. It does not verify publisher identity.
- `new widget` selects the closed version-2 `basic`, `data`, `media`,
  `embedded-media`, `multipage`, or `webapp` controller-first C# template inventory and a
  matching `WidgetRail.WidgetSdk` package in `.widgetrail/packages`. Its
  `template.json` is a closed inventory of bounded text templates and
  byte-preserved binary assets; undeclared, missing, duplicate, traversing,
  reparse, oversized, or unsupported inputs are rejected with the affected
  file or manifest rule. Generation occurs in a private sibling staging
  directory, validates the complete scaffold, and publishes it with one
  directory rename. A failed command removes its staging directory and never
  creates, deletes, or overwrites the requested output path. Consequently the
  output path must not already exist, even as an empty directory. Its
  generated `NuGet.Config` clears external feeds and resolves that dependency
  only from the relative project-local feed, so the scaffold builds offline in
  a clean directory without a platform checkout, machine-wide package-cache
  dependency, or machine-specific project reference. The external-consumer
  contract verifies this with a fresh temporary `NUGET_PACKAGES` root and the
  generated cleared `NuGet.Config`. Each sibling `MSTest.Sdk` 4.3.2 project
  executes the same semantic scenario declared for isolated `wrail preview`; no
  repository project reference or credential is generated. Tests have a separate
  `tests/NuGet.Config` that downloads MSTest and its dependencies from NuGet.org
  on the first run. It keeps the WidgetRail SDK mapped to the local feed.
  `eng/WidgetSdkRelease.props` supplies the shared pre-release version and
  supported template version stamped into the CLI and SDK. The generated
  package adds a deterministic content suffix and the project references that
  exact package version; mismatched CLI/SDK/template release units fail before
  publication. The local SDK package contains `WidgetSdk.dll`,
  `WidgetProtocol.dll`, the narrow `WidgetApplicationRuntime.dll`
  bootstrap, and its .NET-only `WidgetBrokerTransport.dll` dependency. All four
  assemblies contribute to the content-addressed package version. CLI,
  the host-side runtime, `PlatformBroker`, catalog, and
  Settings assemblies remain product implementation and are not bundled into
  the generated widget.
- `validate` checks strict manifest JSON and every WRSS file in a widget
  directory. WRSS validation uses the shared `WidgetStyling` parser/compiler,
  enforces typed bounded properties, and blocks scripts, expressions, URLs,
  file paths, import escapes, and malformed rules. Safe clamping is reported as
  a warning; syntax, security, and type errors fail validation.
- Use a development CLI and host for the local unsigned `dev` loop.
  It accepts a widget source
  directory, one `.csproj`, a prebuilt package directory, or one
  `.wrwidget`. Source projects are validated, built in a child `dotnet`
  process with a 120-second default timeout, staged as a catalog-valid package,
  installed into a session-only catalog, and opened by the unpackaged WinUI overlay.
  Managed sandbox projects run through `WidgetWorkerHost` in a package-specific
  AppContainer. See [worker runtimes](../../docs/reference/widget-packaging.md#worker-runtimes)
  for native and full-access packages. The CLI never loads the widget assembly.
  `--host` selects an explicit `OverlayFrontend.WinUI.exe` path;
  `--installation-root` supplies its complete runtime payload (required when
  using a separately built debug frontend). Without `--host`, the frontend is
  resolved directly within the installation root. Default discovery checks the
  CLI's containing installation, then the current directory's ancestors, then
  `HKCU\Software\WidgetRail\Installation` / `ApplicationRoot` written by Inno Setup.
  No package registration or certificate installation is needed.
  `--configuration` selects the project build configuration,
  `--build-timeout-seconds` is bounded to 10–600 seconds, and `--debounce-ms`
  is bounded to 50–2000 milliseconds.
  `--log <new-file>` records bounded build/lifecycle messages for this invocation.
  Files are created exclusively and capped at 2 MiB; a cap or write failure
  stops file logging while console feedback continues. It does not collect
  installed-host or widget runtime logs. Generation phases, readiness duration
  and unexpected dev-host exits are reported in the terminal.
  `--inspect` opens a read-only native inspector for the development widget.
  It uses production renderer capture for its node tree, layout map, resolved
  styles, focus/cursor information and render timings. Pause capture from its
  menu, or close it and press F12 in the overlay to reopen. A matching host
  build is required. See [visual inspection](../../docs/reference/cli-workflows.md#inspect-a-running-development-widget).
  Source projects use bounded non-recursive per-directory handles for the
  manifest, project file, C# source set, `Directory.Build.props/targets`, and
  WRSS sources; newly created source/style directories are adopted after a
  bounded safe recapture. Prebuilt package directories watch the same bounded,
  reparse-safe file tree consumed by `pack`, including payload dependencies,
  assets, and initially empty directories. Events are coalesced before one
  complete rebuild. Before replacing a last-good overlay, a hidden probe that
  owns no controller/hotkey input must connect to WidgetBridge, reconcile the
  exact installed widget instance in the unique catalog generation, transition
  that widget to `Visible`, launch its generic worker, obtain a protocol-valid
  snapshot for the same instance, and return it to `Background`. Only then may
  it atomically publish a nonce-authenticated readiness record. A valid
  permission-denied UI is still a successful snapshot; worker construction or
  rendering failure is not. The interactive host performs the same bounded
  handshake. Missing, stale, or forged records fail closed, and an active-host
  startup failure restarts the previous generation. Ctrl+C cancels the current build, verifies termination of the
  overlay/bridge/worker process tree, and retries temporary-catalog removal;
  unreclaimed processes or files are reported as cleanup failure. The workflow
  never modifies the user's installed-widget catalog.
- `render` is data-only: it validates, bounds, and prints an existing semantic
  snapshot tree and can write a canonical copy. DLL input fails closed before
  type resolution or output handling. Use `dev` when author code must execute;
  it retains the production AppContainer/worker boundary.
- `preview` lists bounded scenario declarations without loading author code, or
  executes one selected declaration in the isolated preview worker. Add
  `--pinned-layout <exact-id>` to inspect one package-authored pinned projection,
  or `--pinned-layout @all` to inspect all declarations in stable declaration
  order. The output uses the production snapshot validator and the same semantic
  tree formatter as `render`; it includes names, bounded surface extents, roots,
  input scopes, initial focus, actions, shortcuts, focus edges, and accessibility
  metadata. Likely duplicate authored roots are a warning, not a validation
  failure. With `--output`, the versioned scenario JSON is still written while
  the pinned diagnostics remain terminal output. This is not native rendering
  or a screenshot.
- `install` and `enable` reject a package declaring the versioned
  `full-trust-application-v1` entrypoint unless the same command includes
  `--accept-full-trust`. The command then states that the exact package
  executable runs as an ordinary current-user process, outside AppContainer,
  with the user's ambient file, network, registry, database, and child-process
  authority. This is an explicit trust decision, not a capability grant or a
  publisher-verification result. See the
  [widget authoring guide](../../docs/maintainers/security-and-trust.md#execution-models)
  for the manifest and bootstrap contract.
- `replay` walks explicit D-pad focus edges and resolves `A` actions and
  declared non-Guide shortcuts from a versioned JSON event stream.
- `pack` accepts a source widget directory or `.csproj`, or an already-staged
  package directory. Source mode validates manifest and WRSS, runs a bounded
  isolated build with private intermediates, omits compiler symbols, stages the
  declared payload, and then applies the normal packer. Directory mode remains
  the low-level contract and includes its complete bounded tree. Both modes
  reject reparse points, path escapes, ambiguous Windows names, case
  collisions, and oversized trees, then write an ordinal, fixed-metadata,
  deterministic `.wrwidget` ZIP. Use `--configuration` and the bounded
  `--build-timeout-seconds` only for source mode.
- `install` accepts a local `.wrwidget`, an absolute HTTPS URL, or the
  deterministic GitHub shorthand
  `github:owner/repository@tag/asset.wrwidget`. The shorthand maps directly
  to that named GitHub Release asset; it does not query "latest," clone a
  repository, build source, or execute downloaded code. HTTPS URL installs require
  `--sha256` followed by the expected 64-character hexadecimal digest. GitHub
  shorthand can resolve GitHub's asset digest or a standard release checksum
  manifest when the flag is omitted. Local
  installs may also use the option. Every package is validated and extracted
  through the shared `WidgetCatalog` safety boundary. Installed
  `<id>/<version>` directories are immutable; installing the same version again
  is an error.
- `list`, `enable`, and `disable` inspect or update persistent catalog state.
  Official builds default to `%LOCALAPPDATA%\WidgetRail\signed-widgets`.
  Development builds without a configured release key use
  `%LOCALAPPDATA%\WidgetRail\widgets`. The `--catalog <root>` option changes
  the directory without changing signature enforcement.
- `uninstall <widget-id>` requires the widget to be disabled, atomically
  retires the package ID from discovery, removes all of its immutable versions,
  removes/reindexes its catalog-state entry, and retires that catalog's
  package-scoped portable-app registrations. Each `--catalog` root has its own
  `broker/portable-apps` store. If physical cleanup remains, the command reports
  cleanup pending and a later uninstall operation on this catalog retries it.
  It does not enumerate or purge provider-owned secrets; a widget must clear
  known secret slots through its public host service before uninstall when that
  behavior is desired.
- `repair list` is the bounded, data-only recovery view for a catalog that
  normal validation cannot load. It reads only canonical package/version
  directory names and validated catalog state; it never parses a candidate
  manifest or loads package code. Entries are labeled `removable`,
  `selected-protected`, or `enabled-selected-protected`.
- `repair remove <widget-id> <version>` atomically retires exactly one inactive,
  non-selected canonical version, even when another selected version is enabled.
  There is no `--force` path and no recursive
  path supplied by the caller. Repeat until the reported quota is satisfied,
  then use normal `list`/Settings validation again.
- `authority-recovery list` is a local host-control view of interrupted
  AppContainer content-authority transactions. It prints only a bounded
  confirmation token, validated AppContainer profile name, target count, and
  current/legacy format. It never prints journal paths, content paths, file
  identities, security descriptors, or nested exception details.
- `authority-recovery retry <confirmation-token>` re-reads and compares the
  exact pending transaction before restoring and verifying every recorded DACL.
  Obtain the token from a fresh `authority-recovery list`. Stale or malformed
  tokens fail closed. The command has no journal-root option, raw clear, force,
  path argument, or way to supply replacement authority data.
- `version list <widget-id>` lists every immutable installed version and marks
  the active one. `version select <widget-id> <version>` pins any installed
  canonical dotted numeric version. `version rollback <widget-id>` selects the
  greatest installed version older than the active version; `--to <version>`
  selects a specific older version. Selection and rollback require the widget
  to be disabled and leave it disabled. Review the selected package, then run
  `enable` as a separate decision. Use `version select`, not `rollback`, to move
  forward again.

### Theme authoring and distribution

`wrail theme` is the supported global-theme workflow. It uses the production
`PlatformSettings` catalog and `WidgetStyling` compiler, so validation and
preview do not approximate WRSS with a browser or a second parser.

- `theme new` scaffolds a schema-version-2 `theme.json` and safe starter WRSS.
  A theme ID must belong to its declared publisher namespace and its version is
  canonical dotted numeric notation.
- `theme validate` validates either a source directory or `.wrtheme`. It
  follows package-relative imports, compiles typed values and variables, and
  rejects unreachable WRSS files rather than silently shipping dead content.
- `theme preview` prints deterministic computed properties for the semantic
  canvas, backdrop, panel, tray, tray-item states, text, button states, and
  progress roles. It includes the built-in platform layer. It is intentionally
  non-GUI: it is useful in terminals and CI, but does not replace physical
  resolution, contrast, text-scale, or mixed-DPI visual review.
- `theme pack` creates a deterministic `.wrtheme` ZIP with ordinal paths,
  fixed timestamps, fixed metadata, and a printed SHA-256 digest.
- `theme inspect` reports the exact identity, publisher claim, version, entry,
  expanded size, and archive SHA-256 without executing anything.
- `theme install` accepts a local package, an absolute HTTPS URL, or
  `github:owner/repository@tag/asset.wrtheme`. HTTPS URL installation requires
  `--sha256`; GitHub supports the same published checksum lookup as widgets.
  Installation validates through the same compiler, stages on the
  settings volume under a random directory, holds a bounded cross-process
  lock, and atomically publishes a new immutable `<id>/<version>` directory.
  Existing versions are never overwritten, and installation stops at the
  platform catalog limit of 128 user-theme versions.
- `theme list` reports built-in and installed versions, publisher claims,
  validity, and the first safe diagnostic. `--settings-root <root>` gives all
  theme catalog commands an isolated root for testing; otherwise they use
  `%LOCALAPPDATA%\WidgetRail`.
- `theme remove <exact-id> <exact-version>` uses the same exact-version mutation
  policy as Settings. It removes only an inactive user-installed version after
  revalidation under the catalog lock. Built-in and selected versions are
  protected; sibling versions and the appearance record are not rewritten.

The package format is data-only. A `.wrtheme` contains exact-case root
`theme.json` plus UTF-8 `.wrss` files; assemblies, scripts, executables, images,
fonts, browser content, and arbitrary assets are rejected. Validation also
rejects archive traversal, explicit directory and symbolic-link entries,
reparse points in source/install paths, Unicode/path ambiguity, case
collisions, unsafe Windows names, malformed or duplicate JSON, unsupported
manifest members, invalid imports, and bounded-size/count violations. Current
limits are 65 files, 240 characters per archive path, 4 MiB per entry, 4 MiB
expanded total, and 4 MiB compressed archive size.

Schema-version-2 manifests have this strict shape:

```json
{
  "schemaVersion": 2,
  "id": "dev.example.ocean-night",
  "publisher": "dev.example",
  "name": "Ocean Night",
  "version": "1.0.0",
  "entryFile": "theme.wrss"
}
```

Publisher is a claim, not proof. A digest proves exact bytes, not publisher
identity; obtain it through an independent trusted channel. Packages are not
signed and there is no revocation service yet. Legacy schema-version-1 local
theme directories remain readable by the runtime, but `theme pack` accepts
only the publisher-bearing public schema.
