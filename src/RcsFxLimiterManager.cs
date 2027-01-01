using System;
using System.Collections.Generic;
using UnityEngine;

namespace RcsFxLimiter
{
    /// <summary>
    /// Flight-scene manager for RCS FX rate limiting & envelope smoothing.
    /// Maintains a compact active-only list so idle RCS parts cost literally 0.000 ms and 0 B GC per frame.
    /// Runs in Unity Update() right after physics FixedUpdate() and right before Waterfall's LateUpdate().
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class RcsFxLimiterManager : MonoBehaviour
    {
        private const float MaxFrameDt = 0.1f;
        private const float LinearFloorDecayRate = 0.035f; // Gentle tail finish below 5% for deterministic snap-to-zero without distorting main blowdown curve

        private static readonly Dictionary<int, RcsFxState> StatesById = new Dictionary<int, RcsFxState>(64);
        private static readonly List<RcsFxState> ActiveStates = new List<RcsFxState>(32);

        internal static bool InFixedUpdate;
        internal static bool IsInternalDeactivate;
        internal static float LastFrameDt;

        private void Awake()
        {
            RcsFxLimiterSettings.RefreshFromGame();

            GameEvents.OnGameSettingsApplied.Add(OnSettingsChanged);
            GameEvents.onGameStateLoad.Add(OnGameStateLoad);
            GameEvents.onVesselGoOnRails.Add(OnVesselGoOnRails);
            GameEvents.onVesselWillDestroy.Add(OnVesselDestroyed);
            GameEvents.onVesselDestroy.Add(OnVesselDestroyed);
            GameEvents.onGameSceneSwitchRequested.Add(OnSceneSwitchRequested);
        }

        private void OnDestroy()
        {
            GameEvents.OnGameSettingsApplied.Remove(OnSettingsChanged);
            GameEvents.onGameStateLoad.Remove(OnGameStateLoad);
            GameEvents.onVesselGoOnRails.Remove(OnVesselGoOnRails);
            GameEvents.onVesselWillDestroy.Remove(OnVesselDestroyed);
            GameEvents.onVesselDestroy.Remove(OnVesselDestroyed);
            GameEvents.onGameSceneSwitchRequested.Remove(OnSceneSwitchRequested);

            ClearAll();
        }

        private void OnSettingsChanged()
        {
            RcsFxLimiterSettings.RefreshFromGame();
        }

        private void OnGameStateLoad(ConfigNode _)
        {
            RcsFxLimiterSettings.RefreshFromGame();
        }

        private void OnSceneSwitchRequested(GameEvents.FromToAction<GameScenes, GameScenes> _)
        {
            ClearAll();
        }

        private void OnVesselGoOnRails(Vessel vessel)
        {
            if (vessel == null || ActiveStates.Count == 0)
            {
                return;
            }

            for (int i = ActiveStates.Count - 1; i >= 0; i--)
            {
                RcsFxState state = ActiveStates[i];
                if (state.Module == null || state.Module.vessel == vessel)
                {
                    ForceStopState(state, alsoDeactivateStockFx: true);
                }
            }
        }

        private void OnVesselDestroyed(Vessel vessel)
        {
            if (vessel == null || StatesById.Count == 0)
            {
                return;
            }

            // Collect keys only on vessel destruction (rare event, never per-frame)
            List<int> toRemove = null;
            foreach (var kv in StatesById)
            {
                RcsFxState st = kv.Value;
                if (st.Module == null || st.Module.vessel == vessel)
                {
                    RemoveFromActiveList(st);
                    if (toRemove == null)
                    {
                        toRemove = new List<int>(8);
                    }
                    toRemove.Add(kv.Key);
                }
            }

            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    StatesById.Remove(toRemove[i]);
                }
            }
        }

        private void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight)
            {
                LastFrameDt = 0f;
                return;
            }

            if (FlightDriver.Pause || Time.timeScale <= 0f)
            {
                LastFrameDt = 0f;
                return;
            }

            // Use real wall-clock unscaled dt (clamped against hitches) so audio & visual pulses stay
            // crisp and click-free even during 2x-4x physics timewarp or yellow-clock slowdown.
            float dt = Time.unscaledDeltaTime;
            if (dt > MaxFrameDt)
            {
                dt = MaxFrameDt;
            }
            LastFrameDt = dt;

            int activeCount = ActiveStates.Count;
            if (activeCount == 0)
            {
                return;
            }

            if (!RcsFxLimiterSettings.IsAnyActive)
            {
                ForceStopAll(alsoDeactivateStockFx: true);
                return;
            }

            // High rails timewarp: immediately silence everything
            if (TimeWarp.CurrentRate > 1f && TimeWarp.WarpMode == TimeWarp.Modes.HIGH)
            {
                ForceStopAll(alsoDeactivateStockFx: true);
                return;
            }

            // Precompute exponential attack & release factors ONCE per frame (zero Mathf.Exp per nozzle!)
            float attackTau = RcsFxLimiterSettings.AttackTau;
            float attackAlpha = attackTau > 0.0005f ? (1f - Mathf.Exp(-dt / attackTau)) : 1f;
            float releaseTau = RcsFxLimiterSettings.ReleaseTau;
            float releaseAlpha = releaseTau > 0.0005f ? (1f - Mathf.Exp(-dt / releaseTau)) : 1f;
            float linearFloorDrop = LinearFloorDecayRate * dt;
            bool applyStockFx = RcsFxLimiterSettings.IsStockFxActive;
            bool solenoidPwmMode = RcsFxLimiterSettings.SolenoidPwmMode;

            for (int i = activeCount - 1; i >= 0; i--)
            {
                RcsFxState state = ActiveStates[i];
                if (state.Module == null || state.Module.part == null)
                {
                    RemoveFromActiveListAt(i);
                    StatesById.Remove(state.InstanceId);
                    continue;
                }

                bool stillActive = state.Step(dt, attackAlpha, releaseAlpha, linearFloorDrop, applyStockFx, solenoidPwmMode);
                if (!stillActive)
                {
                    RemoveFromActiveListAt(i);
                }
            }
        }

        /// <summary>
        /// Called from ModuleRCS.FixedUpdate Postfix. Reads ModuleRCS.thrustForces[] read-only
        /// without modifying any physics state.
        /// </summary>
        internal static void RecordRawThrust(ModuleRCS rcs, bool isOperating)
        {
            if (rcs == null)
            {
                return;
            }

            // Ultra-fast idle bypass: if module isn't operating and nothing is active, do zero work.
            if (!isOperating)
            {
                if (ActiveStates.Count == 0)
                {
                    return;
                }

                int id = rcs.GetInstanceID();
                if (StatesById.TryGetValue(id, out RcsFxState existing) && existing.InActiveList)
                {
                    existing.ClearLatestRaw();
                }
                return;
            }

            float[] forces = rcs.thrustForces;
            if (forces == null || forces.Length == 0)
            {
                return;
            }

            float thrusterPower = rcs.thrusterPower;
            if (thrusterPower <= 1e-6f)
            {
                return;
            }

            int count = forces.Length;
            float invVisualPower = 1f / thrusterPower;

            // Normalize deadband trigger relative to Thrust Limiter (thrustPercentage) so a deliberately
            // limited RCS block still triggers cleanly while SAS micro-jitter is still suppressed.
            float pctScale = rcs.thrustPercentage * 0.01f;
            if (pctScale < 0.05f)
            {
                pctScale = 0.05f;
            }
            else if (pctScale > 1f)
            {
                pctScale = 1f;
            }
            float invTriggerPower = 1f / (thrusterPower * pctScale);
            float actThresh = RcsFxLimiterSettings.ActivationThreshold;

            int instanceId = rcs.GetInstanceID();
            bool hasExisting = StatesById.TryGetValue(instanceId, out RcsFxState state);

            // If this module is currently sleeping/untracked, check whether ANY nozzle crosses the
            // activation deadband before allocating state or touching arrays.
            if (!hasExisting || !state.InActiveList)
            {
                bool anyAboveDeadband = false;
                for (int i = 0; i < count; i++)
                {
                    float f = forces[i];
                    if (f > 0f && (f * invTriggerPower) >= actThresh)
                    {
                        anyAboveDeadband = true;
                        break;
                    }
                }

                if (!anyAboveDeadband)
                {
                    return;
                }

                if (!hasExisting)
                {
                    state = new RcsFxState(rcs, count);
                    StatesById.Add(instanceId, state);
                }
                else if (state.NozzleCount != count)
                {
                    state.EnsureCapacity(count);
                }
            }
            else if (state.NozzleCount != count)
            {
                state.EnsureCapacity(count);
            }

            state.SolenoidPulsePower = pctScale;

            float[] latestVis = state.LatestRawVisual;
            float[] latestTrig = state.LatestRawTrigger;
            float[] peakVis = state.PeakRawVisual;
            float[] peakTrig = state.PeakRawTrigger;

            for (int i = 0; i < count; i++)
            {
                float f = forces[i];
                if (f > 0f)
                {
                    float vis = f * invVisualPower;
                    if (vis > 1f) vis = 1f;

                    float trig = f * invTriggerPower;
                    if (trig > 1f) trig = 1f;

                    latestVis[i] = vis;
                    latestTrig[i] = trig;

                    if (vis > peakVis[i]) peakVis[i] = vis;
                    if (trig > peakTrig[i]) peakTrig[i] = trig;
                }
                else
                {
                    latestVis[i] = 0f;
                    latestTrig[i] = 0f;
                }
            }

            if (!state.InActiveList)
            {
                AddToActiveList(state);
            }
        }

        internal static RcsFxState TryGetState(ModuleRCS rcs)
        {
            if (rcs == null || StatesById.Count == 0)
            {
                return null;
            }

            StatesById.TryGetValue(rcs.GetInstanceID(), out RcsFxState state);
            return state;
        }

        internal static void ForceStop(ModuleRCS rcs, bool alsoDeactivateStockFx)
        {
            if (rcs == null || StatesById.Count == 0)
            {
                return;
            }

            if (StatesById.TryGetValue(rcs.GetInstanceID(), out RcsFxState state))
            {
                ForceStopState(state, alsoDeactivateStockFx);
            }
        }

        internal static void ForceStopAll(bool alsoDeactivateStockFx)
        {
            for (int i = ActiveStates.Count - 1; i >= 0; i--)
            {
                ForceStopState(ActiveStates[i], alsoDeactivateStockFx);
            }
            ActiveStates.Clear();
        }

        internal static void ResetPwmAccumulators()
        {
            for (int i = 0; i < ActiveStates.Count; i++)
            {
                ActiveStates[i].ResetPwmAccumulator();
            }
        }

        internal static void RemoveModule(ModuleRCS rcs)
        {
            if (rcs == null || StatesById.Count == 0)
            {
                return;
            }

            int id = rcs.GetInstanceID();
            if (StatesById.TryGetValue(id, out RcsFxState state))
            {
                RemoveFromActiveList(state);
                StatesById.Remove(id);
            }
        }

        internal static void ClearAll()
        {
            for (int i = 0; i < ActiveStates.Count; i++)
            {
                ActiveStates[i].InActiveList = false;
                ActiveStates[i].ActiveListIndex = -1;
            }
            ActiveStates.Clear();
            StatesById.Clear();
            InFixedUpdate = false;
            IsInternalDeactivate = false;
            LastFrameDt = 0f;
        }

        private static void ForceStopState(RcsFxState state, bool alsoDeactivateStockFx)
        {
            if (state == null)
            {
                return;
            }

            state.ResetAll();
            RemoveFromActiveList(state);

            if (alsoDeactivateStockFx && state.Module != null && state.Module.part != null)
            {
                IsInternalDeactivate = true;
                try
                {
                    state.Module.DeactivatePowerFX();
                }
                catch (Exception ex)
                {
                    if (RcsFxLimiterSettings.DebugLog)
                    {
                        Debug.LogWarning($"[RcsFxLimiter] DeactivatePowerFX exception during ForceStop: {ex.Message}");
                    }
                }
                finally
                {
                    IsInternalDeactivate = false;
                }
            }
        }

        private static void AddToActiveList(RcsFxState state)
        {
            if (state.InActiveList)
            {
                return;
            }

            state.ActiveListIndex = ActiveStates.Count;
            state.InActiveList = true;
            ActiveStates.Add(state);
        }

        private static void RemoveFromActiveList(RcsFxState state)
        {
            if (!state.InActiveList)
            {
                return;
            }

            int idx = state.ActiveListIndex;
            if ((uint)idx < (uint)ActiveStates.Count && ActiveStates[idx] == state)
            {
                RemoveFromActiveListAt(idx);
            }
            else
            {
                state.InActiveList = false;
                state.ActiveListIndex = -1;
            }
        }

        private static void RemoveFromActiveListAt(int idx)
        {
            int lastIdx = ActiveStates.Count - 1;
            RcsFxState removed = ActiveStates[idx];
            removed.InActiveList = false;
            removed.ActiveListIndex = -1;
            removed.ClearRawAndPeaks();

            if (idx != lastIdx)
            {
                RcsFxState moved = ActiveStates[lastIdx];
                ActiveStates[idx] = moved;
                moved.ActiveListIndex = idx;
            }

            ActiveStates.RemoveAt(lastIdx);
        }
    }
}
