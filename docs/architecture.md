# Architecture

FanCurve is one elevated Windows process with three parts: a WMI hardware layer, a background control loop, and two front ends (a local web dashboard and a tray icon).

```mermaid
flowchart LR
    subgraph Process["FanCurve.exe (elevated)"]
        direction LR
        AWCC["Awcc<br/>WMI wrapper"]
        CTRL["FanController<br/>BackgroundService"]
        STORE["ConfigStore<br/>config.json"]
        API["Minimal API<br/>Kestrel @ 127.0.0.1:5577"]
        TRAY["TrayContext<br/>WinForms, STA thread"]
        AUTO["Autostart<br/>schtasks"]
    end
    BIOS[("BIOS / EC<br/>root\WMI AWCCWmiMethodFunction")]
    UI["Browser<br/>wwwroot/index.html"]

    CTRL -- reads/writes --> AWCC --> BIOS
    CTRL -- reads --> STORE
    API -- state/history --> CTRL
    API -- get/put --> STORE
    API --> AUTO
    TRAY -- state, Reapply, Restore --> CTRL
    UI -- HTTP JSON --> API
```

## Startup sequence

`Program.cs`, top to bottom:

1. **Single instance.** It takes the named mutex `Global\FanCurveAlienware`. If another instance already holds it, it opens the dashboard in the browser and exits. A second launch is a cheap way to bring the UI back.
2. **Hardware discovery.** `new Awcc()` binds to the first `AWCCWmiMethodFunction` instance, and `Discover()` enumerates fans, sensors and profiles. If either step fails (not an Alienware, not elevated, interface missing), it shows a message box and exits. Nothing else runs without hardware.
3. **Config.** `ConfigStore` loads `%APPDATA%\FanCurve\config.json`, normalizes it against the discovered hardware, and writes it back. A config that fails to parse is copied to `config.json.bad` and replaced by defaults.
4. **Web host.** ASP.NET Core minimal API:
   - `ContentRootPath` is pinned to the exe's directory, because Task Scheduler starts the process in `System32`.
   - Logging goes to the debugger only; a `WinExe` has no console.
   - `AllowedHosts` is `127.0.0.1;localhost`.
5. **Controller.** `FanController` is registered as a singleton and as the hosted service, so the API and the tray share the same instance. The first tick runs as soon as the host starts.
6. **Tray.** A dedicated STA thread runs `Application.Run(new TrayContext(...))`. WinForms needs STA and a message pump. The pump is also what delivers `SystemEvents` (power and session notifications).
7. **Browser.** The dashboard opens unless `--tray` was passed (autostart passes it).
8. **Wait.** The main thread waits for host shutdown, which comes from the tray's Quit item calling `IHostApplicationLifetime.StopApplication()`. The host then stops the controller, and `StopAsync` runs `Restore()`.

## Components

### `Awcc` (Awcc.cs)

- A stateless wrapper. Every public method is a single WMI call, serialized by a lock.
- It knows the protocol (op codes, argument packing, failure codes) and the human names of known ids. It knows nothing about curves or policy.
- `Discover()` returns `HardwareInfo`, an immutable record with the fans (each with its linked sensor), the sensors and the profiles. The profiles are sorted from quietest to loudest for display.

See [awcc-protocol.md](awcc-protocol.md).

### `FanController` (FanController.cs)

- Owns all runtime state: smoothed temperatures, last good readings, per-fan output, and the history ring.
- Takes `AppConfig` from the store at the start of every tick. Config changes apply on the next tick with no restart or event plumbing.
- Exposes `State`, `History()`, `Reapply()` and `Restore()`.

See [control-loop.md](control-loop.md).

### `ConfigStore` (Config.cs)

- Holds the current `AppConfig` and persists it atomically (write `config.json.tmp`, then rename).
- `Normalize` is the only validation layer. It clamps numbers, drops unknown fans, adds missing ones, sorts curve points, deduplicates presets and fixes dangling references. The API accepts whatever the browser sends and returns the normalized result, which the UI then adopts.

See [configuration.md](configuration.md).

