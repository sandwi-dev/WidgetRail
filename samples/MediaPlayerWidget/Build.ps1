# Build an unsigned, isolated reference package. Never install on the current profile.
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$work = Join-Path $repo ('artifacts/native-player/' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'stage'
$null = New-Item -ItemType Directory -Path "$stage/payload"
$package = Join-Path $work 'MediaPlayer.wrwidget'
dotnet publish "$PSScriptRoot/MediaPlayerWidget.csproj" -c Release -r win-x64 --self-contained true -p:WidgetRailNativeApplication=true --artifacts-path "$work/graph" -o "$work/worker" -warnaserror -nr:false -m:1
if ($LASTEXITCODE) { throw 'Media Player publish failed.' }
dotnet publish "$repo/tools/WrailCli/WrailCli.csproj" -c Release --no-self-contained --artifacts-path "$work/tools-graph" -o "$work/cli" -nr:false -m:1
if ($LASTEXITCODE) { throw 'WidgetRail CLI build failed.' }

Copy-Item -LiteralPath "$PSScriptRoot/manifest.json", "$PSScriptRoot/styles", "$PSScriptRoot/assets" -Destination $stage -Recurse
Copy-Item -LiteralPath "$work/worker/MediaPlayerWidget.exe" -Destination "$stage/payload"
Copy-Item -LiteralPath "$repo/samples/SdkGalleryWidget/assets/media/sample.mp4" -Destination "$stage/payload/demo.mp4"

# Short original arpeggio. Generate the PCM fixture at package time.
$rate = 22050
$melody = @(60,64,67,71,74,67,64,62,57,60,64,67,71,67,64,60,53,57,60,64,67,64,60,57,55,59,62,66,69,66,62,59)
$length = $melody.Count * $rate
# Keep a measured peak per equal-time bin. The worker never reads or analyzes a selected file.
$envelope = [int[]]::new(173)
$dynamics = @(1, .52, .76, .6, .88, .68, .46, .38)
$noteIndex = 0
$sampleIndex = 0
$writer = [IO.BinaryWriter]::new([IO.File]::Create("$stage/payload/demo.wav"))
try {
    $writer.Write([Text.Encoding]::ASCII.GetBytes("RIFF"))
    $writer.Write([int](36 + $length))
    $writer.Write([Text.Encoding]::ASCII.GetBytes("WAVEfmt "))
    $writer.Write([int]16)
    $writer.Write([int16]1)
    $writer.Write([int16]1)
    $writer.Write([int]$rate)
    $writer.Write([int](2 * $rate))
    $writer.Write([int16]2)
    $writer.Write([int16]16)
    $writer.Write([Text.Encoding]::ASCII.GetBytes("data"))
    $writer.Write([int]$length)
    foreach ($note in $melody) {
        $velocity = $dynamics[$noteIndex++ % $dynamics.Count]
        $omega = 2 * [Math]::PI * 440 * [Math]::Pow(2, ($note - 69) / 12.0)
        for ($i=0; $i -lt $rate/2; ++$i) {
            $t = $i / $rate
            $env = [Math]::Min(1, $t * 90) * [Math]::Exp(-7*$t) * [Math]::Min(1, (0.5-$t)*80)
            $pcm = [int16](7400*$velocity*$env*([Math]::Sin($omega*$t)+0.18*[Math]::Sin(2*$omega*$t)))
            $writer.Write($pcm)
            $bin = [int][Math]::Floor(($sampleIndex++ * $envelope.Length) / ($length / 2))
            $envelope[$bin] = [Math]::Max($envelope[$bin], [Math]::Abs([int]$pcm))
        }
    }
} finally { $writer.Dispose() }
$maximum = ($envelope | Measure-Object -Maximum).Maximum
[IO.File]::WriteAllBytes("$stage/payload/demo.peaks", [byte[]]($envelope | ForEach-Object { 255 * $_ / $maximum }))
& "$work/cli/wrail.exe" validate $stage
if ($LASTEXITCODE) { throw 'Validation failed.' }
& "$work/cli/wrail.exe" pack $stage --output $package
if ($LASTEXITCODE) { throw 'Packaging failed.' }
Write-Output $package
