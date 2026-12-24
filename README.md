# Focus Tray

Lightweight Windows system-tray utility built for **hybrid CPUs (P-cores + E-cores)** and people who want **manual, per-app performance allocation**—without ever opening a write handle on your focused app.

Created by **Syllvete** · Licensed under [MIT](LICENSE).

## Why Focus Tray?
Modern laptops and desktops mix fast **Performance cores (P-cores)** with power-saving **Efficiency cores (E-cores)**. Focus Tray lets you keep your active app completely untouched while steering background apps onto E-cores (or lower priority / EcoQoS), and gives you per-app overrides whenever you want manual control.

## Features
- **Zero-touch focused app:** Never opens `PROCESS_SET_INFORMATION` or `PROCESS_SET_QUOTA` on the app you focus.
- **Hybrid P-core / E-core awareness:** Dynamically discovers CPU topology via `GetLogicalProcessorInformationEx` and `GetSystemCpuSetInformation`. Choose between strict E-core affinity or softer CPU Sets globally; on non-hybrid CPUs it falls back cleanly to `BelowNormal` priority + optional EcoQoS.
- **Manual per-app performance allocation:** Expand any app row in the flyout to assign **`Auto`**, **`E-Core`** (or `Low` on non-hybrid CPUs), **`Eco`** (EcoQoS), or **`Always Normal`**, trigger **`Free Up RAM`**, or focus it explicitly.
- **Audio & shell protection:** Protects Windows shell/system processes, common OEM/audio daemons, anti-cheat runtimes, Chromium/Electron `AudioService` subprocesses, and active WASAPI audio streams.
- **Crash recovery:** Snapshots original affinity, priority, CPU-set, and EcoQoS state tagged with kernel `BootTime` and `(PID, CreationTime, ExePath)` so recycled PIDs are never touched after a crash or reboot.
- **Single hotkey toggle:** Default `Ctrl+Alt+F` (configurable in Settings).
- **Zero idle polling:** The 1.5s child-process watcher stops completely while Focus Mode is off and the flyout is closed.
- **One-time startup opt-in:** Never writes to Windows startup silently. On first launch, a small prompt asks whether to enable `Start with Windows` (`Not now` / `Turn on`); you can change it anytime in Settings.

## What It Does NOT Do
- Does **not** require or request Administrator privileges (`asInvoker`), so it cannot throttle elevated/admin processes.
- Does **not** support 32-bit Windows or Windows 10 on ARM64.
- Does **not** map logical processors outside Group 0 (`64+` logical threads).
- Does **not** permanently modify Windows power plans, registry defaults, or game files.

## Measured Footprint (Windows 11 x64, .NET Framework 4.8)
- **Executable size:** `~141 KB` (uses built-in .NET Framework 4.8 — zero bundled runtime)
- **Settled idle CPU:** `0.000%` (measured over 3.0s)
- **Settled idle memory:** `~34–40 MB` working set (`~101 MB` private)
- **Flyout open memory:** `~86 MB` working set (`~123 MB` private)

> **Windows SmartScreen note:** Release builds are unsigned. Downloading `FocusTray.exe` from GitHub Releases may trigger a SmartScreen warning (`More info → Run anyway`), or you can build it directly from source below.

## Compatibility

| Environment | Status | Notes |
| :--- | :--- | :--- |
| Windows 11 x64 | Supported | Acrylic backdrop, rounded corners, border color, `Segoe UI Variable` / `Segoe Fluent Icons`, EcoQoS |
| Windows 10 x64 (1903+) | Graceful fallback *(untested on live Win10)* | Opaque dark flyout surface, skips Win11-only DWM attributes, falls back to `Segoe UI` / `Segoe MDL2 Assets`. EcoQoS requires Win10 1709+. |
| Windows 11 ARM64 | Emulation only *(untested)* | Default build targets `/platform:x64`. |
| Windows 10 ARM64 | Not supported | Win10 ARM only emulates x86, not x64. |
| 64+ logical threads | Partial | Only Group 0 processors are mapped into affinity/CPU-set masks. |

## Build From Source
Requires Windows with **.NET Framework 4.8** and a **Roslyn `csc.exe`** compiler (included with Visual Studio / Build Tools MSBuild component). No NuGet packages or third-party dependencies are used.

```powershell
# Full app -> bin\FocusTray.exe
.\build.ps1

# Core library only -> bin\FocusTray.Core.dll
.\build.ps1 -CoreOnly

# Run core integration checks (affinity, CPU sets, crash recovery, startup guard)
.\build.ps1 -Test

# Optional overrides
.\build.ps1 -Platform AnyCPU
.\build.ps1 -CscPath "C:\path\to\Roslyn\csc.exe"
```

## Architecture
```text
src/
├── Program.cs                  # Single-instance mutex, first-run prompt, tray/UI wiring, shutdown
├── Contracts/
│   └── FocusContracts.cs       # IFocusEngine interface and immutable snapshot DTOs
├── Core/
│   ├── CpuTopologyDetector.cs  # Dynamic P/E-core & CPU Set detection
│   ├── FocusEngine.cs          # State orchestration, policy loop, watcher, crash recovery
│   ├── HotkeyManager.cs        # Global hotkey registration marshaled to UI thread
│   ├── NativeMethods.cs        # Win32 / NT / WASAPI P/Invoke declarations
│   ├── ProcessProtector.cs     # Shell/audio/anti-cheat shields & UWP child resolution
│   ├── ProcessScanner.cs       # Process, window Z-order, and memory scanning (zero WMI)
│   ├── ProcessThrottler.cs     # Constraint application & PID-safe restoration
│   └── StatePersistence.cs     # Atomic JSON settings, active-state, opt-in Run key
└── UI/
    ├── FlyoutStyles.cs         # Reusable templates, dark scrollbar, pills, formatters
    ├── FlyoutWindow.cs         # 400 DIP WPF flyout, inline drawers, settings, keyboard nav
    ├── HudToastWindow.cs       # Non-focus-stealing status toast
    ├── IconCache.cs            # Off-UI-thread cached icon extraction
    ├── StartupOptInDialog.cs   # One-time first-run Start with Windows opt-in prompt
    ├── ThemeTokens.cs          # Dark palette, Win10/11 DWM chrome, working-set trim
    ├── TrayIconHost.cs         # Direct Shell_NotifyIconW (NOTIFYICON_VERSION_4) host
    └── WindowAnchor.cs         # Multi-monitor DPI-aware tray anchor positioning
```

## Releases
`bin/` is gitignored so the repository stays source-only. Pushing a `v*` tag triggers [`.github/workflows/release.yml`](.github/workflows/release.yml), which builds `FocusTray.exe` on `windows-latest` and attaches it to the GitHub Release for 1-click download.

## License
[MIT License](LICENSE) — Copyright (c) 2026 **Syllvete**. Attribution must be preserved when redistributing or modifying this software.
