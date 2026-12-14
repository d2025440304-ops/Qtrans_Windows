# QuickTranslate for Windows — 架构设计与决策文档

本文档基于现有 macOS 真实代码库（41 个 Swift 源码文件）及 [ARCHITECTURE.md](ARCHITECTURE.md)、[PRODUCT.md](PRODUCT.md)、[PERFORMANCE.md](PERFORMANCE.md) 编写，定义 QuickTranslate Windows 版的原生工程架构、底层约束与架构决策记录（WIN-ADR）。

详细的 UI/交互规格、Provider 协议合同、状态机与分阶段研发排期见 [PLAN_WINDOWS.md](PLAN_WINDOWS.md)。

---

## 1. 架构决策汇总（WIN-ADR）

| 编号 | 决策主题 | 最终结论 | 核心理由 |
|---|---|---|---|
| **WIN-ADR-001** | 技术栈 | **C# + WPF (.NET 8)** + Win32 P/Invoke / COM UIA | 悬浮窗控制、UIA、多屏 DPI 生态最成熟，常驻显隐毫秒级响应，无浏览器内核负担 |
| **WIN-ADR-002** | 跨端协同 | **Swift / C# 各自原生独立实现 + 共享规范与 JSON 测试语料** | 核心翻译逻辑体量小（~1k 行），避免引入 Rust FFI 带来的跨语言构建与异步桥接复杂度 |
| **WIN-ADR-003** | 系统版本与渲染 | **支持 Win10 (19041+) 与 Win11**；手写精简 XAML + `WindowChrome`（**禁止 `AllowsTransparency="True"`**） | 关闭分层透明才能启用 Win11 原生 DWM Mica/Acrylic、圆角与阴影；Win10 自动降级为干净纯色 + 1px 细边框；零重型第三方 UI 库 |
| **WIN-ADR-004** | 划词取词策略 | **单热键双阶段混合 + 安全护栏**：独立 MTA 线程 UIA 优先（≤60ms）；非终端/非禁区应用按需回退安全版 `Ctrl+C`（设置可切回纯 UIA） | 兼顾取词覆盖率与安全性：防止向终端发送 `SIGINT` 杀进程、防止破坏大剪贴板对象及污染 `Win+V` 历史 |
| **WIN-ADR-005** | 显窗与聚焦时序 | **两阶段瞬显**：热键 <15ms 先以 `SW_SHOWNOACTIVATE` 无焦点弹窗，原前台窗口保持焦点供取词；取词完毕或用户点击后立即激活聚焦输入框 | 同时保住 `Hotkey → Window Visible` 极速体验与原窗口取词可靠性；配合 `1.5s` 选区过期淘汰与“用户已手打不覆盖”护栏 |
| **WIN-ADR-006** | 默认全局热键 | **`Ctrl+Alt+M`**（`RegisterHotKey` + `MOD_NOREPEAT`，冲突每 `5s` 自动重试，设置可改），严禁 `WH_KEYBOARD_LL` | 贴近 macOS `⌃⌘M` 肌肉记忆、Windows 常见软件极少占用；规避低级键盘钩子触发杀软误报 |
| **WIN-ADR-007** | 定位、失焦与多桌面 | **当前活跃屏水平居中偏上**（Win32 `SetWindowPos` 物理像素定位）+ `PerMonitorV2` + `IVirtualDesktopManager` 跟随；**失焦不自动关闭**（对齐 macOS `hidesOnDeactivate = false`） | 规避 WPF 混合 DPI 飞窗与虚拟桌面强切；失焦保持浮窗方便边看译文边工作，按 `Esc` / `Ctrl+W` / 关窗按钮 / 热键切换关闭 |
| **WIN-ADR-008** | 权限与全屏边界 | **坚持普通用户权限（绝不提权）** + `SHQueryUserNotificationState` 全屏游戏/演示静默防打扰（设置可关） | 零 UAC 弹窗、安全自启；遇管理员窗口优雅降级为空白输入框；不打断全屏游戏与 PPT |
| **WIN-ADR-009** | 词典朗读（TTS） | **优先 WinRT OneCore 本地语音**（朗读译文 `resultText`），系统缺失目标语言包时自动回退在线音频流（可关闭） | 解决中文 Windows 默认缺少英文/外语语音包或旧版 SAPI 音色生硬的问题 |
| **WIN-ADR-010** | 分发与运行时 | **非 MSIX 用户级安装器**（Inno Setup / Velopack，装入 `%LOCALAPPDATA%`）+ **.NET 8 Self-contained** + 同步提供绿色便携版 Zip | 免管理员安装、零“缺少 .NET 运行时”劝退、标准注册表开机自启 |

