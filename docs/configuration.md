# Configuration

All settings live in one JSON file:

```
%APPDATA%\FanCurve\config.json
```

The dashboard edits this file through `PUT /api/config`. You can also edit it by hand while the app is stopped. Anything invalid is repaired on the next start; see [Normalization](#normalization).

## Full example

```json
{
  "mode": "curve",
  "biosProfile": 160,
  "manual": { "50": 30, "51": 30 },
  "activePreset": "Balanced",
  "presets": [
    {
      "name": "Balanced",
      "fans": [
        {
          "fanId": 50,
          "source": "avg",
          "points": [
            { "t": 40, "p": 0 }, { "t": 50, "p": 15 }, { "t": 60, "p": 30 },
            { "t": 70, "p": 50 }, { "t": 80, "p": 75 }, { "t": 90, "p": 100 }
          ]
        },
        {
          "fanId": 51,
          "source": "sensor:6",
          "points": [ { "t": 45, "p": 0 }, { "t": 85, "p": 100 } ]
        }
      ]
    }
  ],
  "control": {
    "hysteresis": 4,
    "rampUpPerSec": 15,
    "rampDownPerSec": 3,
    "smoothing": 0.35,
    "pollMs": 1000,
    "failsafeTemp": 95,
    "exitProfile": 160
  }
}
```

Ids are decimal in JSON. On the m15 R3:

- fan `50` = `0x32` (CPU fan), fan `51` = `0x33` (GPU fan)
- sensor `1` = CPU, sensor `6` = GPU
- profile `160` = `0xA0` (Balanced)

## Top-level fields

| Field | Type | Default | Meaning |
|---|---|---|---|
| `mode` | `"curve"` \| `"manual"` \| `"bios"` | `"curve"` | Who controls the fans: the active curve preset, a fixed speed, or the BIOS |
| `biosProfile` | profile id | Balanced | Profile activated in `bios` mode |
| `manual` | map of fan id (string) → percent | 30 each | Fixed speeds used in `manual` mode (shown as "Fixed" in the UI) |
| `activePreset` | string | `"Balanced"` | Name of the preset used in `curve` mode |
| `presets` | array | Quiet, Balanced, Performance | Named sets of per-fan curves |
| `control` | object | see below | Loop tuning and safety |

## Presets and curves

A **preset** has a unique `name` and one `fans` entry per fan.

Each fan entry:

| Field | Meaning |
|---|---|
| `fanId` | The fan this curve drives |
| `source` | Which temperature feeds the curve: `"avg"` (mean of all sensors), `"max"` (hottest sensor), or `"sensor:<id>"` |
| `points` | At least 2 points `{ "t": °C, "p": percent }`. Sorted by `t`, interpolated linearly, flat beyond both ends. |

The percent maps linearly to BIOS boost: `0% → 0`, `100% → 255`. 0% means "no boost": the fan follows the low base curve the BIOS uses in the Custom profile. It does **not** mean the fan stops.

### Built-in presets

They are created only when the config has no presets at all.

| Preset | Points (°C → %) |
|---|---|
| Quiet | 40→0, 60→0, 68→20, 76→45, 85→75, 92→100 |
| Balanced | 40→0, 50→15, 60→30, 70→50, 80→75, 90→100 |
| Performance | 40→20, 50→35, 60→55, 70→75, 78→95, 85→100 |

All three default to the `avg` source for both fans.

## `control`

| Field | Range | Default | Meaning |
|---|---|---|---|
| `hysteresis` | 0–20 °C | 4 | How far the temperature must fall before a fan slows down |
| `rampUpPerSec` | 1–100 %/s | 15 | Maximum speed-up rate |
| `rampDownPerSec` | 0.5–100 %/s | 3 | Maximum slow-down rate |
| `smoothing` | 0.05–1 | 0.35 | EMA factor for temperatures; 1 means no smoothing |
| `pollMs` | 500–5000 ms | 1000 | Tick interval |
| `failsafeTemp` | 70–105 °C | 95 | Any raw sensor at or above this forces 100% |
| `exitProfile` | profile id | Balanced | BIOS profile restored when FanCurve quits |

[control-loop.md](control-loop.md) explains how each of these acts on the fans.

## Normalization

`ConfigStore.Normalize` runs on load and on every `PUT`. The file on disk is therefore always valid, and the UI always gets back what the controller will actually use.

- An unknown `mode` becomes `"curve"`.
- Every `control` number is clamped to its range.
- A `biosProfile` or `exitProfile` the hardware doesn't have becomes Balanced (or the first available profile).
- Every fan gets a `manual` entry, clamped to 0–100.
- Presets:
  - blank names are dropped, names are trimmed, and duplicate names keep only the first preset;
  - an empty list is replaced by the built-in presets.
- Fan curves in each preset:
  - curves for fans that don't exist are removed;
  - missing fans get the Balanced curve;
  - an invalid `source` becomes `"avg"`.
- Curve points:
  - clamped to 0–110 °C and 0–100%, then rounded to whole numbers;
  - de-duplicated by temperature and sorted;
  - a curve with fewer than 2 points gets the Balanced curve.
- An `activePreset` that doesn't exist becomes the first preset.

If the file isn't valid JSON at all, it is copied to `config.json.bad` and replaced by defaults.

## Autostart

Autostart is not stored in `config.json`. Its state is the existence of the Task Scheduler task **"FanCurve Alienware"**. To inspect or remove it by hand:

```powershell
schtasks /Query  /TN "FanCurve Alienware" /XML
schtasks /Delete /TN "FanCurve Alienware" /F
```

## Resetting everything

1. Quit FanCurve from the tray.
2. Delete `%APPDATA%\FanCurve\config.json`.
3. Start FanCurve again; defaults are regenerated.
