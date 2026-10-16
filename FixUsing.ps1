<#
.SYNOPSIS
    Recursively sorts, cleans, and standardizes 'using' statements in all C# files.
#>

$csFiles = Get-ChildItem -Path $PSScriptRoot -Filter "*.cs" -Recurse

foreach ($file in $csFiles) {
    $lines = Get-Content -Path $file.FullName
    
    $usingLines = [System.Collections.Generic.List[string]]::new()
    $bodyLines = [System.Collections.Generic.List[string]]::new()
    $collectingUsings = $true
    $topComments = [System.Collections.Generic.List[string]]::new()

    foreach ($line in $lines) {
        $trimmed = $line.Trim()

        if ($collectingUsings) {
            # Capture file-level header comments if any exist before usings
            if ($trimmed.StartsWith("//") -or $trimmed.StartsWith("/*") -or $trimmed.EndsWith("*/")) {
                $topComments.Add($line)
                continue
            }

            # Collect valid using statements
            if ($trimmed.StartsWith("using ") -and $trimmed.EndsWith(";")) {
                $usingLines.Add($trimmed)
                continue
            }

            # Skip empty lines while still looking for usings
            if ([string]::IsNullOrWhiteSpace($trimmed)) {
                continue
            }

            # Once we hit a namespace, class, or code declaration, stop collecting usings
            $collectingUsings = $false
        }

        if (-not $collectingUsings) {
            $bodyLines.Add($line)
        }
    }

    if ($usingLines.Count -eq 0) {
        continue
    }

    # Deduplicate and sort usings (System namespaces first, followed by others alphabetically)
    $uniqueUsings = $usingLines | Select-Object -Unique
    
    $systemUsings = $uniqueUsings | Where-Object { $_ -match "^using System" } | Sort-Object
    $otherUsings = $uniqueUsings | Where-Object { $_ -notmatch "^using System" } | Sort-Object

    $sortedUsings = [System.Collections.Generic.List[string]]::new()
    foreach ($u in $systemUsings) { $sortedUsings.Add($u) }
    
    if ($systemUsings.Count -gt 0 -and $otherUsings.Count -gt 0) {
        $sortedUsings.Add("") # Blank line separator between System and custom usings
    }
    
    foreach ($u in $otherUsings) { $sortedUsings.Add($u) }

    # Rebuild the final file content structure
    $newContent = [System.Collections.Generic.List[string]]::new()
    
    foreach ($c in $topComments) { $newContent.Add($c) }
    if ($topComments.Count -gt 0) { $newContent.Add("") }

    foreach ($u in $sortedUsings) { $newContent.Add($u) }
    
    $newContent.Add("") # Empty line separation before code body
    
    foreach ($b in $bodyLines) { $newContent.Add($b) }

    # Save back to file with UTF-8 encoding
    [System.IO.File]::WriteAllLines($file.FullName, $newContent)
    Write-Host "Cleaned usings: $($file.Name)" -ForegroundColor Green
}

Write-Host "Done! All C# files processed recursively." -ForegroundColor Cyan