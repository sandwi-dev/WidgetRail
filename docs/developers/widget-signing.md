# Sign and verify a widget

This workflow requires a signing-capable preview CLI. Run `wrail help`
and look for `key generate` and `verify`. A signature establishes which key
signed the contents. Verify who controls the key before you trust it.

The examples use fictional widget IDs and key aliases. Supply paths, key
identifiers and service settings from your own private configuration.
Use disposable keys for examples, screenshots and support reports.

## Create a key once

```powershell
wrail key generate --name my-studio
```

Enter a strong, unique passphrase of at least 12 characters. The CLI prints
the public fingerprint and saves the encrypted private key as
`%LOCALAPPDATA%\WidgetRail\author-keys\key-my-studio.wrkey`. You can set
`WRAIL_SIGNING_HOME` to an absolute directory outside the checkout. Back up
the encrypted key offline and keep its passphrase separately. Anyone with both
can publish updates under this identity. Do not add either to source control,
a release, build logs or widget assets.

## Use separate publisher and release keys

For a maintained widget, keep the publisher key offline as the root of
trust. Its fingerprint stays constant across releases. A separate release
key signs the packages. Only the root can authorize a new release key.
Keep two offline copies of the encrypted root, test a restore and keep
the passphrase separate. Record the root fingerprint independently.

On the release signer, create a fresh local key and export only its public
key. For cloud custody use the vault's P-256 public key PEM instead.

```powershell
wrail key generate --name release-one
wrail key export --name release-one --output release-one.pem
```

On the offline machine, check the public fingerprint and the list of widget
IDs before unlocking the root. In PowerShell, quote the comma-separated IDs.

```powershell
wrail key authorize --root my-studio --public release-one.pem --ids 'dev.example.audio,dev.example.voice' --output grants-1
```

Keep a protected record of each ID's latest authorization and generation.
The resulting `.wrgrant` files are public. Copy them to the signing machine.
Use `authorize` once per new ID. Never reset a generation, reuse an old
key, fork the history or rotate from an outdated directory. The offline
tool cannot know which other authorizations have been issued.

## Sign a batch

Stage one to 256 unsigned widget directories directly under `staged`.
Each directory contains its own manifest and the exact payload. Use one
root and one release key per batch. Keep credentials, grants and output
outside the input tree. Use a new destination for every run.

```powershell
wrail sign-batch .\staged --delegations grants-1 --sign release-one --output signed-1
wrail verify .\signed-1\dev.example.audio.wrwidget --fingerprint $expectedRoot
```

Set `$expectedRoot` to the independently recorded publisher fingerprint.
The local signer unlocks once. The CLI verifies each archive before renaming
the completed directory into place. Errors discard staging and leave any
existing release intact. Check the complete ID list against the intended
release before distributing it. Only staged IDs are included.

### Optional detached signing

Use `--requests` to prepare one base64 SHA-256 digest per package. A
remote signer sees only the digest, so generate requests on a trusted
machine from reviewed payloads. Verify the release public key and key
version independently. Restrict signing access to the approved key.