---

## 2. 总体分层与依赖方向

严格延续 macOS 版的单向依赖约束，并用类型化的 `AppCoordinator` 替代散落通知：

```text
┌─────────────────────────────────────────────────────────────────────────┐
│                         QuickTranslate.App (WPF)                        │
│  Views (MainWindow / SettingsWindow / TrayIcon)                         │
│     ↓                                                                   │
│  ViewModels (MainViewModel / SettingsViewModel)   [UI STA Thread]       │
│     ↓                                                                   │
│  AppCoordinator (Hotkey → Capture → Window → Translate 状态机编排)       │
└─────────────────┬──────────────────────────────┬────────────────────────┘
                  ↓                              ↓
┌───────────────────────────────────┐  ┌──────────────────────────────────┐
│     QuickTranslate.Core (纯 C#)    │  │   System & Platform (Win32/COM)  │
│  - TranslationService             │  │  - GlobalHotkeyManager (+5s重试) │
│  - LanguageDetector (11语种离线)   │  │  - SelectionReader (MTA UIA+CB)  │
│  - SlangExpander (3短语+40词)      │  │  - WindowManager (DWM/DPI/VD)    │
│  - DictionaryService (gtx解析)     │  │  - ForegroundPolicy (黑名单/全屏) │
│  - RaceProvider (250ms错峰/60s熔断) │  │  - SpeechService (OneCore+在线)   │
│  - Providers (Google/Ldfy/MyMem)  │  │  - SecretStore (CredManager)     │
│  - TranslationCache (200条 FIFO)   │  │  - SettingsStore (安装/便携双模)  │
│  - ProxyAwareHttpClientPool       │  │  - SingleInstance & LaunchLogin  │
└───────────────────────────────────┘  └──────────────────────────────────┘
```

### 架构红线

1. **`QuickTranslate.Core` 零平台依赖**：不引用任何 WPF / Win32 / WinRT 程序集，在 macOS 或 Windows 上均可直接用 `dotnet test` 毫秒级跑完核心测试。
2. **严格单向依赖**：禁止 `Core → UI`、`Provider → ViewModel`、`System → ViewModel` 反向引用。
3. **非阻塞 UI 线程**：一切网络、JSON 解析、文件 IO、COM UIA 调用严禁在 WPF UI STA 线程阻塞执行。
4. **隐私红线**：原文、译文、剪贴板内容、API Key、Access Token 绝不写入任何日志或诊断转储；API Key 仅存 Windows Credential Manager。

---

## 3. 核心业务层架构（`QuickTranslate.Core`）

完全对齐 macOS 现有 41 个 Swift 文件中的真实行为（详见 [PLAN_WINDOWS.md](PLAN_WINDOWS.md) 第 2 节）：

- **11 种语言与方向解析**：支持 `zh-CN`、`zh-TW`、`en`、`ja`、`ko`、`fr`、`de`、`es`、`ru`、`it`、`pt`；默认目标语言为空（自动中英互译），支持自定义默认目标语言与多组“常用方案（`TranslationPreset`）”；当自动检测到源语言与默认目标语言一致时走 **Identity Shortcut**（直接显示原文，零网络开销）。
- **离线 11 语种语言检测（`LanguageDetector`）**：
  - macOS 使用 `NLLanguageRecognizer`；Windows 无同等离线轻量系统 API，因此采用两级纯 C# 零延迟检测：
    1. **Unicode 脚本区段判定**：日文假名（`ja`）、韩文谚文（`ko`）、西里尔字母（`ru`）、繁简特征字集（`zh-TW` vs `zh-CN`）；
    2. **拉丁语系轻量 Trigram / 停用词打分**：区分 `en` / `fr` / `de` / `es` / `it` / `pt`（内嵌小体积静态表，< 0.2ms），无法判定时回退 `en`（非 CJK）。
