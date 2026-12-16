using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RcsFxLimiter.Patches
{
    /// <summary>
    /// Soft-dependency Harmony integration for Waterfall.RCSController.
    /// Discovers Waterfall dynamically at runtime (zero hard reference to Waterfall.dll) and caches
    /// direct IL FieldRef delegates so per-frame overhead is identical to native field access with 0 B GC.
    /// Preserves Waterfall's controller sleep/wake optimization (isAwake) and in-game Waterfall Editor overrides.
    /// </summary>
    internal static class WaterfallRcsPatch
    {
        private static bool _patched;

        private static AccessTools.FieldRef<object, ModuleRCSFX> _rcsControllerRef;
        private static AccessTools.FieldRef<object, int[]> _activeIndicesRef;
        private static AccessTools.FieldRef<object, float[]> _valuesRef;
        private static AccessTools.FieldRef<object, float> _responseRateUpRef;
        private static AccessTools.FieldRef<object, float> _responseRateDownRef;

        public static bool IsPatched => _patched;

        public static bool TryPatch(Harmony harmony)
        {
            if (_patched)
            {
                return true;
            }

            Type rcsControllerType = AccessTools.TypeByName("Waterfall.RCSController");
            if (rcsControllerType == null)
            {
                return false;
            }

            MethodInfo updateInternal = AccessTools.Method(rcsControllerType, "UpdateInternal");
            if (updateInternal == null)
            {
                Debug.LogWarning("[RcsFxLimiter] Found Waterfall.RCSController, but UpdateInternal() was not found. Skipping Waterfall hook.");
                return false;
            }

            try
            {
                _rcsControllerRef = AccessTools.FieldRefAccess<ModuleRCSFX>(rcsControllerType, "rcsController");
                _activeIndicesRef = AccessTools.FieldRefAccess<int[]>(rcsControllerType, "activeTransformIndices");
                _valuesRef = AccessTools.FieldRefAccess<float[]>(rcsControllerType, "values");
                _responseRateUpRef = AccessTools.FieldRefAccess<float>(rcsControllerType, "responseRateUp");
                _responseRateDownRef = AccessTools.FieldRefAccess<float>(rcsControllerType, "responseRateDown");

                MethodInfo prefix = AccessTools.Method(typeof(WaterfallRcsPatch), nameof(UpdateInternal_Prefix));
                harmony.Patch(updateInternal, prefix: new HarmonyMethod(prefix));

                _patched = true;
                Debug.Log("[RcsFxLimiter] Waterfall.RCSController detected and patched cleanly (zero-GC FieldRef mode).");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RcsFxLimiter] Failed to patch Waterfall.RCSController: {ex}");
                return false;
            }
        }

        private static bool UpdateInternal_Prefix(object __instance, ref bool __result)
        {
            if (!RcsFxLimiterSettings.IsWaterfallActive)
            {
                return true;
            }

            ModuleRCSFX rcs = _rcsControllerRef(__instance);
            if (rcs == null)
            {
                return true;
            }

            float[] values = _valuesRef(__instance);
            int[] indices = _activeIndicesRef(__instance);
            if (values == null || indices == null || values.Length == 0)
            {
                __result = false;
                return false;
            }

            int len = values.Length;
            if (indices.Length < len)
            {
                len = indices.Length;
            }

            // High rails timewarp: snap plumes cleanly to zero so Waterfall sleeps immediately
            if (TimeWarp.CurrentRate > 1f && TimeWarp.WarpMode == TimeWarp.Modes.HIGH)
            {
                bool snapped = false;
                while (len-- > 0)
                {
                    if (values[len] != 0f)
                    {
                        values[len] = 0f;
                        snapped = true;
                    }
                }
                __result = snapped;
                return false;
            }

            // While paused, freeze plume values and keep Waterfall asleep
            float dt = RcsFxLimiterManager.LastFrameDt;
            if (dt <= 0f)
            {
                __result = false;
                return false;
            }

            RcsFxState state = RcsFxLimiterManager.TryGetState(rcs);
            if (state == null || !state.InActiveList)
            {
                // Ultra-fast idle path: if all values are already 0, return false immediately -> Waterfall sleeps!
                bool anyIdleChange = false;
                float rateDownIdle = 0f;
                bool hasRate = false;

                while (len-- > 0)
                {
                    float cur = values[len];
                    if (cur != 0f)
                    {
                        if (!hasRate)
                        {
                            rateDownIdle = _responseRateDownRef(__instance);
                            if (rateDownIdle <= 0f) rateDownIdle = 100f;
                            hasRate = true;
                        }

                        float next = Mathf.MoveTowards(cur, 0f, rateDownIdle * dt);
                        if (next < 0.0001f)
                        {
                            next = 0f;
                        }
                        values[len] = next;
                        anyIdleChange = true;
                    }
                }

                __result = anyIdleChange;
                return false;
            }

            // Active path: track the pre-computed rate-limited & smoothed FX envelope while still honoring
            // any intentionally slower custom Waterfall responseRateUp / responseRateDown config.
            float[] filtered = state.CurrentPower;
            int filteredLen = state.NozzleCount;
            float rateUp = _responseRateUpRef(__instance);
            float rateDown = _responseRateDownRef(__instance);
            if (rateUp <= 0f) rateUp = 100f;
            if (rateDown <= 0f) rateDown = 100f;

            bool anyChanged = false;
            while (len-- > 0)
            {
                int thrusterIdx = indices[len];
                float target = ((uint)thrusterIdx < (uint)filteredLen) ? filtered[thrusterIdx] : 0f;
                float cur = values[len];
                float diff = target - cur;

                if (diff > 0.0001f || diff < -0.0001f)
                {
                    float rate = diff > 0f ? rateUp : rateDown;
                    float next = Mathf.MoveTowards(cur, target, rate * dt);
                    if (target == 0f && next < 0.0001f)
                    {
                        next = 0f;
                    }
                    values[len] = next;
                    anyChanged = true;
                }
                else if (target == 0f && cur != 0f)
                {
                    values[len] = 0f;
                    anyChanged = true;
                }
            }

            __result = anyChanged;
            return false;
        }
    }
}
