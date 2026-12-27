# Project and version check

**Public.** For an installed CLI use PowerShell.

```powershell
$appRoot = (Get-ItemProperty 'HKCU:\Software\WidgetRail\Installation').ApplicationRoot
$wrail = Join-Path $appRoot 'wrail.cmd'
& $wrail help
& $wrail doctor
& $wrail new widget Examplebasic --id dev.example.basic --publisher dev.example --template basic --output .\Examplebasic
Set-Location .\Examplebasic
Get-Content .\manifest.json
dotnet list .\Examplebasic.csproj package
dotnet run --project .\tests\Examplebasic.Tests.csproj -c Release
```

When the user provides a source-built CLI, use that executable directly. In an existing project skip generation. Inspect its manifest runtime, entry type, hostApi range, permissions and architecture, local NuGet.Config, .widgetrail/packages, resolved project.assets.json and generated README. Keep the CLI, template and SDK together. A local package can have a content suffix. Compare with the SDK reference for that build and compile a small call before relying on it. For the protocol inspect the matching public WidgetProtocol assembly and validate the emitted snapshot with the target host. The manifest host API range alone cannot establish support for a new node or member.

| Generated profile | Use |
| --- | --- |
| basic | One action and initial focus. Edit the generated Render and Raise, then exercise the button. |
| data | Retryable reads. Separate load state from content. |
| multipage | Tabs or a navigation stack. |
| media, embedded-media | Start with the generated contract for the type of playback and compare with native playback documentation. |
| webapp | A host-owned browser. Supply --url when generating. |
| web-session | An explicitly managed provider session. |

Default to the sandbox. Full Windows access is a separate trust decision. **Sample-only** code can rely on a particular provider, private storage or a linked file. **Host-only** code includes WinUI controls, the broker, native playback and internal action admission. **Proposed** APIs in plans are unavailable until verified against the project package. For older SDKs keep the working pattern or upgrade the matched developer tools deliberately.

Read [Quickstart](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/developers/widget-quickstart.md), [CLI projects](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/cli-projects.md) and the [SDK index](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/sdk-reference.md). Substitute the project's revision for main when available.
