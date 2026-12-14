# QuickTranslate for Windows — 详细规格与实施总计划

本文档是 QuickTranslate Windows 版的完整工程蓝图：先将 **UI 交互、设置项、核心翻译合同、Windows 平台状态机** 的所有细节定死，再给出 **Phase 0 – Phase 5 的大框架实施计划、验收门禁与跨系统协作方式**。

架构原则与 10 项 WIN-ADR 决策见 [ARCHITECTURE_WINDOWS.md](ARCHITECTURE_WINDOWS.md)。

---

## 第一部分：产品与交互详细规格（对照 macOS 1:1 细化）

### 1.1 主翻译浮窗几何与行为

| 属性 | 规格值（对齐 macOS） | Windows 实现要点 |
|---|---|---|
| 默认尺寸 | `468 × 368` DIP | 首次启动默认值；Resize 后持久化至 `settings.json` |
| 最小 / 最大尺寸 | 最小 `440 × 360`，最大 `1400 × 1200` | `WM_GETMINMAXINFO` 按当前显示器 DPI 换算物理像素硬限位 |
| 左右布局自动扩宽 | 切到 `horizontal` 且宽度 `< 600` 时自动扩至 **`680`** | 保持水平中心点不变，钳制在当前显示器工作区内 |
| 弹出位置 | 鼠标所在显示器水平居中、垂直居中偏上 `12` DIP | 使用 Win32 `MonitorFromPoint` + `GetMonitorInfo` + `SetWindowPos`（物理像素），防混合 DPI 漂移 |
| 四角缩放 | 四角 `16 × 16` 隐形拖拽热区（锚定对角） | `WindowChrome.ResizeBorderThickness` 或自定义 `WM_NCHITTEST`（`HTTOPLEFT`/`HTTOPRIGHT`/`HTBOTTOMLEFT`/`HTBOTTOMRIGHT`），避免嵌套消息循环 |
| 窗口拖动 | 顶栏空白区域拖拽移动 | `WindowChrome` 标题区或 `DragMove()`，不拦截顶栏按钮点击 |
| 失焦行为 | **失焦不自动关闭**（对齐 `hidesOnDeactivate = false`） | `Topmost = true`，`ShowInTaskbar = false`；仅通过 `Esc`、`Ctrl+W`、关闭按钮、或再次按全局热键隐藏 |
| 每次 `show()` 重置 | 清空上次原文/译文/错误/词典/已复制状态，恢复默认目标语言 | 保留持久化的窗口宽高与分栏比例；重新聚焦原文输入框 |

### 1.2 面板布局与分栏数学

1. **顶栏（HeaderBar）**：水平内边距 `18`，顶 `14`、底 `10`，间距 `10`。
   - **左侧 — 方向切换下拉胶囊**（Padding `10h × 5v`，字体 `12pt Medium` + 上下箭头）：
     1. `自动检测（中英互译）` 或 `自动检测 → <默认语言>`
     2. `默认：<默认语言>`（仅当已配置默认目标语言时显示）
     3. 分隔线 + 用户配置的全部常用方案（`translationPresets`）
     4. 分隔线 + `中文 → English` (`target="en"`)、`English → 中文` (`target="zh-CN"`)
   - **右侧**：设置按钮（`24×24` 圆形，Tooltip `"设置（Ctrl+,）"`）+ 关闭按钮（`24×24` 圆形，Tooltip `"关闭（Esc）"`）。

