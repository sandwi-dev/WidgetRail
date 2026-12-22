# Native host to managed widget bridge

The bridge is a disposable managed sidecar. The native overlay starts it with a
random pipe name and a host catalog path; the bridge creates a
current-user-only named-pipe server and exits after the native connection ends.
The WinUI host renders the bridge’s declarative output. Third-party widget
assemblies and native workers execute in separate processes.

```powershell
WidgetBridge.exe --host-pipe wrail-host-<random> --catalog widgets.json
```

The bridge waits 10 seconds for its native client by default. Configure
`--accept-timeout-ms` and `--max-message-bytes` when launching it. The default
and absolute frame limits both use [`MaximumEncodedArtworkFrameBytes`](../WidgetProtocol/ProtocolConstants.cs)
(currently 12 MiB). Individual payload types have their own limits.

## Framing and envelope

Every message is UTF-8 JSON preceded by a 4-byte unsigned-equivalent,
little-endian length. The length must be in `1..maximumMessageBytes`. JSON is
strict: property names are camelCase, enum strings are camelCase, and unknown
members are rejected.

```json
{
  "protocolVersion": 1,
  "type": "get-snapshot",
  "requestId": 3,
  "payload": { "widgetId": "clock" }
}
```

Native requests use nonzero monotonically increasing `requestId` values.
Responses repeat that value. Events have `requestId: 0`. The first request must
be `hello` with `{ "clientName": "WinUI" }`; the bridge responds with
`hello-accepted`.

## Requests

| Type | Payload | Response |
| --- | --- | --- |
| `list-widgets` | `{}` | `widgets` with public descriptors, semantic icons, and quick actions |
| `get-platform-appearance` | `{}` | `platform-appearance` with revision, selected theme, bounded settings, and typed shell styles |
| `get-snapshot` | `{ "widgetId": "clock" }` | `snapshot` with `widgetId`, validated protocol snapshot, and computed `renderStyles` |
| `get-snapshot` (protocol-18 opt-in) | `{ "widgetId": "clock", "capabilities": { ... }, "baseSequence": 7 }` | atomic `presentation-update` when the exact retained base is current and the validated update is cheaper; otherwise a complete `snapshot` checkpoint |
| `set-widget-lifecycle` | `{ "widgetId": "clock", "state": "visible" }` | `acknowledged` |
| `action` | `{ "widgetId": "clock", "action": WidgetActionEvent }` | `acknowledged` |
| `quick-action` | `{ "widgetId": "clock", "quickActionId": "refresh", ... }` | `acknowledged` |
| `controller-input` | `{ "widgetId": "clock", "input": ControllerInputEvent }` | `controller-input-result` with `handled` |
| `stop` | `{}` | `acknowledged`, then clean sidecar exit |

Dashboard quick actions are widget-snapshot commands shown while a dashboard
card is selected (the initial “hover” interaction). The normal native path is a
`controller-input` whose dashboard context, button, positive input sequence,
and snapshot sequence identify one action in the bridge's latest validated
cached snapshot. The catalog `quick-action` request remains only as a bounded
tooling/compatibility path for host-owned catalog metadata; native code must not
know widget action IDs.

Presentation updates are pull-based and explicitly negotiated per request.
The bridge retains only its existing last validated snapshot for the exact
runtime/presentation generation, forwards a worker-produced update only after
materializing and validating it against that base, and otherwise returns a
complete checkpoint. Legacy/native callers omit `capabilities`, so this contract
does not activate incremental native traffic by itself. Update batches are
bounded by protocol version, operation count, serialized bytes, tree depth and
node count; malformed, stale, mismatched, and oversized batches fail closed.

