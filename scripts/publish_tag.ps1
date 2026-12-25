<#
.SYNOPSIS
    One-command release trigger: bumps <Version> in SoftInk.csproj, runs unit tests,
    commits changes, pushes main, creates & pushes tag v<Version> so GitHub Actions
    automatically builds and publishes all 3 Release ZIPs + SHA256SUMS.txt!
.EXAMPLE
    .\scripts\publish_tag.ps1 -Version "1.0.1" -Message "feat: flexible zero-conflict hotkey system"
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [string]$Message = ""
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

$cleanVer = $Version.TrimStart('v')
if ($cleanVer -notmatch '^\d+\.\d+\.\d+$') {
    throw "Invalid semantic version '$Version'. Expected format like 1.0.1"
}
$tag = "v$cleanVer"

# 1. Update <Version> in src/SoftInk/SoftInk.csproj
$csprojPath = Join-Path $RepoRoot 'src\SoftInk\SoftInk.csproj'
$csproj = Get-Content $csprojPath -Raw -Encoding UTF8
$updated = [regex]::Replace($csproj, '<Version>[^<]+</Version>', "<Version>$cleanVer</Version>")
if ($updated -ne $csproj) {
    Set-Content -Path $csprojPath -Value $updated -Encoding UTF8 -NoNewline
    Write-Host "[OK] Updated SoftInk.csproj <Version> -> $cleanVer" -ForegroundColor Green
}

# 2. Verify tests pass locally before pushing
Write-Host "[Test] Running dotnet test SoftInk.sln -c Release ..." -ForegroundColor Cyan
dotnet test SoftInk.sln -c Release
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed. Aborting release." }

# 3. Commit any pending changes & push main
$status = git status --porcelain
if ($status) {
    $commitMsg = if ([string]::IsNullOrWhiteSpace($Message)) { "release: $tag" } else { $Message }
    git add .
    git commit -m $commitMsg
    if ($LASTEXITCODE -ne 0) { throw "git commit failed." }
}

Write-Host "[Push] Pushing main branch..." -ForegroundColor Cyan
git push origin main
if ($LASTEXITCODE -ne 0) { throw "git push origin main failed." }

# 4. Create & push tag -> triggers GitHub Actions full automated release!
$existingTag = git tag -l $tag
if ($existingTag) {
    throw "Tag $tag already exists locally. Choose a newer version number (e.g. 1.0.2)."
}

Write-Host "[Tag] Creating and pushing $tag -> GitHub Actions will auto-build & publish Release!" -ForegroundColor Green
git tag $tag
git push origin $tag
if ($LASTEXITCODE -ne 0) { throw "git push origin $tag failed." }

Write-Host "`nDone! Watch your automated Release build live in the GitHub Actions tab." -ForegroundColor Yellow
