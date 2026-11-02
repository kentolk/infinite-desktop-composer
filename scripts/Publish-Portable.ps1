#requires -Version 7.0
param(
    [string]$OutputDirectory,
    [switch]$RunSmoke,
    [string]$FixtureExecutable = "$PSScriptRoot/../tools/WindowProbes/bin/Release/net8.0-windows/WindowProbes.exe"
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectPath = Join-Path $projectRoot 'src/InfiniteDesktopComposer.Diagnostics/InfiniteDesktopComposer.Diagnostics.csproj'
$stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $outputPath = Join-Path $projectRoot "artifacts/phase10/portable/$stamp"
}
else {
    if (-not [IO.Path]::IsPathFullyQualified($OutputDirectory)) { throw 'OutputDirectory must be an absolute path.' }
    $outputPath = [IO.Path]::GetFullPath($OutputDirectory)
}
$outputPath = $outputPath.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
if ($outputPath -eq [IO.Path]::GetPathRoot($outputPath).TrimEnd([IO.Path]::DirectorySeparatorChar)) { throw 'A filesystem root cannot be used as a package directory.' }
if (Test-Path -LiteralPath $outputPath) {
    if (-not (Test-Path -LiteralPath $outputPath -PathType Container) -or @(Get-ChildItem -LiteralPath $outputPath -Force).Count -ne 0) {
        throw 'OutputDirectory already contains files; choose a new empty directory.'
    }
}
$zipPath = "$outputPath.zip"
$manifestPath = "$outputPath-package.json"
foreach ($path in @($zipPath, $manifestPath)) {
    if (Test-Path -LiteralPath $path) { throw "Refusing to overwrite an existing release artifact: $path" }
}
$fixturePath = [IO.Path]::GetFullPath($FixtureExecutable)
if ($RunSmoke -and -not (Test-Path -LiteralPath $fixturePath -PathType Leaf)) {
    throw "Build the separately controlled WindowProbes fixture before RunSmoke: $fixturePath"
}
New-Item -ItemType Directory -Force -Path $outputPath | Out-Null
& dotnet publish $projectPath -c Release -r win-x64 --self-contained true -o $outputPath -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "Portable publish failed with exit $LASTEXITCODE; incomplete output is preserved at $outputPath" }

$executablePath = Join-Path $outputPath 'InfiniteDesktopComposer.Diagnostics.exe'
foreach ($file in @('InfiniteDesktopComposer.Diagnostics.exe', 'InfiniteDesktopComposer.Diagnostics.deps.json',
    'InfiniteDesktopComposer.Diagnostics.runtimeconfig.json', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'System.Private.CoreLib.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $outputPath $file) -PathType Leaf)) { throw "Self-contained package is missing $file" }
}
$sqlite = @(Get-ChildItem -LiteralPath $outputPath -Recurse -File -Filter 'e_sqlite3.dll')
if ($sqlite.Count -eq 0) { throw 'Portable package is missing the native e_sqlite3.dll library.' }
$guide = @'
INFINITE DESKTOP COMPOSER — НАЧАЛО РАБОТЫ

Переносная сборка для Windows x64. Среда выполнения включена;
устанавливать .NET SDK, установщик или дополнительные компоненты не нужно.
Права администратора и перезагрузка не требуются.

1. Распакуйте весь архив в отдельную папку и запустите
   InfiniteDesktopComposer.Diagnostics.exe.
2. Приложение запускается в трее. Ищите значок возле часов;
   он может находиться среди скрытых значков под стрелкой ^.
3. Правой кнопкой по значку откройте «Редактор раскладки».
   Нажмите добавление окон, явно выберите нужные окна и подтвердите выбор.
4. Через меню трея включите управление. На фоне рабочего стола удерживайте
   среднюю кнопку мыши, чтобы перемещать холст. Внутри приложений — Alt + СКМ.
5. Колесо вниз на фоне рабочего стола открывает полноэкранный обзор холста.
   Колесо меняет масштаб, СКМ перемещает обзор. На 100% возвращаются обычные
   окна; двойной щелчок по карточке переходит к окну. Esc отменяет обзор.

Изменения в редакторе остаются черновиком: «Применить» принимает раскладку,
«Отмена» или Esc отбрасывает черновик. Закрытие редактора или настроек
оставляет приложение в трее.

В настройках доступны HUD, его монитор, время показа и плавного затухания,
а также рабочие пространства. Автозапуск выключен, пока вы сами явно
не включите его в настройках.

Для завершения выберите в трее «Выход с возвратом окон» — приложение
сохранит раскладку и вернёт управляемые окна исходным механизмом Recovery.

Данные пользователя находятся в:
%LOCALAPPDATA%\InfiniteDesktopComposer

СОВМЕСТИМОСТЬ ДАННЫХ
Эта версия использует файл workspaces-v1.db с SQLite user_version=2.
Старые сборки отказываются открывать такой файл, чтобы не перезаписать
настройки новой версии. Перед проверкой старого .exe сохраните резервную
копию каталога данных и используйте для старой сборки отдельный каталог.
Не подменяйте рабочую базу файлом от другой версии.
'@
$guide | Set-Content -LiteralPath (Join-Path $outputPath 'START-HERE.txt') -Encoding UTF8
if ($RunSmoke) {
    $smokeOutput = "$outputPath-smoke"
    & (Join-Path $projectRoot 'src/InfiniteDesktopComposer.Diagnostics/Verify-DesktopSmoke.ps1') `
        -Executable $executablePath -FixtureExecutable $fixturePath -OutputDirectory $smokeOutput
}

$entries = @([IO.Directory]::GetFileSystemEntries($outputPath))
if ($entries.Count -eq 0) { throw 'Refusing to create an empty portable archive.' }
Compress-Archive -LiteralPath $entries -DestinationPath $zipPath -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$manifest = [ordered]@{
    createdUtc = [DateTime]::UtcNow.ToString('O')
    runtime = 'win-x64'
    selfContained = $true
    directory = $outputPath
    executable = $executablePath
    archive = $zipPath
    archiveSha256 = $hash
    nativeSqliteLibraries = @($sqlite | ForEach-Object { [IO.Path]::GetRelativePath($outputPath, $_.FullName) })
    desktopSmokeVerified = [bool]$RunSmoke
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
[pscustomobject]$manifest
