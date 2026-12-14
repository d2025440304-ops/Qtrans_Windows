# QuickTranslate for Windows — Phase 4 Verification Guide & Checklist

本文档定义 QuickTranslate Windows 版 **Phase 4（稳定性压测、性能基线与防杀软审计）** 的标准化实机验收规程、自动化脚本用法及 10 项 Windows 真机签收表。

---

## 1. 自动化预检（Release 构建 + 静态红线审计 + 压测）

在 Windows 10/11 物理机或测试机仓库根目录执行：

```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\windows\verify-phase4.ps1
```

若已在运行 `QuickTranslate.exe`，可附加 `-SampleLiveProcess` 实时采样工作集内存、句柄数以及 Win32 GDI/User 对象数：

```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\windows\verify-phase4.ps1 -SampleLiveProcess
```

### 自动化门禁通过标准

1. **零警告零错误编译**：`QuickTranslate.sln` Release 构建 `0 Warning(s), 0 Error(s)`（全工程开启 `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`）。
2. **核心与平台测试全通过**：`QuickTranslate.Core.Tests` 与 `QuickTranslate.App.Tests` 100% 通过。
3. **静态合规红线（`StaticComplianceAuditTests`）**：
   - `src/` 零 `WH_KEYBOARD_LL` / `SetWindowsHookEx`
   - `src/` 零 `AddClipboardFormatListener`
   - `src/` 零 `AllowsTransparency="True"`（`MainWindow.xaml` 强制 `AllowsTransparency="False"`）
   - `HybridSpeechService.cs` 零 `GetTempPath` / 磁盘临时音频写入
   - `app.manifest` 声明 `PerMonitorV2` 与 `level="asInvoker" uiAccess="false"`
   - `QuickTranslate.Core` 与 `QuickTranslate.App.Core` 零 WPF / WinForms / `net8.0-windows` / `CsWin32` / `DllImport` 依赖
   - `src/` 零将 `inputText`、`resultText`、`translatedText`、`clipboardText`、`apiKey`、`secret`、`Authorization` 传入调试/日志输出
4. **内存与算法压测（`PerformanceAndStabilityTests`）**：
   - `OfflineLanguageDetector.Detect` 1,000 次检测耗时显著低于预算
   - `SlangExpander.Expand` 1,000 次展开耗时显著低于预算
   - `WindowPlacementMath` & `PaneLayoutMath` 10,000 次几何计算耗时显著低于预算
   - `AppCoordinator` 500 次热键/显隐/取词取消竞态压力测试：单调递增 `sessionToken`、零过期选区覆盖、堆增长受控
   - `MainViewModel` + `TranslationCache` 500 次连续翻译/重置：缓存严格受限于 `<= 200` 条、堆增长受控

---

## 2. 性能基线测量规程

### 2.1 `HotkeyToWindowVisible` p50 / p95（目标：p95 < 35ms）

1. 启动发布态 `QuickTranslate.exe`，静置 5 秒确保主窗体完成预热（`EnsurePrewarmed`）。
2. 使用高精度计时工具（ETW / Windows Performance Recorder UI Responsiveness，或连续 20 次按下 `Ctrl+Alt+M` 并在外部高速录屏/帧计时器记录按键消息到达至 `SetWindowPos(..., SWP_SHOWWINDOW)` 完成显示首帧的耗时）。
3. 剔除首次冷启动缓存预热，计算第 2–21 次共 20 次的 **p50** 与 **p95**。
4. 合格线：**p95 < 35 ms**（阶段一无焦点直显目标 `< 15 ms`）。

### 2.2 空闲常驻内存（目标：< 70 MB）

1. 唤起浮窗并翻译 3 次后按 `Esc` 隐藏，等待 30 秒让 .NET GC 回收瞬时对象。
2. 在任务管理器「详细信息」或执行 `verify-phase4.ps1 -SampleLiveProcess` 读取 `WorkingSet64`。
3. 合格线：**Working Set < 70 MB**。

---

## 3. 10 项 Windows 实机验收清单（Checklist）

> 测试环境记录：
> - OS 版本 / Build：______________________（需覆盖 Win11 22621+ 与 Win10 19041+）
> - CPU / 架构：`x64` / `arm64` — ______________________
> - 显示器配置：______________________
> - 测试日期 / 执行人：______________________

