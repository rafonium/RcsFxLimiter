using System;
using System.Reflection;
using UnityEngine;

namespace RcsFxLimiter
{
    /// <summary>
    /// In-game Difficulty Settings panel (Pause -> Settings -> Difficulty Options -> RCS FX Limiter).
    /// Changes apply immediately in flight without restarting KSP.
    /// </summary>
    public sealed class RcsFxLimiterParams : GameParameters.CustomParameterNode
    {
        public override string Title => "RCS FX Limiter";
        public override string DisplaySection => "RCS FX Limiter";
        public override string Section => "RcsFxLimiter";
        public override int SectionOrder => 1;
        public override GameParameters.GameMode GameMode => GameParameters.GameMode.ANY;
        public override bool HasPresets => false;

        [GameParameters.CustomParameterUI(
            "Enable RCS FX Limiter",
            toolTip = "Smooths and rate-limits RCS audio and plume FX without changing RCS physics or SAS behavior.")]
        public bool enabled = RcsFxLimiterSettings.DefaultEnabled;

        [GameParameters.CustomParameterUI(
            "Affect Waterfall Plumes",
            toolTip = "Synchronize Waterfall RCS plumes with the FX rate limiter and envelope smoother.")]
        public bool affectWaterfall = RcsFxLimiterSettings.DefaultAffectWaterfall;

        [GameParameters.CustomParameterUI(
            "Affect Stock Audio & Particles",
            toolTip = "Apply FX rate limiting and anti-click smoothing to ModuleRCS / ModuleRCSFX audio and particle FX.")]
        public bool affectStockFx = RcsFxLimiterSettings.DefaultAffectStockFx;

        [GameParameters.CustomParameterUI(
            "Realistic Solenoid PWM Mode",
            toolTip = "Translates analog SAS/MechJeb throttle into realistic full-power ON/OFF spacecraft solenoid pulses (FX only; physics untouched).")]
        public bool solenoidPwmMode = RcsFxLimiterSettings.DefaultSolenoidPwmMode;

        [GameParameters.CustomIntParameterUI(
            "PWM Continuous Threshold (%)",
            minValue = 50,
            maxValue = 100,
            stepSize = 5,
            toolTip = "Throttle percentage at or above which Solenoid PWM locks into a continuous burn (70% keeps 45° canted nozzles continuous on full input).")]
        public int pwmContinuousThresholdPercent = RcsFxLimiterSettings.DefaultPwmContinuousThresholdPercent;

        [GameParameters.CustomFloatParameterUI(
            "SAS Micro-Jitter Deadband (%)",
            minValue = 0f,
            maxValue = 25f,
            stepCount = 51,
            displayFormat = "F1",
            asPercentage = false,
            toolTip = "Ignore tiny RCS micro-pulses below this thrust percentage for FX only (physics unaffected).")]
        public float deadbandPercent = RcsFxLimiterSettings.DefaultDeadbandPercent;

        [GameParameters.CustomIntParameterUI(
            "Min Pulse On-Time (ms)",
            minValue = 0,
            maxValue = 350,
            stepSize = 10,
            toolTip = "Minimum duration of each RCS FX puff. Eliminates 1-frame clicks and rapid visual flicker.")]
        public int minOnTimeMs = RcsFxLimiterSettings.DefaultMinOnTimeMs;

        [GameParameters.CustomIntParameterUI(
            "Min Cooldown Off-Time (ms)",
            minValue = 0,
            maxValue = 400,
            stepSize = 10,
            toolTip = "Minimum pause before the same nozzle can start a new FX puff. Caps SAS chatter rate.")]
        public int minOffTimeMs = RcsFxLimiterSettings.DefaultMinOffTimeMs;

        [GameParameters.CustomIntParameterUI(
            "Attack Snap (ms)",
            minValue = 0,
            maxValue = 100,
            stepSize = 2,
            toolTip = "Fast solenoid valve-open rise time (exponential snap). Low values (~10-15 ms) feel punchy without audio pops.")]
        public int attackTimeMs = RcsFxLimiterSettings.DefaultAttackTimeMs;

        [GameParameters.CustomIntParameterUI(
            "Release Decay (ms)",
            minValue = 20,
            maxValue = 500,
            stepSize = 10,
            toolTip = "Gradual chamber-blowdown fade-out tail (exponential decay). Higher values (~150-220 ms) give a realistic gas dissipation tail.")]
        public int releaseTimeMs = RcsFxLimiterSettings.DefaultReleaseTimeMs;

