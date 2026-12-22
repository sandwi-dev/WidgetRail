# Maintain current documentation

The README explains the benefit and first successful interaction. `docs/users`
owns everyday workflows. Integration package READMEs own setup, verification,
reconnection and credential cleanup. Developer/reference pages own exact API and
lifecycle contracts; maintainers' pages own build, recovery and release procedures.

Link to a topic's detailed page instead of duplicating its setup steps. Verify
claims against current source, including labels, manifests and release content.
Source behavior and downloadable release behavior can differ. Do not infer
publication, live-service success or physical acceptance from a passing fixture.

## Run the check

From the repository root:

```powershell
dotnet build tests/Documentation.Tests/Documentation.Tests.csproj -c Release '-bl:artifacts/documentation/check-{}.binlog'
dotnet run --project tests/Documentation.Tests/Documentation.Tests.csproj -c Release --no-build
```

This repository uses a small console checker for documentation, not a test-runner
assembly. It checks local Markdown links/images, SDK topic mapping, retired notes, the tray response deadline and selected
source/documentation contracts. It does not fetch external links, exercise the
app or prove every prose claim. Review changed UI labels and service requirements
against source before release; use [the release checklist](release-checklist.md).

## Keep the tree current

Keep plans and experiment journals outside the maintained documentation. Before
retiring a note, transfer current behavior, failure handling and repeatable
checks to the guide for that feature. Put unresolved hardware or live-service
checks in the [release checklist](release-checklist.md). Keep raw measurements
with the build artifacts. Preserve media credits and dependency notices.

### Find older guidance before a release

Use the last commit that touched each tracked document to prioritize review.
This PowerShell example lists documents unchanged for at least two calendar
months. Check pending edits with `git diff` as well.

```powershell
$cutoff = (Get-Date).Date.AddMonths(-2)
git ls-files -- '*.md' | ForEach-Object {
    $path = $_
    $date = git log -1 --format=%cs -- $path
    if ($date -and [datetime]::ParseExact($date, 'yyyy-MM-dd', $null) -le $cutoff) {
        [pscustomobject]@{ LastChanged = $date; Document = $path }
    }
} | Sort-Object LastChanged, Document
```

Check the release and development paths separately. Follow changes in signing,
permissions, storage or UI labels into linked user guides, SDK references and
component READMEs even if they were edited recently. Keep dated evidence,
attributions and historical release notes intact.

Git history holds older work. To find a retired note, run
`git log --all -- docs/<old-name>.md` and read the revision before deletion with
`git show <commit>^:docs/<old-name>.md`. Check the source at that revision before
reusing an old command.

For examples and screenshots, follow the [demonstration inventory](demonstrations.md).