2. **内容区（Split Content，左右内边距 `18`）**：
   - **上下布局（`vertical`，默认）**：
     - 上：原文区（默认占比 `0.38`，最小高度 `76`）
     - 中：译文区（默认占比 `0.36`，最小高度 `76`）
     - 下（条件展示：`showDictionaryCard && !dictionary.IsEmpty`）：词典区（最小高度 `72`）
     - 区域间为 `14` DIP 高的可拖拽 `PaneDivider`（`0.5` 细线 + 胶囊抓手：静息 `32×3` / 悬停或拖动 `40×3.5`；**双击复位默认比例**；有效持久化范围 `(0.05, 0.95)`）。
     - 窗口过矮时（`usableHeight <= sum(mins)`），各区按最小高度等比缩放，保证不溢出错位。
   - **左右布局（`horizontal`）**：
     - 上排：左译文（默认占比 `0.50`，最小宽度 `160`）+ `14` DIP 宽纵向可拖分隔条 + 右原文（最小宽度 `160`）。
     - 下排（条件展示）：`14` DIP 静态分隔线 + 通栏词典区（不可拖拽，高度 `clamp(usableHeight * 0.28, 72, max(usableHeight * 0.50, 72))`）。

3. **三区内部交互细节**：
   - **原文区（`"原文"`）**：
     - 标题行高 `20`，非空时右侧显示“清空原文”图标按钮（清空并重聚焦输入框）。
     - 多行纯文本 `TextBox`（内边距 `12h × 10v`，自动软换行，垂直滚动条按需显示，支持撤销/重做，**关闭拼写检查与智能标点替换**以保护代码）。
     - Placeholder：`"输入或粘贴要翻译的文本…"`。
     - 仅在输入框获焦且窗口激活时显示 `1pt` 强调色边框，其余状态为 `0.5pt` 分隔边框。
   - **译文区（`"译文"`）**：
     - 标题行：当 `isLoading && !resultText.IsEmpty` 时在标题旁显示迷你旋转指示器 + `"更新中…"`；右侧显示 `"复制"` 胶囊按钮，复制成功后切换为绿色对勾 + **`"已复制"` 持续 `1.2s`**。
     - 内容四态：
       1. 首次加载中（`isLoading && resultText.IsEmpty`）：小菊花 + `"正在翻译…"`；
       2. 报错（`errorMessage != null && !isLoading`）：红色感叹号 + `"翻译失败，请检查网络后重试"` + `"重试"` 按钮 + `"或按 ↩ 重新翻译"`；
       3. 空态：`"翻译结果将显示在这里"`；
       4. 有译文：可选中复制的滚动文本（新请求刷新中时透明度降至 `0.45`）。
   - **词典区（`"词典"`）**：
     - 顶行：左为格式化音标（自动补齐 `/.../`，已有 `/.../` 或 `[...]` 则保留；无音标时显示 `"常见释义"`），右为 `"朗读"` 胶囊按钮（Tooltip `"朗读译文"`，点击朗读 `resultText`）。
     - 分隔线下方按词性行展示：左为词性标签（最小宽 `44`，`11pt Medium`，圆角 `5`），右为**最多 5 条释义**，以全角分号 **`；`** 连接（`13.5pt`，可选中）。

4. **底部快捷键提示栏（`showKeyboardHints == true` 时显示）**：
   - 高度 `16`，内边距 `18h`，顶 `8` 底 `12`；
   - 左：`↩ 翻译` · `⇧↩ 换行` · `Ctrl+C 复制` · `Ctrl+L 方向`；右：`Esc 关闭`。

### 1.3 完整快捷键与粘贴行为表（macOS → Windows 映射）

