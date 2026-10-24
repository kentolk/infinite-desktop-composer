param(
    [string]$Executable = "$PSScriptRoot/bin/Release/net8.0-windows/InfiniteDesktopComposer.Diagnostics.exe",
    [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/phase4-host-smoke"
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Executable)) { throw 'Diagnostics executable has not been built.' }
foreach ($invalidArguments in @('--run-probes', '--smoke-test', '--report unused.json', '--smoke-test --smoke-test', '--control-smoke', '--control-smoke --report unused.json', '--smoke-test --control-smoke --control-smoke', '--geometry-smoke', '--smoke-test --geometry-smoke --geometry-smoke', '--smoke-test --control-smoke --geometry-smoke --report unused.json --screenshot unused.png')) {
    $invalidProcess = Start-Process -FilePath $Executable -ArgumentList $invalidArguments -PassThru -WindowStyle Hidden
    if (-not $invalidProcess.WaitForExit(10000)) {
        $invalidProcess.Kill()
        throw "Invalid CLI did not exit: $invalidArguments"
    }
    if ($invalidProcess.ExitCode -ne 2) { throw "Invalid CLI requires exit 2: $invalidArguments" }
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
foreach ($mode in @('baseline', 'control', 'geometry')) {
$controlMode = $mode -eq 'control'
$geometryMode = $mode -eq 'geometry'
$prefix = if ($mode -eq 'baseline') { '' } else { $mode + '-' }
$reportPath = [IO.Path]::GetFullPath((Join-Path $OutputDirectory ($prefix + 'summary.json')))
$screenshotPath = [IO.Path]::GetFullPath((Join-Path $OutputDirectory ($prefix + 'host.png')))
$startedAt = [DateTime]::UtcNow
$smokeArguments = @('--smoke-test', '--report', "`"$reportPath`"", '--screenshot', "`"$screenshotPath`"")
if ($controlMode) { $smokeArguments += '--control-smoke' }
if ($geometryMode) { $smokeArguments += '--geometry-smoke' }
$process = Start-Process -FilePath $Executable -ArgumentList $smokeArguments -PassThru -WindowStyle Hidden
if (-not $process.WaitForExit(30000)) {
    $process.Kill()
    throw 'Diagnostics smoke timed out after 30 seconds.'
}
if ($process.ExitCode -ne 0) { throw "Diagnostics smoke exited with $($process.ExitCode)." }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
if (-not $report.scanSucceeded -or $report.windowCount -lt 1 -or $report.monitorCount -lt 1) { throw 'Smoke requires a successful real scan with windows and monitors.' }
if ((Get-Item -LiteralPath $reportPath).LastWriteTimeUtc -lt $startedAt) { throw 'Report is stale.' }
if ((Get-Item -LiteralPath $screenshotPath).LastWriteTimeUtc -lt $startedAt) { throw 'Screenshot is stale.' }
$png = [IO.File]::ReadAllBytes($screenshotPath)
if ($png.Length -lt 1024 -or ($png[0..7] -join ',') -ne '137,80,78,71,13,10,26,10') { throw 'Screenshot is not a meaningful PNG.' }
if ((Get-Content -LiteralPath $reportPath -Raw) -match '"title"\s*:') { throw 'Smoke report must not contain user window titles.' }
if ($report.inputStarted) { throw 'Smoke must leave global input disabled.' }
if (-not $report.monitorDpiMeasured -or @($report.monitors | Where-Object { $_.effectiveDpiX -le 0 -or $_.effectiveDpiY -le 0 }).Count -ne 0) { throw 'Actual monitor DPI missing.' }
if ($geometryMode) {
    $g = $report.geometrySmoke
    if (-not $report.geometrySmokeRequested -or -not $g.Passed -or $g.DragPixels -ne 200 -or -not $g.PinUnpinPreservedScreen -or -not $g.HugeCancellationVisible -or -not $g.GapHasNoNativeBounds -or $g.VisibleWorldRegions -ne 2 -or -not $g.LocalWpfRoundtrip -or $null -eq $g.LocalDipX -or $null -eq $g.LocalDipY -or [double]::IsNaN($g.LocalDipX) -or [double]::IsInfinity($g.LocalDipX) -or [double]::IsNaN($g.LocalDipY) -or [double]::IsInfinity($g.LocalDipY) -or [Math]::Abs($g.LocalDipX - 200) -ge 1e-8 -or [Math]::Abs($g.LocalDipY - 80) -ge 1e-8 -or -not $g.LiveMonitorDpiAvailable -or -not $g.FixtureMixedDpiConversion -or -not $g.ExactNativeRectangles -or $g.WpfDpiX -le 0 -or $g.WpfDpiY -le 0) { throw 'Geometry smoke failed production geometry or live local DPI evidence.' }
}
if ($controlMode) {
    if (-not $report.controlSmokeRequested -or -not $report.controlSmoke.Passed -or -not $report.controlSmoke.RecoveryCancelledOperation -or $report.controlSmoke.InputRunning) { throw 'Control smoke failed its real state/token evidence.' }
    $steps = @($report.controlSmoke.Observations)
    if ($steps.Count -ne 8 -or ($steps | Where-Object Step -eq 'end-final-absolute').CameraX -ne -50 -or ($steps | Where-Object Step -eq 'end-final-absolute').CameraY -ne -60) { throw 'Control smoke has incorrect final camera evidence.' }
    if (($steps | Where-Object Step -eq 'cancel-overview').LastCancellation -ne 'User' -or ($steps | Where-Object Step -eq 'recovery').Mode -ne 'Recovery' -or ($steps | Select-Object -Last 1).Mode -ne 'Normal') { throw 'Control smoke has incorrect mode/cancellation evidence.' }
    $coalescing = $report.controlSmoke.RenderCoalescing
    if (-not $coalescing.Passed -or $coalescing.StateUpdates -lt 500 -or $coalescing.MaximumPendingUiActions -ne 1 -or $coalescing.ScheduledUiActions -ne 2 -or $coalescing.RenderedSnapshots -ne 2 -or $coalescing.RenderedVersion -ne $coalescing.LatestStateVersion -or -not $coalescing.RescheduledPublicationDuringDrain) { throw 'State rendering did not coalesce delayed UI work or lost its final update.' }
}
"Smoke passed (mode=$mode): $($report.windowCount) windows, $($report.monitorCount) monitors; $($png.Length) screenshot bytes."
}
