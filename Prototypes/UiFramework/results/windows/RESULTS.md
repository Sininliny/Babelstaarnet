# Windows results: Avalonia vs MAUI vs the current WPF app (2026-12-13)

PC: AMD Ryzen 9 6900HS (8 cores / 16 threads), 31.3 GB RAM, Windows 11 Pro build 26300.
.NET SDK 10.0.401, runtime 10.0.12. Release builds. The repo sits on **E: (exFAT)**. About 12–18 % background CPU load from other programs during the runs.
Each number is the median of 3 runs. The raw JSON is in this folder.

| Metric | Avalonia (after fix) | Avalonia (original, acrylic) | MAUI (WinUI 3) | WPF app (baseline) |
|---|---|---|---|---|
| Startup to first window, ms | **1765** (1765 / 1765 / 1985) | 5763 (31372 / 2208 / 5763) | 5085 (22341 / 4008 / 5085) | 1393 (1393 / 1381 / 1675)¹ |
| Working set, MB | 146.0 | 145.9 | 165.8 | 190.0 (at 10 s) |
| Private, MB | 90.0 | 90.3 | 74.7 | 98.6 (at 10 s) |
| Overlay update p50 / p95, ms | 5.97 / 6.40 | 5.95 / 6.64 | 0.005 / 0.018² | n/a |
| Idle CPU, % (30 s) | 0.003 | 0.007 | 0.137 | 0.003 |

¹ The WPF numbers come from an outside script (`Get-Process` plus polling for the first visible window), not from PerfProbe. The WPF app's first window is its Settings window (1100×900), because local engines/OCR are not set up on this PC. The first WPF launch (cold) showed no window within 10 s and is left out. Runs 2–4 are used.
² The MAUI overlay latency is **not valid**: there is no frame callback, and the `Dispatcher.Dispatch` stand-in finishes almost at once (microseconds). This is not frame latency. Do not compare it with Avalonia.

Startup noise: the first launch of each new binary took 22–31 s, and the Avalonia (acrylic) build varied from 2.2 to 8.8 s on warm runs (`perf-avalonia-acrylic-*.json`, runs 4–6 were 8.8 / 7.6 / 6.1 s). The same acrylic build copied to C: (NTFS) started in 4.0 / 2.6 / 2.1 s. So exFAT, probably together with Defender rescans, adds seconds. After the transparency fix, the Avalonia build started in a steady 1.8–2.0 s from E:. I can't tell how much of that improvement comes from dropping acrylic and how much is chance.

## Functional check (demo mode, no input)

| | Avalonia | MAUI |
|---|---|---|
| Overlay ex-style | LAYERED, NOACTIVATE, TOPMOST, TOOLWINDOW; TRANSPARENT toggles every 5 s as designed (`functional-avalonia.txt`) | LAYERED, TRANSPARENT, NOACTIVATE, TOPMOST, TOOLWINDOW, all the time (no toggle in MAUI demo) |
| Tray icon | Registered (Shell_NotifyIconGetRect, uID 1 on the Avalonia message window) | `TrayHost.Install` runs without error (checked with a temporary log) and the H.NotifyIcon host window exists. H.NotifyIcon registers by a GUID I can't read from outside, so the shell query could not confirm the icon itself. **Not confirmed visually** |
| Settings window | `--settings` opens it, screenshot `avalonia-settings.png` | The new `--settings` flag opens it, screenshot `maui-settings.png`. (A first check missed it because a freshly built binary takes 20–30 s on its first start) |
| Screenshots | `avalonia-overlay.png`, `avalonia-settings.png`, plus `*-before-fix.png` | `maui-overlay.png`, `maui-settings.png` |

MAUI bubble problems you can see in `maui-overlay.png` (not fixed):
- A white 1 px rectangular border stays around the whole window, even with `SetBorderAndTitleBar(false, false)`.
- The card looks much more see-through than its 90 % alpha, so whatever is behind it shows through the text.
- In dark mode the text is white on the light card, the same contrast bug Avalonia had (Avalonia is now fixed).
- The settings window has no title text in its title bar.

## Fixes made
- **MAUI build**: MAUI 10.0.20 pins the WindowsAppSDK 1.7 meta-package, while WinUIEx 2.9 pulls the 1.8 parts. The MSIX targets then fail with an error about `CustomBeforeMicrosoftCommonTargets`. Fixed by referencing `Microsoft.WindowsAppSDK 1.8.*` for Windows. Also fixed `IActivationState`, which is in `Microsoft.Maui`, not `ApplicationModel`.
- **Avalonia bubble**: `TransparencyLevelHint` asked for AcrylicBlur first. On Windows 11 that paints a dark blurred box over the whole window around the card (see `avalonia-overlay-before-fix.png`). It now asks for Transparent only. In dark mode the card text was white on a near-white card, so the overlay is now pinned to the light theme.
- **MAUI**: added a `--settings` smoke flag, the same as Avalonia's.
- WPF baseline: `pwsh` (PowerShell 7) is not installed and the pre-build step calls it. I built with a temporary `pwsh.cmd` shim that calls Windows PowerShell 5.1. Nothing was installed. Running `dotnet workload install maui` was not needed, because `maui-windows` was already installed by Visual Studio.

Build warnings: none for Avalonia or WPF. MAUI gave 5 MSB4011 "imported again" warnings before the WindowsAppSDK pin and none after it.

## Open
- The MAUI tray icon is not confirmed visually (look in the notification-area overflow), and the MAUI bubble problems listed above are not fixed.
- A valid MAUI overlay-latency measurement is still needed (for example `CompositionTarget.Rendering` on WinUI).