        [GameParameters.CustomParameterUI(
            "Debug Logging",
            toolTip = "Write extra diagnostic logs to KSP.log.")]
        public bool debugLog = RcsFxLimiterSettings.DefaultDebugLog;

        public override bool Enabled(MemberInfo member, GameParameters parameters)
        {
            if (member == null || member.Name == nameof(enabled))
            {
                return true;
            }
            if (!enabled)
            {
                return false;
            }
            if (member.Name == nameof(pwmContinuousThresholdPercent))
            {
                return solenoidPwmMode;
            }
            return true;
        }
    }

    /// <summary>
    /// Fast static cache of active RCS FX Limiter settings (zero allocations / lookups per frame).
    /// Refreshed on game load, scene load, and OnGameSettingsApplied.
    /// </summary>
    internal static class RcsFxLimiterSettings
    {
        // Global defaults (can be overridden by RCS_FX_LIMITER_SETTINGS ConfigNode in GameData)
        public static bool DefaultEnabled = true;
        public static bool DefaultAffectWaterfall = true;
        public static bool DefaultAffectStockFx = true;
        public static bool DefaultSolenoidPwmMode = true;
        public static int DefaultPwmContinuousThresholdPercent = 70;
        public static float DefaultDeadbandPercent = 4.0f;
        public static int DefaultMinOnTimeMs = 70;
        public static int DefaultMinOffTimeMs = 110;
        public static int DefaultAttackTimeMs = 12;
        public static int DefaultReleaseTimeMs = 180;
        public static bool DefaultDebugLog = false;

        // Cached hot-path runtime values
        public static bool Enabled = true;
        public static bool AffectWaterfall = true;
        public static bool AffectStockFx = true;
        public static bool SolenoidPwmMode = true;
        public static float PwmContinuousThreshold = 0.70f;
        public static bool IsAnyActive = true;
        public static bool IsWaterfallActive = true;
        public static bool IsStockFxActive = true;

        public static float ActivationThreshold = 0.04f;
        public static float DeactivationThreshold = 0.02f;
        public static float MinOnTime = 0.070f;
        public static float MinOffTime = 0.110f;
        public static float AttackTime = 0.012f;
        public static float AttackTau = 0.004f;
        public static float ReleaseTime = 0.180f;
        public static float ReleaseTau = 0.072f;
        public static bool DebugLog = false;

        private static bool _cfgDefaultsLoaded;

