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

Write-Host "Found $($projFiles.Count) project(s). Running Roslyn code cleanup..." -ForegroundColor Cyan

foreach ($proj in $projFiles) {
    Write-Host "Cleaning usings for: $($proj.Name)..." -ForegroundColor Yellow
    
    # Executes dotnet format on the specific project file to organize imports and sort/strip usings
    dotnet format $proj.FullName
}

Write-Host "Done! Usings cleaned and sorted successfully for all projects." -ForegroundColor Green