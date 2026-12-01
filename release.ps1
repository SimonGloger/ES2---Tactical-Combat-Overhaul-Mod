# Builds the release zips into release\:
#   TacticalCombat-<version>-plugin.zip  the mod only (for players who already have BepInEx 5)
#   TacticalCombat-<version>-full.zip    the mod plus BepInEx 5, unzipped straight into the game folder
# Zip entries use forward slashes, so the zips also unpack correctly on Linux and macOS.
# The full zip needs BepInEx's (MIT) licence text in third-party\BepInEx-LICENSE.txt; without it only the plugin zip is built.

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$game = (Resolve-Path (Join-Path $here '..')).Path
$proj = Join-Path $here 'TacticalCombat'

$m = Select-String -Path (Join-Path $proj 'src\Plugin.cs') -Pattern 'Version = "([^"]+)"'
if (-not $m) { throw 'Version not found in Plugin.cs' }
$version = $m.Matches[0].Groups[1].Value

& dotnet build (Join-Path $proj 'TacticalCombat.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$dll = Join-Path $proj 'bin\Release\TacticalCombat.dll'
if (-not (Test-Path $dll)) { $dll = Join-Path $proj 'bin\TacticalCombat.dll' }
if (-not (Test-Path $dll)) { throw 'Built TacticalCombat.dll not found' }

$out = Join-Path $here 'release'
New-Item -ItemType Directory -Force $out | Out-Null

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-Zip([string]$path, $entries) {
    if (Test-Path $path) { Remove-Item $path -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($path, 'Create')
    try {
        foreach ($e in $entries) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $e.Source, $e.Name, 'Optimal') | Out-Null
        }
    } finally { $zip.Dispose() }
    Write-Host ("{0}  ({1} files, {2:N0} KB)" -f (Split-Path -Leaf $path), @($entries).Count, ((Get-Item $path).Length / 1KB))
}

$plugin = 'BepInEx/plugins/TacticalCombat/'
$mod = @(
    @{ Source = $dll;                              Name = $plugin + 'TacticalCombat.dll' },
    @{ Source = (Join-Path $here 'README.md');     Name = $plugin + 'README.md' },
    @{ Source = (Join-Path $here 'CHANGELOG.md');  Name = $plugin + 'CHANGELOG.md' },
    @{ Source = (Join-Path $here 'LICENSE');       Name = $plugin + 'LICENSE.txt' }
)
New-Zip (Join-Path $out "TacticalCombat-$version-plugin.zip") $mod

$licence = Join-Path $here 'third-party\BepInEx-LICENSE.txt'
if (-not (Test-Path $licence)) {
    Write-Warning 'third-party\BepInEx-LICENSE.txt is missing: the full zip (with BepInEx) was not built.'
    return
}

# BepInEx as its own release zip ships it: loader, config, version file, changelog and the core folder
$full = @($mod)
foreach ($f in 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'changelog.txt') {
    $p = Join-Path $game $f
    if (-not (Test-Path $p)) { throw "BepInEx file missing from the game folder: $f" }
    $full += @{ Source = $p; Name = $f }
}
$core = Join-Path $game 'BepInEx\core'
foreach ($f in Get-ChildItem $core -File) { $full += @{ Source = $f.FullName; Name = 'BepInEx/core/' + $f.Name } }
$full += @{ Source = $licence; Name = $plugin + 'third-party/BepInEx-LICENSE.txt' }
New-Zip (Join-Path $out "TacticalCombat-$version-full.zip") $full
