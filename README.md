# FanCurve

[![Build](https://github.com/kn04nd/alienfan-curve/actions/workflows/build.yml/badge.svg)](https://github.com/kn04nd/alienfan-curve/actions/workflows/build.yml)
[![Latest release](https://img.shields.io/github/v/release/kn04nd/alienfan-curve)](https://github.com/kn04nd/alienfan-curve/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**Custom fan curves for Alienware laptops. No Alienware Command Center required.**

FanCurve talks directly to the BIOS thermal interface that AWCC uses under the hood. It lets you draw your own temperature → fan speed curve for the CPU and GPU fans, from a clean local web dashboard.

![FanCurve dashboard](docs/images/dashboard.png)

Built and tested on an **Alienware m15 R3** (BIOS 1.30.0). It should work on any Alienware laptop whose BIOS exposes the AWCC WMI interface (`root\WMI AWCCWmiMethodFunction`), which covers most models since about 2019.

## Features

- **Drag-and-drop fan curves.** Edit points on a live graph: double-click to add a point, right-click to remove one. A marker shows where each fan sits on its curve right now.
- **Per-fan curves.** Give the CPU and GPU fans their own curves, or link them into one.
- **Pick the input temperature.** Drive each fan from the average of CPU and GPU, the hottest sensor, or a single sensor.
- **Presets.** Ships with Quiet, Balanced and Performance; save, rename and delete your own.
- **Three modes:**
  - **Curve:** your curves drive the fans.
  - **Fixed:** constant speed per fan, set with sliders.
  - **BIOS profile:** one-click switch back to the factory profiles (Quiet, Cool, Balanced, Performance, …).
- **Smooth, not twitchy.** Temperature smoothing, a hysteresis band and separate ramp-up and ramp-down rates. The fans stop hunting up and down around a breakpoint.
- **Failsafe.** If any sensor reaches the safety limit (95 °C by default), both fans go to 100%, whatever mode you're in.
- **Live monitoring.** Temperatures, RPM and boost, with 10 minutes of history charts.
- **Tray icon.** It shows the hottest temperature as a color-coded number. Quitting from the tray hands control back to the BIOS.
- **Starts with Windows**, silently, with no UAC prompt at logon (it registers a Task Scheduler task).
- **Survives sleep and hotkeys.** If the `Fn` thermal hotkey, resume from sleep or another tool switches the profile, control is re-applied on the next tick.
- **Tiny and local.** One exe with a single dependency (`System.Management`). The dashboard is served only on `127.0.0.1` and has no internet access or telemetry.

## How fan control works on these laptops (read this)

Alienware BIOSes don't accept a target RPM. They expose a per-fan **boost** value from 0 to 255, which is added on top of the BIOS's own fan curve for the active thermal profile. Boost only takes effect in the **Custom** profile, so FanCurve switches to Custom while your curves are in charge.

In practice:

- **0% in FanCurve is not "fan off".** It means "boost 0": the fan follows the BIOS base curve of the Custom profile. That curve is low (well under 3000 RPM at idle on the m15 R3), so you still get a wide range.
- **100% is boost 255, full speed.** On the m15 R3 that is about 6900 RPM, faster than the factory Performance profile (about 5800 RPM).
- **Nothing can push a fan *below* the BIOS curve.** That is a firmware limit, and it applies to every tool that uses this interface.

Measured on the m15 R3:

| Boost | 0 (idle) | 75 | 100 | 150 | 200 | 255 |
|---|---|---|---|---|---|---|
| RPM ≈ | < 2900 | 4000 | 5000 | 5900 | 6600 | 6900 |

The full protocol, with sources, is in [docs/awcc-protocol.md](docs/awcc-protocol.md).

## Install

### Download (recommended)

1. Download **`FanCurve.exe`** from the [latest release](https://github.com/kn04nd/alienfan-curve/releases/latest). It is a single self-contained file: no installer, and no .NET install needed.
2. Close Alienware Command Center / Alienware Control Center, and any other fan tool such as alienfan-tools. They write the same BIOS registers, and two controllers will fight each other.
3. Run `FanCurve.exe` and approve the UAC prompt. The dashboard opens at <http://127.0.0.1:5577>.
4. Optional: turn on **Start with Windows** under *Advanced settings*, so it starts silently in the tray at every logon.

> The exe is not code-signed, so Windows SmartScreen may show "Windows protected your PC" on first run. Click **More info → Run anyway**. Each release also ships a `FanCurve.exe.sha256` you can compare against `(Get-FileHash FanCurve.exe).Hash`.

Requirements: Windows 10 or 11 (x64), an Alienware laptop with the AWCC WMI interface, and administrator rights (the BIOS interface refuses non-admin callers).

### Build from source

Needs the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/kn04nd/alienfan-curve.git
cd alienfan-curve
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
.\publish\FanCurve.exe
```

## Usage

1. **Pick a mode** at the top of the control card: *Curve*, *Fixed* or *BIOS profile*.
2. In **Curve** mode:
   - choose a preset, and a fan tab if the curves aren't linked;
   - drag the points; changes apply within a second and are saved automatically;
   - use *Temperature source* to choose which reading feeds the curve.
3. Tune the feel under **Advanced settings**:

   | Setting | Default | What it does |
   |---|---|---|
   | Hysteresis | 4 °C | How far it must cool before a fan slows down |
   | Ramp up | 15 %/s | How fast fans speed up |
   | Ramp down | 3 %/s | How fast fans slow down |
   | Temperature smoothing | 0.35 | Filters out short spikes (1 = raw readings) |
   | Safety limit | 95 °C | Fans go to 100% at or above this |
   | Profile on exit | Balanced | BIOS profile restored when you quit |
   | Start with Windows | off | Launches hidden in the tray at logon |

4. Close the browser tab whenever you like: FanCurve keeps running in the tray. Double-click the tray icon to reopen the dashboard. Use **Quit** in the tray menu to stop it and give control back to the BIOS.

Settings are stored in `%APPDATA%\FanCurve\config.json`. See [docs/configuration.md](docs/configuration.md).

## Documentation

| Doc | Covers |
|---|---|
| [docs/architecture.md](docs/architecture.md) | Components, startup, HTTP API, security model, failure modes |
| [docs/awcc-protocol.md](docs/awcc-protocol.md) | The BIOS WMI interface: op codes, ids, boost semantics, measurements |
| [docs/control-loop.md](docs/control-loop.md) | Smoothing, curve evaluation, hysteresis, ramping, failsafe, restore |
| [docs/configuration.md](docs/configuration.md) | Every config field, defaults, validation rules |
| [docs/web-ui.md](docs/web-ui.md) | The dashboard: layout, editor interactions, data flow, charts |
| [docs/development.md](docs/development.md) | Building, publishing, debugging, adding new models |

## FAQ

**Is this safe for my laptop?**
FanCurve can only *add* fan speed on top of the BIOS curve; it can't make the fans slower than the firmware allows. The BIOS keeps its own thermal protection (throttling and shutdown) regardless. On top of that, FanCurve has a failsafe that forces 100% at a configurable temperature. Even so, this is unofficial software that talks to your firmware: use it at your own risk.

**What happens if FanCurve crashes or I kill it?**
The fans stay at their last boost in the Custom profile until FanCurve starts again, you press the thermal hotkey, or you reboot. The BIOS base curve still applies underneath, so the fans never go *slower* than the BIOS wants.

**Why does it need admin?**
The BIOS WMI class denies access to non-elevated processes. The "Start with Windows" option uses Task Scheduler with highest privileges, so you won't see a UAC prompt at every logon.

**Can other devices on my network open the dashboard?**
No. The server binds to `127.0.0.1` only and rejects requests whose `Host` header isn't `127.0.0.1` or `localhost`.

**My model isn't an m15 R3. Will it work?**
Probably, if the AWCC WMI class exists. Check from an elevated PowerShell:
`Get-CimClass -Namespace root\WMI -ClassName AWCCWmiMethodFunction`.
If fans or sensors show up with generic names, or boost behaves differently, please open an issue with your model and BIOS version ([how to probe](docs/development.md#adding-support-for-another-model)).

## Acknowledgements

- The Linux kernel `alienware-wmi` driver (`drivers/platform/x86/dell/alienware-wmi-wmax.c`), for documenting the AWCC thermal interface.
- [T-Troll/alienfx-tools](https://github.com/T-Troll/alienfx-tools), for years of reverse engineering of Alienware fan control.

## Disclaimer

FanCurve is an independent project and is not affiliated with, endorsed by, or supported by Dell or Alienware. "Alienware" is a trademark of Dell Inc. Use at your own risk.

## License

[MIT](LICENSE)
