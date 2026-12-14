# Development

## Requirements

- Windows 10 or 11, x64
- .NET SDK 11 (`dotnet --list-sdks`)
- An Alienware laptop that exposes `root\WMI AWCCWmiMethodFunction`. The app exits at startup without one.
- Administrator rights. The manifest requests elevation, so every launch shows a UAC prompt.

## Build, run, publish

```powershell
dotnet build -c Release
.\bin\Release\net11.0-windows\FanCurve.exe          # opens the dashboard
.\bin\Release\net11.0-windows\FanCurve.exe --tray   # tray only
```

Single-file build that depends on the installed .NET runtime:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Fully self-contained build (no .NET install needed, about 70 MB):

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The dashboard is an embedded resource, so the published exe is the only file you need.

## The rebuild loop

A running FanCurve instance locks its exe and runs elevated. A normal shell can't kill it. Before rebuilding, either:

- right-click the tray icon → **Quit**, or
- run from an elevated shell: `Stop-Process -Name FanCurve`.

Quitting through the tray also restores the BIOS profile. `Stop-Process` does not; the next launch re-asserts control anyway.

## Poking the API

The API needs no elevation to call, only the app needs to be running:

```powershell
$base = "http://127.0.0.1:5577"
Invoke-RestMethod "$base/api/info"
Invoke-RestMethod "$base/api/state" | ConvertTo-Json -Depth 5

# Switch to a fixed 60% on both fans
$cfg = Invoke-RestMethod "$base/api/config"
$cfg.mode = "manual"; $cfg.manual.'50' = 60; $cfg.manual.'51' = 60
Invoke-RestMethod "$base/api/config" -Method Put -ContentType application/json -Body ($cfg | ConvertTo-Json -Depth 10)
```

## Probing the hardware directly

To explore a model FanCurve hasn't seen yet, use the read-only snippet in [awcc-protocol.md](awcc-protocol.md#trying-it-by-hand), from an elevated PowerShell. Do this with FanCurve closed: both would talk to the same BIOS method, and the controller would overwrite whatever you set.

## Adding support for another model

Most AWCC laptops should work as-is: discovery is driven entirely by the BIOS's own resource list. When something is off, it is usually one of these:

| Symptom | Where to look |
|---|---|
| Fan or sensor shows as "Fan 0x34" / "Sensor 0x03" | Add names in `Awcc.FanName` / `Awcc.SensorName` |
| Profiles missing or unnamed | `Awcc.ProfileName` / `ProfileOrder` (Legacy ids `0x96`–`0x99`) |
| Boost has no effect | The model may need the profile switched differently, or may only accept boost 0–100. Measure as in [awcc-protocol.md](awcc-protocol.md#measurements-on-the-m15-r3). |
| Temperatures jump to absurd values | The 150 °C cutoff in `Awcc.Temperature` |

Please open an issue or a PR with your model, BIOS version and the output of the read-only probe.

## Code style

- English everywhere: identifiers, comments, UI text, docs.
- C# 14 / .NET 11 idioms: file-scoped namespaces, primary constructors, collection expressions, `Lock`.
- Comments explain *why*, not *what*. Most of the "why" in this project is hardware behavior; link to `docs/awcc-protocol.md` rather than repeating it.
- The dashboard stays a single dependency-free file.
