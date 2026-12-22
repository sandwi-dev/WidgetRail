# Widget package format

A `.wrwidget` is a ZIP package with a manifest, code, and declared assets. Users
install a specific immutable version, then review and enable it.

Startup verifies enabled, selected versions rather than reading every retained
payload. The requested initial widget is validated first, and verified widgets
become available progressively. An incomplete catalog does not mean that other
widgets were uninstalled. Finishing discovery does not select a widget, reopen
the overlay, or restore pins.

The lightweight inventory used by catalogue and CLI lists contains display
information and version directories only; it grants no execution or permission
authority. Enabling, selecting a different version, permission review, and
launch admission still use verified package content. Launch holds verified file
handles, so inventory data or file timestamps never substitute for validation.

## Typical layout

```text
manifest.json
payload/
    MyWidget.dll
styles/
    default.wrss
assets/
    ...
```

## Worker runtimes

| Manifest runtime | Entrypoint | Execution |
| --- | --- | --- |
| `dotnet-worker` | `assembly` and a namespace-qualified `type` | Generic managed host in the package AppContainer |
| `native-worker-v1` | One package-relative `executable` under `payload/` | Windows x64 executable in the package AppContainer |
| `full-trust-application-v1` | One package-relative `executable` | [Full-access application](application-widgets.md) with separate user approval |

Keep the managed entrypoint in a sandboxed widget's source manifest. Use
`wrail pack MyWidget.csproj --native` to compile a static factory and produce a
native package. The CLI sets `architectures` to `["x64"]` and replaces the
entrypoint in the staged manifest. A native entrypoint cannot also specify
an assembly or type.

```json
{
  "runtime": "native-worker-v1",
  "executable": "payload/WidgetRailNativeWorker.exe"
}
```

The runtime declares the execution policy. A PE header check verifies image
compatibility, not authorship. Installation, publisher verification, exact
file leases, process jobs, authenticated broker connections and consent
remain in force. An unsupported host rejects the runtime. It never grants
full access as a fallback. Publish changed bytes at a new widget version and
retain the signing identity to preserve the widget's data.

### Authoring for Native AOT

Use a Windows x64 machine with the .NET 10 SDK, Visual Studio C++ build tools
and Windows SDK. Keep ordinary development and preview builds managed. To
review the exact native files before signing, use a new directory.

```powershell
& $wrail publish-native .\MyWidget.csproj --output .\native-stage
& $wrail validate .\native-stage
& $wrail pack .\native-stage --sign my-key --output .\MyWidget.wrwidget
```

The compiler uses the declared widget class and its accessible parameterless
constructor. Use statically known types and source-generated JSON metadata
for custom data. For typed private state, pass your generated context's
`Default.Options` as `serializerOptions` to both `ReadAsync` and `WriteAsync`.
Preserve the original JSON naming policy and defaults for older saves. The
standard `WidgetIntentPayload.Web`, `Video` and `VideoSearch` helpers create
the matching typed payloads. Continue declaring and validating the same
intent contracts.

Native apps carry their runtime. Rebuild and sign them when servicing the
runtime or worker framework. Test a real package, including delayed messages,
events and state restoration. A clean native build cannot prove every message
was registered. Keep using a managed package if the widget needs dynamic
assembly loading, runtime code generation or unconverted serializers.

The manifest also declares identity, publisher label, version, host compatibility,
permissions, supported architecture, and optional presentation/residency settings.
Use a generated template and `wrail validate` instead of creating fields by guesswork.

## Validation and installation

The catalog checks archive paths, duplicates/collisions, sizes, manifest shape,
declared content, and compatibility. Archive traversal or a path escaping the
package is rejected. Package files are inspected before publication.

Installation publishes a version without overwriting an existing version's bytes.
A file lock and verified content identities protect the launch handoff; this is
not a claim that a user-owned directory is physically immutable forever.

A digest proves which bytes were reviewed. It does not prove the publisher's
identity. Changed unsigned content requires its own review and cannot inherit
authority simply by reusing a name or version string.

## Signature version one

Signed packages add `signatureFormat` with value `ecdsa-p256-sha256-v1` to
the manifest and one root file named `.wrail-signature`. This field requires
a matching envelope. A strict older reader rejects the manifest. A package
cannot supply the host metadata file `.wrail-integrity.json`.