### HTTP API (Program.cs)

| Method | Path | Body / result |
|---|---|---|
| GET | `/` | The dashboard (embedded `index.html`) |
| GET | `/api/info` | `HardwareInfo`: fans, sensors, profiles |
| GET | `/api/state` | Latest `ControllerState`, or `204` before the first tick |
| GET | `/api/history` | Array of `HistorySample` (up to 600) |
| GET | `/api/config` | Current `AppConfig` |
| PUT | `/api/config` | Full `AppConfig`, returns the normalized config |
| GET | `/api/autostart` | `{ "enabled": bool }` |
| PUT | `/api/autostart` | `{ "enabled": bool }`, returns the resulting state |

All JSON is camelCase. There is no authentication; the safety boundary is the network binding:

- Kestrel listens on `127.0.0.1` only, so nothing on the LAN can reach it.
- Host filtering returns `400` for any `Host` header other than `127.0.0.1` or `localhost`. This blocks DNS-rebinding pages.
- Every mutating endpoint is `PUT` with a JSON body. Browsers always preflight such cross-origin requests, and the server sends no CORS headers, so a random web page can't change fan settings.

### `TrayContext` (Tray.cs)

- The tray icon is a colored disc with the hottest current temperature drawn as a number:

  | Color | Meaning |
  |---|---|
  | Blue | below 75 °C |
  | Orange | 75 °C to 89 °C |
  | Red | 90 °C and above, or failsafe active |

  It is redrawn every 2 s. Each GDI icon handle is freed with `DestroyIcon` to avoid leaking handles.
- The tooltip shows all temperatures and RPMs.
- Double-click, or the "Open dashboard" menu item, opens the browser. "Quit" stops the host, which restores the BIOS profile.
- `PowerModeChanged(Resume)` → `controller.Reapply()`.
- `SessionEnding` → `controller.Restore()`.

### `Autostart` (Autostart.cs)

- An app that requires elevation can't use the `Run` registry key without a UAC prompt at every logon. FanCurve registers a **Task Scheduler** task instead, with `RunLevel = HighestAvailable` and a logon trigger for the current user.
- The task is created from XML rather than `schtasks /SC ONLOGON` flags, because the defaults of those flags would:
  - refuse to start on battery (`DisallowStartIfOnBatteries`),
  - stop the task when the laptop is unplugged (`StopIfGoingOnBatteries`),
  - kill it after 72 hours (`ExecutionTimeLimit`).
- The task starts the exe with `--tray`.

### Dashboard (wwwroot/index.html)

A single file with no dependencies, embedded into the assembly as the resource `index.html`. See [web-ui.md](web-ui.md).

## Why these choices

| Decision | Reason |
|---|---|
| C# / .NET | First-class WMI (`System.Management`), WinForms tray, Task Scheduler, a single self-contained exe. Python or Node would need native WMI bindings plus a separate elevation story. |
| Web UI instead of WinForms/WPF UI | The curve editor and live charts are far easier in SVG/JS, the UI works in any browser, and it can be restyled without recompiling C# logic. |
| Elevated single process | The WMI class requires admin. Splitting into an elevated service plus an unelevated UI would add IPC with no real benefit for a single-user laptop tool. |
| Poll at 1 Hz | BIOS temperatures update about once a second, and fans take seconds to change speed. Faster polling only adds WMI traffic. |
| Embedded HTML | One exe to copy around, with no `wwwroot` folder to lose. It also works with `PublishSingleFile`. |

## Failure modes

| Situation | Behavior |
|---|---|
| Not elevated / not Alienware | Message box at startup, then exit |
| A WMI call throws during a tick | Logged; `state.error` is set (the dashboard shows a red "error" pill); the next tick retries |
| BIOS returns a garbage temperature | The last good value is used |
| Dashboard can't reach the API | The pill turns red with "app not running?"; polling continues |
| Process killed | Fans stay at their last boost in Custom until restart, a hotkey profile change or a reboot. The BIOS curve still applies underneath. |
| Sleep / resume | Re-applies Custom and boost on the first tick after resume |
