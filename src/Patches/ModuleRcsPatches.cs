using System;
using HarmonyLib;

namespace RcsFxLimiter.Patches
{
    /// <summary>
    /// Surgical Harmony patches for stock ModuleRCS & ModuleRCSFX.
    /// Physics (AddForceAtPosition, propellant consumption, thrustForces[]) are NEVER altered.
    /// Only raw FX emission is intercepted and routed through RcsFxLimiterManager.
    /// </summary>
    [HarmonyPatch(typeof(ModuleRCS), nameof(ModuleRCS.FixedUpdate))]
    internal static class ModuleRcs_FixedUpdate_Patch
    {
        private static void Prefix()
        {
            RcsFxLimiterManager.InFixedUpdate = true;
        }

        private static Exception Finalizer(ModuleRCS __instance, bool ___isOperating, Exception __exception)
        {
            RcsFxLimiterManager.InFixedUpdate = false;

            if (__exception == null && RcsFxLimiterSettings.IsAnyActive && HighLogic.LoadedSceneIsFlight)
            {
                if (!(TimeWarp.CurrentRate > 1f && TimeWarp.WarpMode == TimeWarp.Modes.HIGH))
                {
                    RcsFxLimiterManager.RecordRawThrust(__instance, ___isOperating);
                }
            }

            return __exception;
        }
    }

    [HarmonyPatch(typeof(ModuleRCS), "UpdatePowerFX")]
    internal static class ModuleRcs_UpdatePowerFX_Patch
    {
        private static bool Prefix()
        {
            return !RcsFxLimiterSettings.IsStockFxActive;
        }
    }

    [HarmonyPatch(typeof(ModuleRCSFX), "UpdatePowerFX")]
    internal static class ModuleRcsFx_UpdatePowerFX_Patch
    {
        private static bool Prefix()
        {
            return !RcsFxLimiterSettings.IsStockFxActive;
        }
    }

    [HarmonyPatch(typeof(ModuleRCS), nameof(ModuleRCS.DeactivateFX))]
    internal static class ModuleRcs_DeactivateFX_Patch
    {
        private static bool Prefix(ModuleRCS __instance)
        {
            if (!RcsFxLimiterSettings.IsStockFxActive)
            {
                return true;
            }

            if (RcsFxLimiterManager.InFixedUpdate)
            {
                // Preserve base ModuleRCS behavior of zeroing thrustForces[] when called inside FixedUpdate,
                // while letting our envelope manager smoothly finish HoldTail & Release instead of hard-cutting audio.
                float[] forces = __instance.thrustForces;
                if (forces != null)
                {
                    int i = forces.Length;
                    while (i-- > 0)
                    {
                        forces[i] = 0f;
                    }
                }
                return false;
            }

            // External call (e.g. vessel pack/unload): force immediate clean shutoff.
            RcsFxLimiterManager.ForceStop(__instance, alsoDeactivateStockFx: false);
            return true;
        }
    }

    [HarmonyPatch(typeof(ModuleRCSFX), nameof(ModuleRCSFX.DeactivateFX))]
    internal static class ModuleRcsFx_DeactivateFX_Patch
    {
        private static bool Prefix(ModuleRCSFX __instance)
        {
            if (!RcsFxLimiterSettings.IsStockFxActive)
            {
                return true;
            }

            if (RcsFxLimiterManager.InFixedUpdate)
            {
                // Suppress immediate hard-cut part.Effect(runningEffectName, 0f) during normal FixedUpdate idle ticks;
                // RcsFxLimiterManager.Update() will smoothly fade out and stop the audio cleanly.
                return false;
            }

            // External call: force immediate clean shutoff.
            RcsFxLimiterManager.ForceStop(__instance, alsoDeactivateStockFx: false);
            return true;
        }
    }

    [HarmonyPatch(typeof(ModuleRCS), nameof(ModuleRCS.DeactivatePowerFX))]
    internal static class ModuleRcs_DeactivatePowerFX_Patch
    {
        private static bool Prefix(ModuleRCS __instance)
        {
            if (!RcsFxLimiterManager.IsInternalDeactivate)
            {
                RcsFxLimiterManager.ForceStop(__instance, alsoDeactivateStockFx: false);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ModuleRCSFX), nameof(ModuleRCSFX.DeactivatePowerFX))]
    internal static class ModuleRcsFx_DeactivatePowerFX_Patch
    {
        private static bool Prefix(ModuleRCSFX __instance)
        {
            if (!RcsFxLimiterManager.IsInternalDeactivate)
            {
                RcsFxLimiterManager.ForceStop(__instance, alsoDeactivateStockFx: false);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(ModuleRCS), "OnDestroy")]
    internal static class ModuleRcs_OnDestroy_Patch
    {
        private static void Prefix(ModuleRCS __instance)
        {
            RcsFxLimiterManager.RemoveModule(__instance);
        }
    }
}