`controller-input` is the normal native integration path. Its input contains
`button`, `phase`, `context`, optional `focusedElementId`, `sequence`,
`monotonicTimestampMicroseconds`, `activeInputScopeId`, and
`snapshotSequence`. For `dashboardQuickAction`, the SDK resolves the button
from the latest rendered snapshot's `quickActions`. The host owns A activation,
B close, Y reorder, D-pad/analog navigation, and Guide; widgets may declare X,
bumpers, triggers, stick clicks, or Menu as dashboard quick actions. View is
reserved for host pinned-surface navigation; authored View mappings are rejected.

A snapshot quick action may optionally name one `WidgetQuickActionCapability`
(capability ID plus operation ID). For a Pressed event while the widget remains
Visible, the bridge revalidates the exact cached snapshot/button/sequence,
closed control operation, package declaration, and worker session before
recording a dormant host-owned reservation for at most 10 seconds. The
reservation is not broker authority; it only allows bounded serial widget work
to reach its exact call. When the exact typed operation is invoked, the runtime
atomically matches and removes the reservation and asks the identity/PID-bound
companion to activate one broker lease for at most two seconds. The broker
consumes the exact operation once and still enforces consent, payload, provider,
and revocation checks. Neither stage promotes lifecycle or authorizes
subscriptions/background work, and neither can be minted by widget IPC.

For `openWidget`, the SDK requires `activeInputScopeId` and
`snapshotSequence` to match its latest snapshot. It checks a focused-node
shortcut and then the explicitly active Stack/Row/Scroll scope. A focus ID outside the
scope, a stale sequence, or the wrong scope returns unhandled. Focus may be
absent, allowing a modal container's B shortcut to resolve. Lookup never
bubbles into parent or sibling scopes.

The MVP native host emits only `pressed`. A is reserved for focused button
activation and D-pad for focus navigation, so neither may be declared as an
open-widget shortcut. A widget may override the SDK handler for richer controls
within the semantic events the host actually transports. The older `action`
and catalog `quick-action` messages are tooling/compatibility paths; native code
must not contain per-widget action IDs.

Lifecycle state is host-authoritative, not worker-process state. The bridge
accepts only `background`, `visible`, or `interactive`; `created` and
`destroying` are runtime-owned and rejected on this transport. The native host
publishes `visible` for the selected dashboard card, `interactive` for the open
widget, and `background` before hiding or switching it. Requesting Background
for an unstarted worker remains lazy and does not launch it. Duplicate stable
transitions are idempotent.

`WidgetBridgeServer` owns only the pipe session, framing, request routing,
reserved Stop handling, replies, and serialized writes. One internal client
registry owns the current catalog revision and every worker generation,
including operation serialization, residency admission, cached snapshots,
idle unload, restart, catalog replacement/removal, and terminal disposal.
Request handlers consume typed registry operations and immutable results; they
never retain mutable registration objects. Each generation has one bounded
notification lane: it retains only the latest queued invalidation and at most
32 ordered, non-coalescible action/runtime failures. Overflow is counted with a
saturating counter, never converted into an unbounded task or exception list.
Only an accepted lane item receives a publication lease; coalesced, full, and
closed admissions do not create one.

A retiring generation remains the reserved widget slot, closed to new
admission, until its exact-generation publication leases, tracked idle work,
client, and residency lease drain. Retirement closes and cancels its
notification lane before waiting for admitted sends. Lane cancellation may
withdraw an event while it waits for the server's serialized writer. One
internal frame-write boundary owns reply and event writer admission, the fixed
four-second in-flight deadline, and session abort through one adapter to the
real frame channel. Once a frame starts, request or publication cancellation
no longer interrupts it; a stalled frame terminates the session before another
frame can use the possibly partial stream. This changes only internal pipe-
session behavior, not the framing format or public protocol. Registry identity
changes happen under the catalog gate, while external client cancellation and
disposal start only after leaving that gate. A cancelled or timed-out restart
transfers the reserved generation to the same tracked exact-once retirement
path, so concurrent requests cannot create a competing worker. Replies and
admitted events retain their internal generation lease through the server's serialized
send. Restart prepares and lifecycle-restores one fresh client before
publication; every unpublished client is disposed on failure. Terminal
disposal owns active retirement tasks in one registry set, with each
registration's resource and terminal completion outcomes shared by waiters. It
attempts every client and retains only a saturating failure count plus the first
failure before completing its one shared outcome; registrations do not retain
an unconsumed duplicate retirement task.