- **口语缩写展开（`SlangExpander`）**：仅当有效源语言为 `"en"` 时执行；单遍字母数字分词，1:1 复刻 macOS 3 条双词短语 + 40 条单词映射，不破坏代码标识符（如 `u2`、`guest`）。
- **三源错峰竞速与熔断（`RaceProvider`）**：
  - 默认链 `Google (gtx)` → `Ldfy`（4 引擎可选：DeepL / Google / 百度 / 有道）→ `MyMemory`（480 字符智能分块 + 120ms 节流 + 7 条配额错误过滤）。
  - 错峰间隔 `250ms`（0ms / 250ms / 500ms），60 秒单端点熔断冷却，全部冷却时全量放行；取消请求绝不计入失败。
- **单词词典与渐进增强（`DictionaryService`）**：
  - `isWordLike`（1–32 字符、无空白、含至少一个字母）触发 `Google gtx` 单请求携带 `dt=t&dt=bd&dt=rm`；
  - 若胜出端无词典（Ldfy / MyMemory / 缓存命中），主译文先上屏，后台异步补查 `gtx`（3s 超时、无重试、带代数校验防止过期覆盖）；
  - 说明：macOS 额外使用 `DCSCopyTextDefinition` 补强系统英汉音标与释义；Windows 无系统级等价内置词典，首版以 `gtx` 词典数据为主，预留可选本地词典接口供后续扩展。
- **内存缓存与 Key 负缓存（`TranslationCache` & `SecretStore`）**：
  - 内存 FIFO 缓存，默认容量 **200 条**，SHA-256 哈希键（`provider|source|target|sha256(normalizedText)`），仅缓存译文文本；
  - `SecretStore` 内存缓存含“已确认缺失”负缓存，避免每次竞速反复查 Credential Manager。
- **Windows 代理/VPN 韧性（`ProxyAwareHttpClientPool`）**：
  - 默认跟随系统代理（`HttpClient.DefaultProxy`），设置短连接池生命周期（`90s`），监听 `NetworkAddressChanged` 与系统代理注册表变化，切换 Clash / v2rayN / TUN 时平滑重建 `HttpClient` 并重置熔断冷却。

---

## 4. Windows 平台层架构（`QuickTranslate.App/Platform`）

### 4.1 全局热键（`GlobalHotkeyManager`）
- 使用隐藏 `HwndSource` 窗口 + Win32 `RegisterHotKey`（强制 `MOD_NOREPEAT`），绝不使用 `WH_KEYBOARD_LL`。
- 冲突时每 **`5s`** 自动重试（对齐 macOS `AppContext`），并在托盘菜单与快捷键设置页展示冲突横幅；录制新快捷键时先挂起旧热键，新热键注册成功再注销旧热键。

### 4.2 两阶段瞬显与窗口管理（`WindowManager` + `DwmBackdropHelper`）
- **窗口预热与复用**：启动即后台创建唯一 `MainWindow`，常驻隐藏复用；显窗时重置上次翻译内容与临时方向覆盖，保持记住的窗口尺寸与分栏比例。
- **失焦不关闭**：对齐 macOS `hidesOnDeactivate = false`，保持 `Topmost` 浮窗，便于边对照译文边在原应用操作；由 `Esc`（IME 安全）、`Ctrl+W`、关闭按钮或再次按全局热键关闭。
- **两阶段瞬显**：
  1. `WM_HOTKEY` 到达 → 检查全屏防护与当前显隐状态 → 记录 `targetHwnd` 与进程属性 → **<15ms** 用 `SetWindowPos(..., SWP_NOACTIVATE | SWP_SHOWWINDOW)` 在活跃屏居中偏上无焦点显窗；
  2. 后台取词结束（或用户点击窗口/按键）→ 晋升前台激活（`SetForegroundWindow` + 必要时成对 `AttachThreadInput` 兜底）并聚焦输入框；仅在用户尚未键入且取词年龄 ≤ `1.5s` 时填入选中文本并立即翻译。