| 作用域 | Windows 按键 | 对应 macOS | 精确行为 |
|---|---|---|---|
| 全局 | **`Ctrl+Alt+M`**（可自定义） | `⌃⌘M` | 切换显示/隐藏浮窗（`MOD_NOREPEAT`） |
| 浮窗任意焦点 | **`Esc`** | `Esc` | **先检测 IME 组词状态**（`ImmGetCompositionString` / `Key.ImeProcessed`）：组词中只取消输入法候选框；非组词关闭浮窗并温和归还焦点 |
| 浮窗任意焦点 | **`Ctrl+W`** | `⌘W` | 关闭浮窗 |
| 浮窗任意焦点 | **`Ctrl+,`** | `⌘,` | 打开设置窗口 |
| 输入框获焦 | **`Enter`**（含小键盘） | `↩` | IME 组词中交还输入法上屏；非组词时立即翻译（跳过防抖） |
| 输入框获焦 | **`Shift+Enter`** / **`Alt+Enter`** | `⇧↩` / `⌥↩` | 插入换行符 |
| 输入框获焦 | **`Ctrl+Enter`** | `⌘↩` | 立即翻译（跳过防抖） |
| 输入框获焦 | **`Ctrl+C`** | `⌘C` | 若原文框有选区则复制选中原文；**若无选区则复制译文 `resultText`** 并闪烁 `"已复制"` `1.2s` |
| 浮窗任意焦点 | **`Ctrl+Shift+C`** | `⌘⇧C` | 始终复制译文 `resultText`（无视原文选区） |
| 浮窗任意焦点 | **`Ctrl+L`** | `⌘L` | 顺次循环目标语言覆盖：`null`(自动) → `defaultTarget`(若有) → `en` → `zh-CN` → `null`（自动去重，并清除源语言覆盖） |
| 输入框获焦 | **`Ctrl+V`**（粘贴） | `⌘V` 粘贴即译 | 开启 `pasteInstantTranslate` 时，WPF 可直接挂钩 `DataObject.AddPastingHandler` 精确识别粘贴事件（单次粘贴长度 > `20` 字符或按设置直接跳过防抖立即翻译，比 macOS 轮询 `changeCount` 更精准） |
| 托盘右键菜单 | 打开 / 默认目标语言 / 设置 / 退出 | MenuBarView | 与 macOS 菜单结构一致；热键冲突时顶部展示红色冲突状态条 |

### 1.4 视觉与主题 Token 规格

- **外观模式**：`system`（跟随 Windows `AppsUseLightTheme` 注册表实时响应，默认）/ `light` / `dark`。
- **窗口表面与圆角**：
  - Win11（Build `22621+`）：`AllowsTransparency="False"` + `WindowChrome` (`GlassFrameThickness="-1"`) + `DWMWA_SYSTEMBACKDROP_TYPE`（Transient/Acrylic 或 MainWindow/Mica）+ `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND` + `DWMWA_USE_IMMERSIVE_DARK_MODE`。
  - Win10（`19041+`）：纯色表面（深色 `#202020` / 浅色 `#F9F9F9`）+ `1px` 主题细边框，零模糊残影。
  - 内部容器圆角 `12` DIP；文字大小三档：
    - `compact`（紧凑）：原文 `13` / 译文 `14`
    - `standard`（标准，默认）：原文 `15` / 译文 `16`
    - `large`（大号）：原文 `17` / 译文 `19`
- **字体栈**：`Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI`（确保 Win11/10 下中英文混排清晰对齐）。

### 1.5 设置窗口完整清单（6 页，`580 × 560` DIP）

所有配置持久化至 `settings.json`，**“恢复默认设置”只重置下表标注可重置项**，不清空 Credential Manager API Key、不改开机自启、不重置窗口宽高与分栏比例（对齐 macOS `AppSettings.reset()`）：