The 155-byte envelope contains a 91-byte DER SubjectPublicKeyInfo for
P-256 with an uncompressed point and a 64-byte IEEE P1363 ECDSA signature.
The key fingerprint is lowercase hexadecimal SHA-256 of the public key DER.
For verification, hash the concatenation of the following fields with SHA-256.

1. UTF-8 bytes of `WidgetRail.WidgetPackage.v1` followed by one zero byte.
2. The exact 91 public key bytes.
3. The raw 32-byte SHA-256 content-tree digest.

The tree hash starts with the UTF-8 bytes of `sha256-content-tree-v1`.
For each non-directory payload entry in ordinal path order, append the UTF-8
path length, path bytes, file length and exact file bytes. Lengths use eight
big-endian bytes. Use canonical NFC relative paths with forward slashes.
Include the packaged manifest and exclude the signature envelope. The installer
checks the archive, verifies staged content before publishing and retains
the envelope in host metadata for discovery. Download checksums and exact
launch file checks remain independent. See [signing instructions](../developers/widget-signing.md).

## Delegated signatures (version two)

The manifest specifies `signatureFormat` as `ecdsa-p256-sha256-delegated-v2`.
Its `signingDelegation` is canonical padded base64 of a 254-byte binary grant.
The release key signs the same package statement as version one, including
the exact manifest with that grant in the content tree. The envelope's key
must match the authorized release key.

The first 190 bytes are the root SPKI, release SPKI (91 bytes each),
generation and minimum allowed generation (two signed big-endian 32-bit
integers). Keys are distinct P-256 keys in the same encoding as version
one. Generation is positive and the minimum ranges from zero to generation.
The last 64 bytes are the root's P1363 ECDSA signature over SHA-256 of
`WidgetRail.ReleaseKey.v1`, a zero byte, the exact package ID, a zero
byte and the first 190 bytes. Encode strings as UTF-8.

Catalogue trust pins the root fingerprint per package ID. The current
release key, generation, minimum and optional previous digest persist
through uninstall. A new generation needs a different release key and
cannot lower the minimum. Programs can skip generations. A planned change
can retain the exact previous selection for local rollback. Emergency
recovery raises the minimum to the new generation, blocking all older
builds. Neither operation permits new installs signed by a retired key in
that catalogue. A directly signed v1 package is generation zero. A signed
file by itself cannot prove it is the latest version.

## Selection and updates

The catalog records the selected version separately from the versions on disk.
An invalid or missing selected version should not silently execute some other
version. Updates automatically keep the current version and one previous version.
Older package versions are removed after publication and selection succeed;
locked files are retried on a later catalog change. Existing longer histories
are trimmed when that widget is next installed or updated, not during startup.
The larger internal discovery ceiling permits legacy catalogs and cleanup retries.

Catalogue and Settings updates preserve enabled state; CLI updates require the
widget to be disabled first. Settings exposes **Revert to previous version** in
its existing **Technical details** section. Disable the widget before reverting,
then review permissions and enable it again. After reverting, use the normal Catalogue, file or CLI update flow
to return to a newer version. A retained package is verified against the reviewed
archive and reused without overwriting its immutable files. Rollback changes package selection;
it does not restore a snapshot of saved widget data.

Raw CLI installation keeps an existing explicit selection and retains it with
the incoming version until selection. Package versions remain immutable.
`wrail dev` uses isolated generations and is unaffected by normal retention.
Users can uninstall a community widget through Settings. Saved widget data is
preserved; cleanup never grants permissions or copies credentials.
See [Package and share](../developers/publishing-and-installation.md).

## Runtime boundary

Both sandbox runtimes require AppContainer isolation. The generic worker loads
a managed widget assembly. A native worker starts its package executable under
the same isolation policy. A manifest cannot request the trusted Settings
worker’s launch privileges or a desktop-token fallback. Full-access applications
require separate review, even when signed by the same publisher.

See [Security boundaries](../maintainers/security-and-trust.md) for details.
The format and installation implementation live in
[`WidgetProtocol`](../../src/WidgetProtocol/) and [`WidgetCatalog`](../../src/WidgetCatalog/).