- **Win11 / Win10 渲染分离**：强制 `AllowsTransparency="False"` + `WindowChrome`（`GlassFrameThickness="-1"`）；Win11 启用 `DWMWA_SYSTEMBACKDROP_TYPE`（Acrylic/Mica）+ 原生圆角 + 暗黑模式；Win10 自动降级为干净纯色背景 + 1px 主题细边框。
- **多屏混合 DPI & 虚拟桌面 & 托盘韧性**：
  - `app.manifest` 声明 `PerMonitorV2` + `asInvoker`；
  - 每次显窗通过 Win32 `MonitorFromPoint` + `GetMonitorInfo` 计算物理像素坐标并用 `SetWindowPos` 定位，防止 WPF 混合 DPI 飞窗；
  - 通过 `IVirtualDesktopManager` 检测跨虚拟桌面并确保窗口显示在当前桌面；
  - 监听 `RegisterWindowMessage("TaskbarCreated")`，`explorer.exe` 重启后自动重建系统托盘图标。

### 4.3 独立 MTA 划词取词与安全回退（`SelectionReader` + `ClipboardFallback` + `ForegroundPolicy`）
- **Stage 1（首选，不碰剪贴板）**：专用单通道 **MTA 工作线程**持有 `CUIAutomation8`，通过 `IUIAutomation2` 设置 COM 级 `ConnectionTimeout = 50ms` 与 `TransactionTimeout = 50ms`；读取 `GetFocusedElement()` 的 `TextPattern2`/`TextPattern` 选区（硬上限截断 5,000 字符）。
- **Stage 2（安全护栏回退）**：仅在“开启回退 + UIA 为空 + 非高权限进程 + 非黑名单进程”时执行：
  - **进程黑名单**：内置所有主流终端（`WindowsTerminal`, `OpenConsole`, `cmd`, `powershell`, `pwsh`, `mintty`, `wezterm-gui`, `alacritty`, `ConEmu64`, `Tabby`, `Hyper`, `putty`, `xshell`, `SecureCRT`）与远程桌面/虚拟机客户端（`mstsc`, `vmware-vmx`），严禁发 `Ctrl+C`；
  - **剪贴板安全快照**：`OpenClipboard` 退避重试（5ms × 6）；仅备份常规安全格式且单格式 ≤ 2MB；遇到延迟渲染（`hData == 0`）或大对象直接放弃本次回退；
  - **按键与防污染**：轮询等待 `Alt`/`M` 释放（≤120ms），需要合成释放时注入 `0xFF` 掩码防菜单栏误触；恢复剪贴板时附加 `CanIncludeInClipboardHistory = 0`、`CanUploadToCloudClipboard = 0`、`ExcludeClipboardContentFromMonitorProcessing` 防 `Win+V` 与第三方剪贴板工具记录；绝不常驻 `AddClipboardFormatListener`。

### 4.4 语音朗读、存储与单实例
- **TTS（`SpeechService`）**：朗读 `resultText`（对应 `lastTargetLanguage` 语音，再次点击立即重播）；优先 WinRT OneCore 本地语音，缺失目标语言包时按设置回退在线单词发音音频流（带内存短缓存）。
- **存储（`SettingsStore` / `SecretStore`）**：安装版配置存 `%LOCALAPPDATA%\QuickTranslate\settings.json`（原子写入），同目录存在 `.portable` 文件时切为便携模式 `./data/settings.json`；API Key 统一存 Windows Credential Manager。
- **单实例与自启（`SingleInstanceGuard` / `LaunchAtLoginService`）**：`Local\QuickTranslate_SingleInstance_{SID}` Mutex + Named Pipe（支持普通双击唤醒已有实例，以及 `--takeover` 参数供安装器平滑替换旧进程）；开机自启写 `HKCU\...\Run` 并自动校准移动后的路径。

---

## 5. 文档导航

- 完整 UI/交互/快捷键/设置项/Provider 合同与 Phase 0–5 实施总计划：[PLAN_WINDOWS.md](PLAN_WINDOWS.md)
- macOS 原版架构与决策参考：[ARCHITECTURE.md](ARCHITECTURE.md) · [DECISIONS.md](DECISIONS.md) · [PERFORMANCE.md](PERFORMANCE.md)
