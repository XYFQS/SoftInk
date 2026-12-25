<div align="center">

<img src="src/SoftInk/Assets/icon.png" width="76" height="76" alt="SoftInk Logo" />

# SoftInk

**极简、优雅、100% 离线的 Windows 学术划词词典与本地整句翻译工具**

*Warm Editorial Minimalism · Sub-Millisecond Local Dictionary · Zero Network Calls*

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-1E1C19?style=flat-square)](https://github.com)
[![.NET](https://img.shields.io/badge/.NET-10%20WPF-B85C3A?style=flat-square)](https://dotnet.microsoft.com/)
[![Offline](https://img.shields.io/badge/Network-100%25%20Offline-527A5E?style=flat-square)](#设计理念与核心原则)
[![License](https://img.shields.io/badge/License-MIT-59534B?style=flat-square)](LICENSE)

简体中文 | [English](README_EN.md)

</div>

---

## 设计理念与核心原则

写论文与读文献时，联网词典偶发卡顿、来回粘贴 AI 费时打断心流、传统翻译软件又过于臃肿。**SoftInk** 为纯粹的本地阅读与科研写作而生，坚持三条不可动摇的原则：

1. **极简高级的阅读质感**：暖白书纸（`#FAF7F2`）与暖炭深色（`#191816`）双主题，衬线体标题（`Georgia` + 内置子集化开源思源宋体 `Noto Serif CJK SC`）配轻盈无衬线正文，克制的陶土棕点缀，全链路 `PerMonitorV2 + DirectWrite ClearType` 锐利渲染。
2. **极致的响应速度**：77 万词条本地 SQLite 词库毫秒级查词（常驻约 `1–3 ms`）；可选本地 GPU 加速整句翻译约 `0.15–0.4 s` 流式输出。
3. **100% 纯本地离线**：**不接入任何联网翻译 API，不接入云端大模型 Key，无遥测统计、无后台联网检查更新**。断网与实验室隔离内网下体验完全一致。

---

## 界面一览

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/light-dict.png" alt="浅色主题 · 本地词典与学术术语" width="100%" /><br />
      <sub><b>浅色主题</b> · 毫秒级本地查词、点击音标离线朗读、科研术语置顶</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/dark-sentence.png" alt="深色主题 · 本地 GPU 整句翻译" width="100%" /><br />
      <sub><b>深色主题</b> · 本地 GPU 整句翻译（0.27s）+ 科研术语自动注入</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/dark-dict.png" alt="深色主题 · 词形变化与学术释义" width="100%" /><br />
      <sub><b>深色主题</b> · 词形变化一键反查、暖炭纸面质感</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/light-settings.png" alt="单窗口内联偏好设置" width="100%" /><br />
      <sub><b>内联偏好设置</b> · 三态主题即时切换、自定义快捷键录制</sub>
    </td>
  </tr>
</table>

<details>
<summary>查看更多：欢迎页实拍截图</summary>
<p align="center">
  <img src="docs/screenshots/light-welcome.png" alt="SoftInk 欢迎页" width="440" />
</p>
</details>

---

## 下载指南：我应该下载哪个版本？

为了避免安装包动辄上 GB，SoftInk 采用 **「轻量化主程序 + 可选离线整句扩展包」** 的模块化发行方式。请按需对照下表选择，避免下错版本：

> ### 3 秒快速选择
> - **不确定自己电脑有没有装 `.NET 10`（绝大多数用户）**：👉 直接下载 **`Portable`（独立免安装版）**，解压后直接双击 `SoftInk.exe` 即可使用！
> - **确定电脑已安装 `.NET 10 Desktop Runtime`（开发者/省流量）**：👉 下载 **`FrameworkDependent`（依赖运行库极简版）**，功能与独立版 **100% 相同**，仅体积更小。
> - **除了查词，还需要离线整句/段落翻译**：👉 在上述**任一主程序**基础上，再按下方「[解锁离线整句翻译](#可选解锁本地离线整句翻译)」额外下载 24 MB 引擎扩展包 + 按需选择本地 `.gguf` 模型即可。

### 发行包详细对比

| 发行包文件名 | 类型 | 下载体积 (ZIP) | 解压后体积 | 是否需提前装 `.NET 10` | 内含内容与说明 |
| :--- | :---: | :---: | :---: | :---: | :--- |
| **`SoftInk-v1.0.0-win-x64-Portable.zip`** | **主程序<br/>（推荐）** | **124 MB** | 208 MB | **❌ 无需安装**<br/>开箱即用 | 单文件自包含 `SoftInk.exe`（内置 `.NET 10` + 开源思源宋体）+ 77 万离线词库 + 多领域术语表。**解压后仅 1 个可执行文件 + `Data/` 文件夹，清爽无杂乱 DLL。** |
| **`SoftInk-v1.0.0-win-x64-FrameworkDependent.zip`** | **主程序<br/>（极简版）** | **58 MB** | 138 MB | **✅ 需要预装**<br/>[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | 与 `Portable` 版功能完全一致，但不包含 `.NET 10` 运行库。如未安装运行库，双击时 Windows 会弹出官方下载引导。 |
| **`SoftInk-SentenceEngine-win-x64.zip`** | **可选扩展包<br/>（非独立程序）** | **24 MB** | 62 MB | — | 仅包含 `llama.cpp` Vulkan 本地推理引擎（MIT 协议）及 `Models/` 说明目录，**不能单独运行**，需解压合并至主程序目录并配合本地 `.gguf` 模型使用。 |

> **基本使用**：解压主程序后双击 `SoftInk.exe` 即可。默认划词快捷键为 `Alt + D`，呼出/隐藏窗口为 `Alt + G`，均可在右上角「⚙ 偏好设置」内自定义录制。

---

## 可选：解锁本地离线整句翻译

如果你平时仅查单词/词组/学术术语，**主程序本身就已 100% 完整可用**；若希望同时拥有 100% 离线的学术长句与段落翻译能力，只需两步：

1. **安装引擎扩展包**：从 GitHub Releases 下载 **`SoftInk-SentenceEngine-win-x64.zip`**（24 MB），直接解压到 `SoftInk.exe` 所在目录，使目录结构变为：
   ```text
   SoftInk/
   ├── SoftInk.exe
   ├── Data/
   ├── Runtime/llama/llama-server.exe   ← 来自扩展包
   └── Models/                          ← 模型放在这里
   ```
2. **下载本地 `.gguf` 翻译模型**（推荐腾讯混元翻译 **HY-MT1.5-1.8B**，中英学术质量极佳且原生支持术语注入）：
   - Hugging Face：[`tencent/HY-MT1.5-1.8B-GGUF`](https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF)
   - 国内镜像（免梯子）：[`hf-mirror.com/tencent/HY-MT1.5-1.8B-GGUF`](https://hf-mirror.com/tencent/HY-MT1.5-1.8B-GGUF)
   - 推荐下载 `HY-MT1.5-1.8B-Q4_K_M.gguf`（约 1.08 GB；显存/磁盘紧张也可选更轻量的 `Q3_K_M` / `Q2_K` 或任意其他本地 `.gguf` 模型）。
   - 将 `.gguf` 文件放入 `Models/` 目录（或在「⚙ 偏好设置 → 离线整句翻译 → 选择模型...」中直接指定路径），重启 SoftInk 即可启用。

> 支持 NVIDIA / AMD / Intel Vulkan 显卡自动硬件加速（RTX 显卡约 `0.15–0.4 s` 译完一句）；若电脑无独立显卡或驱动不兼容，SoftInk 会自动无感回退至纯 CPU 运行。

---

## 核心特性

### 1. 毫秒级离线双语词典
- **77 万本地词库**：基于 [skywind3000/ECDICT](https://github.com/skywind3000/ECDICT) 预构建 SQLite 索引，全量保留 77 万英译中词条、5.8 万词形还原映射，并将中译英 FTS5 索引聚焦于 22.8 万高质量核心词汇（既缩小体积又消除反查噪音）。
- **PDF 论文文本自动清洗**：自动拼接跨行连字符断词（`evapo-\ntranspiration` → `evapotranspiration`），修复 `fi / fl / ffi` 连字与多余换行。
- **点击音标离线朗读**：直接点击 `英` / `美` / `IPA` 音标即可调用 Windows 原生离线语音引擎（SAPI5）发音。

### 2. 可插拔多领域科研术语表（`glossaries/*.csv`）
- **开箱内置双词表**：通用学术写作词表（`general_academic.csv`）+ 生态/遥感/CMIP/机器学习示例词表（`ecology_rs_cmip_ml.csv`），共 286 条术语。
- **多词表热重载**：把任意学科的 UTF-8 `.csv` 放入 `%LocalAppData%\SoftInk\glossaries\`（设置中一键打开目录），无需重启立即生效。
- **查词置顶 + 句译自动注入**：查词时以暖色批注条优先展示学科释义；整句翻译时自动识别句中术语并注入本地模型提示词。

### 3. 为桌面细节打磨的交互体验
- **全局自由缩放**：支持窗口四边与四角原生 8 方向自由拖拽调整大小，自动记忆尺寸。
- **全自由零冲突快捷键录制**：在中文输入法下也能无障碍录制任意 `Ctrl / Alt / Shift / Win` 组合键、`F1–F24`、小键盘、**双击 `Ctrl / Alt / Shift`**、**双击 `Ctrl+C`**，甚至**鼠标中键/侧键**（单手划词），并实时检测键位占用与重复冲突。
- **完整剪贴板保护**：划词取词后自动恢复用户原有的**文本、截图图片与文件列表**。
- **全屏防打扰**：自动识别全屏 PPT 演示、视频播放与游戏窗口，自动静默鼠标划词。
- **单实例智能唤醒 & 零残留进程**：重复运行直接唤醒已有窗口；Win32 `JobObject` 保证退出时零残留后台进程。

---

## 自定义学科术语表

CSV 采用 7 列标准格式（UTF-8 编码，`#` 开头为注释行）：

```csv
term,aliases,domain,pos,phonetic,zh,en_note
evapotranspiration,ET|evapo-transpiration,生态系统,n.,ɪˌvæpəʊˌtrænspɪˈreɪʃən,蒸散发；蒸腾蒸发,Sum of soil/canopy evaporation and plant transpiration.
ablation,ablation study|ablation experiment,机器学习,n.,æbˈleɪʃən,消融；消融实验,Systematically removing model components to evaluate their contribution.
```

欢迎各学科研究者向 `data/glossaries/` 提交 PR，详见 [CONTRIBUTING.md](CONTRIBUTING.md)。

---

## 项目结构与开发者构建

整个源码仓库体积仅 **~0.7 MB**，源码、数据、脚本、测试与本地大体积资产严格分离：

```text
SoftInk/
├── .github/workflows/           # GitHub Actions 自动化 CI 与 Release 发布流
├── data/
│   └── glossaries/              # 开源维护的多学科术语表源文件 (*.csv)
├── docs/
│   └── screenshots/             # 实机原生 DPI 浅色/深色展示截图
├── scripts/
│   ├── build_db.py              # 从 ECDICT 构建优化版 SQLite 词库与 FTS5 索引
│   ├── subset_font.py           # 思源宋体字符子集化脚本 (23.7 MB -> 2.5 MB)
│   ├── generate_icon.py         # 应用图标生成脚本
│   ├── setup_assets.ps1         # 开发者一键准备本地词库/字体/(可选)模型
│   └── package_release.ps1      # 一键打包 Portable / FrameworkDependent / Engine 发行包
├── src/
│   └── SoftInk/                 # .NET 10 WPF 主程序纯源码目录
│       ├── Assets/              # 应用图标与子集化内嵌字体
│       ├── Models/              # 纯 C# 配置与查词数据模型
│       ├── Services/            # 词典引擎、多词表、PDF 清洗、SAPI5 朗读、llama.cpp 推理与全局划词
│       ├── Themes/              # 暖白/暖炭主题字典与排版样式
│       ├── ViewModels/          # MVVM 视图模型
│       └── Views/               # 主窗口、内联设置与快捷键录制器
├── tests/
│   └── SoftInk.Tests/           # xUnit 单元测试套件
├── local_assets/                # (已 Git 忽略) 本地开发资产缓存：词库、引擎与 GGUF 模型
├── SoftInk.sln
├── LICENSE
├── THIRD_PARTY_NOTICES.md
└── CONTRIBUTING.md
```

### 从源码一键构建

需要 Windows 10/11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 Python 3.10+（推荐 `pip install fonttools` 以自动子集化字体）：

```powershell
# 1. 下载 ECDICT 构建词库 + 下载并子集化思源宋体（存入 local_assets/）
.\scripts\setup_assets.ps1

# （可选）额外下载 llama.cpp 引擎与 HY-MT1.5-1.8B 本地模型用于开发调试
.\scripts\setup_assets.ps1 -IncludeSentenceModel

# 2. 编译并运行单元测试
dotnet test SoftInk.sln -c Release

# 3. 启动运行
dotnet run --project src\SoftInk\SoftInk.csproj -c Release

# 4. 打包全部 Release 压缩包（输出至 release/）
.\scripts\package_release.ps1 -Version "1.0.0"
```

---

## 开源许可与致谢

- **SoftInk 源代码与主程序发行包**基于 [MIT License](LICENSE) 开源。
- 完整第三方依赖与可选模型许可说明请参阅 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)：
  - [skywind3000/ECDICT](https://github.com/skywind3000/ECDICT) — MIT License
  - [notofonts/noto-cjk](https://github.com/notofonts/noto-cjk)（Noto Serif CJK SC）— SIL Open Font License 1.1
  - [ggml-org/llama.cpp](https://github.com/ggml-org/llama.cpp) — MIT License
  - [tencent/HY-MT1.5-1.8B-GGUF](https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF)（用户独立下载的可选本地模型）— Tencent Hunyuan Community License