| Tab | 配置项 | JSON Key | 类型与默认值 | 备注 / Windows 差异 |
|---|---|---|---|---|
| **1. 通用** | 自动读取选中文字 | `autoReadSelection` | `bool = true` | 关闭后热键仅弹空白框 |
| | 剪贴板安全回退 *(Win新增)* | `enableClipboardFallback` | `bool = true` | 关闭即为纯 UIA 模式，永不模拟 `Ctrl+C` |
| | 粘贴后立即翻译 | `pasteInstantTranslate` | `bool = true` | 跳过防抖 |
| | 显示底部快捷键提示 | `showKeyboardHints` | `bool = true` | 控制底栏显隐 |
| | 全屏游戏/演示静默 *(Win新增)* | `suppressInFullscreen` | `bool = true` | 检测 `SHQueryUserNotificationState` |
| | 登录时启动 | *(注册表 `HKCU\...\Run`)* | 显式开关（默认 `false` 或首次引导） | 启动时自动校准路径 |
| | 翻译缓存 | *(只读状态 + 操作)* | 显示 `N 条` / 清空 / 刷新 | 内存缓存 |
| **2. 翻译** | 默认翻译语言 | `defaultTargetLanguageCode` | `string = ""`（自动中英互译） | 支持 11 语种 |
| | 常用方案 | `translationPresets` | `Preset[] = []` | `{ id, sourceCode?, targetCode }`，去重 |
| | 面板布局 | `panelLayout` | `"vertical"` \| `"horizontal"` | 默认 `"vertical"` |
| | 输入防抖 | `translationDebounce` | `"fast"`(120ms) / `"balanced"`(250ms) / `"relaxed"`(400ms) | 默认 `"balanced"` |
| | 显示单词词典卡片 | `showDictionaryCard` | `bool = true` | 控制 `dt=bd/rm` 与词典区 |
| | 缺失语音包时在线朗读 *(Win新增)* | `allowOnlineTtsFallback` | `bool = true` | 仅本地 OneCore 无对应语言包时生效 |
| | LDFY 引擎 | `ldfyEngineType` | `"1"`(DeepL) / `"2"`(Google) / `"3"`(百度) / `"4"`(有道) | 默认 `"1"`；下方静态展示竞速链与策略 |
| **3. 外观** | 外观模式 | `appAppearance` | `"system"` / `"light"` / `"dark"` | 默认 `"system"`，3 卡片选择 |
| | 文字大小 | `translationTextSize` | `"compact"` / `"standard"` / `"large"` | 默认 `"standard"`，带实时预览卡片 |
| **4. 快捷键** | 全局快捷键 | `hotkeyVirtualKey` / `hotkeyModifiers` | 默认 `VK_M (0x4D)` + `MOD_CONTROL \| MOD_ALT` | 展示状态（生效中/冲突重试中）、录制器、恢复默认、面板内快捷键一览 |
| **5. 隐私** | LDFY API Key | *(Credential Manager)* | 密文输入框 + 保存 / 清除 | 不落明文文件；状态提示保存/清除结果 |
| | 禁用 `Ctrl+C` 进程黑名单 *(Win新增)* | `clipboardFallbackDenyList` | 内置终端列表 + 用户追加项 | 明确透明展示受保护终端列表 |
| | 数据流向说明 | *(只读说明)* | 在线端点 / 本地隐私 / 取词机制说明 | 透明告知剪贴板回退机制 |
| **6. 关于** | 版本 / 链接 / 恢复默认 | — | 版本号、GitHub、恢复默认（二次确认弹窗） | 保留 Key / 自启 / 几何 5 键 |
| *(几何保留)* | 窗口与分栏几何（5 键） | `panelWidth`, `panelHeight`, `sourceFraction`, `translationFraction`, `horizontalTranslationFraction` | `468`, `368`, `0.38`, `0.36`, `0.50` | 不随“恢复默认设置”清除 |

---

## 第二部分：核心翻译引擎行为合同（`QuickTranslate.Core`）

### 2.1 11 语种映射与离线语言检测

- **支持语种表（`SupportedLanguage`）**：`zh-CN`、`zh-TW`、`en`、`ja`、`ko`、`fr`、`de`、`es`、`ru`、`it`、`pt`（同时保留对应 TTS 区域码：`zh-CN`, `zh-TW`, `en-US`, `ja-JP`, `ko-KR`, `fr-FR`, `de-DE`, `es-ES`, `ru-RU`, `it-IT`, `pt-PT`）。
- **离线检测流水线（`LanguageDetector`）**：
  1. 去首尾空白，空串返回 `null`；
  2. **非拉丁脚本直接判定**：含平假名/片假名 → `ja`；含谚文 → `ko`；含西里尔字母 → `ru`；含 CJK 统一表意文字 → 用高频繁简差异字表区分 `zh-TW` 与 `zh-CN`；
  3. **拉丁语系轻量打分**：内置 6 语种（`en`/`fr`/`de`/`es`/`it`/`pt`）高频停用词 + 变音符号（`äöüß`, `éèêç`, `ñ¿¡`, `ãõ`）+ Trigram 权重表（纯静态数据 < 40KB，零网络/零外部模型）；
  4. 方向解析完全对齐 macOS：
     - `effectiveSource = detected ?? (ContainsCJK(text) ? null : "en")`
     - `target = explicitTarget ?? defaultTarget ?? (effectiveSource == "en" ? "zh-CN" : "en")`
     - **Identity Shortcut**：当 `explicitTarget == null && defaultTarget != null && effectiveSource == defaultTarget`，零网络直接返回原文，界面方向栏展示 `"<TargetName>（原文）"`。

