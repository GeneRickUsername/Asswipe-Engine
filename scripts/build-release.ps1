param(
    [string]$Version = "dev",
    [string]$Rid = "win-x64",
    [switch]$ClientOnly,
    [Alias("FullEngine")]
    [switch]$Everything,
    [switch]$SelfContained,
    [switch]$IncludeGeneratedTextures,
    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$Flavor   = if ($Everything) { "everything" } elseif ($ClientOnly) { "client" } else { "full" }
$StageDir = Join-Path (Join-Path $RepoRoot $OutDir) "Asswipe-Engine-$Flavor-$Rid-$Version"
$ZipPath  = "$StageDir.zip"

if (Test-Path $StageDir) { Remove-Item -Recurse -Force $StageDir }
if (Test-Path $ZipPath)  { Remove-Item -Force $ZipPath }
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

$sc = if ($SelfContained) { "true" } else { "false" }
$includeGen = $Everything -or $IncludeGeneratedTextures
$skipGen = if ($includeGen) { "false" } else { "true" }

Write-Host "[Release] Publishing Asswipe.Client ($Rid, flavor=$Flavor, self-contained=$sc, includeGeneratedTextures=$includeGen)..."
dotnet publish (Join-Path $RepoRoot "Asswipe.Client\Asswipe.Client.csproj") `
    -c Release -r $Rid --self-contained $sc `
    -p:DebugType=none -p:DebugSymbols=false `
    -p:SkipGeneratedTexturesOnPublish=$skipGen `
    -o $StageDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $ClientOnly -or $Everything) {
    Write-Host "[Release] Publishing Asswipe.Server ($Rid, self-contained=$sc)..."
    $ServerDir = Join-Path $StageDir "server"
    dotnet publish (Join-Path $RepoRoot "Asswipe.Server\Asswipe.Server.csproj") `
        -c Release -r $Rid --self-contained $sc `
        -p:DebugType=none -p:DebugSymbols=false `
        -p:SkipCopyRuntimeAssetsOnPublish=true `
        -o $ServerDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ($Everything) {
    Write-Host "[Release] Pre-baking procedural ground & trim textures for full -Everything package..."
    Push-Location $RepoRoot
    try {
        dotnet run --project "Asswipe.Client\Asswipe.Client.csproj" -c Release -- --bake-ground (Join-Path $StageDir "Assets\Textures\Ground")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        dotnet run --project "Asswipe.Client\Asswipe.Client.csproj" -c Release -- --bake-trims (Join-Path $StageDir "Assets\Textures\Trims")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    finally {
        Pop-Location
    }
    # Copy any raw authoring/CAD/Blender files too when -Everything is explicitly requested
    Write-Host "[Release] Copying full Assets/ tree (including authoring sources) for -Everything package..."
    Copy-Item -Path (Join-Path $RepoRoot "Assets\*") -Destination (Join-Path $StageDir "Assets") -Recurse -Force
}

# Strip stray PDBs to keep the release zip clean
Get-ChildItem -Path $StageDir -Recurse -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "[Release] Compressing -> $ZipPath ..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $StageDir,
    $ZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
)

$zipMb = [math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
Write-Host "[Release] Done: $ZipPath ($zipMb MB)"
