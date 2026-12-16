# RcsFxLimiter (KSP 1.12.5)

FX-only rate limiter and envelope smoother for Kerbal Space Program RCS thrusters.

## What It Does
- **Zero physics impact:** `ModuleRCS` thrust forces, propellant usage, `thrustForces[]`, and SAS control remain 100% untouched.
- **Eliminates SAS audio clicking & plume strobing:**
  - **Deadband & Hysteresis:** Ignores tiny SAS micro-jitter below threshold (default `4%`) for FX only, scaled cleanly with Thrust Limiter (`thrustPercentage`).
  - **Min Pulse On-Time (default `80 ms`):** Stretches 1-frame SAS spikes into realistic spacecraft gas puffs.
  - **Min Cooldown Off-Time (default `100 ms`):** Caps rapid SAS chatter per nozzle into natural pulsing instead of 25–50 Hz strobing.
  - **Smooth Attack / Exponential Release (`20 ms` / `75 ms`):** Smooth onset and chamber-pressure-like tail decay remove waveform cut-off clicks even on sharp audio volume curves.
- **Native Waterfall Compatibility (Soft Dependency):**
  - Dynamically patches `Waterfall.RCSController.UpdateInternal()` via cached IL `FieldRef` delegates (zero hard reference to `Waterfall.dll`, zero reflection per frame).
  - Preserves Waterfall's `isAwake` sleep optimization, custom slower `responseRateUp`/`responseRateDown` configs, `ModulePartVariants` active transform mapping, and Waterfall Editor `overridden` previews.
- **Optimized for Large Vessels:**
  - Compact active-only registry (`0.000 ms` / `0 B` GC when idle).
  - Fixes stock KSP's `O(N^2)` idle nozzle `part.Effect(..., 0f, i)` churn in `AudioMultiPooledFX` (great for multi-nozzle RCS arrays like `BestPartIsNoPart`).
  - Uses unscaled real-time `dt` while unpaused so audio stays click-free during 2x–4x physics warp and cuts cleanly on High TimeWarp / pause / rails.

## In-Game Configuration
Adjust all settings live in flight via:
**ESC -> Settings -> Difficulty Options -> RCS FX Limiter**

Default values for new saves can also be edited in `GameData/RcsFxLimiter/RcsFxLimiter.cfg`.
