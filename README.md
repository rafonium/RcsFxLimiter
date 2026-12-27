# RcsFxLimiter

RcsFxLimiter is an FX-only rate limiter and envelope smoother for Kerbal Space Program 1.12.5 RCS thrusters. It eliminates SAS audio clicking and 25 to 50 Hz plume strobing without changing RCS thrust, propellant consumption, or attitude control.

## How it works

- **Zero physics impact.** `ModuleRCS` thrust forces, propellant draw, `thrustForces[]`, and SAS control torques stay untouched.
- **Deadband and hysteresis.** Ignores SAS micro-jitter below threshold (4% default) for visuals and sound only, scaled with the part's `thrustPercentage` limiter.
- **Minimum pulse and cooldown timers.** Holds brief 1-frame SAS spikes open for at least 80 ms (default) and enforces a 100 ms (default) per-nozzle cooldown between pulses so thrusters fire discrete gas puffs instead of chattering.
- **Smooth attack and exponential release.** A 20 ms attack ramp and 75 ms exponential tail decay remove audio waveform clicks even on sharp volume curves.
- **Soft Waterfall integration.** Patches `Waterfall.RCSController.UpdateInternal()` through cached IL `FieldRef` delegates with zero hard reference to `Waterfall.dll` and zero per-frame reflection. Preserves Waterfall's `isAwake` sleep optimization, custom slower `responseRateUp` and `responseRateDown` configs, `ModulePartVariants` active transform mapping, and editor `overridden` previews.
- **Low overhead on large vessels.** Tracks only active thrusters (0.000 ms and 0 B GC when idle) and avoids stock KSP's `O(N^2)` idle nozzle `part.Effect(..., 0f, i)` churn inside `AudioMultiPooledFX`. Uses unscaled real-time `dt` while unpaused so audio stays clean during 2x to 4x physics warp and cuts off cleanly during high time warp, rails, or pause.

## Configuration

Adjust all settings live in flight via `ESC`, `Settings`, `Difficulty Options`, `RCS FX Limiter`. Default values for new saves live in `GameData/RcsFxLimiter/RcsFxLimiter.cfg`.

## Requirements and installation

Required:

- Kerbal Space Program 1.12.5
- HarmonyKSP (`000_Harmony`)

Optional:

- Waterfall (automatically detected at runtime)

Installation:

1. Download `RcsFxLimiter.zip` from [GitHub Releases](https://github.com/rafonium/RcsFxLimiter/releases).
2. Extract `GameData/RcsFxLimiter/` into `<KSP>/GameData/`.

## Building from source

Compile `src/RcsFxLimiter.csproj` targeting `.NET Framework 4.7.2` against KSP 1.12.5 managed assemblies with `<Private>false</Private>` on all KSP, Unity, and Harmony references.

## License

MIT License. See [LICENSE](LICENSE).
