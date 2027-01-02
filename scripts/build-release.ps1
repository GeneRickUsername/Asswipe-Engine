param(
    [string]$Version = "dev",
    [string]$Rid = "win-x64",
    [switch]$SelfContained,
    [switch]$IncludeGeneratedTextures,
    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$StageDir = Join-Path (Join-Path $RepoRoot $OutDir) "Asswipe-Engine-$Rid-$Version"
$ZipPath  = "$StageDir.zip"

if (Test-Path $StageDir) { Remove-Item -Recurse -Force $StageDir }
if (Test-Path $ZipPath)  { Remove-Item -Force $ZipPath }
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

$sc = if ($SelfContained) { "true" } else { "false" }
$skipGen = if ($IncludeGeneratedTextures) { "false" } else { "true" }

Write-Host "[Release] Publishing Asswipe.Client ($Rid, self-contained=$sc, skipGeneratedTextures=$skipGen)..."
dotnet publish (Join-Path $RepoRoot "Asswipe.Client\Asswipe.Client.csproj") `
    -c Release -r $Rid --self-contained $sc `
    -p:DebugType=none -p:DebugSymbols=false `
    -p:SkipGeneratedTexturesOnPublish=$skipGen `
    -o $StageDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[Release] Publishing Asswipe.Server ($Rid, self-contained=$sc)..."
$ServerDir = Join-Path $StageDir "server"
dotnet publish (Join-Path $RepoRoot "Asswipe.Server\Asswipe.Server.csproj") `
    -c Release -r $Rid --self-contained $sc `
    -p:DebugType=none -p:DebugSymbols=false `
    -p:SkipCopyRuntimeAssetsOnPublish=true `
    -o $ServerDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Strip stray PDBs to keep the release zip lean
Get-ChildItem -Path $StageDir -Recurse -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "[Release] Compressing -> $ZipPath ..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $StageDir,
    $ZipPath,
    [System.IO.Compression.CompressionLevel]::SmallestSize,
    $false
)

$zipMb = [math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
Write-Host "[Release] Done: $ZipPath ($zipMb MB)"
