# UI 框架原型：Avalonia vs MAUI

目的：在把 Mac（SwiftUI）和 Windows（WPF）两套界面合成一套共享 C# 界面之前，
先用两个最小原型验证最难的三件事，并量出性能，再决定框架。

| 目录 | 内容 |
|---|---|
| `AUDIT.md` | 现有 Mac / Windows 界面差异审查 |
| `Babelstaarnet.Ui.Contracts` | 两个原型共用：`IShellModel`、`ILearningSnapshotSource`（学习引擎接入口）、`ShellLayout`（菜单顺序与设置分页的唯一来源）、`NativeOverlay`（唯一的系统相关窗口代码）、`PerfProbe` |
| `Babelstaarnet.Ui.Avalonia` | Avalonia 12.2 原型（Mac + Windows 同一个 net10.0 项目） |
| `Babelstaarnet.Ui.Maui` | .NET MAUI 10 原型（Windows = WinUI 3，Mac = Mac Catalyst） |

原型不引用学习逻辑，也不引用 OCR / 翻译引擎；数据来自 `FakeShellModel`。

## 每个原型验证什么

1. **托盘 / 菜单栏图标**：同一份 `ShellLayout.TrayMenu` 渲染原生菜单；Windows 左键打开共享面板。
2. **透明悬浮气泡**：无边框、透明、置顶、不抢焦点、鼠标穿透；演示模式每 5 秒在“穿透 / 可点击”之间切换（真实应用里由按住修饰键切换）。
3. **设置窗口**：左侧导航 + 单页，10 个分页两边一致。

## 运行

```sh
# Avalonia（Mac 或 Windows 都是这一条）
dotnet run --project Prototypes/UiFramework/Babelstaarnet.Ui.Avalonia
dotnet run --project Prototypes/UiFramework/Babelstaarnet.Ui.Avalonia -c Release -- --perf
# macOS 上比较“点击菜单栏弹出共享面板”的手感：
dotnet run --project Prototypes/UiFramework/Babelstaarnet.Ui.Avalonia -- --mac-panel

# MAUI（需要 `dotnet workload install maui`）
dotnet build Prototypes/UiFramework/Babelstaarnet.Ui.Maui -f net10.0-maccatalyst -t:Run          # Mac
dotnet build Prototypes/UiFramework/Babelstaarnet.Ui.Maui -f net10.0-windows10.0.19041.0 -t:Run  # Windows
# 性能：Release 构建后直接带 --perf 启动可执行文件
```

`--perf` 会打印并写出 `perf-<framework>.json`：

| 指标 | 含义 |
|---|---|
| `startup_ms` | 进程启动到第一个窗口出帧 |
| `working_set_mb` / `private_mb` | 跑完 200 次气泡更新后的内存 |
| `overlay_p50_ms` / `overlay_p95_ms` | 换词 + 移动气泡到下一帧（Avalonia 用帧回调；MAUI 没有帧回调，用下一次调度近似，偏乐观） |
| `idle_cpu_percent` | 气泡隐藏后 30 秒的平均 CPU |

基线：现有 WPF 应用和 Swift 应用应该用同样的场景各测一次，迁移后的结果不能比基线差。

## Linux 冒烟测试结果（2026-12-11，云端 Xvfb）

.NET SDK 10.0.405 / 运行时 10.0.16，Release 构建，Xvfb 软件渲染、无合成器。只能证明能编译、能启动、三个窗口都能画出来；
**数字不能代表 Mac / Windows 真机**，只作为以后回归的参照。

| 指标 | 值 |
|---|---|
| startup_ms | 1261 |
| working_set_mb / private_mb | 182 / 223 |
| overlay_p50_ms / p95_ms | 16.0 / 16.7（≈ 一帧，60 Hz 量化） |
| idle_cpu_percent | 0.02 |

- 气泡、托盘共享面板（`--panel`）、设置窗口（`--settings`，10 个分页）都正常显示，运行中无异常。
- Xvfb 没有合成器，所以气泡背景显示为白色矩形而不是透明；这是测试环境的限制，不是原型的问题。
- 编译修复：补上 `Avalonia.Fonts.Inter` 包（`WithInterFont()` 需要它）；`ApplicationLifetime` 改为模式匹配；设置窗口的 `Closed` 只订阅一次。
- 在 Linux 上直接运行生成的可执行文件需要 `DOTNET_ROOT` 指向 SDK 目录（用 dotnet-install.sh 装在用户目录时）。

```sh
xvfb-run -a -s "-screen 0 1920x1080x24" \
  Prototypes/UiFramework/Babelstaarnet.Ui.Avalonia/bin/Release/net10.0/BabelUiAvalonia --perf
```

## 已知风险（写代码时发现的）

- **MAUI / Mac**：Mac Catalyst 是 UIKit，没有菜单栏图标和 NSWindow 的公开 API。原型通过 Objective-C 运行时
  调用 `NSStatusBar` 和私有的 `hostWindowForUIWindow:` 才做到，苹果改动就会失效；无边框样式也可能在缩放时被 Catalyst 恢复。
  MAUI 第一个窗口不能不存在，所以气泡兼做主窗口。
  微软在 maui-labs 里有实验性的 AppKit 后端（`Microsoft.Maui.Platforms.MacOS` 0.1 preview），尚不可用于正式产品。
- **MAUI / Windows**：托盘需要第三方 H.NotifyIcon，透明窗口需要 WinUIEx 的 `TransparentTintBackdrop`。
- **Avalonia**：托盘、原生菜单、透明窗口、置顶都是内置 API；鼠标穿透要几行原生调用（与现有两套应用的做法相同）。
  macOS 上 `TryGetPlatformHandle()` 取 NSWindow 的方式需要在真机上确认。
