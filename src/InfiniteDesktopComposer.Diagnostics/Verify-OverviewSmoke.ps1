param(
 [string]$Executable = "$PSScriptRoot/bin/Release/net8.0-windows/InfiniteDesktopComposer.Diagnostics.exe",
 [string]$FixtureExecutable = "$PSScriptRoot/../../tools/WindowProbes/bin/Release/net8.0-windows/WindowProbes.exe",
 [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/phase8-host-smoke"
)
$ErrorActionPreference='Stop'
if (-not (Test-Path -LiteralPath $Executable) -or -not (Test-Path -LiteralPath $FixtureExecutable)) { throw 'Build diagnostics and owned fixture first.' }
$fixture=[IO.Path]::GetFullPath($FixtureExecutable)
$invalidCases=@('--overview-smoke', '--smoke-test --overview-smoke --report unused.json --screenshot unused.png',
 ('--smoke-test --overview-smoke --movement-smoke --fixture-executable "'+$fixture+'" --report unused.json --screenshot unused.png'),
 ('--smoke-test --overview-smoke --overview-smoke --fixture-executable "'+$fixture+'" --report unused.json --screenshot unused.png'))
foreach ($invalid in $invalidCases) {
 $bad=Start-Process -FilePath $Executable -ArgumentList $invalid -PassThru -WindowStyle Hidden
 if (-not $bad.WaitForExit(10000)) { $bad.Kill(); throw 'Invalid CLI timeout.' }
 if ($bad.ExitCode -ne 2) { throw "Invalid CLI requires exit 2: $invalid" }
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$reportPath=[IO.Path]::GetFullPath((Join-Path $OutputDirectory 'overview-summary.json'))
$imagePath=[IO.Path]::GetFullPath((Join-Path $OutputDirectory 'overview-host.png'))
$startedAt=[DateTime]::UtcNow
$arguments=@('--smoke-test','--overview-smoke','--fixture-executable',"`"$fixture`"",'--report',"`"$reportPath`"",'--screenshot',"`"$imagePath`"")
$process=Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru -WindowStyle Hidden
if (-not $process.WaitForExit(45000)) { $process.Kill(); throw 'Overview smoke timed out.' }
if ($process.ExitCode -ne 0) { throw "Overview smoke exited $($process.ExitCode); inspect $reportPath" }
$report=Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
$e=$report.overviewSmoke
if (-not $report.overviewSmokeRequested -or -not $e.Passed -or $report.inputStarted -or $e.ArbitraryUserWindowsMoved) { throw 'Overview smoke or ownership/input evidence failed.' }
if (-not $e.CancelSourceAndNativeUnchanged -or -not $e.AppliedActualMoveAndResize -or -not $e.ForcedFallbackReadable -or -not $e.ExternalGeometryConflictRefused -or -not $e.ClosedSourceRefused -or -not $e.RecoveryBeforeImageBytesUnchanged) { throw 'Overview draft/apply/refusal evidence failed.' }
if (-not $e.PreviewRegistrationsReleased -or $e.FinalRegistrationCount -ne $e.InitialRegistrationCount -or $e.SelectedResizeHandleCount -ne 8) { throw 'Preview cleanup or selection handles failed.' }
if (-not $e.WpfLayoutScreenshotOnly -or $e.LiveDwmOutputCaptured) { throw 'WPF screenshot must not be presented as composed DWM output.' }
foreach ($path in @($reportPath,$imagePath,$e.EditorScreenshotPath)) {
 if ((Get-Item -LiteralPath $path).LastWriteTimeUtc -lt $startedAt) { throw 'Stale evidence.' }
 if ($path -ne $reportPath) {
  $png=[IO.File]::ReadAllBytes($path)
  if ($png.Length -lt 1024 -or ($png[0..7] -join ',') -ne '137,80,78,71,13,10,26,10') { throw 'Invalid screenshot.' }
 }
}
if ((Get-Content -LiteralPath $reportPath -Raw) -match '"title"\s*:') { throw 'Report must not contain user window titles.' }
'Overview smoke passed: isolated draft/Esc, actual apply move+resize, external/closed refusal, fallback/eight handles, no registrations left.'
