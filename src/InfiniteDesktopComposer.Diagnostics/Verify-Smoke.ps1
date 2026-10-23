param(
    [string]$Executable = "$PSScriptRoot/bin/Release/net8.0-windows/InfiniteDesktopComposer.Diagnostics.exe",
    [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/phase2-host-smoke"
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Executable)) { throw 'Diagnostics executable has not been built.' }
foreach ($invalidArguments in @('--run-probes', '--smoke-test', '--report unused.json', '--smoke-test --smoke-test')) {
    $invalidProcess = Start-Process -FilePath $Executable -ArgumentList $invalidArguments -PassThru -WindowStyle Hidden
    if (-not $invalidProcess.WaitForExit(10000)) {
        $invalidProcess.Kill()
        throw "Invalid CLI did not exit: $invalidArguments"
    }
    if ($invalidProcess.ExitCode -ne 2) { throw "Invalid CLI requires exit 2: $invalidArguments" }
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$reportPath = [IO.Path]::GetFullPath((Join-Path $OutputDirectory 'summary.json'))
$screenshotPath = [IO.Path]::GetFullPath((Join-Path $OutputDirectory 'host.png'))
$startedAt = [DateTime]::UtcNow
$process = Start-Process -FilePath $Executable -ArgumentList @('--smoke-test', '--report', "`"$reportPath`"", '--screenshot', "`"$screenshotPath`"") -PassThru -WindowStyle Hidden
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
"Smoke passed: $($report.windowCount) windows, $($report.monitorCount) monitors; $($png.Length) screenshot bytes."
