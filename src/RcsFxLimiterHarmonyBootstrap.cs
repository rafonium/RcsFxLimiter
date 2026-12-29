using System;
using System.Reflection;
using HarmonyLib;
using RcsFxLimiter.Patches;
using UnityEngine;

namespace RcsFxLimiter
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class RcsFxLimiterHarmonyBootstrap : MonoBehaviour
    {
        public const string HarmonyId = "Rafif.RcsFxLimiter";

        private static Harmony _harmony;
        private static bool _corePatched;

        private void Awake()
        {
            if (_corePatched)
            {
                return;
            }

            try
            {
                _harmony = new Harmony(HarmonyId);
                _harmony.PatchAll(Assembly.GetExecutingAssembly());
                _corePatched = true;

                bool waterfallHooked = WaterfallRcsPatch.TryPatch(_harmony);
                Debug.Log($"[RcsFxLimiter] Initialized v1.1.0 ({HarmonyId}). Stock RCS patched: True | Waterfall patched: {waterfallHooked}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RcsFxLimiter] Failed to apply Harmony patches: {ex}");
            }
        }

        internal static void EnsureLateHooksAndConfig()
        {
            RcsFxLimiterSettings.LoadCfgDefaults();

            if (_harmony != null && !WaterfallRcsPatch.IsPatched)
            {
                WaterfallRcsPatch.TryPatch(_harmony);
            }
        }
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    internal sealed class RcsFxLimiterMainMenuInit : MonoBehaviour
    {
        private void Start()
        {
            RcsFxLimiterHarmonyBootstrap.EnsureLateHooksAndConfig();
        }
    }
}