### 2.2 `SlangExpander` 精确合同

- 仅当 `effectiveSource == "en"` 时执行；单遍切分 `[Letter|Digit]+` Token 与非字母数字分隔符。
- 优先匹配 2 词短语（仅由空格/Tab 分隔，大小写无关）：`thx u` / `thx you` / `thank u` → `"thank you"`。
- 完整复刻 macOS 40 词映射表（`gotta`…`u`），通过双端共享的 `slang-cases.json` fixture 回归锁定。

### 2.3 三大 Provider 精确网络合同

| 维度 | `GoogleTranslateProvider` (`"google"`) | `LdfyTranslateProvider` (`"ldfy"`) | `MyMemoryProvider` (`"mymemory"`) |
|---|---|---|---|
| **请求方式与 URL** | `GET https://translate.googleapis.com/translate_a/single` | `POST https://ldfy.cc/translation/language/translate` | `GET https://api.mymemory.translated.net/get` |
| **关键参数 / Body** | `client=gtx&sl={src\|auto}&tl={tgt}&dt=t[&dt=bd&dt=rm]&q={enc}`；严格编码 `"+&=?/"` | JSON: `{ text, sourceLang, targetLang, type: "1..4", deeplType?: "quality_optimized" }`（`type=="1"` 才带 `deeplType`；`zh-CN`/`zh-TW` 归一为 `zh`） | `q={chunk}&langpair={src}\|{tgt}`；无 `auto`（缺失时用 `LanguageDetector` 补全，回退 `en`）；超 **`480`** 字按标点/空白分块，块间间隔 **`120ms`** |
| **请求头** | 常规桌面浏览器 `User-Agent` | `Content-Type: application/json`, `Authorization: Bearer <key>`（无 Key 立即抛 `Network`） | `User-Agent: QuickTranslate/1.0` |
| **超时与重试** | 单次 `4s`，最多 `2` 次，仅 `Network` 重试，退避 `200ms` | 单次 `4s`，最多 `2` 次，固定间隔 `200ms` | 每块 `4s`，最多 `2` 次，固定间隔 `200ms` |
| **解析与错误过滤** | `root[0]` 拼译文，`root[2]` 检测源语；单词模式内联解析 `dt=bd/rm` | `code == 200`（兼容 int/string），取 `data.translatedText` | 校验 `quotaFinished != true`、`responseStatus == 200`，过滤 7 条配额/超长告警文案 |

### 2.4 `RaceProvider`、词典增强与缓存合同

- **错峰竞速**：顺序 `[Google, Ldfy, MyMemory]`，按健康候选列表下标 `offset * 250ms` 启动（0ms / 250ms / 500ms）；首个有效结果取消全部其余任务。
- **熔断器**：单端点失败后冷却 **`60s`**；`OperationCanceledException` 绝不触发熔断；全部冷却时全量放行试探；网络/代理切换事件发生时清空冷却表。
- **单词判断与词典增强**：
  - `DictionaryService.IsWordLike`：去首尾空白后 `1 <= len <= 32`、无空白/换行、至少含 1 个字母。
  - 14 种英文词性统一映射为中文（`noun→名词` … `suffix→后缀`），每个词性最多展示 5 条释义。
  - 若胜出译文无词典（Ldfy / MyMemory / 缓存命中）且 `showDictionaryCard && IsWordLike && source != target`，主译文先上屏，独立异步补查 `gtx`（`3s` 超时、无重试、带 `generation` 代数校验防旧结果覆盖）。
