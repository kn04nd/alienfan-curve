# The control loop

`FanController` is a hosted `BackgroundService`. Every `pollMs` milliseconds (default 1000) it runs one **tick**. A tick reads the hardware, decides a speed for each fan and writes the boost values. This document walks through a tick and explains why each step exists.

## One tick

```mermaid
flowchart TD
    A[Read every sensor] --> B[Drop bogus values,<br/>keep last good reading]
    B --> C[Exponential smoothing]
    C --> D{Mode?}
    D -- bios --> E[On change: boost 0,<br/>activate BIOS profile]
    D -- manual / curve --> F[Profile != Custom?<br/>activate Custom]
    F --> G{Mode?}
    G -- manual --> H[output = fixed %]
    G -- curve --> I[input temp from source]
    I --> J[Evaluate curve + hysteresis]
    J --> K[Rate-limit toward target]
    H --> L{Any sensor ≥ failsafe?}
    K --> L
    L -- yes --> M[output = 100%]
    L -- no --> N[raw = round output × 2.55]
    M --> N
    N --> O{readback != raw?}
    O -- yes --> P[SetBoost]
    O -- no --> Q[skip write]
    P --> R[Publish state + history]
    Q --> R
    E --> R
```

### 1. Read and clean the temperatures

For every sensor reported by the BIOS:

- `Awcc.Temperature` returns `null` for failure codes and for values above 150 °C.
- When the reading is `null`, the controller reuses the **last good value** for that sensor. One bad read never makes the fans jump.
- The value is then smoothed with an exponential moving average:

```
smoothed = smoothed + α · (raw − smoothed)
```

`α` is the **Temperature smoothing** setting. It defaults to 0.35, and its allowed range is 0.05–1:

- **1** disables smoothing.
- **0.35** at 1 s polling means a sudden 10 °C jump shows up as +3.5 °C, then +5.8, then +7.3, and so on. Short CPU boost spikes (a browser tab opening, a compile starting) barely move the fans, while a sustained load still comes through within a few seconds.

The *raw* temperature, not the smoothed one, is what the failsafe looks at.

### 2. Make sure the right profile is active

| Mode | What the tick enforces |
|---|---|
| `bios` | When the mode or the selected BIOS profile changes, it writes boost 0 to every fan and then activates the selected profile. Otherwise it does nothing, so the BIOS (and the `Fn` hotkey) stay in charge. |
| `manual`, `curve` | When the current profile is not Custom (`0x00`), it activates Custom. This runs every tick, because the profile can change behind our back (hotkey, sleep, another tool). |

### 3. Pick a target speed

**Fixed mode (`manual`):** the target is the percentage configured for that fan, applied immediately with no ramping.

**Curve mode:** the fan's curve has a temperature **source**:

| Source | Input temperature |
|---|---|
| `avg` | Mean of every smoothed sensor (CPU + GPU on the m15 R3) |
| `max` | The hottest smoothed sensor |
| `sensor:<id>` | One specific sensor, e.g. `sensor:1` for the CPU |

The curve is a list of `(t, p)` points sorted by temperature, and it is evaluated by linear interpolation:

- Below the first point, the speed is the first point's `p`.
- Above the last point, it is the last point's `p`.

```csharp
public static double Evaluate(List<CurvePoint> pts, double t)
```

### 4. Hysteresis

A plain curve makes the fan "hunt". When the temperature hovers around a breakpoint, the fan speeds up and slows down every few seconds, and the changing pitch is more annoying than a constant one.

FanCurve uses a band instead of a single line:

```
up   = curve(t)               // speed the curve asks for now
down = curve(t + hysteresis)  // speed we'd drop to, as if it were `hysteresis` °C hotter

if up > output:   target = up      // heating: follow the curve immediately
elif down < output: target = down  // cooling enough: drop, but only to the shifted curve
else:             target = output  // inside the band: hold
```

In effect, the fan **speeds up along the curve, and slows down only along a copy of the curve shifted `hysteresis` °C to the left**. With the default of 4 °C, a fan that reached 50% at 70 °C stays at 50% until the temperature falls to 66 °C.

### 5. Rate limiting

The target is not applied in one step. The output moves toward it by at most:

- **`rampUpPerSec`** (default 15 %/s) when speeding up, so a fan reacts to real load within a few seconds.
- **`rampDownPerSec`** (default 3 %/s) when slowing down, which gives a gentle, barely noticeable spin-down.

The step size is scaled by the real time elapsed since the last tick (`dt`, clamped to 0.1–10 s), so changing the poll interval doesn't change the ramp speeds.

The fans also ramp physically on their own, over roughly 5–10 seconds from idle to full. The software ramp mainly controls how quickly speed *drops*.

### 6. Failsafe

If **any raw sensor reading** is at or above `failsafeTemp` (default 95 °C), every fan's output and target are forced to 100% for that tick. This happens in fixed and curve mode. In BIOS mode the BIOS is responsible.

The dashboard shows a red "Failsafe" pill while it is active. Once the temperature drops below the limit, the fans come down at the normal ramp-down rate.

### 7. Write only what changed

```
raw = round(output × 2.55)   // 0..100 % → boost 0..255
```

The controller reads the fan's current boost back (`Thermal_Information` op `0x0C`) and writes only when:

- the readback differs from `raw` (the value changed, or something else overwrote it), or
- the mode just changed, or a re-apply was requested (resume from sleep).

### 8. Publish

A `ControllerState` snapshot (temperatures, RPMs, boost, output, target, input temperature, mode, profile) is stored for `/api/state`. A compact `HistorySample` is appended to a 600-entry ring buffer (10 minutes at 1 s) for `/api/history`.

## Threading

| Lock | Protects |
|---|---|
| `Awcc._gate` | Every WMI call. `ManagementObject` is not meant for concurrent use, and the BIOS method is not reentrant. |
| `FanController._tickGate` | A whole tick, and `Restore()`. A restore triggered from the tray thread (session ending) never interleaves with a tick that would undo it. |
| `FanController._gate` | The published state and history, read by HTTP handlers. |

`Restore()` also sets `_halted`, so no tick runs after it. The app is shutting down at that point.

## Restoring control on exit

`Restore()` runs on:

- normal shutdown (`StopAsync`, triggered by the tray's Quit item), and
- `SystemEvents.SessionEnding`, which fires on Windows logoff or shutdown.

It writes boost 0 to every fan and activates `exitProfile` (Balanced by default). If the user was already in BIOS mode, nothing is changed.

If the process is killed (Task Manager → End task), restore cannot run. The fans are left in Custom at their last boost until the next start of FanCurve, a profile change via the `Fn` hotkey, or a reboot. The BIOS keeps cooling the machine in all cases: boost only ever *adds* speed on top of the BIOS curve.

## Tuning tips

| Symptom | Try |
|---|---|
| Fans rev up briefly when opening apps | Lower **smoothing** (0.2), or raise the first non-zero point of the curve |
| Fans keep changing pitch at a steady load | Raise **hysteresis** (6–8 °C) |
| Fans take too long to react under gaming load | Raise **ramp up** (25–40 %/s) |
| Spin-down is noticeable | Lower **ramp down** (1–2 %/s) |
| GPU-heavy games heat up while the CPU fan stays quiet | Use the **max** source, or give each fan its own sensor |
