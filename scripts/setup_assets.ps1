<#
.SYNOPSIS
    Bootstraps reproducible binary assets for SoftInk into local_assets/ (gitignored):
      1. Downloads SIL OFL 1.1 Noto Serif CJK SC Medium and subsets it (~24 MB -> ~2.5 MB)
      2. Downloads skywind3000/ECDICT CSV and builds optimized local_dict.db
      3. Optional (-IncludeSentenceEngine): downloads MIT llama.cpp Vulkan win-x64 runtime (~24 MB)
      4. Optional (-IncludeSentenceModel): downloads both llama.cpp runtime and HY-MT1.5-1.8B GGUF (~1.08 GB)
.EXAMPLE
    .\scripts\setup_assets.ps1
    .\scripts\setup_assets.ps1 -IncludeSentenceEngine
    .\scripts\setup_assets.ps1 -IncludeSentenceModel
#>
param(
    [switch]$IncludeSentenceEngine,
    [switch]$IncludeSentenceModel,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

function Download-File {
    param([string]$Url, [string]$OutFile, [string]$Label)
    if ((Test-Path $OutFile) -and (-not $Force)) {
        Write-Host "[Skip] $Label already exists: $OutFile" -ForegroundColor DarkGray
        return
    }
    $dir = Split-Path -Parent $OutFile
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Write-Host "[Download] $Label ..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $Url -OutFile $OutFile -TimeoutSec 300 -UseBasicParsing
    $mb = [math]::Round((Get-Item $OutFile).Length / 1MB, 2)
    Write-Host "  -> Saved ($mb MB): $OutFile" -ForegroundColor Green
}

Write-Host "=== SoftInk Asset Bootstrap ===" -ForegroundColor Yellow

# 1. Download & subset SIL OFL 1.1 Noto Serif CJK SC Medium (~24 MB -> ~2.5 MB)
$rawFont = Join-Path $RepoRoot 'local_assets\raw\NotoSerifCJKsc-Medium.otf'
$subFont = Join-Path $RepoRoot 'src\SoftInk\Assets\Fonts\NotoSerifSC-Medium.otf'
if ((-not (Test-Path $subFont)) -or $Force) {
    Download-File `
        -Url 'https://raw.githubusercontent.com/notofonts/noto-cjk/main/Serif/OTF/SimplifiedChinese/NotoSerifCJKsc-Medium.otf' `
        -OutFile $rawFont `
        -Label 'Noto Serif CJK SC Medium (SIL OFL 1.1)'

    $hasFontTools = $false
    try {
        $chk = python -c "import importlib.util; print('1' if importlib.util.find_spec('fontTools') else '0')"
        $hasFontTools = ($chk.Trim() -eq '1')
    } catch { }

    if ($hasFontTools) {
        Write-Host "[Subset] Subsetting Noto Serif CJK SC via scripts\subset_font.py ..." -ForegroundColor Cyan
        python (Join-Path $RepoRoot 'scripts\subset_font.py') $rawFont $subFont
        if ($LASTEXITCODE -ne 0) { throw "subset_font.py failed" }
    } else {
        Write-Host "[Warn] Python 'fonttools' not installed; copying full 24 MB font (pip install fonttools to shrink to ~2.5 MB)." -ForegroundColor Yellow
        New-Item -ItemType Directory -Path (Split-Path -Parent $subFont) -Force | Out-Null
        Copy-Item $rawFont -Destination $subFont -Force
    }
} else {
    Write-Host "[Skip] Bundled serif font already exists: $subFont" -ForegroundColor DarkGray
}

# 2. Download skywind3000/ECDICT CSV & build local_assets\data\local_dict.db
$dbOut = Join-Path $RepoRoot 'local_assets\data\local_dict.db'
if ((-not (Test-Path $dbOut)) -or $Force) {
    $ecdictCsv = Join-Path $RepoRoot 'local_assets\raw\ecdict.csv'
    Download-File `
        -Url 'https://raw.githubusercontent.com/skywind3000/ECDICT/master/ecdict.csv' `
        -OutFile $ecdictCsv `
        -Label 'skywind3000/ECDICT ecdict.csv (~63 MB)'

    Write-Host "[Build] Building local_assets\data\local_dict.db via scripts\build_db.py ..." -ForegroundColor Cyan
    python (Join-Path $RepoRoot 'scripts\build_db.py') $ecdictCsv $dbOut
    if ($LASTEXITCODE -ne 0) { throw "build_db.py failed with exit code $LASTEXITCODE" }
} else {
    Write-Host "[Skip] local_dict.db already exists: $dbOut" -ForegroundColor DarkGray
}

# 3. Optional: Download MIT llama.cpp Vulkan Windows x64 runtime
if ($IncludeSentenceEngine -or $IncludeSentenceModel) {
    $llamaExe = Join-Path $RepoRoot 'local_assets\runtime\llama\llama-server.exe'
    if ((-not (Test-Path $llamaExe)) -or $Force) {
        Write-Host "[Query] Resolving latest complete llama.cpp Vulkan win-x64 release..." -ForegroundColor Cyan
        $headers = @{ 'User-Agent' = 'SoftInk-Setup' }
        if ($env:GITHUB_TOKEN) {
            $headers['Authorization'] = "Bearer $env:GITHUB_TOKEN"
        }

        $assetUrl = $null
        $assetName = $null
        try {
            # Query recent 10 releases so an in-progress llama.cpp CI release (without Windows zip yet) never breaks builds
            $rels = Invoke-RestMethod -Uri 'https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10' -Headers $headers -TimeoutSec 30
            foreach ($r in $rels) {
                $match = $r.assets | Where-Object { $_.name -match 'bin-win-vulkan-x64\.zip$' } | Select-Object -First 1
                if ($match) {
                    $assetUrl = $match.browser_download_url
                    $assetName = $match.name
                    break
                }
            }
        } catch {
            Write-Host "[Warn] GitHub API query failed ($($_.Exception.Message)); falling back to pinned release." -ForegroundColor Yellow
        }

        if (-not $assetUrl) {
            $assetName = 'llama-b13710-bin-win-vulkan-x64.zip'
            $assetUrl = "https://github.com/ggml-org/llama.cpp/releases/download/b13710/$assetName"
        }

        $zipPath = Join-Path $RepoRoot 'local_assets\raw\llama-win-vulkan-x64.zip'
        Download-File -Url $assetUrl -OutFile $zipPath -Label $assetName

        $llamaDir = Join-Path $RepoRoot 'local_assets\runtime\llama'
        if (Test-Path $llamaDir) { Remove-Item $llamaDir -Recurse -Force }
        New-Item -ItemType Directory -Path $llamaDir -Force | Out-Null
        Expand-Archive -Path $zipPath -DestinationPath $llamaDir -Force
        Remove-Item $zipPath -Force
        Write-Host "[OK] Extracted llama.cpp runtime -> $llamaDir" -ForegroundColor Green
    } else {
        Write-Host "[Skip] llama-server.exe already exists." -ForegroundColor DarkGray
    }
}

# 4. Optional: Download Tencent HY-MT1.5-1.8B GGUF model (~1.08 GB, local dev only)
if ($IncludeSentenceModel) {
    $modelOut = Join-Path $RepoRoot 'local_assets\models\HY-MT1.5-1.8B-Q4_K_M.gguf'
    Download-File `
        -Url 'https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF/resolve/main/HY-MT1.5-1.8B-Q4_K_M.gguf' `
        -OutFile $modelOut `
        -Label 'Tencent HY-MT1.5-1.8B-Q4_K_M.gguf (~1.08 GB)'
}

Write-Host "`nAll requested assets are ready. Run: dotnet build SoftInk.sln -c Release" -ForegroundColor Green
