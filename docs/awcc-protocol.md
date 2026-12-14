# The AWCC WMI thermal protocol

The BIOS of recent Alienware laptops exposes its fans, temperature sensors and thermal profiles through a WMI class. Alienware Command Center (AWCC) drives the fans through this class, and FanCurve does the same. This document describes the parts FanCurve uses, along with what was measured on an Alienware m15 R3.

## Where it lives

| | |
|---|---|
| Namespace | `root\WMI` |
| Class | `AWCCWmiMethodFunction` |
| WMI GUID | `A70591CE-A997-11DA-B012-B622A1EF5492` |
| ACPI device | `\_SB.AMW1.WMAX` on the m15/m17 family |
| Access | **Administrator only.** Non-elevated callers get "Access denied". |

Every method takes one `uint32` input named `arg2` and returns one `uint32` named `argr`. You can list the methods from PowerShell:

```powershell
(Get-CimClass -Namespace root\WMI -ClassName AWCCWmiMethodFunction).CimClassMethods
```

On the m15 R3 (BIOS 1.30.0) the relevant ones are:

| Method | WMI method id | Purpose |
|---|---|---|
| `GetFanSensors` | 0x13 | Which temperature sensor(s) a fan is tied to |
| `Thermal_Information` | 0x14 | Read-only queries: counts, ids, temperatures, RPM, boost, profile |
| `Thermal_Control` | 0x15 | Writes: activate a thermal profile, set fan boost |

The m15 R3 has **no `GameShiftStatus` method**, so G-Mode is not available through this interface on this model.

## Argument packing

The 32-bit argument packs four bytes, little-endian:

```
bits  0..7   operation
bits  8..15  arg1   (usually a fan, sensor or profile id)
bits 16..23  arg2   (e.g. a boost value or an index)
bits 24..31  arg3   (unused for thermal methods)
```

```csharp
uint packed = (uint)(op | arg1 << 8 | arg2 << 16);
```

Examples:

| Call | Packed |
|---|---|
| Temperature of sensor `0x01` | `0x00000104` |
| Activate the Custom profile (`0x00`) | `0x00000001` |
| Set fan `0x32` boost to 50 | `0x00323202` |

**Failure codes:** `0xFFFFFFFF` and `0xFFFFFFFE`. `Awcc.Call` maps both to `null`.

## Thermal_Information operations

| Op | Name | arg1 | Returns |
|---|---|---|---|
| `0x02` | System description | – | Four counts, one per byte (below) |
| `0x03` | Resource id at index | index | Resource id; the low byte is the id |
| `0x04` | Temperature | sensor id | °C (whole degrees) |
| `0x05` | Fan RPM | fan id | RPM |
| `0x06` | Fan speed percent | fan id | Not implemented on the m15 R3 (always 0) |
| `0x08` | Fan min RPM | fan id | On the m15 R3 this returned 0 |
| `0x09` | Fan max RPM | fan id | Unreliable on the m15 R3 (returned the current RPM) |
| `0x0B` | Current profile | – | Profile id (low byte) |
| `0x0C` | Fan boost | fan id | Current raw boost, 0–255 |

### System description (op `0x02`)

```
byte 0: number of fans
byte 1: number of temperature sensors
byte 2: number of "unknown" resources
byte 3: number of thermal profiles
```

The m15 R3 returns `0x05000202`: 2 fans, 2 sensors, 0 unknown, 5 profiles.

### Resource ids (op `0x03`)

Resources are listed in a fixed order: fans, then sensors, then unknown resources, then profiles. To enumerate them, call op `0x03` with an index running from `0` to `sum(counts) - 1`:

| Index range | Kind |
|---|---|
| `0 .. fans-1` | fan ids |
| `fans .. fans+sensors-1` | sensor ids (bit 8 is set as a "sensor" flag; mask with `0xFF`) |
| `fans+sensors+unknown ..` | profile ids |

On the m15 R3:

| Index | Raw | Meaning |
|---|---|---|
| 0 | `0x032` | CPU fan |
| 1 | `0x033` | GPU fan |
| 2 | `0x101` | CPU sensor (`0x01`) |
| 3 | `0x106` | GPU sensor (`0x06`) |
| 4 | `0x0A3` | Quiet |
| 5 | `0x0A0` | Balanced |
| 6 | `0x0A1` | Balanced Performance |
| 7 | `0x0A4` | Performance |
| 8 | `0x0A2` | Cool |

The Linux driver warns that some BIOSes report more profiles than they actually list. Stop the enumeration at the first failure code. `Awcc.Discover` does this.

## GetFanSensors

| Op | arg1 | arg2 | Returns |
|---|---|---|---|
| `0x01` | fan id | – | Number of sensors tied to the fan |
| `0x02` | fan id | index | Sensor id (low byte) |

On the m15 R3, fan `0x32` maps to sensor `0x01` (CPU) and fan `0x33` maps to sensor `0x06` (GPU). FanCurve uses this mapping to name the fans and to offer per-sensor temperature sources.