For example, the [OCI adapter](../../scripts/Invoke-OciWidgetSigning.ps1)
uses the [OCI CLI](https://docs.oracle.com/en-us/iaas/tools/oci-cli/latest/oci_cli_docs/cmdref/kms/crypto/signed-data/sign.html).
Load `$endpoint`, `$keyId`, `$versionId` and `$profileName` from your
signing environment. Keep the actual values out of shared examples and logs.

```powershell
wrail sign-batch .\staged --delegations grants-1 --requests --output requests
.\scripts\Invoke-OciWidgetSigning.ps1 -Requests .\requests -OutputDirectory .\responses -Endpoint $endpoint -KeyId $keyId -KeyVersionId $versionId -Profile $profileName
wrail sign-batch .\staged --delegations grants-1 --responses responses --output signed-1
```

The adapter makes one signing request per package. The CLI accepts base64
P1363 or DER ECDSA signatures and verifies them against the staged files
and authorized key locally. It never retries with a different key.
Rehearse with a disposable key in each new environment.

## Rotate or recover

Create a fresh release key, check its exported public key and choose **one**
operation on the offline machine. Pass a directory containing exactly the
current grants for the affected IDs.

```powershell
# Routine replacement
wrail key rotate --root my-studio --public replacement.pem --previous grants-1 --output grants-2

# Alternative for a lost or compromised release key
wrail key recover --root my-studio --public replacement.pem --previous grants-1 --output recovery-2
```

Disable compromised credentials immediately. Neither operation requires
the old release private key. Check every reported ID, generation and
rollback floor, then sign newer widget versions using the new grants.
Distribute them as reviewed updates. Signing alone changes no installation.

* Planned rotation lets users roll back to the exact prior selected build
  while retained and eligible. It cannot authorize new files from an old key.
* Recovery blocks selection of any earlier generation when a device accepts
  the recovery update or a later rotation carrying that floor. Disconnected
  devices and new installations without that history cannot detect a stale
  release. Publish the latest trusted version and checksum independently.
  Recovery cannot undo code execution or credential exposure.

If a public grant file is missing, verify the latest trusted signed archive
and its generation against your records before extracting the grant. To
restore an offline root backup, set `$backupPath` to the encrypted backup
file, supply the independently recorded root fingerprint and use an unused
local alias.

```powershell
wrail key extract --file .\signed-1\dev.example.audio.wrwidget --output recovered-grant
wrail key restore --name restored-root --file $backupPath --fingerprint $expectedRoot
```

If the root is compromised or all backups or the passphrase are lost,
stop publishing. There is no automatic root replacement or trust reset.
Never treat a newly generated root as the old publisher.

## Direct signing for a simple package (v1)

A direct key has no independent recovery authority. If you later delegate,
use the original key as the root. After accepting a delegated update, the
catalogue rejects new directly signed packages for that ID.

```powershell
wrail pack . --sign my-studio --output ..\MyWidget.wrwidget
wrail verify ..\MyWidget.wrwidget
```

Use the same key and increment the manifest version for each release.
The packer adds the format marker to its packaged manifest. Leave the source
manifest unchanged. Publish the SHA-256 fingerprint of the public key through
a channel your users can independently verify. Publish the download checksum
as well. It changes for each archive, even if two signatures cover identical
content.

A project build can run code. In CI, build on a machine without secrets,
then sign the reviewed **staged directory** on a protected worker. Use a
secret pipe for a single passphrase line. Never supply a passphrase as a
command argument. The CLI rejects redirected signing input for project builds.
Use the protected signer's own trusted copy of the CLI.

## Install with a known key

Substitute the fingerprint obtained independently from the publisher.

```powershell
$expected = '<64 hexadecimal characters>'
wrail verify .\MyWidget.wrwidget --fingerprint $expected
wrail install .\MyWidget.wrwidget --trust-key $expected --catalog .\scratch\catalog
```

The first approved installation pins the key to this package ID in the
catalogue. For a community widget listed in Catalogue, users can review and
approve that fingerprint directly in the installation dialog. Local files use
the review in Settings. Publish the **publisher root** fingerprint where users
can check it independently. The download checksum and the delegated release
key have different purposes.

The decision applies only to this package ID. Other widgets from the same
publisher get their own review. A full-access application also requires
explicit full-trust approval. Keep an existing installation if the fingerprint
differs.
Ask the original publisher for a matching package. Uninstalling does not
reset a trusted key. A local key cannot authorize the reserved WidgetRail
namespace.

Signed updates keep the same owner. Use the [reviewed update commands](../reference/cli-packages.md)
and the original catalogue path. A signed-only build starts a fresh catalogue.
Unsigned preview settings, permissions and bindings are never imported.
See the [package format](../reference/widget-packaging.md) for verification rules.
