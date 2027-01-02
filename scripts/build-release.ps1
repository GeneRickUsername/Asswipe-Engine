param(
    [string]$Version = "dev",
    [string]$Rid = "win-x64",
    [ValidateSet("All", "Full", "Scoped", "ScopedLite")]
    [string]$Package = "All",
    [ValidateSet("All", "WithServer", "ClientOnly")]
    [string]$Topology = "All",
    [switch]$ClientOnly,
    [Alias("FullEngine")]
    [switch]$Everything,
    [switch]$SelfContained,
    [string]$Maps = "",
    [string]$GameDir = "",
    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
if ($ClientOnly) { $Topology = "ClientOnly" }
if ($Everything) { $Package = "Full" }

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$DistRoot = Join-Path $RepoRoot $OutDir
New-Item -ItemType Directory -Force -Path $DistRoot | Out-Null

$sc = if ($SelfContained) { "true" } else { "false" }

$topologies = if ($Topology -eq "All") { @("WithServer", "ClientOnly") } else { @($Topology) }
$packages   = if ($Package -eq "All")   { @("Full", "Scoped", "ScopedLite") } else { @($Package) }

$needServer  = $topologies -contains "WithServer"
$needFull    = $packages -contains "Full"
$needScoped  = ($packages -contains "Scoped") -or ($packages -contains "ScopedLite")
$needGenTex  = ($packages -contains "Full") -or ($packages -contains "Scoped")

# Shared temporary staging caches (published & baked ONCE, reused across all requested flavors!)
$CacheRoot    = Join-Path $DistRoot "_cache-$Rid-$Version"
$ClientBin    = Join-Path $CacheRoot "client-bin"
$ServerBin    = Join-Path $CacheRoot "server-bin"
$GenTexCache  = Join-Path $CacheRoot "generated-textures"
$ScopedAssets = Join-Path $CacheRoot "scoped-assets"

if (Test-Path $CacheRoot) { Remove-Item -Recurse -Force $CacheRoot }
New-Item -ItemType Directory -Force -Path $ClientBin | Out-Null

Write-Host "[Release] 1/4 Publishing Asswipe.Client ($Rid, self-contained=$sc)..."
dotnet publish (Join-Path $RepoRoot "Asswipe.Client\Asswipe.Client.csproj") `
    -c Release -r $Rid --self-contained $sc `
    -p:DebugType=none -p:DebugSymbols=false `
    -p:SkipCopyRuntimeAssetsOnPublish=true `
    -o $ClientBin
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-ChildItem -Path $ClientBin -Recurse -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

if ($needServer) {
    Write-Host "[Release] 2/4 Publishing Asswipe.Server ($Rid, self-contained=$sc)..."
    dotnet publish (Join-Path $RepoRoot "Asswipe.Server\Asswipe.Server.csproj") `
        -c Release -r $Rid --self-contained $sc `
        -p:DebugType=none -p:DebugSymbols=false `
        -p:SkipCopyRuntimeAssetsOnPublish=true `
        -o $ServerBin
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Get-ChildItem -Path $ServerBin -Recurse -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue
}

# Build Asswipe.Client once for CLI baker / texture generator invocations
if ($needGenTex -or ($needScoped -and ($GameDir -ne "" -or $Maps -ne ""))) {
    dotnet build (Join-Path $RepoRoot "Asswipe.Client\Asswipe.Client.csproj") -c Release -v minimal
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ($needGenTex) {
    Write-Host "[Release] 3/4 Pre-baking procedural ground & trim textures once..."
    Push-Location $RepoRoot
    try {
        dotnet run --project "Asswipe.Client\Asswipe.Client.csproj" -c Release --no-build -- --bake-ground (Join-Path $GenTexCache "Ground")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        dotnet run --project "Asswipe.Client\Asswipe.Client.csproj" -c Release --no-build -- --bake-trims (Join-Path $GenTexCache "Trims")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    finally { Pop-Location }
}

if ($needScoped) {
    New-Item -ItemType Directory -Force -Path $ScopedAssets | Out-Null
    if ($GameDir -ne "") {
        Write-Host "[Release] Baking tree-shaken scoped assets for game '$GameDir'..."
        Push-Location $RepoRoot
        try {
            $bakeArgs = @("run", "--project", "Asswipe.Client\Asswipe.Client.csproj", "-c", "Release", "--no-build", "--", "--bake-game", $GameDir, $ScopedAssets)
            if ($Maps -ne "") { $bakeArgs += @("--maps", $Maps) }
            & dotnet @bakeArgs
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
        finally { Pop-Location }
    } else {
        Write-Host "[Release] Preparing scoped runtime Assets (excluding CAD/Blender/dev files & generated textures)..."
        $srcAssets = Join-Path $RepoRoot "Assets"
        $dstAssets = Join-Path $ScopedAssets "Assets"
        $devExts = @(".step", ".stp", ".fcstd", ".fcstd1", ".blend", ".blend1", ".py", ".pyc", ".psd", ".xcf")
        Get-ChildItem -Path $srcAssets -Recurse -File | ForEach-Object {
            $rel = $_.FullName.Substring($srcAssets.Length).TrimStart('\', '/')
            $relNorm = $rel.Replace('\', '/')
            if ($devExts -contains $_.Extension.ToLowerInvariant()) { return }
            if ($relNorm -match '(^|/)parts_step/|(^|/)__pycache__/|AnimCaptureSuites\.yml$') { return }
            if ($relNorm -match '^Textures/(Ground|Trims|Generated)/|^Cache/|\.spom$') { return }
            if ($Maps -ne "" -and $relNorm -match '^Maps/[^/]+\.ya?ml$') {
                $mapList = $Maps.Split(',') | ForEach-Object { $_.Trim() }
                $base = [System.IO.Path]::GetFileNameWithoutExtension($_.Name)
                if ($mapList -notcontains $base) { return }
            }
            $target = Join-Path $dstAssets $rel
            $dir = Split-Path $target -Parent
            if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
            Copy-Item -LiteralPath $_.FullName -Destination $target -Force
        }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
Write-Host "[Release] 4/4 Assembling & compressing requested release packages..."

foreach ($topo in $topologies) {
    $topoPrefix = if ($topo -eq "ClientOnly") { "client-" } else { "" }

    foreach ($pkg in $packages) {
        $pkgSlug = switch ($pkg) {
            "Full"       { "full" }
            "Scoped"     { "scoped" }
            "ScopedLite" { "scoped-lite" }
        }

        $Name     = "Asswipe-Engine-$topoPrefix$pkgSlug-$Rid-$Version"
        $StageDir = Join-Path $DistRoot $Name
        $ZipPath  = "$StageDir.zip"

        if (Test-Path $StageDir) { Remove-Item -Recurse -Force $StageDir }
        if (Test-Path $ZipPath)  { Remove-Item -Force $ZipPath }

        Copy-Item -Recurse -Force $ClientBin $StageDir
        if ($topo -eq "WithServer") {
            Copy-Item -Recurse -Force $ServerBin (Join-Path $StageDir "server")
        }

        if ($pkg -eq "Full") {
            # Full runtime Assets (every map, prototype, model, texture, shader + pre-baked generated textures — never raw CAD/Blender/Python sources)
            $srcAssets = Join-Path $RepoRoot "Assets"
            $dstAssets = Join-Path $StageDir "Assets"
            $authoringExts = @(".step", ".stp", ".fcstd", ".fcstd1", ".blend", ".blend1", ".py", ".pyc", ".psd", ".xcf")
            Get-ChildItem -Path $srcAssets -Recurse -File | ForEach-Object {
                $rel = $_.FullName.Substring($srcAssets.Length).TrimStart('\', '/')
                $relNorm = $rel.Replace('\', '/')
                if ($authoringExts -contains $_.Extension.ToLowerInvariant()) { return }
                if ($relNorm -match '(^|/)parts_step/|(^|/)__pycache__/') { return }
                $target = Join-Path $dstAssets $rel
                $dir = Split-Path $target -Parent
                if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
                Copy-Item -LiteralPath $_.FullName -Destination $target -Force
            }
            Copy-Item -Recurse -Force (Join-Path $GenTexCache "Ground") (Join-Path $StageDir "Assets\Textures\Ground")
            Copy-Item -Recurse -Force (Join-Path $GenTexCache "Trims")  (Join-Path $StageDir "Assets\Textures\Trims")
        } else {
            Copy-Item -Recurse -Force (Join-Path $ScopedAssets "Assets") (Join-Path $StageDir "Assets")
            if ($pkg -eq "Scoped") {
                Copy-Item -Recurse -Force (Join-Path $GenTexCache "Ground") (Join-Path $StageDir "Assets\Textures\Ground")
                Copy-Item -Recurse -Force (Join-Path $GenTexCache "Trims")  (Join-Path $StageDir "Assets\Textures\Trims")
            }
        }

        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $StageDir,
            $ZipPath,
            [System.IO.Compression.CompressionLevel]::Optimal,
            $false
        )
        $zipMb = [math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
        Write-Host ("  -> {0,-56} {1,7:N2} MB" -f (Split-Path $ZipPath -Leaf), $zipMb)
        Remove-Item -Recurse -Force $StageDir
    }
}

Remove-Item -Recurse -Force $CacheRoot -ErrorAction SilentlyContinue