`RunningWorkerCount` reports admitted residency slots rather than only
operation-ready sessions. It therefore remains nonzero while a terminal
session is completing bounded cleanup and releases the slot at the same exact
boundary as `ResidencyBudget`. Per-widget diagnostic `IsRunning` continues to
mean that the current session is operation-ready. Consumers which require full
worker retirement wait for `RunningWorkerCount` to reach zero; they do not
combine two unsynchronized snapshots or add a delay.

A launched Background worker remains resident under the default `keep-alive`
policy. Entering Background cancels the shared Visible/Interactive lifetime
used by presentation work, but explicitly permitted widget-lifetime background
work may continue. Manifest `residencyPolicy` schema 1 also supports
`suspend-when-hidden` and an explicit 5–86,400-second `unload-after-idle`.
Suspension is cooperative lifecycle cancellation, not Windows thread
suspension. Idle unload serializes with operations, caches the last validated
snapshot, sends bounded Destroying, releases the worker and companion, and
recreates the worker lazily when it becomes visible. Intentional unload does not
consume crash budget. The capability broker denies normal operations and every
subscription in Background.

Application-worker count has no framework limit by default.
`--max-resident-workers` provides an optional positive trusted launch-time cap
for a user or administrator who wants one. Optional manifest memory guidance is
reported in diagnostics but is neither reserved nor enforced as a private-memory
ceiling. Admission and accounting remain serialized before launch. A configured
cap never evicts an existing `keep-alive` worker. Reservations are released by
failed launch/crash, idle unload, restart retirement, catalog removal, and
shutdown. The exact trusted Settings identity uses one separate control-plane
slot, and private diagnostics report the configured application cap or its
absence alongside both worker counts and advisory memory.

For a widget with closed declared capabilities, the bridge creates a fresh
`BrokerWidgetProcessCompanion` on every worker start/restart. Package,
publisher, instance, declarations, consent store, backend, random pipe, and
nonce are bridge-owned. The runtime propagates only host lifecycle to its
`BrokerPipeServer`; worker messages cannot promote broker lifecycle. The worker
bootstrap authenticates the nonce/full identity and attaches typed
`WidgetHostServices` before widget creation. For installed/community workers,
the companion pipe is additionally ACLed to the runtime's exact AppContainer
SID, labeled for Low-integrity access, and bound to the exact started PID before
accept. The production bridge composes the narrow real Core Audio, Windows
network/Bluetooth, foreground-activity, Start Menu app-library, and GSMTC
media-session providers plus constrained loopback JSON and write-only package
secret services;
deterministic tests use `SimulatedPlatformBrokerBackend`.
See [widget capabilities](../../docs/reference/capabilities.md) and [local companion HTTP
and private secrets](../../docs/reference/community-companion-services.md).

Asynchronous `widget-invalidated` and `widget-failed` events identify the widget
by catalog ID. `platform-appearance-changed` instead contains only the newly
published global revision. Worker executable paths and arguments are never
returned to the native process.

## Platform appearance and live theme revisions

At startup the bridge loads strict current-user appearance settings and an
exact theme ID/version through `PlatformSettings`. It watches only
`platform-settings.json` and the versioned theme tree with `FileSystemWatcher`;
there is no scan or timer poll while files are unchanged. Write/create/delete/
rename bursts are coalesced for 200 ms.

A valid reload publishes one immutable revision, clears per-widget layered-
theme caches, and emits:

```json
{
  "protocolVersion": 1,
  "type": "platform-appearance-changed",
  "requestId": 0,
  "payload": { "revision": 4 }
}
```

