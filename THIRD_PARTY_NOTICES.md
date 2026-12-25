# Third-Party Notices & Licenses

SoftInk's source code is licensed under the **MIT License** (see [`LICENSE`](LICENSE)).
SoftInk builds upon and integrates the following open-source libraries, datasets, fonts, and optional local models. All components run **100% locally** with zero telemetry or network API calls.

---

## 1. Bundled Libraries & Runtime Components

### CommunityToolkit.Mvvm
- **Project**: https://github.com/CommunityToolkit/dotnet
- **License**: MIT License
- **Copyright**: .NET Foundation and Contributors

### Microsoft.Data.Sqlite & System.Speech
- **Project**: https://github.com/dotnet/efcore / https://github.com/dotnet/runtime
- **License**: MIT License
- **Copyright**: .NET Foundation and Contributors

### SQLite & SQLitePCLRaw
- **SQLite**: https://www.sqlite.org/copyright.html — Public Domain
- **SQLitePCLRaw**: https://github.com/ericsink/SQLitePCL.raw — Apache License 2.0

---

## 2. Offline Dictionary Data & Bundled Typography

### ECDICT (English-Chinese Dictionary Database)
- **Project**: https://github.com/skywind3000/ECDICT
- **License**: MIT License
- **Usage**: Used to generate `local_dict.db` (~770,000 entries, morphological lemma map, and CJK bigram FTS5 index) via `scripts/build_db.py`.

### Noto Serif CJK SC (Medium)
- **Project**: https://github.com/notofonts/noto-cjk
- **License**: SIL Open Font License 1.1 (OFL-1.1) — https://scripts.sil.org/OFL
- **Usage**: Subsetted via `scripts/subset_font.py` (retaining GB2312 + academic/UI codepoints) and embedded as an application resource in release builds to provide consistent warm editorial Chinese serif typography across all Windows machines without manual font installation.

---

## 3. Optional Offline Sentence Translation Add-on & Models

The main **Portable** and **FrameworkDependent** releases of SoftInk ship strictly under **MIT + SIL OFL 1.1** as a pure offline dictionary without AI weights. Users who also want offline neural sentence translation can optionally download:

### llama.cpp (Vulkan Windows x64 Runtime — Optional Engine Add-on)
- **Project**: https://github.com/ggml-org/llama.cpp
- **License**: MIT License
- **Usage**: Packaged separately as `SoftInk-SentenceEngine-win-x64.zip` (runs `llama-server.exe` bound strictly to `127.0.0.1` loopback with GPU Vulkan acceleration and automatic CPU fallback).

### Tencent HY-MT1.5-1.8B (GGUF — Downloaded Independently by User)
- **Project**: https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF
- **License**: **Tencent Hunyuan Community License** (NOT MIT)
- **Important Notice**: Model weights (`.gguf`) are **never** bundled in SoftInk's Git repository or GitHub Releases. Users download weights directly from Hugging Face / mirrors under Tencent's license terms, or choose any other compatible local GGUF model in Settings.