## Thermal_Control operations

| Op | Name | arg1 | arg2 |
|---|---|---|---|
| `0x01` | Activate profile | profile id | – |
| `0x02` | Set fan boost | fan id | boost (0–255) |

Both return `0` on success.

### Thermal profiles

| Id | Name | Notes |
|---|---|---|
| `0x00` | Custom | Every model supports it; required for manual boost to take effect |
| `0x96`–`0x99` | Legacy Quiet / Balanced / Balanced Perf / Performance | Older models |
| `0xA0` | Balanced | "USTT" family (the m15 R3 uses this family) |
| `0xA1` | Balanced Performance | |
| `0xA2` | Cool | |
| `0xA3` | Quiet | |
| `0xA4` | Performance | |
| `0xA5` | Low Power | Not present on the m15 R3 |
| `0xAB` | G-Mode | Needs `GameShiftStatus`; not present on the m15 R3 |

A machine has either the Legacy set or the USTT set, never both.

## What "boost" means

Boost is **not** a target RPM and **not** a PWM duty cycle. It is an offset the BIOS adds on top of its own curve for the active profile:

- **Boost 0** leaves the fan on the BIOS curve.
- **Higher boost** pushes the fan toward its maximum.

The Linux driver describes the relation as roughly `pwm = base + boost/255 × (max − base)`.

Two consequences:

1. **You cannot slow a fan below the BIOS curve.** The only way to get a lower floor is a profile with a lower base curve.
2. **In the Custom profile the base curve is very low**, so in practice boost covers almost the whole range, from near idle to full speed.

### Measurements on the m15 R3

Both fans were set to the same boost in the Custom profile, and each value was held for about 9 seconds. Fans ramp physically over several seconds, so the readings near the start still include spin-down from the previous (Performance) state.

| Profile / boost | CPU fan RPM | GPU fan RPM |
|---|---|---|
| Performance (`0xA4`), boost 0, idle | 5800 | 5900 |
| Custom, boost 0 (after 12 s, still falling) | 4600 | 4700 |
| Custom, boost 25 | 3600 | 3900 |
| Custom, boost 50 | 2900 | 2900 |
| Custom, boost 75 | 4000 | 4000 |
| Custom, boost 100 | 5000 | 5000 |
| Custom, boost 150 | 5900 | 5900 |
| Custom, boost 200 | 6600 | 6500 |
| Custom, boost 255 | **6900** | **6800** |

Conclusions:

- **The boost range on this model is the full 0–255.** RPM keeps rising all the way to 255.
- **Boost 255 is faster than the Performance profile** (6900 vs 5800 RPM).
- The idle floor in Custom with boost 0 is below 2900 RPM. The exact floor was not measured; the fans were still spinning down.

FanCurve maps its 0–100% scale linearly onto boost 0–255 (`raw = round(pct × 2.55)`).

## Behavior notes and gotchas

- **The profile can change under you.** The `Fn` thermal hotkey, sleep/resume and other tools can switch the profile away from Custom, and boost writes are then ignored. FanCurve reads the profile every tick and switches back to Custom when it is in curve or fixed mode.
- **Sleep.** The Linux driver zeroes boost before suspend and restores it after resume. FanCurve listens for `PowerModes.Resume` and forces a full re-apply on the next tick.
- **Conflicting software.** AWCC, Dell Client Management Service, Dell Tech Hub or alienfan-tools all write the same registers. Run only one fan controller at a time.
- **No BIOS keep-alive observed.** Boost written once stayed in place during testing. FanCurve still reads boost back every tick and rewrites it when it differs.
- **Bogus temperatures.** Some BIOSes occasionally return values in the thousands. FanCurve discards anything above 150 °C and keeps the last good reading.
- **Call cost.** Each WMI call takes a few milliseconds. One tick makes about 8 reads plus any writes, which is negligible at a 1 s poll.

## Trying it by hand

Read-only, from an elevated PowerShell:

```powershell
$awcc = Get-CimInstance -Namespace root\WMI -ClassName AWCCWmiMethodFunction
function Info($op, $a1 = 0) {
    (Invoke-CimMethod -InputObject $awcc -MethodName Thermal_Information `
        -Arguments @{ arg2 = [uint32]($op -bor ($a1 -shl 8)) }).argr
}
"{0:X8}" -f (Info 0x02)   # system description
Info 0x04 0x01            # CPU temperature
Info 0x05 0x32            # CPU fan RPM
```

## Sources

- Linux kernel, `drivers/platform/x86/dell/alienware-wmi-wmax.c`, and `Documentation/wmi/devices/alienware-wmi.rst`
- T-Troll, [alienfx-tools](https://github.com/T-Troll/alienfx-tools), `alienfan-tools/alienfan-SDK_v2`
- Measurements in this document: Alienware m15 R3, BIOS 1.30.0, December 2026
