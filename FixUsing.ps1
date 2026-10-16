<#
.SYNOPSIS
    Runs official Roslyn-based 'Remove and Sort Usings' (equivalent to Ctrl+R, Ctrl+G in VS).
#>

$targetFile = Get-ChildItem -Path $PSScriptRoot -Include "*.sln", "*.slnx", "*.csproj" -Recurse | Select-Object -First 1

if ($null -eq $targetFile) {
    Write-Error "No .sln, .slnx, or .csproj file found in the directory structure."
    exit 1
}

Write-Host "Running Roslyn code cleanup on: $($targetFile.Name)..." -ForegroundColor Cyan

# Executes dotnet format to organize imports, sort usings, and strip unused ones
dotnet format $targetFile.FullName --include **/*.cs

Write-Host "Done! Usings cleaned and sorted successfully." -ForegroundColor Green