- **缓存**：内存 FIFO，容量 **`200`**，Key 为 `"{providerName}|{source ?? "auto"}|{target}|{sha256LowerHex(normalizedText)}"`，仅缓存 `translatedText`。
- **错误展示**：所有非取消错误统一展示 **`"翻译失败，请检查网络后重试"`**，绝不向用户暴露原始异常或 HTTP 状态码。

---

## 第三部分：Windows 平台层核心状态机与接口合同

### 3.1 `AppCoordinator` 状态机（防竞态核心）

```text
           [WM_HOTKEY (全屏静默拦截则留原地)]
  ┌──────────────────────────────────────────────────────┐
  ↓                                                      │
Hidden ──(Hotkey)──► RevealingNoActivate (<15ms 显窗)     │
  ▲                       │                              │
  │                       ├─(自动取词关 或 目标高权限)──► ActiveReady (直接聚焦空白框)
  │                       │                              │
  │                       ▼                              │
  │                  Capturing (独立 MTA 线程)            │
  │                   ├─ 用户中途点击窗口 ──(取消取词)──► ActiveReady
  │                   ├─ 取词完成/超时 ─────────────────► ActiveReady
  │                   │    └─ 若 inputText 仍为空 && age ≤ 1.5s: 填入文本 + 立即翻译
  │                   └─ 再次按 Hotkey ──────────────────┘
  │
  └─(Esc非IME / Ctrl+W / 关闭按钮 / 再次按Hotkey)─── ActiveReady / Translating
```

每个状态跃迁携带单调递增的 **`sessionToken`（代数 ID）**：任何延迟到达的旧取词结果、旧翻译结果、旧词典补齐结果只要 `token != currentToken` 立即静默丢弃。

### 3.2 平台层接口边界（便于单测与 Mock）

| 接口 | 默认实现 | 可单测内容（无 UI / 无真窗口） |
|---|---|---|
| `IGlobalHotkeyManager` | `Win32HotkeyManager` | 冲突 5s 重试调度、录制期间挂起与原子切换 |
| `IForegroundPolicy` | `Win32ForegroundPolicy` | 终端黑名单匹配（不区分大小写/去路径）、全屏状态判定、提权降级判定 |
| `ISelectionReader` | `HybridSelectionReader` (`MtaUiaWorker` + `ClipboardFallback`) | Stage 1→2 降级条件、1.5s 过期淘汰、黑名单拦截、超长截断（5,000 字符） |
| `IClipboardAccess` | `Win32ClipboardAccess` | 锁重试退避（5ms×6）、格式白名单与 2MB/延迟渲染主动避让、`Win+V` 屏蔽格式注入 |
| `IWindowManager` | `WpfWindowManager` | 多屏混合 DPI 物理像素居中计算、横向布局 `<600 → 680` 扩宽钳制、分栏比例数学 |
| `ISecretStore` | `CredentialManagerSecretStore` | 读写封装 + 内存负缓存命中与写删失效 |
| `ISettingsStore` | `JsonSettingsStore` | 原子写入、`.portable` 模式切换、14 键重置保留 5 几何键 |
| `ISpeechService` | `HybridSpeechService` | 语言码映射、本地无语音包时在线回退开关、连点立即重播取消 |

---

## 第四部分：大框架工程实施计划（Phase 0 – Phase 5）

### 跨系统开发策略（你在 macOS 上即可推进前半程）

- **在当前 macOS 机器上可直接完成**：
  - 安装 `.NET 8 SDK (macOS arm64)` 后，**Phase 0（共享语料 + 整个 `QuickTranslate.Core` + 全量单元测试）** 以及平台层的纯逻辑状态机测试（`ForegroundPolicy`、`PaneLayout`、`AppCoordinator` 状态机测试）全部可以在 macOS 上本地开发、编译并用 `dotnet test` 验证。