| # | 验收场景 | 操作步骤与检查点 | 通过标准 | 实测结果 | 状态 |
|---|---|---|---|---|---|
| **1** | **热键首帧延迟与空闲内存** | 后台常驻状态下连续 20 次按 `Ctrl+Alt+M` 显隐；结束后静置 30s 采样 `WorkingSet64` | `HotkeyToWindowVisible` p95 `< 35ms`；空闲内存 `< 70MB` | p50: ___ms / p95: ___ms / Mem: ___MB | [ ] Pass |
| **2** | **Win11 DWM 质感与 Win10 降级** | 在 Win11 (22621+) 验证 Acrylic/Transient 背景、原生圆角、阴影与浅/深色切换；在 Win10 (19041+) 验证纯色表面 (`#F9F9F9`/`#202020`) + 1px 细边框 | 无黑边、无透明穿透残影、无模糊闪烁；文字清晰 | Win11: ___ / Win10: ___ | [ ] Pass |
| **3** | **混合 DPI 多屏定位与缩放** | 双屏不同 DPI（如主屏 `100%` + 副屏 `150%`/`200%`），分别将鼠标放在各屏按 `Ctrl+Alt+M`；拖动窗口跨越屏幕边界并四角缩放 | 每次均在鼠标所在屏水平居中偏上 `12 DIP` 出现，无飞窗/越界；四角缩放流畅且宽高持久化正确 | 100%: ___ / 150%: ___ | [ ] Pass |
| **4** | **中文 IME 安全拦截 (`Esc` / `Enter`)** | 在微软拼音/搜狗输入法组词未上屏状态下：分别按 `Esc` 与 `Enter`；上屏后再按 `Esc` 与 `Enter` | 组词中按 `Esc` 仅取消候选框不关窗，按 `Enter` 仅上屏英文不误触发翻译；非组词时 `Esc` 关窗、`Enter` 立即翻译 | IME 表现：___ | [ ] Pass |
| **5** | **终端 `ping -t` 防误杀 (`Ctrl+C` 护栏)** | 在 Windows Terminal (`cmd` / `pwsh`) 运行 `ping -t 127.0.0.1`，选中或不选中文本按 `Ctrl+Alt+M`；同理抽测 `mintty`/`putty` | `ping -t` **持续运行不被中断**（绝不发送 `Ctrl+C`）；浮窗正常弹出且不读取非法终端信号 | 终端进程存活：___ | [ ] Pass |
| **6** | **VS Code / JetBrains UIA vs 整行复制风险检查** | 在 VS Code 与 JetBrains IDE 中：A) 选中单词/代码按 `Ctrl+Alt+M`；B) **无选区**将光标停在某行中间按 `Ctrl+Alt+M` | 观察是否走 Stage 1 UIA（不触碰剪贴板）或 Stage 2 回退；记录无选区时是否触发 IDE 默认整行复制并验证用户将 IDE 加入自定义黑名单或关闭剪贴板回退后的行为 | VS Code: ___ / JetBrains: ___ | [ ] Pass |
| **7** | **`Win+V` 零污染与大剪贴板/文件保护** | A) 复制 `>2MB` 文本或图片(`CF_BITMAP`) 或资源管理器复制文件(`CF_HDROP`)，在记事本划词按 `Ctrl+Alt+M`，按 `Win+V` 检查；B) 测试延迟渲染应用后剪贴板恢复 | 原剪贴板大对象/图片/文件**完好无损**；划词文本与临时剪贴板均**不进入 `Win+V` 历史** | Win+V 干净：___ / 大对象完好：___ | [ ] Pass |
| **8** | **UAC 高权限窗口降级** | 以管理员身份打开 Task Manager 或管理员 `cmd`，按 `Ctrl+Alt+M`；同时检查任务管理器 QuickTranslate 进程权限 | QuickTranslate 保持普通用户权限（无 UAC 弹窗），检测到提权目标后**瞬间跳过取词并直接聚焦空白输入框** | 权限：`asInvoker` / 行为：___ | [ ] Pass |
| **9** | **全屏静默与虚拟桌面跟随** | A) 开启全屏 PPT 放映或 D3D 全屏游戏按 `Ctrl+Alt+M`；B) 在桌面 1 打开浮窗后切至桌面 2 再唤起（`Ctrl+Alt+M` 及托盘「打开翻译窗口」） | 全屏下默认静默不弹窗（设置关闭后可弹出）；切桌面后窗口跟随至当前虚拟桌面，无强切回旧桌面 | 全屏静默：___ / 虚拟桌面：___ | [ ] Pass |
| **10** | **24h+ 稳定性、事件韧性与 Defender 审计** | A) 常驻 24h+ 含睡眠/唤醒、外接显示器热插拔、任务管理器重启 `explorer.exe`；B) 采样前后句柄/GDI/User 数；C) Windows Defender 全盘/目录扫描发布产物 | `explorer.exe` 重启后托盘图标自动重建（`TaskbarCreated`）；GDI/User 对象与内存无持续爬升泄漏；Windows Defender 零报毒 | 24h Mem/Handle/GDI/User: ___ / Defender: ___ | [ ] Pass |

---

## 4. 24h+ 稳定性与句柄对比记录表

使用 `.\scripts\windows\verify-phase4.ps1 -SampleLiveProcess` 在压测前后记录：

| 采样时刻 | WorkingSet (MB) | PrivateBytes (MB) | OS Handles | GDI Objects | User Objects | 备注 |
|---|---:|---:|---:|---:|---:|---|
| 启动后 5 分钟（基线） | | | | | | |
| 连续 100 次显隐+翻译后 | | | | | | |
| 休眠唤醒 + 热插拔显示器 + 重启 `explorer.exe` 后 | | | | | | |
| 常驻 24 小时后 | | | | | | |

**判定标准**：24 小时及 100 次循环后，GDI Objects 与 User Objects 增量均趋近于 0（无每轮固定泄露），`WorkingSet64 < 70 MB`。
