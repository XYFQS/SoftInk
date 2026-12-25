# Contributing to SoftInk / 参与贡献

Thank you for your interest in **SoftInk**! SoftInk follows three non-negotiable core principles:

1. **Minimalist Editorial Aesthetic (极简高级的风格)** — Warm archival paper tones, crisp DirectWrite/ClearType typography, generous whitespace, zero UI clutter.
2. **Extreme Responsiveness (极致的响应速度)** — Sub-millisecond local dictionary lookups and fast local GPU/CPU sentence translation.
3. **100% Local Offline (彻底本地化)** — **No online translation APIs, no cloud LLM keys, no telemetry, and no background update checks.** PRs introducing online API calls will not be accepted.

---

## 1. Contributing a Domain Glossary Pack (推荐：贡献学科术语表)

Researchers in any discipline (Computer Science, Medicine/Biology, Economics, Physics, Earth Science, Law, etc.) can contribute a modular CSV glossary pack under `data/glossaries/`!

### File Naming
Place a UTF-8 (with or without BOM) CSV file in `data/glossaries/`, e.g.:
- `data/glossaries/computer_science_ai.csv`
- `data/glossaries/biomedicine.csv`
- `data/glossaries/economics_finance.csv`

### CSV Schema (7 Columns)
```csv
term,aliases,domain,pos,phonetic,zh,en_note
evapotranspiration,ET|evapo-transpiration,生态系统,n.,ɪˌvæpəʊˌtrænspɪˈreɪʃən,蒸散发；蒸腾蒸发,Sum of soil/canopy evaporation and plant transpiration.
ablation,ablation study|ablation experiment,机器学习,n.,æbˈleɪʃən,消融；消融实验,Systematically removing model components to evaluate their contribution.
```

- `term`: Primary English term or acronym (required)
- `aliases`: Pipe-separated (`|`) abbreviations, British/American spelling variants, or inflections (optional)
- `domain`: Short discipline label shown as a badge, e.g., `机器学习`, `生物医学`, `生态遥感` (required)
- `pos`: Part of speech, e.g., `n.`, `v.`, `adj.`, `abbr.` (optional)
- `phonetic`: IPA transcription without outer slashes (optional; falls back to ECDICT automatically)
- `zh`: Concise Chinese translations separated by `；` (required; first entry is also used for local sentence translation terminology injection)
- `en_note`: One-sentence English technical note (optional)
- Lines starting with `#` are treated as section comments.

---

## 2. Building & Testing Locally

### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Python 3.10+ (for building `local_dict.db` from ECDICT)

### Bootstrap Assets & Run
```powershell
# 1. Download ECDICT + build local_dict.db + download SIL OFL Noto Serif CJK SC font
.\scripts\setup_assets.ps1

# (Optional) Also download llama.cpp Vulkan runtime + HY-MT1.5-1.8B GGUF model (~1.1 GB)
.\scripts\setup_assets.ps1 -IncludeSentenceModel

# 2. Build & run unit tests
dotnet test SoftInk.sln -c Release

# 3. Run SoftInk
dotnet run --project src\SoftInk\SoftInk.csproj -c Release
```

### Pull Request Checklist
- Keep `dotnet build SoftInk.sln -c Release` and `dotnet test SoftInk.sln -c Release` at **0 warnings, 0 errors**.
- Preserve WPF text sharpness: never place `DropShadowEffect` on any container that holds text, and keep `TextFormattingMode="Ideal"` + `ClearType` + `PerMonitorV2`.
- Respect the strict offline boundary: never introduce external HTTP requests in application runtime code.