Invalid settings, missing/invalid theme versions, unsafe imports, or WRSS
errors retain the last valid appearance and revision. A client retrieves the
complete current value with `get-platform-appearance`; the response includes
the exact theme ID/version, finite bounded interface/text scale and backdrop
opacity, motion preference, and typed maps for 12 semantic shell states. This
request never launches a widget worker. Its optional `display` object (`id`, `name`,
`devicePaths`) reports the host-selected monitor connections. The shared display
provider resolves a physical serial identity and returns `activeDisplayId`; only
that resolved ID and the label reach the private Settings channel. This context is
session-local and never writes preferences. The response also carries an optional
`displayScales` map, bounded to 32 monitor identities, with `interfaceScale` and
`textScale` pairs. Native placement selects a saved pair or the global fallback
before building its anchor. Display selection does not change the theme revision.
Duplicated outputs use a stable identity for their shared display group. Missing
or duplicated hardware serials use connection-based sizing keys. Monitor identity
is refreshed when selecting a new placement anchor, not during painting.

For widget snapshots, the bridge compiles explicit platform → widget → user
layers. Higher layer priority wins before selector specificity, so a user
semantic-role rule can override a widget ID rule. Static selected/disabled
snapshot state participates in both complete `base` and `focused` maps. The
cache key includes the global revision.

The native client consumes the initial platform appearance and later revision
events, coalesces the latest announced revision, ignores stale values, and
retains its last good state after a failed refresh. It applies supported shell
styles, interface geometry, shell WinUI text scale, backdrop opacity, and
motion without launching or restarting widget workers. It also passes bounded
platform text scale through the native post-style accessibility policy into
generic declarative widget text and layout, preserving non-compounding `em`
inheritance. A global change reaches widget pixels when the host requests that
widget's next snapshot.

## Computed render styles

Native code never reads or parses WRSS. The bridge loads each configured widget
style package, layers it with the current platform/user theme, and compiles
typed results per global revision. The excerpt below omits other required
fields. The [bridge envelope](../WidgetBridge.Contracts/BridgeProtocol.cs)
and the [widget snapshot](../WidgetProtocol/ProtocolConstants.cs) have
independent protocol versions.

```json
{
  "protocolVersion": 1,
  "type": "snapshot",
  "requestId": 3,
  "payload": {
    "widgetId": "clock",
    "snapshot": { "protocolVersion": 165, "sequence": 1 },
    "renderStyles": {
      "refresh": {
        "base": {
          "font-size": {
            "kind": "length",
            "text": "18px",
            "number": 18,
            "unit": "px"
          }
        },
        "focused": {
          "scale": {
            "kind": "number",
            "text": "1.04",
            "number": 1.04,
            "unit": null
          }
        }
      }
    }
  }
}
```

`renderStyles` contains every snapshot node keyed by its stable node ID, even
when both state maps are empty. `base` and `focused` are independently complete
computed styles; native must select the appropriate map rather than implement a
cascade or merge pseudo-state rules itself. Resolution uses the closed
lower-camel node role (`stack`, `row`, `scroll`, `text`, `button`, `progress`,
`spacer`, `image`, `icon`, `loadingIndicator`, `actionSurface`, `grid`,
`textEntry`, `mediaViewport`, `backgroundSurface`, or
`focusPresentationSurface`) plus the node ID and style classes. Value `kind` is one of
`color`, `length`, `lengthList`, `number`, `integer`, `ratio`, `duration`,
`keyword`, or `fontFamily`. `text`, `number`, and `unit` preserve the compiler's
typed canonical value; numeric and unit fields are explicitly `null` when they
do not apply.

The bridge enforces the protocol's 2,048-node ceiling, at most 64 properties per
node state, at most 32,768 properties per response, bounded property/value
strings, and the negotiated length-prefixed message ceiling.

## Catalog