- **在 Windows 真机或 GitHub Actions `windows-latest` 上完成**：
  - `QuickTranslate.App`（WPF + Win32/COM/WinRT）的编译、打包、UI 视觉走查与 10 项 Windows 实机验收场景（可在 GitHub Actions 配 `windows-latest` CI 做到每次提交自动构建 Release + 跑全套单元测试）。

---

### Phase 0 — 共享语料抽取与 `QuickTranslate.Core` 闭环

- **目标**：建立 `QuickTranslate.Windows` 解决方案，把纯业务引擎做到与 macOS 行为 100% 一致且全测通过。
- **产出**：
  - 共享语料目录 `shared-fixtures/`（直接复用 macOS 现有 `translation_cases.json`，并补充 `slang-cases.json`、`gtx-dictionary-responses.json`、`language-detect-cases.json`）；
  - `QuickTranslate.Core` 全部代码（`SupportedLanguage`、`LanguageDetector`、`SlangExpander`、`DictionaryService`、`TranslationCache`、`Google/Ldfy/MyMemory` Providers、`RaceProvider`、`TranslationService`、`ProxyAwareHttpClientPool`）；
  - `QuickTranslate.Core.Tests`（对齐 macOS 117 项核心单测覆盖度）。
- **退出门禁**：`dotnet test` 零警告、100% 通过；离线验证三 Provider 解析、480 字符分块、250ms 错峰、60s 熔断、200 条 FIFO 淘汰与 40 词口语展开。

### Phase 1 — 极速常驻窗口与键盘闭环（无划词）

- **目标**：先打通核心铁律 **`App Running → Global Hotkey → Window Visible (<15ms) → 手动输入翻译`**。
- **产出**：
  - `app.manifest`（`PerMonitorV2` + `asInvoker`）；
  - `SingleInstanceGuard`（Mutex + Named Pipe）、`TrayIconManager`（含 `TaskbarCreated` 重建）、`GlobalHotkeyManager`（`Ctrl+Alt+M` + `MOD_NOREPEAT` + 5s 冲突重试）；
  - 预热复用的 `MainWindow`（`AllowsTransparency="False"` + `WindowChrome` + Win11 DWM Mica/Acrylic/圆角 + Win10 降级）+ 混合 DPI `SetWindowPos` 居中定位 + 四角缩放 + 上下/左右可拖分栏；
  - `MainViewModel` + 输入防抖（120/250/400ms）+ 请求取消 + IME 安全 `Esc`/`Enter` + 智能 `Ctrl+C` / `Ctrl+Shift+C` / `Ctrl+L` / 显式粘贴即译。
- **退出门禁**：Windows 实机连续唤起 20 次，`HotkeyToWindowVisible` p95 < 35ms，空闲内存 < 70MB，Win10/Win11 双机外观正常、混合 DPI 无飞窗、中文输入法按 `Esc` 不误关窗。

### Phase 2 — 安全划词取词与 Windows 边界防护

- **目标**：上线“选中文字 → 按 `Ctrl+Alt+M` → 瞬间出译文”，同时守住终端不误杀、剪贴板不污染、全屏不打扰三条安全底线。
- **产出**：
  - `MtaUiaWorker`（独立 MTA 线程 + `IUIAutomation2` 50ms 真超时）；
  - `ForegroundPolicy`（终端/远程桌面黑名单、UAC 高权限检测、`SHQueryUserNotificationState` 全屏检测）；
  - `ClipboardFallback`（锁重试、安全白名单备份/延迟渲染避让、修饰键释放 + `Alt` 菜单栏掩码、`Win+V` 屏蔽标记）；
  - `AppCoordinator` 两阶段瞬显编排（`SW_SHOWNOACTIVATE` → 后台取词 → 焦点晋升 + `1.5s` 过期保护）+ `IVirtualDesktopManager` 虚拟桌面跟随。
- **退出门禁**：在 Windows 真机通过终端防误杀（`ping -t`）、大剪贴板/文件保护、`Win+V` 零污染、管理员窗口降级、全屏 PPT/游戏静默、跨虚拟桌面、Chrome/Edge/VS Code/Word/PDF 取词验证。

