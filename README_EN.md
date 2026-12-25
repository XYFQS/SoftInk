<div align="center">

<img src="src/SoftInk/Assets/icon.png" width="76" height="76" alt="SoftInk Logo" />

# SoftInk

**A Minimalist, Editorial, 100% Offline Academic Dictionary & Local Neural Translator for Windows**

*Warm Archival Typography · Sub-Millisecond Lookups · Zero Network Calls*

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-1E1C19?style=flat-square)](https://github.com)
[![.NET](https://img.shields.io/badge/.NET-10%20WPF-B85C3A?style=flat-square)](https://dotnet.microsoft.com/)
[![Offline](https://img.shields.io/badge/Network-100%25%20Offline-527A5E?style=flat-square)](#core-principles)
[![License](https://img.shields.io/badge/License-MIT-59534B?style=flat-square)](LICENSE)

[简体中文](README.md) | English

</div>

---

## Core Principles

**SoftInk** is built for distraction-free reading of academic papers and technical literature on Windows:

1. **Minimalist Editorial Aesthetic** — Warm alabaster (`#FAF7F2`) and warm espresso (`#191816`) surfaces paired with a single muted terracotta accent (`#B85C3A` / `#D67E5C`), serif headings (`Georgia` + bundled subsetted SIL OFL `Noto Serif CJK SC`), airy sans-serif body text, and crisp `PerMonitorV2 + DirectWrite ClearType` rendering.
2. **Extreme Responsiveness** — Local 770k-entry SQLite dictionary delivers ~1–3 ms lookups; optional local Vulkan GPU neural translation streams sentences in ~0.15–0.4 s.
3. **100% Local Offline** — **Zero online translation APIs, zero cloud LLM keys, zero telemetry, and zero background network checks.**

---

## Showcase

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/light-dict.png" alt="Light Theme Dictionary" width="100%" /><br />
      <sub><b>Light Theme</b> · Instant local lookup, clickable offline pronunciation, academic glossary callout</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/dark-sentence.png" alt="Dark Theme GPU Sentence Translation" width="100%" /><br />
      <sub><b>Dark Theme</b> · Local GPU sentence translation (0.27s) with automatic glossary terminology injection</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/dark-dict.png" alt="Dark Theme Inflections" width="100%" /><br />
      <sub><b>Dark Theme</b> · Clickable inflections, warm espresso surface</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/light-settings.png" alt="Inline Editorial Settings" width="100%" /><br />
      <sub><b>Inline Settings</b> · Instant System/Light/Dark switching & custom hotkey recorder</sub>
    </td>
  </tr>
</table>

---

## Download Guide: Which File Should I Download?

To keep downloads lean and licensing spotless, SoftInk decouples the **main lightweight app** from the **optional offline neural translation add-on**. Pick the right file below:

> ### Quick 3-Second Pick
> - **Not sure if `.NET 10` is installed (most Windows users)**: 👉 Download **`Portable`** — zero prerequisites, extract and double-click `SoftInk.exe`!
> - **Already have `.NET 10 Desktop Runtime` installed**: 👉 Download **`FrameworkDependent`** — identical features, half the download size.
> - **Also want offline sentence/paragraph translation**: 👉 In addition to either main app above, follow [Optional: Enable Offline Sentence Translation](#optional-enable-offline-sentence-translation) below.

### Package Comparison

| Release File | Role | ZIP Size | Extracted | Requires `.NET 10`? | What's Inside |
| :--- | :---: | :---: | :---: | :---: | :--- |
| **`SoftInk-v1.0.0-win-x64-Portable.zip`** | **Main App<br/>(Recommended)** | **124 MB** | 208 MB | **No**<br/>Zero setup | Single-file self-contained `SoftInk.exe` (`.NET 10` + subsetted `Noto Serif CJK SC` embedded) + 770k offline SQLite DB + modular glossaries. Clean folder with no scattered DLLs. |
| **`SoftInk-v1.0.0-win-x64-FrameworkDependent.zip`** | **Main App<br/>(Minimal)** | **58 MB** | 138 MB | **Yes**<br/>[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | 100% identical features without the bundled `.NET 10` runtime. Windows prompts with the official runtime link if missing. |
| **`SoftInk-SentenceEngine-win-x64.zip`** | **Optional Add-on<br/>(Not standalone)** | **24 MB** | 62 MB | — | `llama.cpp` Vulkan inference engine (`MIT`) + `Models/` guide. Extract into SoftInk's folder and pair with a local `.gguf` model to unlock offline sentence translation. |

Default shortcuts: `Alt + D` (lookup selection) and `Alt + G` (show/hide window). Both are customizable in Settings.

---

## Optional: Enable Offline Sentence Translation

1. Download **`SoftInk-SentenceEngine-win-x64.zip`** (24 MB) from Releases and extract it directly into your `SoftInk.exe` folder so `Runtime/llama/llama-server.exe` and `Models/` sit beside `SoftInk.exe`.
2. Download any compatible local `.gguf` translation model and place it in `Models/` (or pick it in **Settings → Offline Sentence Translation → Browse Model**):
   - Recommended: [`tencent/HY-MT1.5-1.8B-GGUF`](https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF) (`HY-MT1.5-1.8B-Q4_K_M.gguf` ~1.08 GB, or lighter `Q3_K_M` / `Q2_K` quantizations).
3. Restart SoftInk. Vulkan GPU acceleration works automatically (with seamless fallback to CPU when no compatible GPU is present).

---

## Highlights

- **770k Local Bilingual Dictionary (EN ↔ ZH)** — Built from [ECDICT](https://github.com/skywind3000/ECDICT) with 58k morphological lemmas and a denoised 228k high-value CJK bigram FTS5 index for C2E reverse lookup.
- **PDF Paper Text Cleaning** — Rejoins cross-line hyphenated breaks (`evapo-\ntranspiration` → `evapotranspiration`) and normalizes `fi` / `fl` / `ffi` ligatures.
- **Offline Pronunciation** — Click any phonetic pill (`UK` / `US` / `IPA`) to hear native offline Windows SAPI5 pronunciation.
- **Modular Multi-Glossary System (`glossaries/*.csv`)** — Ships with `general_academic.csv` and `ecology_rs_cmip_ml.csv` (286 terms). Drop any discipline `.csv` into `%LocalAppData%\SoftInk\glossaries\` for instant hot-reload in both dictionary lookups and sentence terminology injection.
- **Zero-Conflict Flexible Hotkeys (IME-Safe)** — Record arbitrary `Ctrl / Alt / Shift / Win` combos, `F1–F24`, NumPad, **double-tap `Ctrl / Alt / Shift`**, **double-tap `Ctrl+C`**, or **mouse middle/side buttons (`Mouse4` / `Mouse5`)**, with real-time conflict & duplicate detection.
- **Thoughtful Desktop Craftsmanship** — Native 8-direction resizing, full clipboard preservation (Text + Bitmap Images + FileDropList), fullscreen guard for auto-mouse selection, single-instance named-pipe window wakeup, and Win32 `JobObject` cleanup.

---

## Repository Structure & Build From Source

```text
SoftInk/
├── .github/workflows/           # GitHub Actions CI & Release workflows
├── data/glossaries/             # Open-source modular CSV glossaries (single source of truth)
├── docs/screenshots/            # Native-DPI Light & Dark showcase screenshots
├── scripts/                     # build_db.py, subset_font.py, setup_assets.ps1, package_release.ps1
├── src/SoftInk/                 # Pure .NET 10 WPF source code (Assets, Models, Services, Themes, ViewModels, Views)
├── tests/SoftInk.Tests/         # xUnit test suite
├── local_assets/                # (Gitignored) Local dev binary cache: DB, llama runtime, GGUF models
└── SoftInk.sln
```

### Prerequisites
- Windows 10 / 11 (x64), [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), Python 3.10+ (`pip install fonttools` recommended for font subsetting)

```powershell
# 1. Bootstrap local SQLite dictionary & subsetted SIL OFL Noto Serif CJK SC font
.\scripts\setup_assets.ps1

# (Optional) Also download llama.cpp Vulkan runtime + HY-MT1.5-1.8B GGUF for local dev
.\scripts\setup_assets.ps1 -IncludeSentenceModel

# 2. Build & run unit tests
dotnet test SoftInk.sln -c Release

# 3. Run SoftInk
dotnet run --project src\SoftInk\SoftInk.csproj -c Release

# 4. Package Portable, FrameworkDependent & SentenceEngine Release archives
.\scripts\package_release.ps1 -Version "1.0.0"
```

---

## Contributing & Licenses

- Contributions — especially discipline-specific CSV glossary packs under `data/glossaries/` — are warmly welcome! See [CONTRIBUTING.md](CONTRIBUTING.md).
- SoftInk source code & main Releases are licensed under the **[MIT License](LICENSE)**.
- See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party attribution and optional model license details.