```json
{
  "catalogVersion": 1,
  "genericWorkerExecutable": "runtime/WidgetWorkerHost/WidgetWorkerHost.exe",
  "widgets": [],
  "bundledWidgets": [{
    "id": "media-sessions",
    "packageId": "widgetrail.firstparty.media-sessions",
    "instanceId": "media-sessions.default",
    "packageRoot": "runtime/MediaSessions",
    "icon": "music",
    "quickActions": []
  }]
}
```

For a trusted `widgets` entry, `styleFile` is optional and must be a normalized
package-relative `.wrss` path under the catalog directory. For a
`bundledWidgets` or installed package, the bridge discovers
`styles/default.wrss` under its immutable package root. The styling package
loader rejects absolute paths, schemes, backslashes, `.`/`..` traversal,
reparse-point escapes, oversized sources, unsafe imports, and invalid WRSS. A
configured invalid style prevents that entry from publishing, with bounded
relative-file, line, column, code, and single-line diagnostics; absolute
package paths are not disclosed. Widgets without a style file receive empty
`base` and `focused` maps for every node.

`icon` is an optional closed `WidgetGlyph` semantic value (`music`, `settings`,
`connection`, and the other SDK glyphs). It defaults to `connection`. Unknown
values fail catalog loading; widgets cannot supply SVG, font, file, or drawing
payloads through the descriptor.

The host catalog has two distinct sections. `widgets` contains the small set of
trusted Job-only exceptions with host-owned executable, arguments, and policy.
`bundledWidgets` contains platform-shipped packages intentionally held to the
community execution model: the catalog pins shell ID, package ID/root, instance,
icon, and optional presentation metadata, while the package manifest supplies
publisher, entrypoint, name, capabilities, memory request, residency, and
styles. Sandboxed entries use the generic managed worker or their declared
native worker executable. Both require a host-created AppContainer. A manifest
or worker message cannot request the Settings launch policy.

Catalog structure, the complete declared widget/package identity set, and the
shared generic worker are validated before individual admission. Malformed
catalogs, duplicate identities, or invalid shared worker authority fail closed;
on reload they retain the last-good catalog. The exact trusted Settings identity
also remains required for normal `--show` startup. Any other widget-local
declaration, package, manifest, entrypoint, capability, integrity, path, or WRSS
failure excludes only that widget. Healthy widgets still publish, and the
Settings catalog diagnostic names each rejected widget with a bounded stable
reason. A reload that makes a previously valid widget locally invalid removes
and retires it; correcting the package admits it through the ordinary catalog
generation path. Invalid styles are never replaced with an empty or prior theme.

At startup the bridge also discovers the current-user `WidgetCatalog` and joins
enabled, host/architecture-compatible packages in persisted order. It assigns
each installed package a verified package root and selects its launch path
from the validated runtime and trust model. Listing does not launch workers. Disabled
packages stay inert. Invalid installed state or package integrity publishes a
trusted-only catalog revision; Community registrations are removed
synchronously and running workers retire before a stale ID can relaunch. A
conflicting, incompatible, unsupported-capability, or invalid-WRSS installed
package is skipped with a bounded warning. Supported
required and optional manifest declarations are combined into the broker
declaration set; neither kind is auto-granted.

For `dotnet-worker`, `WidgetWorkerHost` loads a public concrete SDK `Widget`
type from the verified package root. It rejects path escapes and reparse
points. For `native-worker-v1`, the host launches the package executable.
Both sandboxed runtimes use a package-specific, capability-free Low-integrity AppContainer
with a stripped environment, explicit read/execute runtime and package grants,
and Job Object process-tree accounting/UI/cleanup restrictions. Child processes
remain in the same non-breakaway Job and are terminated with it. Main and
broker pipes verify the exact worker PID in addition to their protocol
authentication. Isolation setup is fail-closed; there is no Job-only fallback.
The native host and bridge never load the widget assembly.