        public static void LoadCfgDefaults()
        {
            if (_cfgDefaultsLoaded)
            {
                return;
            }
            _cfgDefaultsLoaded = true;

            try
            {
                if (GameDatabase.Instance != null)
                {
                    ConfigNode[] nodes = GameDatabase.Instance.GetConfigNodes("RCS_FX_LIMITER_SETTINGS");
                    if (nodes != null && nodes.Length > 0)
                    {
                        ConfigNode node = nodes[nodes.Length - 1];
                        TryReadBool(node, "enabled", ref DefaultEnabled);
                        TryReadBool(node, "affectWaterfall", ref DefaultAffectWaterfall);
                        TryReadBool(node, "affectStockFx", ref DefaultAffectStockFx);
                        TryReadBool(node, "solenoidPwmMode", ref DefaultSolenoidPwmMode);
                        TryReadInt(node, "pwmContinuousThresholdPercent", ref DefaultPwmContinuousThresholdPercent, 50, 100);
                        TryReadFloat(node, "deadbandPercent", ref DefaultDeadbandPercent, 0f, 25f);
                        TryReadInt(node, "minOnTimeMs", ref DefaultMinOnTimeMs, 0, 350);
                        TryReadInt(node, "minOffTimeMs", ref DefaultMinOffTimeMs, 0, 400);
                        TryReadInt(node, "attackTimeMs", ref DefaultAttackTimeMs, 0, 100);
                        TryReadInt(node, "releaseTimeMs", ref DefaultReleaseTimeMs, 20, 500);
                        TryReadBool(node, "debugLog", ref DefaultDebugLog);

                        Debug.Log("[RcsFxLimiter] Loaded default configuration from RCS_FX_LIMITER_SETTINGS.");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RcsFxLimiter] Error reading RCS_FX_LIMITER_SETTINGS cfg: {ex.Message}");
            }

            ApplyValues(
                DefaultEnabled,
                DefaultAffectWaterfall,
                DefaultAffectStockFx,
                DefaultSolenoidPwmMode,
                DefaultPwmContinuousThresholdPercent,
                DefaultDeadbandPercent,
                DefaultMinOnTimeMs,
                DefaultMinOffTimeMs,
                DefaultAttackTimeMs,
                DefaultReleaseTimeMs,
                DefaultDebugLog);
        }

        public static void RefreshFromGame()
        {
            if (!_cfgDefaultsLoaded)
            {
                LoadCfgDefaults();
            }

            bool wasAnyActive = IsAnyActive;
            bool wasStockActive = IsStockFxActive;
            bool wasPwmMode = SolenoidPwmMode;

            try
            {
                RcsFxLimiterParams p = HighLogic.CurrentGame?.Parameters?.CustomParams<RcsFxLimiterParams>();
                if (p != null)
                {
                    ApplyValues(
                        p.enabled,
                        p.affectWaterfall,
                        p.affectStockFx,
                        p.solenoidPwmMode,
                        p.pwmContinuousThresholdPercent,
                        p.deadbandPercent,
                        p.minOnTimeMs,
                        p.minOffTimeMs,
                        p.attackTimeMs,
                        p.releaseTimeMs,
                        p.debugLog);
                }
                else
                {
                    ApplyValues(
                        DefaultEnabled,
                        DefaultAffectWaterfall,
                        DefaultAffectStockFx,
                        DefaultSolenoidPwmMode,
                        DefaultPwmContinuousThresholdPercent,
                        DefaultDeadbandPercent,
                        DefaultMinOnTimeMs,
                        DefaultMinOffTimeMs,
                        DefaultAttackTimeMs,
                        DefaultReleaseTimeMs,
                        DefaultDebugLog);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RcsFxLimiter] Failed to refresh settings: {ex.Message}");
            }

            // If user toggled limiter off live in flight, cleanly stop lingering FX so stock/Waterfall take over cleanly
            if ((wasAnyActive && !IsAnyActive) || (wasStockActive && !IsStockFxActive))
            {
                RcsFxLimiterManager.ForceStopAll(alsoDeactivateStockFx: true);
            }
            else if (wasPwmMode != SolenoidPwmMode)
            {
                RcsFxLimiterManager.ResetPwmAccumulators();
            }
        }

        private static void ApplyValues(
            bool enabled,
            bool affectWaterfall,
            bool affectStockFx,
            bool solenoidPwmMode,
            int pwmContinuousThresholdPercent,
            float deadbandPercent,
            int minOnTimeMs,
            int minOffTimeMs,
            int attackTimeMs,
            int releaseTimeMs,
            bool debugLog)
        {
            Enabled = enabled;
            AffectWaterfall = affectWaterfall;
            AffectStockFx = affectStockFx;
            SolenoidPwmMode = solenoidPwmMode;
            PwmContinuousThreshold = Mathf.Clamp(pwmContinuousThresholdPercent, 50, 100) * 0.01f;
            IsWaterfallActive = enabled && affectWaterfall;
            IsStockFxActive = enabled && affectStockFx;
            IsAnyActive = enabled && (affectWaterfall || affectStockFx);

            float deadband = Mathf.Clamp(deadbandPercent, 0f, 25f) * 0.01f;
            ActivationThreshold = deadband;
            DeactivationThreshold = deadband * 0.5f;

            MinOnTime = Mathf.Clamp(minOnTimeMs, 0, 350) * 0.001f;
            MinOffTime = Mathf.Clamp(minOffTimeMs, 0, 400) * 0.001f;

            AttackTime = Mathf.Clamp(attackTimeMs, 0, 100) * 0.001f;
            // Fast concave solenoid rise: reaches ~95% in AttackTime (t = 3 * tau)
            AttackTau = AttackTime > 0.0005f ? (AttackTime * (1f / 3f)) : 0f;

            ReleaseTime = Mathf.Clamp(releaseTimeMs, 0, 500) * 0.001f;
            // Realistic gradual chamber-blowdown exponential tail: reaches ~8% at ReleaseTime (t = 2.5 * tau)
            ReleaseTau = ReleaseTime > 0.001f ? (ReleaseTime * 0.4f) : 0f;

            DebugLog = debugLog;
        }

        private static void TryReadBool(ConfigNode node, string key, ref bool target)
        {
            if (node.HasValue(key) && bool.TryParse(node.GetValue(key), out bool parsed))
            {
                target = parsed;
            }
        }

        private static void TryReadFloat(ConfigNode node, string key, ref float target, float min, float max)
        {
            if (node.HasValue(key) && float.TryParse(node.GetValue(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed))
            {
                target = Mathf.Clamp(parsed, min, max);
            }
        }

        private static void TryReadInt(ConfigNode node, string key, ref int target, int min, int max)
        {
            if (node.HasValue(key) && int.TryParse(node.GetValue(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            {
                target = Mathf.Clamp(parsed, min, max);
            }
        }
    }
}
