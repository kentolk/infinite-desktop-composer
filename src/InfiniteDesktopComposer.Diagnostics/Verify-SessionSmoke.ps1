param(
 [string]$Executable = "$PSScriptRoot/bin/Release/net8.0-windows/InfiniteDesktopComposer.Diagnostics.exe",
 [string]$FixtureExecutable = "$PSScriptRoot/../../tools/WindowProbes/bin/Release/net8.0-windows/WindowProbes.exe",
 [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/phase9-host-smoke"
)
$ErrorActionPreference='Stop'
if (-not (Test-Path -LiteralPath $Executable) -or -not (Test-Path -LiteralPath $FixtureExecutable)) { throw 'Build diagnostics and owned fixture first.' }
$fixture=[IO.Path]::GetFullPath($FixtureExecutable)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$reportPath=[IO.Path]::GetFullPath((Join-Path $OutputDirectory 'session-summary.json'))
$imagePath=[IO.Path]::GetFullPath((Join-Path $OutputDirectory 'session-host.png'))
$startedAt=[DateTime]::UtcNow
$arguments=@('--smoke-test','--session-smoke','--fixture-executable',"`"$fixture`"",'--report',"`"$reportPath`"",'--screenshot',"`"$imagePath`"")
$process=Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru -WindowStyle Hidden
if (-not $process.WaitForExit(60000)) { $process.Kill(); throw 'Session smoke timed out.' }
if ($process.ExitCode -ne 0) { throw "Session smoke exited $($process.ExitCode); inspect $reportPath" }
$report=Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
$s=$report.sessionSmoke
if ($s.Outcomes -notcontains 'confirmed-recovery:resumed-without-replay') { throw 'Confirmed Recovery resume evidence is missing.' }
if (-not $report.sessionSmokeRequested -or -not $s.Passed -or $report.inputStarted -or $s.ArbitraryUserWindowsMoved) { throw 'Session smoke or ownership/input evidence failed.' }
foreach ($field in @('SavedRoundTrip','ManualLayoutRestored','AllowedMissingLaunch','AmbiguityBlocked','PartialFailureReported','LegacyBytesPreserved','RecoveryDurable','CleanShutdown')) {
 if (-not $s.$field) { throw "Missing session evidence: $field" }
}
foreach ($path in @($reportPath,$imagePath,$s.WorkspaceScreenshotPath)) {
 if ((Get-Item -LiteralPath $path).LastWriteTimeUtc -lt $startedAt) { throw 'Stale evidence.' }
 if ($path -ne $reportPath) {
  $png=[IO.File]::ReadAllBytes($path)
  if ($png.Length -lt 1024 -or ($png[0..7] -join ',') -ne '137,80,78,71,13,10,26,10') { throw 'Invalid screenshot.' }
 }
}
if ((Get-Content -LiteralPath $reportPath -Raw) -match '"title"\s*:') { throw 'Report must not contain user window titles.' }
'Session smoke passed: SQLite restart, manual layout, allowed fixture launch, ambiguity/partial results, recovery and cleanup.'
