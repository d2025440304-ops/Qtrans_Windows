# QuickTranslate for Windows

QuickTranslate Windows 原生版（C# + WPF / .NET 8），延续 macOS 版两大核心目标：

1. **全局热键唤起极快**（常驻预热窗口 + 两阶段瞬显）
2. **翻译质量高**（多源错峰竞速 + 熔断降级 + 单词词典增强）

## 当前进度

- **Phase 0（已完成）**：`QuickTranslate.Core` 核心翻译引擎（11 语种离线检测、英文口语展开、Google / LDFY / MyMemory 三源错峰竞速与 60s 熔断、词典解析、200 条 FIFO 内存缓存、代理感知 HttpClient 池）与单元测试（16/16 通过）。
- **Phase 1 – Phase 5（规划中）**：WPF 常驻浮窗、全局热键、独立 MTA UIA 划词 + 安全剪贴板回退、OneCore TTS、6 页设置窗口与安装包分发。

## 构建与测试

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（`QuickTranslate.Core` 零平台依赖，可在 Windows / macOS / Linux 直接编译测试）：

```bash
dotnet restore QuickTranslate.sln
dotnet build QuickTranslate.sln --configuration Release --no-restore
dotnet test QuickTranslate.sln --configuration Release --no-build --verbosity normal
```

## 文档

- 架构设计与 WIN-ADR 决策：[docs/ARCHITECTURE_WINDOWS.md](docs/ARCHITECTURE_WINDOWS.md)
- 详细规格与 Phase 0–5 实施总计划：[docs/PLAN_WINDOWS.md](docs/PLAN_WINDOWS.md)
