# QuickTranslate for Windows

QuickTranslate Windows 原生版（C# + WPF / .NET 8），与 [macOS 原版 QuickTranslate](https://github.com/d2025440304-ops/QuickTranslate) 保持 1:1 功能与交互对齐，围绕两大核心目标打造：

1. **全局热键唤起极快** — 常驻预热浮窗 + 两阶段无焦点瞬显（`SW_SHOWNOACTIVATE` → 后台取词 → 焦点晋升）
2. **翻译质量高** — Google / LDFY / MyMemory 三源错峰竞速（`250ms`）+ `60s` 熔断降级 + 单词词典渐进补全

---

## 核心特性

### 1:1 macOS 功能对等
- **11 语种离线语言检测**：Unicode 脚本直判（中/繁简/日/韩/俄）+ 6 语种拉丁 Trigram / 停用词轻量打分（`< 40KB` 零外部模型），支持 Identity Shortcut 零网络直出原文。
- **英文口语缩写展开**：覆盖 3 组双词短语 + 40 词口语映射，不破坏代码标识符与版本号。
- **三源错峰竞速与熔断**：`Google (gtx)` → `Ldfy`（DeepL / Google / 百度 / 有道 4 引擎）→ `MyMemory`（`480` 字分块 + `120ms` 节流），`200` 条 SHA-256 FIFO 内存缓存。
- **单词词典与语音朗读**：14 类词性中文化释义 + 音标卡片；优先 WinRT OneCore 本地语音，缺失语言包时可按设置回退内存音频流朗读（零临时文件）。
- **紧凑浮窗与完整键盘流**：上下 / 左右可拖拽分栏、双击复位、四角隐形缩放、IME 组词安全 `Esc` / `Enter`、智能 `Ctrl+C` 选区优先、`Ctrl+Shift+C` 复制译文、`Ctrl+L` 循环方向、`Ctrl+V` 粘贴即译、6 页设置窗口。

### Windows 原生安全与体验护栏
- **无低级键盘钩子**：全局热键（默认 `Ctrl+Alt+M`）严格使用隐藏 `HwndSource` + `RegisterHotKey` + `MOD_NOREPEAT`（冲突每 `5s` 重试），杜绝 `WH_KEYBOARD_LL` 杀软误报。
- **双阶段安全划词**：专用 MTA 线程 `IUIAutomation2`（`50ms` COM 超时）优先；仅在非高权限、非内置/自定义终端与远程桌面黑名单（`WindowsTerminal`、`cmd`、`powershell`、`pwsh`、`putty`、`mstsc` 等）时按需安全回退 `Ctrl+C`，备份/恢复剪贴板并注入 `Win+V` 屏蔽标记，绝不常驻剪贴板监听。
- **Win11 / Win10 原生渲染**：`AllowsTransparency="False"` + `WindowChrome`，Win11 启用原生 DWM Backdrop 与圆角，Win10 自动降级为干净纯色 + 1px 细边框；支持 `PerMonitorV2` 混合 DPI 防飞窗与 `IVirtualDesktopManager` 跨虚拟桌面跟随。
- **全屏防打扰 & 隐私保护**：`SHQueryUserNotificationState` 全屏游戏/演示静默；API Key 仅存 Windows Credential Manager（带正/负缓存），绝不落盘明文或写入日志。
- **双模存储 & 单实例控制**：安装版存 `%LOCALAPPDATA%\QuickTranslate\settings.json`，同目录存在 `.portable` 文件自动切换便携模式 `./data/settings.json`；支持 `--takeover` 与 `--quit` CLI 参数供安装器/卸载器平滑接管。

---

## 仓库结构

```text
QuickTranslate.sln
├── shared-fixtures/             # 与 macOS 共享的测试语料（26 条翻译用例、口语、词典、语言检测）
├── src/
│   ├── QuickTranslate.Core/     # net8.0 — 纯翻译引擎（零 UI / Win32 / WinRT 依赖）
│   ├── QuickTranslate.App.Core/ # net8.0 — 平台接口契约、策略护栏、分栏/DPI 数学、ViewModel、Coordinator
│   └── QuickTranslate.App/      # net8.0-windows10.0.19041.0 — WPF 视图、Win32/COM/WinRT 实现
├── tests/
│   ├── QuickTranslate.Core.Tests/
│   └── QuickTranslate.App.Tests/ # 含 App.Core 单测、Phase 4 静态红线审计与微基准
├── packaging/
│   ├── installer/QuickTranslate.iss  # Inno Setup 6 用户级双架构安装脚本（x64 / arm64）
│   └── portable/                     # .portable 标记文件与便携版说明
├── scripts/windows/
│   ├── package-release.ps1      # 本地一键构建、测试、发布与打包脚本
│   └── verify-phase4.ps1        # Windows 实机 Phase 4 验证辅助脚本
└── docs/                        # 工程设计、规格、实机验收与签名策略文档
```

---

## 构建与测试

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（所有项目均开启 `TreatWarningsAsErrors`）。

### Windows 本地构建与全量测试

```powershell
dotnet restore QuickTranslate.sln
dotnet build QuickTranslate.sln --configuration Release --no-restore
dotnet test QuickTranslate.sln --configuration Release --no-build --verbosity normal
```

### macOS / Linux 交叉编译与核心测试

`QuickTranslate.Core` 与 `QuickTranslate.App.Core` 零 Windows 依赖；启用 `EnableWindowsTargeting=true` 后可在 macOS 上编译整个解决方案并运行全量非 GUI 单测与静态审计：

```bash
dotnet restore QuickTranslate.sln
dotnet build QuickTranslate.sln --configuration Release --no-restore -p:EnableWindowsTargeting=true
dotnet test QuickTranslate.sln --configuration Release --no-build --verbosity normal
```

---

## 打包与分发（Windows）

在 Windows 上安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 与 [Inno Setup 6](https://jrsoftware.org/isinfo.php) 后，运行：

```powershell
.\scripts\windows\package-release.ps1
```

脚本将自动构建、测试并产出至 `artifacts/packages/`：
- **用户级安装器（免管理员权限，装入 `%LOCALAPPDATA%\Programs\QuickTranslate`）**：
  - `QuickTranslate-Setup-<version>-win-x64.exe`
  - `QuickTranslate-Setup-<version>-win-arm64.exe`
- **绿色便携版压缩包（内置 `.portable` 标记，配置保存在 `./data/settings.json`）**：
  - `QuickTranslate-portable-win-x64.zip`
  - `QuickTranslate-portable-win-arm64.zip`

GitHub Actions 工作流（[`.github/workflows/ci.yml`](.github/workflows/ci.yml)）在每次 `push` / `pull_request` 至 `main` 时自动在 `windows-latest` 执行构建、测试（上传 `.trx`）、便携版打包与双架构 Inno Setup 安装包编译并归档产物。

---

## 文档导航

- 详细规格、1:1 交互合同与 Phase 0–5 计划：[docs/PLAN_WINDOWS.md](docs/PLAN_WINDOWS.md)
- 架构设计与 10 项 WIN-ADR 决策：[docs/ARCHITECTURE_WINDOWS.md](docs/ARCHITECTURE_WINDOWS.md)
- Phase 4 实机 10 项验收清单与基线模板：[docs/PHASE4_VERIFICATION.md](docs/PHASE4_VERIFICATION.md)
- 代码签名、SmartScreen 与 Defender 误报申诉策略：[docs/SIGNING_STRATEGY.md](docs/SIGNING_STRATEGY.md)
