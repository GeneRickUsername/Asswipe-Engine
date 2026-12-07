<#
.SYNOPSIS
    Runs official Roslyn-based 'Remove and Sort Usings' (equivalent to Ctrl+R, Ctrl+G in VS)
    across all available .csproj files recursively.
#>

$projFiles = Get-ChildItem -Path $PSScriptRoot -Filter "*.csproj" -Recurse

if ($null -eq $projFiles -or $projFiles.Count -eq 0) {
    Write-Error "No .csproj files found in the directory structure."
    exit 1
}

Write-Host "Found $($projFiles.Count) project(s). Building and running Roslyn code cleanup..." -ForegroundColor Cyan

foreach ($proj in $projFiles) {
    Write-Host "Processing: $($proj.Name)..." -ForegroundColor Yellow
    
    # 1. Build first so generated GlobalUsings.g.cs and source generators exist in obj/
    dotnet build $proj.FullName --nologo -v quiet
    
    # 2. Explicitly target IDE0005 (remove unused/duplicate global usings) and format/sort
    dotnet format style $proj.FullName --diagnostics IDE0005 --severity info --no-restore
    dotnet format whitespace $proj.FullName --no-restore
}

Write-Host "Done! Usings cleaned and sorted successfully for all projects." -ForegroundColor Green
