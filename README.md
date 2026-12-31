<div align="center">

<h1>RcsFxLimiter</h1>

<p>Zero-physics-impact RCS audio and plume rate limiter with attack-hold-release smoothing for Kerbal Space Program 1.12.5 stock FX and Waterfall.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-1.1.0-0284c7?style=flat-square" alt="Version 1.1.0">
  <img src="https://img.shields.io/badge/.NET-4.7.2-1e293b?style=flat-square" alt=".NET 4.7.2">
  <img src="https://img.shields.io/badge/Harmony-2.x-334155?style=flat-square" alt="Harmony 2">
  <img src="https://img.shields.io/badge/license-MIT-15803d?style=flat-square" alt="License MIT">
</p>

<p>
  <a href="#overview">Overview</a> |
  <a href="#how-it-works">How it works</a> |
  <a href="#configuration">Configuration</a> |
  <a href="#architecture-and-performance">Architecture</a> |
  <a href="#installation">Installation</a> |
  <a href="#building-from-source">Build</a>
</p>

</div>

## Overview

KSP's SAS PID controller stabilizes attitude by sending single-frame micro-pulses at 25 Hz to 50 Hz across opposing RCS thrusters. Those pulses cause rapid audio clicking inside stock `AudioMultiPooledFX`, strobing plumes in both stock effects and Waterfall, and quadratic idle-nozzle `part.Effect` churn across multi-nozzle blocks.

RcsFxLimiter intercepts only the visual and audio presentation layer of `ModuleRCS`, `ModuleRCSFX`, and `Waterfall.RCSController`. It never alters thrust forces, `thrustForces[]`, propellant flow, or SAS control torques. Every nozzle runs through an independent deadband, hysteresis latch, cooldown timer, and attack-release envelope so brief SAS micro-corrections stay silent while real attitude burns trigger clean, continuous plumes and audio.

| Property | Value |
|---|---|
| Target game | Kerbal Space Program 1.12.5 |
| Runtime framework | .NET Framework 4.7.2 |
| Hard dependency | `000_Harmony` |
| Soft-optional integration | Waterfall via dynamic runtime Harmony patch and IL `FieldRef` accessors |
| Physics impact | None. `ModuleRCS` thrust, propellant draw, and SAS torque stay untouched |
| In-game settings | Stock Difficulty Options panel with live flight reload |

## How it works

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Firing: trigger >= deadband
    Idle --> HoldTail: sub-frame spike and minOn > 0
    Firing --> HoldTail: trigger < deadband * 0.5 and holdTimer > 0
    Firing --> Cooldown: trigger < deadband * 0.5 and holdTimer == 0
    HoldTail --> Cooldown: holdTimer expires and minOff > 0
    HoldTail --> Firing: holdTimer expires, minOff == 0, and trigger >= deadband
    Cooldown --> Firing: cooldownTimer expires and trigger >= deadband
    Cooldown --> HoldTail: cooldownTimer expires on sub-frame spike
    Cooldown --> Idle: cooldownTimer expires and envelope reaches zero
