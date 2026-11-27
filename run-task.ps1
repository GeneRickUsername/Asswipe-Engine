param(
    [string]$Goal = "",
    [int]$MaxAttempts = 15,
    [switch]$SkipInit
)

$goalFile = ".ai_goal.md"
$model = "ollama/qwen3.5-caveman:latest"
$cavemanRule = "CRITICAL RULE: Think strictly in ultra-short caveman fragments (3-5 words max per thought, no full sentences, max 150 tokens of thought before calling a tool). Example: 'Read file. Find struct. Edit line.' Act immediately with tool calls."

# Default to .ai_goal.md if -Goal is empty or omitted
if ([string]::IsNullOrWhiteSpace($Goal)) {
    if (Test-Path $goalFile) {
        $Goal = Get-Content -Path $goalFile -Raw
        Write-Host "Loaded goal from $goalFile" -ForegroundColor Cyan
    } else {
        Write-Error "No -Goal provided and $goalFile does not exist."
        exit 1
    }
} else {
    Set-Content -Path $goalFile -Value "# Target Goal`n$Goal"
}

# 1. Safety checkpoint in Git
git add -A
git commit -m "Checkpoint before automated task" --allow-empty

# 2. Prevent Windows from sleeping while plugged in
powercfg /change standby-timeout-ac 0

# 3. Locate OpenCode's CLI binary
$opencode = (Get-ChildItem "$env:LOCALAPPDATA\Programs", "$env:ProgramFiles" -Recurse -Filter "opencode-cli.exe" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
if (-not $opencode) {
    Write-Error "Could not find opencode-cli.exe"
    exit 1
}

# 4. Step 1: Initial implementation in a fresh session
if (-not $SkipInit) {
    Write-Host "`n=== Step 1: Implementing Goal in Fresh Session ===" -ForegroundColor Cyan
    $initPrompt = @"
Read $goalFile and inspect the relevant files in this repository.
Implement the requested changes cleanly using surgical edit patches (never rewrite entire large files).
Follow existing project conventions (such as ECS struct/value-type patterns, existing YAML prototypes, and preserving comments).
Do not stop until the changes are written to disk.

$cavemanRule
"@
    & $opencode run --model $model $initPrompt | Tee-Object -FilePath "task.log" -Append
}

# 5. Step 2: Fresh-session build + goal verification loop
for ($i = 1; $i -le $MaxAttempts; $i++) {
    Write-Host "`n=== Verification Pass ($i/$MaxAttempts) ===" -ForegroundColor Yellow
    
    $buildOutput = dotnet build --no-restore 2>&1 | Select-String -Pattern "error " | Out-String
    $changedFiles = git status --short | Out-String

    if ($LASTEXITCODE -eq 0 -and [string]::IsNullOrWhiteSpace($buildOutput) -and -not [string]::IsNullOrWhiteSpace($changedFiles)) {
        Write-Host "SUCCESS: Files were created/modified and build passed with 0 errors!" -ForegroundColor Green
        break
    }

    Write-Host "Build failed or no files modified yet. Launching fresh session..." -ForegroundColor Red
    $fixPrompt = @"
You are continuing work on the goal in $goalFile.

Currently modified/created files:
$changedFiles

dotnet build failed with these exact errors:
$buildOutput

Instructions:
1. Read $goalFile and ONLY the lines around the reported compiler errors.
2. Fix the compiler errors using surgical edit patches WITHOUT deleting or stubbing out the required functionality from $goalFile.
3. Exit immediately after applying the edits.

$cavemanRule
"@
    & $opencode run --model $model $fixPrompt | Tee-Object -FilePath "task.log" -Append
}

# 6. Restore normal 30-minute sleep timeout when done (keeps .ai_goal.md on disk)
powercfg /change standby-timeout-ac 30