Win32k system-call disable is not active: testing that mitigation caused
CoreCLR DLL initialization failure (`0xC0000142`). Job Object UI restrictions
remain enabled.

Trusted bundled Settings uses a host-controlled Job-only path for desktop-user
resources. The standalone
[YouTube Music application](../../samples/YtMusicWidget/README.md) installs through
the Community catalog as `full-trust-application-v1`, with explicit full-trust
approval. Its package owns authentication, catalogue access and local playback;
it does not use the sandboxed worker's AppContainer or companion broker.
The Settings exception is host policy and cannot be introduced through catalog
JSON or a package manifest.

Audio Mixer, Network Controls, Games & Apps and Now Playing are ordinary
sandboxed packages in the [standard installation](../../eng/release-content.json).
The managed conformance fixture exercises the generic worker path. Check
[the native worker list](../../eng/native-workers.json) for release builds.
`wrail dev` supplies a session catalogue through `--development-catalog-root`
so local author builds leave installed widgets alone. The legacy
[YT Music companion fixture](../../tests/YtMusicCompanionFixture/README.md) adds
a Community-package AppContainer conformance case built and installed by the
public CLI rather than appearing in `bundledWidgets`. This fixture does not test
the standalone YouTube Music application; its checks are documented in the
[standalone development notes](../../samples/YtMusicWidget/DEVELOPMENT.md#verification).

The bridge watches current-user catalog state and package changes without
polling, publishes complete semantic revisions, preserves compatible workers,
and retires workers whose identity, code, declarations, or isolation policy
changes. Reload and listing remain lazy. Official builds enforce package
signatures and pin publisher roots per ID. Live requests still belong to the
exact worker generation. Read [Security and trust](../../docs/maintainers/security-and-trust.md)
for separate permission, application approval and key recovery rules.

## Indexed collection range transport

The private `read-indexed-range` / `indexed-range` exchange carries a widget ID,
instance ID, runtime generation, presentation generation, and the SDK indexed
range request/result. `cancel-indexed-range` uses the exact same request identity
and acknowledges whether that captured demand was found. Receiving a range does
not grant item action, controller, or artwork authority.

Read/cancel requests bypass per-widget FIFO tails. Cancellation waits only for a
matching earlier read handler to register its demand, so immediately cancelling
a just-written read cannot race its asynchronous dispatch. Eight global read
slots leave dispatcher capacity for ordinary work; each widget admits at most
four reads. The registry checks the current parent/query and worker start ordinal
before and after the read. It briefly takes OperationGate to inspect/publish
state, but does not hold it during provider I/O.

Reads require an already-published running worker. The runtime's exact-start
internal overload never starts or recovers a worker. A registration publication
lease keeps that captured client alive until its actual read has drained. Query
replacement, presentation-generation change, worker retirement, and session
cancellation cancel captured demand. Production IBridgeWidgetClient range reads
must preserve WidgetProcessClient's bounded cancellation/terminal-session
contract; the registry does not abandon client calls or dispose their resources
under a still-running trusted implementation.

`acquire-indexed-range` additionally returns a bounded semantic lease. The registry
owns the exact worker lease until explicit release, cancelled/failed delivery,
query/projection retirement or session teardown. Owned ranges, items and nodes
include pending acquisition reservations; a retiring owner remains accounted for
until its active operations and remote release finish. No registry lock is held
during provider work or remote disposal.

`indexed-input` joins the ordinary per-widget ordering. It resolves the leased
row and logical parent path in both the user's origin snapshot and the current
snapshot. Only an unchanged, available binding can be forwarded with the current
worker sequence. A modal disables parent input without discarding unchanged
parent data. Row actions and parent shortcuts use the same worker action queue.

`resolve-indexed-artwork` and exact-demand cancellation use the independent
provider lane. The handle must occur in the retained row or its presentation
fragment. Artwork and input retain the owning registration through actual
completion, so query/worker replacement cannot dispose it underneath them.
