<#
.SYNOPSIS
    Packages clean, decoupled SoftInk Windows x64 Release archives:
      1. SoftInk-v<Ver>-win-x64-Portable.zip          (Recommended: self-contained single-file exe + 770k DB + subsetted serif font, zero prerequisites)
      2. SoftInk-v<Ver>-win-x64-FrameworkDependent.zip (Minimal: requires .NET 10 Desktop Runtime installed on PC, smallest download)
      3. SoftInk-SentenceEngine-win-x64.zip            (Optional add-on: llama.cpp Vulkan runtime only; users download GGUF models separately)
.EXAMPLE
    .\scripts\package_release.ps1 -Version "1.0.0"
#>
param(
    [string]$Version = '1.0.0',
    [switch]$SkipEngineAddon
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

$ReleaseRoot = Join-Path $RepoRoot 'release'
$ProjectFile = Join-Path $RepoRoot 'src\SoftInk\SoftInk.csproj'
$LocalDb     = Join-Path $RepoRoot 'local_assets\data\local_dict.db'

if (-not (Test-Path $LocalDb)) {
    throw "Missing $LocalDb. Run .\scripts\setup_assets.ps1 first."
}

if (Test-Path $ReleaseRoot) { Remove-Item $ReleaseRoot -Recurse -Force }
New-Item -ItemType Directory -Path $ReleaseRoot -Force | Out-Null

function Publish-AppEdition {
    param(
        [string]$Suffix,
        [bool]$SelfContained
    )

    $stageDir = Join-Path $ReleaseRoot "SoftInk-v$Version-win-x64-$Suffix"
    $zipPath  = "$stageDir.zip"

    Write-Host "`n=== Publishing SoftInk v$Version ($Suffix | SelfContained=$SelfContained) ===" -ForegroundColor Cyan

    $pubArgs = @(
        'publish', $ProjectFile,
        '-c', 'Release',
        '-r', 'win-x64',
        "--self-contained=$($SelfContained.ToString().ToLowerInvariant())",
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        "-p:Version=$Version",
        '-o', $stageDir
    )
    if ($SelfContained) {
        $pubArgs += '-p:EnableCompressionInSingleFile=true'
    }

    & dotnet @pubArgs | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $Suffix" }

    # Clean stray debug symbols if any
    Get-ChildItem -Path $stageDir -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

    # Copy MIT LICENSE and third-party notices into release root
    Copy-Item (Join-Path $RepoRoot 'LICENSE') -Destination $stageDir -Force
    Copy-Item (Join-Path $RepoRoot 'THIRD_PARTY_NOTICES.md') -Destination $stageDir -Force

    Write-Host "Compressing -> $zipPath ..." -ForegroundColor Cyan
    Compress-Archive -Path "$stageDir\*" -DestinationPath $zipPath -CompressionLevel Optimal -Force

    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    $dirMb = [math]::Round(((Get-ChildItem $stageDir -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
    Write-Host "[OK] $(Split-Path -Leaf $zipPath) | ZIP: $zipMb MB | Extracted: $dirMb MB" -ForegroundColor Green
    return $zipPath
}

$artifacts = @()
$artifacts += Publish-AppEdition -Suffix 'Portable' -SelfContained $true
$artifacts += Publish-AppEdition -Suffix 'FrameworkDependent' -SelfContained $false

# Optional decoupled offline sentence engine add-on (llama.cpp Vulkan runtime, MIT; zero non-MIT weights)
$llamaSrc = Join-Path $RepoRoot 'local_assets\runtime\llama'
if ((-not $SkipEngineAddon) -and (Test-Path (Join-Path $llamaSrc 'llama-server.exe'))) {
    $addonDir = Join-Path $ReleaseRoot 'SoftInk-SentenceEngine-win-x64'
    $addonZip = "$addonDir.zip"

    Write-Host "`n=== Packaging Optional Offline Sentence Engine Add-on (llama.cpp Vulkan) ===" -ForegroundColor Cyan
    $dstLlama  = Join-Path $addonDir 'Runtime\llama'
    $dstModels = Join-Path $addonDir 'Models'
    New-Item -ItemType Directory -Path $dstLlama, $dstModels -Force | Out-Null

    Copy-Item "$llamaSrc\*" -Destination $dstLlama -Recurse -Force

    $modelHint = @"
SoftInk 离线整句翻译模型放置说明 / Local GGUF Model Instructions
==============================================================

1. 将此扩展包解压到 SoftInk.exe 所在目录（使 Runtime\llama\ 与 Models\ 位于 SoftInk.exe 同级）。
2. 从 Hugging Face 或国内镜像下载本地 GGUF 翻译模型并放入本 Models\ 文件夹中（或在 SoftInk 设置 -> 离线整句翻译 -> 选择模型...）：

   推荐默认模型（腾讯混元翻译 1.8B，学术质量极佳）：
   - Hugging Face: https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF
   - 国内镜像 (HF-Mirror): https://hf-mirror.com/tencent/HY-MT1.5-1.8B-GGUF
   - 推荐文件: HY-MT1.5-1.8B-Q4_K_M.gguf (~1.08 GB) 或更轻量的 Q3_K_M / Q2_K 量化版本。

3. 重启 SoftInk 即可启用 100% 离线 GPU/CPU 整句翻译（无独立显卡将自动回退 CPU 运行）。
"@
    Set-Content -Path (Join-Path $dstModels 'README_MODELS.txt') -Value $modelHint -Encoding UTF8

    Compress-Archive -Path "$addonDir\*" -DestinationPath $addonZip -CompressionLevel Optimal -Force
    $zipMb = [math]::Round((Get-Item $addonZip).Length / 1MB, 1)
    Write-Host "[OK] $(Split-Path -Leaf $addonZip) | ZIP: $zipMb MB" -ForegroundColor Green
    $artifacts += $addonZip
}

# Write SHA256SUMS.txt
$sumsPath = Join-Path $ReleaseRoot 'SHA256SUMS.txt'
$sumLines = foreach ($file in $artifacts) {
    $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $file)"
}
Set-Content -Path $sumsPath -Value $sumLines -Encoding ASCII

Write-Host "`n=== Release Packaging Summary ===" -ForegroundColor Green
Get-Content $sumsPath
