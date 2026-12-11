# Mac 与 Windows 界面差异审查

审查对象：`main` @ `1c34f1d`。Mac 界面在 `Sources/BabelstaarnetKit/App` 与
`Sources/BabelstaarnetKit/Overlay`（SwiftUI + AppKit），Windows 界面在
`Windows/Babelstaarnet.Windows/Presentation`（WPF + WinForms 托盘）。

结论：两边的**文案和功能项基本一致**（同一组按钮名、同一组设置分组），但**信息架构和布局完全不同**。
下表里除了“系统行为”一列，其余差异都不是操作系统强制的，而是两套代码各自长出来的。

## 1. 托盘 / 菜单栏

| 项目 | Mac (`MenuBarContentView.swift`) | Windows (`TrayPanel.cs` + `TrayMenu.cs`) | 是否系统导致 |
|---|---|---|---|
| 形态 | 原生下拉菜单（`MenuBarExtra` 菜单样式） | 自绘 290px 卡片弹窗，左右键都打开它 | 否 |
| 头部 | 无 | 图标 + “Babelstårnet” + 状态行（Active / Idle / Installing…） | 否 |
| Word Book | 普通菜单项，`⌘⇧B` | 大号加粗按钮，标题带数量与待复习数 | 否 |
| 开始/停止 | 一行菜单项 | 带说明文字的大按钮（“Hover a word to begin”） | 否 |
| Word meaning / Whole sentence | 收在子菜单 “Reading options” 里 | 直接平铺为两个复选框 | 否 |
| 快捷键提示 | 子菜单里的只读文本行 | 卡片底部的提示段落 | 否 |
| 错误 | 一行只读文本 | 红字 + Retry 按钮 | 否 |
| 权限引导 | “Set up screen reading” / “Enabled it? Relaunch” | 无（Windows 不需要屏幕录制授权） | **是** |
| 次序 | Word Book → News → 卡片 → 分隔 → 开始/停止 → 阅读选项 → 分隔 → Settings → Quit | 同样的项目，但 “Reading controls…” 是 Windows 独有项 | 部分 |

## 2. 设置窗口

| 项目 | Mac (`SettingsView.swift`) | Windows (`SettingsShell.cs` + `SettingsPanel.cs`) | 是否系统导致 |
|---|---|---|---|
| 结构 | 单页长滚动 `Form`，分组标题 | 左侧 210px 导航栏 + 右侧单页，标题 28pt | 否 |
| 分组 | Languages & packs, Translation, Reading, News, Shortcuts, What you have picked up, Local engines, Contextual meanings, Access（9 组） | 同上 + **Appearance**（10 组）；“What you have picked up” 在导航里改名 “Learning profile” | 否 |
| 主题 | 跟随系统，无设置项 | 可选 System / Light / Dark | 否 |
| 声音 | 只读显示当前系统语音 + 引导去系统设置下载增强语音 | 下拉选择 Danish neural / Windows 语音 + Try voice / Install | 部分（语音来源不同，但 UI 可以统一为“下拉 + 试听”） |
| Access 页 | 打开屏幕录制设置 | 打开 Windows 语言设置 | **是**（内容不同，位置可统一） |

## 3. Word Book

两边都是 “Words / Read something new · internet” 两页、搜索 + All/Learning/Known 筛选 + Export + Review。
差异：Mac 用分段 Picker 切页、条目操作用右侧详情按钮；Windows 用 TabControl、条目操作在右键菜单，
到期显示文案也不同（“Due now / Next …” vs “Ready to review / In N days”）。都不是系统导致的。

## 4. 悬浮气泡（Overlay）

| 项目 | Mac (`OverlayRootView.swift`) | Windows (`OverlayCard.cs`) |
|---|---|---|
| 材质 | Liquid Glass 毛玻璃，圆角 12/14 | 纯色面板，圆角 8 |
| 字号 | 单词 15 semibold rounded，释义 11–12 | 释义 16 / 原词 12（直接释义时互换） |
| 按钮 | Knew / Don’t know / Pin | Known / Don't know / Pin（措辞不同） |
| 加载文案 | “No local meaning yet” / “Translating locally…” | “Looking up locally…” / “Local meaning unavailable” |
| 窗口行为 | `NSPanel`，`.statusBar` 层级，标记层 `ignoresMouseEvents` | 分层窗口 `WS_EX_LAYERED|NOACTIVATE|TOOLWINDOW`，标记层 `WS_EX_TRANSPARENT` |

窗口行为（不抢焦点、穿透点击、置顶）是系统 API 差异，应留在原生层；卡片内容、字号、措辞应统一。

## 5. 统一方案要点

1. 托盘统一为**一个共享弹出面板**（Windows 现有卡片的结构），Mac 菜单栏图标点击也弹出同一面板；
   原生菜单只保留最小的右键菜单（Word Book / 开始停止 / Settings / Quit），两边一致。
2. 设置统一为**左侧导航 + 单页**，10 个分组两边相同；系统专属的只有 Access 页的内容。
3. 气泡卡片统一字号、措辞（建议用 Mac 的 “Knew / Don’t know”，与 Word Book 复习按钮一致），
   材质用“半透明 + 系统可用时模糊”，由原生层决定能否模糊。
4. 共享 UI 只依赖接口（见 `Babelstaarnet.Ui.Contracts`），学习引擎由另一条线在 `Babelstaarnet.Core` 里重写，
   通过 `ILearningSnapshotSource` 接入，UI 不碰学习逻辑。
