---
title: "RcsFxLimiter"
type: mod-record
description: "FX-only RCS rate limiter and anti-click envelope with Waterfall integration for smooth SAS micro-pulsing."
status: active
version: "1.0.0"
repo: "git@github-ksp:rafonium/RcsFxLimiter.git"
---

# RcsFxLimiter — Mod Record Contract (L2)

One job: maintain, build, and package the `RcsFxLimiter` KSP 1.12.5 mod.

## Inputs
- Reference (every run): `../../_shared/ksp-1.12.5-rules.md`
- Reference (every run): `../../_shared/git-github-policy.md`
- Working (this run): `src/`
- Working (this run): `GameData/RcsFxLimiter/`

Do NOT load: sibling mods under `../`, workspace `../../dist/`, or scratch `work/` directories.

## Process
1. Edit C# sources under `src/` and parts/patches/assets under `GameData/RcsFxLimiter/`.
2. Build and PE-verify via `.\ksp-dev.cmd build RcsFxLimiter -Configuration Release` from `D:\Game\ksp-mod-dev`.
3. Stage for live testing only per `../../_shared/ksp-1.12.5-rules.md` (`agent-plugins` by default; `gamedata` requires explicit approval + `sync-mods.ps1`).

## Outputs
- Release tree -> `../../dist/RcsFxLimiter/GameData/RcsFxLimiter/`
- Standalone Git repo -> `git@github-ksp:rafonium/RcsFxLimiter.git`

## Check
`.\ksp-dev.cmd build RcsFxLimiter` passes `Mono.Cecil` verification (`Net_4_0`, `net472`, zero leaked KSP DLLs) and `git status` shows no untracked binaries or `work/` files.