### Phase 3 — 词典卡片、TTS 朗读、完整 6 页设置与网络韧性

- **目标**：补齐全部产品功能，达到与 macOS 1.0 对等的功能完整度。
- **产出**：
  - `WordCard`（音标 + 14 词性分组最多 5 释义 + 渐进增强补齐）；
  - `HybridSpeechService`（WinRT OneCore 语音检测 + 缺失语言包自动在线音频流回退 + 内存短缓存）；
  - 6 页 `SettingsWindow`（通用 / 翻译 / 外观 / 快捷键录制 / 隐私含黑名单与 Key 管理 / 关于）；
  - `CredentialManagerSecretStore`（含负缓存）、`JsonSettingsStore`（含 `.portable` 便携模式）、`LaunchAtLoginService`（`HKCU\...\Run` 路径自校准）；
  - 网络/代理变更监听（Clash / v2rayN 开关及 TUN 切换免重启）。
- **退出门禁**：6 页设置全部持久化与重置行为符合表 1.5；断网/开闭代理/缺失英文语音包均优雅降级无异常。

### Phase 4 — 稳定性压测、性能基线与防杀软审计

- **目标**：确保长时间后台常驻不泄漏内存/句柄，无崩溃、无性能退化。
- **产出**：
  - 10 项 Windows 实机验收清单（见 [ARCHITECTURE_WINDOWS.md](ARCHITECTURE_WINDOWS.md) 第 6 节）全量打勾并记录实测 p50/p95 基线表；
  - 长时间后台运行（24h+、反复休眠唤醒、插拔显示器、重启 `explorer.exe`）句柄与 GDI/User 对象计数检查；
  - Windows Defender / 主流安全软件扫描验证（确认无 `WH_KEYBOARD_LL`、无常驻剪贴板钩子、行为干净）。

### Phase 5 — 打包分发与 CI 自动化

- **目标**：可重复、免管理员、零依赖一键安装与便携分发。
- **产出**：
  - GitHub Actions `windows-latest` CI（构建、全量单测、警告门禁、产物归档）；
  - 用户级安装器（Inno Setup 或 Velopack，装入 `%LOCALAPPDATA%\Programs\QuickTranslate`，升级时通过 `--takeover` 平滑关闭旧实例，打包 .NET 8 Self-contained）；
  - 绿色便携版 Zip（内置 `.portable` 标记文件）；
  - 签名策略文档（自签/开源证书或 Azure Trusted Signing，及未签名期的 SmartScreen 首次运行说明）。

---

## 第五部分：风险台账与提前规避

| 风险项 | 严重度 | 规避措施 |
|---|---|---|
| VS Code / JetBrains 无选区按 `Ctrl+C` 复制整行 | 中高 | 优先验证这些编辑器对 Stage 1 UIA 的支持度；对已稳定支持 UIA 的 IDE 加入“仅 UIA 不回退 `Ctrl+C`”策略，或通过换行特征做保护 |
| 异步取词后 `SetForegroundWindow` 被系统 Foreground Lock 拦截 | 高 | 热键同步阶段预取前台状态 + 晋升激活失败时启用短时成对 `AttachThreadInput` 兜底，实机重点压测 Win10/11 |
| 未签名安装包 + `SendInput` 触发 SmartScreen / 杀软误报 | 中高 | 坚决不用键盘钩子与常驻剪贴板监听；发布前提交 Microsoft Security Intelligence 误报申诉，长期规划代码签名 |
| macOS 独有系统词典 `DCSCopyTextDefinition` 在 Windows 缺失 | 低中 | 依赖 `gtx dt=bd/rm` 已覆盖绝大多数常用词；抽象 `ILocalDictionaryEnricher` 接口，后续可零侵入接入离线 ECDICT 精简表 |
| `QuickTranslate.Core` 与 macOS 后续演进漂移 | 中 | 将 `translation_cases.json`、`slang-cases.json`、`gtx-dictionary-responses.json` 抽为双端共同校验的测试基线 |
