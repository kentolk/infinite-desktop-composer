param(
 [string]$Executable = "$PSScriptRoot/bin/Release/net8.0-windows/InfiniteDesktopComposer.Diagnostics.exe",
 [string]$FixtureExecutable = "$PSScriptRoot/../../tools/WindowProbes/bin/Release/net8.0-windows/WindowProbes.exe",
 [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/phase5-host-smoke"
)
$ErrorActionPreference='Stop'
if (-not (Test-Path -LiteralPath $Executable) -or -not (Test-Path -LiteralPath $FixtureExecutable)) { throw 'Build diagnostics and owned fixture first.' }
$fixture=[IO.Path]::GetFullPath($FixtureExecutable)
$invalidCases=@('--movement-smoke','--smoke-test --movement-smoke --report unused.json --screenshot unused.png',('--fixture-executable "'+$fixture+'"'),('--smoke-test --movement-smoke --control-smoke --fixture-executable "'+$fixture+'" --report unused.json --screenshot unused.png'),('--smoke-test --movement-smoke --movement-smoke --fixture-executable "'+$fixture+'" --report unused.json --screenshot unused.png'))
foreach ($invalid in $invalidCases) {
 $bad=Start-Process -FilePath $Executable -ArgumentList $invalid -PassThru -WindowStyle Hidden
 if (-not $bad.WaitForExit(10000)) { $bad.Kill(); throw 'Invalid CLI timeout.' }
 if ($bad.ExitCode -ne 2) { throw "Invalid CLI requires exit 2: $invalid" }
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$reportPath=[IO.Path]::GetFullPath((Join-Path $OutputDirectory 'movement-summary.json'))
$imagePath=[IO.Path]::GetFullPath((Join-Path $OutputDirectory 'movement-host.png'))
$startedAt=[DateTime]::UtcNow
$arguments=@('--smoke-test','--movement-smoke','--fixture-executable',"`"$fixture`"",'--report',"`"$reportPath`"",'--screenshot',"`"$imagePath`"")
$process=Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru -WindowStyle Hidden
if (-not $process.WaitForExit(45000)) { $process.Kill(); throw 'Owned movement smoke timed out.' }
if ($process.ExitCode -ne 0) { throw "Owned movement smoke exited $($process.ExitCode); inspect $reportPath" }
$report=Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
$m=$report.movementSmoke
if (-not $report.movementSmokeRequested -or -not $m.Passed -or $m.ArbitraryUserWindowsMoved -or $report.inputStarted -or $m.DragPixels -ne 200 -or -not $m.ForegroundAndZOrderPreserved) { throw 'Movement, ownership, focus or input evidence failed.' }
if (($m.PendingRecoveryCounts -join ',') -ne '2,2,0' -or @($m.Steps).Count -ne 4) { throw 'Recovery obligations/steps missing.' }
$steps=@($m.Steps)
if ($steps[0].Step -ne 'pan-200' -or $steps[1].Step -ne 'pin-second-pan-200' -or $steps[2].Step -ne 'unpin-no-jump' -or $steps[3].Step -ne 'recovery') { throw 'Wrong movement sequence.' }
foreach ($step in $steps) {
 if (@($step.Bounds).Count -ne 2) { throw 'Exactly two owned windows required.' }
 foreach ($bounds in $step.Bounds) { foreach ($edge in @('Left','Top','Right','Bottom')) {
  $value=[double]$bounds.$edge
  if ([double]::IsNaN($value) -or [double]::IsInfinity($value)) { throw 'Nonfinite actual geometry.' }
 } }
}
if ([Math]::Abs($steps[1].Bounds[0].Left-$steps[0].Bounds[0].Left-200) -gt 0.01 -or [Math]::Abs($steps[1].Bounds[1].Left-$steps[0].Bounds[1].Left) -gt 0.01 -or [Math]::Abs($steps[2].Bounds[1].Left-$steps[1].Bounds[1].Left) -gt 0.01) { throw 'Actual sibling pan/pin/unpin geometry mismatch.' }
foreach ($path in @($reportPath,$imagePath)) { if ((Get-Item -LiteralPath $path).LastWriteTimeUtc -lt $startedAt) { throw 'Stale evidence.' } }
$png=[IO.File]::ReadAllBytes($imagePath)
if ($png.Length -lt 1024 -or ($png[0..7] -join ',') -ne '137,80,78,71,13,10,26,10') { throw 'Invalid screenshot.' }
'Owned movement smoke passed: actual 200px, pin sibling, unpin without jump, restored; pending 2,2,0.'
