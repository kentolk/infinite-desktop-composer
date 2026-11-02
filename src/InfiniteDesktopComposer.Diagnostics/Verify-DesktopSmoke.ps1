param(
    [string]$Executable = "$PSScriptRoot/bin/Release/net8.0-windows/InfiniteDesktopComposer.Diagnostics.exe",
    [string]$FixtureExecutable = "$PSScriptRoot/../../tools/WindowProbes/bin/Release/net8.0-windows/WindowProbes.exe",
    [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/phase10/desktop-smoke"
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$executablePath = [IO.Path]::GetFullPath($Executable)
$fixturePath = [IO.Path]::GetFullPath($FixtureExecutable)
$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
foreach ($path in @($executablePath, $fixturePath)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Build the host and controlled fixture first: $path" }
}
if ($executablePath -eq $fixturePath) { throw 'The host and controlled fixture must be separate executables.' }
New-Item -ItemType Directory -Force -Path $outputPath | Out-Null
$reportPath = Join-Path $outputPath 'desktop-summary.json'
$imagePath = Join-Path $outputPath 'desktop-host.png'
foreach ($path in @($reportPath, $imagePath)) {
    if (Test-Path -LiteralPath $path) { throw "Use a fresh evidence directory; file already exists: $path" }
}

function Invoke-OwnedHost([string[]]$Arguments, [int]$ExpectedExit, [int]$TimeoutMilliseconds) {
    $process = Start-Process -FilePath $executablePath -ArgumentList $Arguments -PassThru -WindowStyle Hidden
    try {
        if (-not $process.WaitForExit($TimeoutMilliseconds)) {
            $process.Kill()
            throw "Owned desktop smoke host timed out after $TimeoutMilliseconds ms."
        }
        if ($process.ExitCode -ne $ExpectedExit) {
            throw "Host exited $($process.ExitCode), expected $ExpectedExit; inspect $reportPath"
        }
    }
    finally { $process.Dispose() }
}

$common = @('--smoke-test', '--desktop-smoke', '--fixture-executable', "`"$fixturePath`"",
    '--report', "`"$reportPath`"", '--screenshot', "`"$imagePath`"")
$invalidCases = @(
    @('--desktop-smoke'),
    @('--smoke-test', '--desktop-smoke', '--report', "`"$reportPath`"", '--screenshot', "`"$imagePath`""),
    @($common + '--desktop-smoke'),
    @($common + '--control-smoke'),
    @($common + '--geometry-smoke'),
    @($common + '--movement-smoke'),
    @($common + '--overview-smoke'),
    @($common + '--session-smoke')
)
foreach ($arguments in $invalidCases) { Invoke-OwnedHost -Arguments $arguments -ExpectedExit 2 -TimeoutMilliseconds 10000 }

$startedAt = [DateTime]::UtcNow
Invoke-OwnedHost -Arguments $common -ExpectedExit 0 -TimeoutMilliseconds 60000
foreach ($path in @($reportPath, $imagePath)) {
    $file = Get-Item -LiteralPath $path
    if ($file.LastWriteTimeUtc -lt $startedAt) { throw "Stale evidence: $path" }
}
$rawReport = Get-Content -LiteralPath $reportPath -Raw
$report = $rawReport | ConvertFrom-Json
if ($report.schemaVersion -ne 4 -or $report.desktopSmokeRequested -ne $true) { throw 'Desktop smoke requires schema version 4 and its requested-mode marker.' }
if ($report.inputStarted -ne $false) { throw 'Desktop smoke must leave global input disabled.' }
if ($rawReport -match '"title"\s*:') { throw 'Desktop report must not include arbitrary user window titles.' }
$desktop = $report.desktopSmoke
foreach ($field in @('Passed', 'StartupHidden', 'ExplicitPinRoute', 'DesktopZoom', 'TrayAvailable', 'EditorOpened', 'SettingsOpened', 'WorkspacePanelHosted', 'SettingsRoundTrip', 'CleanShutdown')) {
    if ($desktop.$field -ne $true) { throw "Missing desktop evidence: $field" }
}
if ($desktop.ArbitraryUserWindowsMoved -ne $false) { throw 'Desktop smoke must move only its controlled fixture windows.' }
if ($null -ne $desktop.Error) { throw "Desktop smoke reported an error: $($desktop.Error)" }
$hud = $desktop.Hud
foreach ($field in @('Passed', 'NativeStyles', 'TransparentHitTest', 'ForegroundUnchanged', 'PlacementInsideWorkArea',
    'SmoothFade', 'HiddenAtZero', 'RepeatSafe', 'DisabledHidden', 'DisposeSafe', 'FailureRecovery')) {
    if ($hud.$field -ne $true) { throw "Missing HUD evidence: $field" }
}
if ($hud.MidFadeOpacity -le 0 -or $hud.MidFadeOpacity -ge 1 -or $null -ne $hud.ErrorType) { throw 'HUD fade or error evidence is invalid.' }

# Include any explicitly reported desktop screenshots, in addition to the required host image.
$images = @($imagePath)
foreach ($property in $desktop.PSObject.Properties) {
    if ($property.Name -like '*ScreenshotPath' -and -not [string]::IsNullOrWhiteSpace([string]$property.Value)) {
        $images += [IO.Path]::GetFullPath([string]$property.Value)
    }
}
foreach ($path in @($images | Select-Object -Unique)) {
    $file = Get-Item -LiteralPath $path
    if ($file.LastWriteTimeUtc -lt $startedAt) { throw "Stale screenshot: $path" }
    $png = [IO.File]::ReadAllBytes($path)
    if ($png.Length -lt 1024 -or ($png[0..7] -join ',') -ne '137,80,78,71,13,10,26,10') { throw "Invalid PNG evidence: $path" }
}
'Desktop smoke passed: tray, editor/settings/workspaces, preferences, owned nonactivating HUD, and clean shutdown.'
