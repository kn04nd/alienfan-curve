# Web dashboard

The dashboard is `wwwroot/index.html`, a single file with inline CSS and vanilla JavaScript, embedded into the exe and served at `/`. It has no build step and no external requests.

## Layout

| Section | Content |
|---|---|
| Header | Device summary; pills for the current controller (preset / fixed / BIOS profile), the failsafe, and connection status |
| Live cards | One card per sensor (temperature, smoothed value) and one per fan (RPM, output % meter, raw boost, input temperature and source) |
| Control card | Mode switch (**Curve / Fixed / BIOS profile**) and the panel for the selected mode |
| History | Two line charts covering the last 10 minutes: temperatures (°C) and fan speeds (RPM) |
| Advanced settings | The `control` section of the config, plus the autostart toggle |

### Curve panel

- **Preset bar:**
  - choosing a preset in the select activates it immediately;
  - "Save as new" copies the active preset, using the typed name or "<name> (copy)";
  - "Rename" renames the active preset;
  - "Delete" removes it, and is disabled while only one preset remains.
- **Fan tabs:** pick which fan's curve you are editing.
- **Temperature source:** Average / Hottest / one specific sensor.
- **Same curve for both fans:** while checked, every edit (points and source) is copied to all fans of the preset. It starts checked when the curves are already identical.
- **Curve editor (SVG):**
  - X axis 20–100 °C, Y axis 0–100%;
  - drag a point to move it (snaps to 1 °C / 1%, and can't cross its neighbours);
  - double-click empty space to add a point;
  - right-click a point to remove it (at least 2 points must remain);
  - the dashed line is the other fan's curve, shown when the curves are not linked;
  - the vertical dotted line and white dot show where the fan is right now: input temperature → current output. The output trails the curve while ramping or holding inside the hysteresis band.

### Fixed panel

One slider per fan, from 0 to 100%. With "Move both together" checked, all sliders move as one.

### BIOS profile panel

One button per profile the BIOS reported, sorted from quiet to loud. Clicking a button switches to BIOS mode with that profile.

## Data flow

```mermaid
sequenceDiagram
    participant UI as Browser
    participant API as FanCurve API
    UI->>API: GET /api/info, /api/config, /api/history
    loop every 1 s
        UI->>API: GET /api/state
        API-->>UI: ControllerState
        UI->>UI: append to history, re-render cards, charts, curve marker
    end
    UI->>UI: user edits (drag, select, slider)
    UI->>API: PUT /api/config (debounced)
    API-->>UI: normalized AppConfig
```

- The page keeps a **working copy** of the config. Every edit mutates that copy, re-renders, and schedules a save:
  - 0 ms for discrete actions (clicks, selects, drag end);
  - about 200–250 ms for continuous ones (sliders, source changes).
- The server's normalized config replaces the working copy after each save, unless a drag is in progress. A save that fires mid-drag is skipped, and the drag-end save sends the final state.
- The "saving… / saved / save failed" indicator next to the mode switch reflects the last `PUT`.
- History is preloaded from `/api/history`, so the charts are full on open, then extended from each `/api/state` poll and capped at 600 samples.

## Charts

Both history charts follow the same rules:

- **One y-axis per chart.** Temperature and RPM are separate charts, never a dual axis.
- **Colors follow identity, not rank.** Slot 1 (blue) is the CPU sensor and the CPU fan; slot 2 (orange) is the GPU sensor and the GPU fan. The same colors appear on the live cards, fan tabs and legends.
- A legend is always shown, and the latest value is printed at the end of each line. When two end labels would overlap, they are pushed apart.
- Hovering shows a crosshair and a tooltip with the timestamp and every series value at that sample.
- Fixed y ranges: 20–100 °C and 0–7000 RPM. Lines don't rescale as values move.

## Theming

Colors are CSS custom properties on `:root`. There is a light set and a dark set:

- `@media (prefers-color-scheme: dark)`, guarded by `:root:not([data-theme="light"])`, follows the OS setting;
- `:root[data-theme="dark"]` forces dark.

Series colors come from a palette validated for color-vision deficiency on both surfaces. Text always uses text tokens, never a series color.

## Accessibility

- Mode buttons use `aria-pressed`, fan tabs use `role="tab"` and `aria-selected`, and fan meters are `role="meter"` with values.
- The live card region is `aria-live="polite"`.
- Identity never relies on color alone: every swatch sits next to a text label.
- The layout works down to phone width. Cards and charts reflow and slider rows stack.

## Changing the UI

1. Edit `wwwroot/index.html`.
2. Rebuild (`dotnet build`); the file is embedded at compile time.
3. Restart FanCurve.

For faster iteration, you can serve the file from disk instead of the embedded resource. In `Program.cs`, temporarily replace the `/` handler with `Results.File(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot", "index.html"), "text/html")`.
