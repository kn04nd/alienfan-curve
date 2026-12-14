# CLAUDE.md

Guidance for Claude Code (and humans) working in this repository.

## What this is

FanCurve is a small Windows app that controls the CPU and GPU fans of Alienware laptops (built and tested on an **Alienware m15 R3**, BIOS 1.30.0) through the BIOS's AWCC WMI interface: the same interface Alienware Command Center uses. It runs elevated, serves a dashboard at `http://127.0.0.1:5577`, sits in the tray, and drives each fan from a user-defined temperature → speed curve.

## Layout

| File | Role |
|---|---|
| `Program.cs` | Entry point: single-instance mutex, hardware discovery, ASP.NET Core minimal API, tray thread |
| `Awcc.cs` | Thin wrapper over `root\WMI AWCCWmiMethodFunction` (`Thermal_Information`, `Thermal_Control`, `GetFanSensors`) and hardware discovery |
| `FanController.cs` | `BackgroundService` control loop: read sensors, smooth, evaluate curve, hysteresis, ramp, failsafe, write boost |
| `Config.cs` | Config model (`AppConfig`, presets, curves, control settings) and `ConfigStore` (load, normalize, atomic save) |
| `Tray.cs` | WinForms `NotifyIcon` with live temperature icon, power/session event hooks |
| `Autostart.cs` | Start-at-logon via a Task Scheduler task (XML) with highest privileges |
| `wwwroot/index.html` | The entire dashboard: vanilla HTML/CSS/JS, embedded into the exe as a resource |
| `app.manifest` | `requireAdministrator`; the WMI class denies non-elevated callers |
| `docs/` | Deep dives; read the relevant one before changing that area |

## Build & run

```powershell
dotnet build -c Release
# The exe requests elevation (UAC). --tray skips opening the browser.
.\bin\Release\net11.0-windows\FanCurve.exe
```

- Target: `net11.0-windows`, WinForms enabled, Web SDK.
- Only one NuGet dependency: `System.Management`.
- A running instance locks the exe. It runs elevated, so stop it with the tray menu ("Quit") or an elevated `Stop-Process -Name FanCurve` before rebuilding.
- Config lives at `%APPDATA%\FanCurve\config.json`.

## Hard facts about the hardware (do not "fix" these)

- **Boost is the only knob.** `Thermal_Control` op `0x02` sets a per-fan boost from 0 to 255. There is no direct RPM or PWM control.
- **Manual boost needs the Custom profile (`0x00`).** The controller re-asserts Custom every tick in curve and fixed mode, because hotkeys, sleep or other tools can switch it.
- **0% is not "off".** Boost 0 means "follow the BIOS base curve of the active profile". In Custom, that base curve is low (under 2900 RPM at idle on the m15 R3).
- **Measured on the m15 R3:** boost 100 gives about 5000 RPM, 200 about 6600 RPM, 255 about 6900 RPM.
- Temperatures above 150 °C are BIOS garbage and are discarded.
- Arguments pack as `op | arg1 << 8 | arg2 << 16`. `0xFFFFFFFF` and `0xFFFFFFFE` are failure codes.

See `docs/awcc-protocol.md` for the full protocol and sources.

## Conventions

- Everything is in English: code, comments, identifiers, UI strings, docs.
- C#: file-scoped namespaces, primary constructors, records for DTOs, `Lock` for synchronization. Keep comments sparse and explain *why*.
- JSON uses web defaults (camelCase). `ConfigStore.Normalize` is the single place that validates and clamps config. Any new setting must be clamped there.
- The dashboard is a single dependency-free HTML file. Colors are CSS tokens on `:root` with light and dark variants. Keep it that way: no build step, no CDN.
- The HTTP server binds to `127.0.0.1` only, and `AllowedHosts` rejects other Host headers as a defense against DNS rebinding. Do not widen either without adding authentication.

## Safety rules when changing control code

- Never leave the fans in a state the BIOS can't recover from on exit. `FanController.Restore()` must set boost to 0 on every fan and activate a real BIOS profile.
- The failsafe (any sensor ≥ `failsafeTemp` → 100%) must apply in every non-BIOS mode.
- WMI calls are serialized by a lock in `Awcc`. Tick and restore are serialized by `_tickGate` in `FanController`. Keep it that way.