```

### Deadband and peak capture

A Harmony prefix and finalizer on `ModuleRCS.FixedUpdate` read `rcs.thrustForces[]` without mutating it. For each nozzle, `RcsFxLimiterManager` computes two normalized values:

- **Visual power.** Evaluates `Clamp01(force / thrusterPower)` to match physical exhaust intensity.
- **Trigger power.** Evaluates `Clamp01(force / (thrusterPower * Clamp(thrustPercentage * 0.01, 0.05, 1.0)))`, scaled by the part's thrust limiter so low-limiter vernier blocks still trigger on intentional burns.

Inter-frame peaks accumulate between physics ticks so `RcsFxLimiterManager.Update`, which runs between `FixedUpdate` and Waterfall's `LateUpdate`, never misses a single-tick pulse. The activation threshold equals `deadbandPercent * 0.01`, and the deactivation threshold sits at half that value to prevent boundary chatter.

### Four-state nozzle gate and envelope smoother

Each nozzle advances through four states using clamped unscaled real-time `dt = min(Time.unscaledDeltaTime, 0.1 s)`. State updates freeze on pause and stop immediately on high rails time warp:

- **`Idle`.** Zero visual output until trigger power crosses `deadbandPercent`.
- **`Firing`.** Latches the `minOnTimeMs` timer and drives the output upward toward raw visual power.
- **`HoldTail`.** Stretches sub-frame spikes to the full `minOnTimeMs` duration so plumes and audio never pop in and out on a single tick.
- **`Cooldown`.** Enforces a `minOffTimeMs` lockout before the nozzle can re-fire while the envelope decays to zero.

Attack uses a fast concave exponential rise with `attackTau = attackTime / 3`, reaching roughly `95%` in `attackTimeMs` to match solenoid valve opening without audio pops. Release uses a pure exponential chamber-blowdown decay with `releaseTau = releaseTime * 0.4`, reaching roughly `8%` at `releaseTimeMs` across `1.0` to `0.05`, then adds a `0.035 * dt` floor drop below `0.05` and snaps to `0` below `0.0015`.

### Stock FX and Waterfall dispatch

- **Stock `ModuleRCSFX`.** Harmony prefixes on `UpdatePowerFX`, `DeactivateFX`, and `DeactivatePowerFX` suppress raw per-tick calls during `FixedUpdate` so active envelopes can finish their tail and release. `ApplyStockFx` pushes smoothed levels in two passes. Pass one sends `part.Effect(runningEffectName, 0f, i)` only for nozzles that just turned off, and pass two sends positive levels only for active nozzles. Sending zeroes first stops inactive nozzles from resetting `AudioMultiPooledFX` pitch on firing nozzles. Legacy `ModuleRCS` parts update `thrusterFX[i].Power` and `setActive` directly.
- **Waterfall `RCSController`.** `WaterfallRcsPatch` discovers `Waterfall.RCSController.UpdateInternal` at startup with a fallback retry at the Main Menu and replaces raw thrust sampling with compiled `AccessTools.FieldRefAccess` delegates. It preserves `ModulePartVariants` `activeTransformIndices` mapping, editor `overridden` previews, Waterfall's `isAwake` sleep optimization, and slower custom `responseRateUp` or `responseRateDown` settings.

## Configuration

Default values load from [GameData/RcsFxLimiter/RcsFxLimiter.cfg](GameData/RcsFxLimiter/RcsFxLimiter.cfg) inside an `RCS_FX_LIMITER_SETTINGS` node. Every parameter is also exposed live in the Stock Difficulty Settings window under `ESC`, `Settings`, `Difficulty Options`, `RCS FX Limiter`. Applying settings in flight takes effect immediately via `GameEvents.OnGameSettingsApplied`, and disabling the mod stops all active envelopes immediately.

```cfg
RCS_FX_LIMITER_SETTINGS
{
    enabled = true
    affectWaterfall = true
    affectStockFx = true
    deadbandPercent = 4.0
    minOnTimeMs = 70
    minOffTimeMs = 110
    attackTimeMs = 12
    releaseTimeMs = 180
    debugLog = false
}
```

| Key | Default | Range | Effect |
|---|---|---|---|
| `enabled` | `true` | `true`, `false` | Master toggle for the plugin. |
| `affectWaterfall` | `true` | `true`, `false` | Applies rate limiting and smoothing to `Waterfall.RCSController`. |
| `affectStockFx` | `true` | `true`, `false` | Applies rate limiting and smoothing to stock `ModuleRCS` and `ModuleRCSFX`. |
| `deadbandPercent` | `4.0` | `0.0%` to `25.0%` | Minimum throttle fraction required to trigger visuals and audio. Deactivation sits at half this value. |
| `minOnTimeMs` | `70` | `0 ms` to `350 ms` | Minimum visual and audio burst duration once a nozzle triggers. |
| `minOffTimeMs` | `110` | `0 ms` to `400 ms` | Minimum lockout time after a burst ends before the nozzle can re-trigger. |
| `attackTimeMs` | `12` | `0 ms` to `100 ms` | Fast concave solenoid valve-open rise time (exponential snap). |
| `releaseTimeMs` | `180` | `20 ms` to `500 ms` | Gradual exponential chamber-blowdown decay tail after firing ends. |
| `debugLog` | `false` | `true`, `false` | Enables verbose diagnostics in `KSP.log`. |

## Architecture and performance

<details>
<summary>Source module map and performance profile</summary>

| File | Responsibility |
|---|---|
| `src/RcsFxLimiterHarmonyBootstrap.cs` | `[KSPAddon(Instantly, true)]` and `[KSPAddon(MainMenu, true)]` entry points that apply Harmony patches under ID `Rafif.RcsFxLimiter` and bind Waterfall if installed. |
| `src/RcsFxLimiterSettings.cs` | `RcsFxLimiterParams` stock Difficulty Options node and static `RcsFxLimiterSettings` hot-path cache. |
| `src/RcsFxState.cs` | Per-`ModuleRCS` flat parallel arrays storing raw levels, peak latches, nozzle state, timers, and smoothed power. |
| `src/RcsFxLimiterManager.cs` | Flight-scene manager holding `StatesById` and a swap-remove `ActiveStates` list plus pause and time-warp hooks. |
| `src/Patches/ModuleRcsPatches.cs` | Harmony hooks on `ModuleRCS` and `ModuleRCSFX` for `FixedUpdate`, `UpdatePowerFX`, `DeactivateFX`, `DeactivatePowerFX`, and `OnDestroy`. |
| `src/Patches/WaterfallRcsPatch.cs` | Dynamic Harmony prefix on `Waterfall.RCSController.UpdateInternal` backed by IL `FieldRef` delegates. |

**Steady-state cost.** Idle RCS modules do not allocate an `RcsFxState` until a nozzle crosses the deadband. Active states live in a swap-remove list so idle flight costs `0.000 ms` and `0 B` of GC allocation. Both exponential attack and decay factors compute `Mathf.Exp` once per frame for all active thrusters, and skipping unchanged `0f` nozzles stops stock `AudioMultiPooledFX` idle churn.

</details>

## Installation

1. Install [HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP) so `GameData/000_Harmony/0Harmony.dll` is present.
2. Download the latest release archive from [GitHub Releases](https://github.com/rafonium/RcsFxLimiter/releases).
3. Extract `RcsFxLimiter` into `GameData/`.

```text
GameData/
└── RcsFxLimiter/
    ├── Plugins/
    │   └── RcsFxLimiter.dll
    ├── RcsFxLimiter.cfg
    └── RcsFxLimiter.version
```

## Building from source

Targets `.NET Framework 4.7.2` against KSP 1.12.5 core assemblies and `0Harmony.dll`.

From the `ksp-mod-dev` workspace root:

```powershell
.\ksp-dev.cmd build RcsFxLimiter -Configuration Release
```

## License

Released under the [MIT License](LICENSE). Copyright 2026 rafonium.
