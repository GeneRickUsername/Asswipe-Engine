# Automatically targets the folder where this script is located
$TargetDir = $PSScriptRoot

# Find all .cs files recursively in this folder, ignoring build/IDE folders
$csFiles = Get-ChildItem -Path $TargetDir -Filter "*.cs" -Recurse -File | Where-Object {
    $_.FullName -notmatch '\\(obj|bin|\.git|\.vs)\\'
}

$writtenFiles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

# Helper function to safely write files even if an IDE/LSP briefly locks them
function Write-FileWithRetry {
    param([string]$Path, [string]$Value)
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            Set-Content -Path $Path -Value $Value -Encoding UTF8 -ErrorAction Stop
            return
        }
        catch [System.IO.IOException] {
            if ($attempt -eq 5) { throw }
            Start-Sleep -Milliseconds 150
        }
    }
}

foreach ($file in $csFiles) {
    $content = Get-Content -Path $file.FullName -Raw
    $lines = $content -split "`r?`n"

    # 1. Extract top-level using directives and namespace from the current file
    $usings = @()
    $namespace = ""
    $isFileScopedNamespace = $false
    $baseBraceDepth = 0

    foreach ($line in $lines) {
        if ($line -match '^\s*(global\s+)?using\s+[^;]+;') {
            $usings += $line.Trim()
        }
        elseif ($line -match '^\s*namespace\s+([\w\.]+)\s*;') {
            $namespace = $Matches[1]
            $isFileScopedNamespace = $true
            $baseBraceDepth = 0
        }
        elseif ($line -match '^\s*namespace\s+([\w\.]+)') {
            $namespace = $Matches[1]
            $isFileScopedNamespace = $false
            $baseBraceDepth = 1
        }
    }

    $header = ($usings -join "`r`n")
    if ($header) { $header += "`r`n`r`n" }

    # 2. Scan for top-level public types (ignores nested types)
    $i = 0
    $currentDepth = 0
    $newLines = [System.Collections.Generic.List[string]]::new()
    $extractedCount = 0
    $currentFolder = $file.DirectoryName

    while ($i -lt $lines.Count) {
        $line = $lines[$i]

        # Only extract if we are at top-level namespace depth
        if ($currentDepth -eq $baseBraceDepth -and $line -match '^\s*public\s+(?:(?:abstract|sealed|static|readonly|ref|partial|record)\s+)*(?:struct|class|record|interface|enum)\s+(\w+)') {
            $typeName = $Matches[1]
            $outFile = Join-Path $currentFolder "$typeName.cs"

            # FIX: Keep type in place if it matches ClassName.cs OR ClassName.<Anything>.cs (partial convention)
            $isPrimaryFile = ($outFile -eq $file.FullName)
            $isPartialConventionFile = $file.Name.StartsWith("$typeName.", [System.StringComparison]::OrdinalIgnoreCase)

            if ($isPrimaryFile -or $isPartialConventionFile) {
                $newLines.Add($line)
                $currentDepth += ([regex]::Matches($line, '\{')).Count - ([regex]::Matches($line, '\}')).Count
                $i++
                continue
            }

            $startIndex = $i

            # Walk backwards to grab XML comments (///), multi-line comments (/* ... */), and attributes ([...])
            while ($startIndex -gt 0) {
                $prevLine = $lines[$startIndex - 1].Trim()
                if ($prevLine -match '^(\[.*\]|///.*|/\*.*|\*.*|\*/)$') {
                    $startIndex--
                    if ($newLines.Count -gt 0) {
                        $newLines.RemoveAt($newLines.Count - 1)
                    }
                }
                elseif ($prevLine -eq "" -and $startIndex -ge 2 -and $lines[$startIndex - 2].Trim() -match '^(\[.*\]|///.*)$') {
                    $startIndex--
                    if ($newLines.Count -gt 0) {
                        $newLines.RemoveAt($newLines.Count - 1)
                    }
                }
                else {
                    break
                }
            }

            # Find the end of the type declaration
            $braceCount = 0
            $foundOpenBrace = $false
            $endIndex = $i

            while ($endIndex -lt $lines.Count) {
                $curr = $lines[$endIndex]

                # Handle single-line primary constructor types like: public record Foo(int X);
                if (-not $foundOpenBrace -and $curr -match ';') {
                    break
                }

                $openBraces = ([regex]::Matches($curr, '\{')).Count
                $closeBraces = ([regex]::Matches($curr, '\}')).Count

                if ($openBraces -gt 0) { $foundOpenBrace = $true }
                $braceCount += ($openBraces - $closeBraces)

                if ($foundOpenBrace -and $braceCount -le 0) {
                    break
                }
                $endIndex++
            }

            # Normalize indentation for the extracted block
            $typeLines = $lines[$startIndex..$endIndex]
            $minIndent = ($typeLines | Where-Object { $_.Trim() -ne "" } | ForEach-Object {
                if ($_ -match '^(\s*)') { $Matches[1].Length } else { 0 }
            } | Measure-Object -Minimum).Minimum

            $normalizedType = ($typeLines | ForEach-Object {
                if ($_.Length -ge $minIndent) { $_.Substring($minIndent) } else { $_ }
            }) -join "`r`n"

            # Rebuild file with original usings and namespace
            $fileBody = $header
            if ($namespace) {
                if ($isFileScopedNamespace) {
                    $fileBody += "namespace $namespace;`r`n`r`n$normalizedType`r`n"
                }
                else {
                    $indentedBody = ($normalizedType -split "`r?`n" | ForEach-Object { if ($_) { "    $_" } else { "" } }) -join "`r`n"
                    $fileBody += "namespace $namespace`r`n{`r`n$indentedBody`r`n}`r`n"
                }
            }
            else {
                $fileBody += "$normalizedType`r`n"
            }

            Write-FileWithRetry -Path $outFile -Value $fileBody
            [void]$writtenFiles.Add($outFile)
            Write-Host "Extracted: $typeName -> $outFile" -ForegroundColor Green

            $extractedCount++
            $i = $endIndex + 1
            continue
        }

        $newLines.Add($line)
        $currentDepth += ([regex]::Matches($line, '\{')).Count - ([regex]::Matches($line, '\}')).Count
        $i++
    }

    # 3. Clean up or delete the original file if types were moved out
    if ($extractedCount -gt 0) {
        $remainingText = ($newLines -join "`r`n") -replace "(`r?`n){3,}", "`r`n`r`n"
        
        $strippedCode = $remainingText -replace '(?m)^\s*(global\s+)?using\s+[^;]+;\s*$', '' `
                                       -replace '(?m)^\s*namespace\s+[\w\.]+\s*;?\s*$', '' `
                                       -replace '[\{\}\s]', ''

        if ([string]::IsNullOrWhiteSpace($strippedCode) -and -not $writtenFiles.Contains($file.FullName)) {
            Remove-Item -Path $file.FullName
            Write-Host "Removed empty container file: $($file.FullName)" -ForegroundColor Yellow
        }
        else {
            Write-FileWithRetry -Path $file.FullName -Value $remainingText
            Write-Host "Updated original file: $($file.FullName)"
        }
    }
}

Write-Host "`nAll done!" -ForegroundColor Cyan
