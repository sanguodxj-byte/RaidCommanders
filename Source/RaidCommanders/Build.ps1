param(
    [string]$RimWorldDir = "D:\Steam\steamapps\common\RimWorld",
    [string]$Configuration = "Release",
    [switch]$DeployToMods
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$modRoot = Resolve-Path (Join-Path $scriptDir "..\..")
$csproj = Join-Path $scriptDir "RaidCommanders.csproj"

Write-Host "[RaidCommanders] Building ($Configuration) against $RimWorldDir ..."
dotnet build $csproj -c $Configuration --disable-build-servers -p:RimWorldDir="$RimWorldDir"

if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$dllPath = Join-Path $modRoot "1.7\Assemblies\RaidCommanders.dll"
if (-not (Test-Path $dllPath)) {
    throw "Build succeeded but DLL not found at $dllPath"
}
Write-Host "[RaidCommanders] Built: $dllPath"

if ($DeployToMods) {
    $dest = Join-Path $RimWorldDir "Mods\RaidCommanders"
    Write-Host "[RaidCommanders] Deploying to $dest ..."
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Recurse -Force (Join-Path $modRoot "About") $dest
    Copy-Item -Recurse -Force (Join-Path $modRoot "1.7") $dest
    Copy-Item -Force (Join-Path $modRoot "LoadFolders.xml") (Join-Path $dest "LoadFolders.xml")
    Write-Host "[RaidCommanders] Deployed cleanly to $dest"
}
