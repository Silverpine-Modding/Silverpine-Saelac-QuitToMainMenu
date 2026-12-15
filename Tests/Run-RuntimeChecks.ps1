param([switch]$AllMods, [switch]$NpcRegressionOnly, [switch]$SpriteRegressionOnly, [string]$TestRoot = '', [switch]$KeepTestCopy)
$ErrorActionPreference = 'Stop'
$gameRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
$reuse = [bool]$TestRoot
if ($NpcRegressionOnly -and $SpriteRegressionOnly) { throw 'Choose one focused regression per run.' }
$markerText = 'Isolated runtime checks. No user saves or profile data.'
if (!$TestRoot) {
    $TestRoot = Join-Path $gameRoot ('artifacts\QuitToMenuRuntime-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6))
} elseif (!(Test-Path -LiteralPath (Join-Path $TestRoot 'quit-to-menu-test.instance'))) {
    throw 'Only an explicitly marked test copy can be reused.'
}
$TestRoot = [IO.Path]::GetFullPath($TestRoot).TrimEnd('\')
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $gameRoot 'artifacts'))
if ([IO.Path]::GetDirectoryName($TestRoot) -ne $artifactRoot -or
    [IO.Path]::GetFileName($TestRoot) -notmatch '^QuitToMenuRuntime-\d{8}-\d{6}-[a-f0-9]{6}$') {
    throw 'Expected a runtime test directory directly under the workspace artifacts directory.'
}
$marker = Join-Path $TestRoot 'quit-to-menu-test.instance'
function Assert-IsolatedTestDirectory {
    foreach ($path in @($artifactRoot, $TestRoot, $marker, (Join-Path $TestRoot 'BepInEx'))) {
        if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing linked test path $path"
        }
    }
    if ((Resolve-Path -LiteralPath $TestRoot).Path -ne $TestRoot -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne $markerText) {
        throw 'Invalid runtime instance marker or directory.'
    }
    if (Get-Process -Name Silverpine -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $TestRoot 'Silverpine.exe') }) {
        throw 'The test instance is still running.'
    }
}
$build = Join-Path $PSScriptRoot '..\bin\RuntimeTests'
dotnet build (Join-Path $PSScriptRoot '..\QuitToMainMenu.csproj') -c Release -p:RuntimeTests=true -o $build
if ($LASTEXITCODE) { throw 'Runtime probe build failed.' }
dotnet build (Join-Path $PSScriptRoot 'Isolation\Isolation.csproj') -c Release
if ($LASTEXITCODE) { throw 'Isolation patcher build failed.' }
if (!$reuse) {
    New-Item -ItemType Directory -Path $testRoot | Out-Null
    Set-Content -LiteralPath $marker -Value $markerText
}
Assert-IsolatedTestDirectory
$results = Join-Path $artifactRoot ('QuitToMenuResults-' + [guid]::NewGuid().ToString('N').Substring(0,12))
New-Item -ItemType Directory -Path $results | Out-Null
Write-Output "Test results in $results"
try {
$regressionMarker = Join-Path $testRoot 'quit-to-menu-test.npc-regression'
if ($NpcRegressionOnly) { Set-Content -LiteralPath $regressionMarker -Value 'Run the repeated custom NPC spawn regression.' }
elseif (Test-Path -LiteralPath $regressionMarker) { Remove-Item -LiteralPath $regressionMarker }
$spriteMarker = Join-Path $testRoot 'quit-to-menu-test.sprite-regression'
if ($SpriteRegressionOnly) { Set-Content -LiteralPath $spriteMarker -Value 'Check character switches and starting equipment after returning to the menu.' }
elseif (Test-Path -LiteralPath $spriteMarker) { Remove-Item -LiteralPath $spriteMarker }
if (!$reuse) {
foreach ($file in @('Silverpine.exe','UnityPlayer.dll','UnityCrashHandler64.exe','winhttp.dll','doorstop_config.ini')) {
    Copy-Item -LiteralPath (Join-Path $gameRoot $file) -Destination $testRoot
}
Copy-Item -LiteralPath (Join-Path $gameRoot 'MonoBleedingEdge') -Destination $testRoot -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $testRoot 'Silverpine_Data') -Force | Out-Null
foreach ($item in Get-ChildItem -LiteralPath (Join-Path $gameRoot 'Silverpine_Data')) {
    if ($item.Name -ne 'StreamingAssets') {
        Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $testRoot 'Silverpine_Data') -Recurse -Force
    }
}
New-Item -ItemType Directory -Path (Join-Path $testRoot 'Silverpine_Data\StreamingAssets') -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $gameRoot 'Silverpine_Data\StreamingAssets') -File | Copy-Item -Destination (Join-Path $testRoot 'Silverpine_Data\StreamingAssets') -Force
}
# Reset only the marked, validated test instance so repeat runs stay independent.
foreach ($relative in @('TestData', 'BepInEx\plugins', 'BepInEx\patchers')) {
    $targetPath = [IO.Path]::GetFullPath((Join-Path $testRoot $relative))
    if (!$targetPath.StartsWith($TestRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Test cleanup target escaped its test instance.'
    }
    if (Test-Path -LiteralPath $targetPath) {
        $item = Get-Item -LiteralPath $targetPath -Force
        if ($item.FullName -ne $targetPath -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing linked test path $targetPath"
        }
        Remove-Item -LiteralPath $targetPath -Recurse -Force
    }
}
$bepinex = Join-Path $testRoot 'BepInEx'
New-Item -ItemType Directory -Path $bepinex -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $gameRoot 'BepInEx\core') -Destination $bepinex -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $bepinex 'plugins'),(Join-Path $bepinex 'patchers'),(Join-Path $bepinex 'config') -Force | Out-Null
if ($AllMods) {
    Get-ChildItem -LiteralPath (Join-Path $gameRoot 'BepInEx\plugins') -File -Filter '*.dll' |
        Where-Object { $_.Name -notin @('QuitToMainMenu.dll', 'ModUpdateChecker.dll') } |
        Copy-Item -Destination (Join-Path $bepinex 'plugins') -Force
    Get-ChildItem -LiteralPath (Join-Path $gameRoot 'BepInEx\patchers') -File -Filter '*.dll' |
        Copy-Item -Destination (Join-Path $bepinex 'patchers') -Force
    foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $gameRoot 'BepInEx\plugins') -Directory) {
        if ($folder.Name -notin @('QuitToMainMenu','ModUpdateChecker')) {
            Copy-Item -LiteralPath $folder.FullName -Destination (Join-Path $bepinex 'plugins') -Recurse -Force
        }
    }
    $fixtureDirectory = Join-Path $bepinex 'config\StartingInventory'
    New-Item -ItemType Directory -Path $fixtureDirectory -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'loadout.json') -Destination $fixtureDirectory -Force
} else {
    Copy-Item -LiteralPath (Join-Path $gameRoot 'BepInEx\plugins\ModdingTools') -Destination (Join-Path $bepinex 'plugins') -Recurse -Force
}
New-Item -ItemType Directory -Path (Join-Path $bepinex 'plugins\QuitToMainMenu') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $build 'QuitToMainMenu.dll') -Destination (Join-Path $bepinex 'plugins\QuitToMainMenu')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Isolation\bin\Release\netstandard2.1\QuitToMenuTestIsolation.dll') -Destination (Join-Path $bepinex 'patchers')
$relaunch = Join-Path $testRoot 'quit-to-menu-test.relaunch'
if (Test-Path -LiteralPath $relaunch) { Remove-Item -LiteralPath $relaunch }
function Invoke-IsolatedGame {
$report = Join-Path $testRoot 'runtime-report.txt'
if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
$process = Start-Process -FilePath (Join-Path $testRoot 'Silverpine.exe') -ArgumentList '-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile runtime-player.log' -WorkingDirectory $testRoot -WindowStyle Hidden -PassThru
[pscustomobject]@{ TestRoot=$testRoot; ProcessId=$process.Id; AllMods=[bool]$AllMods } | ConvertTo-Json -Compress
if (!$process.WaitForExit(750000)) {
    $process.Kill()
    $process.WaitForExit()
    throw 'The isolated game timed out.'
}
Write-Output ('Game test exit code: ' + $process.ExitCode)
if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report) -or
    (Get-Content -LiteralPath $report -Tail 1) -ne 'ALL RUNTIME CHECKS PASSED') {
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Tail 8 }
    throw "Runtime checks failed. See $results"
}
Write-Output ('Passed checks: ' + @(Select-String -LiteralPath $report -Pattern '^PASS:').Count)
}
Invoke-IsolatedGame
if (!$NpcRegressionOnly -and !$SpriteRegressionOnly) {
    # Start a second process against the same isolated fixture to test Continue
    # as the first action, with neither startup state nor patches carried over.
    foreach ($name in @('runtime-player.log','runtime-report.txt','BepInEx\LogOutput.log')) {
        Copy-Item -LiteralPath (Join-Path $testRoot $name) -Destination (Join-Path $results ([IO.Path]::GetFileName($name)))
    }
    if (Get-ChildItem -LiteralPath (Join-Path $bepinex 'cache\QuitToMainMenu') -Filter 'startup-*.sav') {
        throw 'The game did not remove its temporary startup snapshot on exit.'
    }
    Set-Content -LiteralPath $relaunch -Value 'Continue the isolated fixture on a fresh launch.'
    Invoke-IsolatedGame
}
} finally {
    $prefix = if (Test-Path -LiteralPath $relaunch) { 'relaunch-' } else { '' }
    Get-ChildItem -LiteralPath $TestRoot -File | Where-Object { $_.Name -in @('runtime-player.log','runtime-report.txt','isolation.txt') -or $_.Extension -eq '.png' } |
        ForEach-Object {
            $name = if ($_.Name -like 'runtime-*') { $prefix + $_.Name } else { $_.Name }
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $results $name)
        }
    $log = Join-Path $TestRoot 'BepInEx\LogOutput.log'
    if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination (Join-Path $results ($prefix + 'LogOutput.log')) }
    if (!$reuse -and !$KeepTestCopy) {
        Assert-IsolatedTestDirectory
        Remove-Item -LiteralPath $TestRoot -Recurse -Force
    }
}
