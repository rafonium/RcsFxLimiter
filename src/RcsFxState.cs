using System;
using UnityEngine;

namespace RcsFxLimiter
{
    /// <summary>
    /// Per-ModuleRCS flat-array FX rate limiter & envelope state.
    /// Zero heap allocations during runtime updates (only grows if thruster count increases dynamically).
    /// </summary>
    internal sealed class RcsFxState
    {
        private const byte StateIdle = 0;
        private const byte StateFiring = 1;
        private const byte StateHoldTail = 2;
        private const byte StateCooldown = 3;

        private const float SnapZeroThreshold = 0.0015f;

        public readonly ModuleRCS Module;
        public readonly ModuleRCSFX ModuleFx;
        public readonly int InstanceId;

        public bool InActiveList;
        public int ActiveListIndex = -1;
        public int NozzleCount;

        // Flat parallel per-nozzle arrays (zero per-frame GC)
        public float[] LatestRawVisual;
        public float[] LatestRawTrigger;
        public float[] PeakRawVisual;
        public float[] PeakRawTrigger;

        public byte[] NozzleState;
        public float[] HoldTimer;
        public float[] CooldownTimer;
        public float[] LatchedPower;
        public float[] CurrentPower;
        public float[] LastSentFx;

        public RcsFxState(ModuleRCS module, int initialCount)
        {
            Module = module;
            ModuleFx = module as ModuleRCSFX;
            InstanceId = module.GetInstanceID();
            EnsureCapacity(initialCount);
        }

        public void EnsureCapacity(int count)
        {
            if (count <= 0)
            {
                NozzleCount = 0;
                return;
            }

            if (CurrentPower != null && CurrentPower.Length >= count)
            {
                if (count > NozzleCount)
                {
                    // Clear newly exposed tail slots
                    int oldCount = NozzleCount;
                    int delta = count - oldCount;
                    Array.Clear(LatestRawVisual, oldCount, delta);
                    Array.Clear(LatestRawTrigger, oldCount, delta);
                    Array.Clear(PeakRawVisual, oldCount, delta);
                    Array.Clear(PeakRawTrigger, oldCount, delta);
                    Array.Clear(NozzleState, oldCount, delta);
                    Array.Clear(HoldTimer, oldCount, delta);
                    Array.Clear(CooldownTimer, oldCount, delta);
                    Array.Clear(LatchedPower, oldCount, delta);
                    Array.Clear(CurrentPower, oldCount, delta);
                    Array.Clear(LastSentFx, oldCount, delta);
                }
                NozzleCount = count;
                return;
            }

            int oldLen = NozzleCount;
            int newCap = count;

            ResizeArray(ref LatestRawVisual, oldLen, newCap);
            ResizeArray(ref LatestRawTrigger, oldLen, newCap);
            ResizeArray(ref PeakRawVisual, oldLen, newCap);
            ResizeArray(ref PeakRawTrigger, oldLen, newCap);
            ResizeArray(ref NozzleState, oldLen, newCap);
            ResizeArray(ref HoldTimer, oldLen, newCap);
            ResizeArray(ref CooldownTimer, oldLen, newCap);
            ResizeArray(ref LatchedPower, oldLen, newCap);
            ResizeArray(ref CurrentPower, oldLen, newCap);
            ResizeArray(ref LastSentFx, oldLen, newCap);

            NozzleCount = count;
        }

        private static void ResizeArray<T>(ref T[] array, int copyCount, int newCap)
        {
            T[] next = new T[newCap];
            if (array != null && copyCount > 0)
            {
                int toCopy = copyCount < array.Length ? copyCount : array.Length;
                if (toCopy > newCap)
                {
                    toCopy = newCap;
                }
                Array.Copy(array, next, toCopy);
            }
            array = next;
        }

        public void ClearLatestRaw()
        {
            if (NozzleCount > 0)
            {
                Array.Clear(LatestRawVisual, 0, NozzleCount);
                Array.Clear(LatestRawTrigger, 0, NozzleCount);
            }
        }

        public void ClearRawAndPeaks()
        {
            if (NozzleCount > 0)
            {
                Array.Clear(LatestRawVisual, 0, NozzleCount);
                Array.Clear(LatestRawTrigger, 0, NozzleCount);
                Array.Clear(PeakRawVisual, 0, NozzleCount);
                Array.Clear(PeakRawTrigger, 0, NozzleCount);
            }
        }

        public void ResetAll()
        {
            if (NozzleCount <= 0)
            {
                return;
            }

            Array.Clear(LatestRawVisual, 0, NozzleCount);
            Array.Clear(LatestRawTrigger, 0, NozzleCount);
            Array.Clear(PeakRawVisual, 0, NozzleCount);
            Array.Clear(PeakRawTrigger, 0, NozzleCount);
            Array.Clear(NozzleState, 0, NozzleCount);
            Array.Clear(HoldTimer, 0, NozzleCount);
            Array.Clear(CooldownTimer, 0, NozzleCount);
            Array.Clear(LatchedPower, 0, NozzleCount);
            Array.Clear(CurrentPower, 0, NozzleCount);
            Array.Clear(LastSentFx, 0, NozzleCount);
        }

        /// <summary>
        /// Advances the 4-state per-nozzle rate limiter & envelope smoother by dt seconds,
        /// and pushes filtered FX to ModuleRCSFX / ModuleRCS if enabled.
        /// Returns true if any nozzle still has active FX, timers, or pending zero transitions.
        /// </summary>
        public bool Step(float dt, float attackAlpha, float releaseAlpha, float linearFloorDrop, bool applyStockFx)
        {
            int count = NozzleCount;
            if (count <= 0)
            {
                return false;
            }

            float actThresh = RcsFxLimiterSettings.ActivationThreshold;
            float deactThresh = RcsFxLimiterSettings.DeactivationThreshold;
            float minOn = RcsFxLimiterSettings.MinOnTime;
            float minOff = RcsFxLimiterSettings.MinOffTime;

            bool anyActive = false;
            bool anyTurningOff = false;
            bool anyPositive = false;

            float[] latestVis = LatestRawVisual;
            float[] latestTrig = LatestRawTrigger;
            float[] peakVisArr = PeakRawVisual;
            float[] peakTrigArr = PeakRawTrigger;
            byte[] states = NozzleState;
            float[] holdArr = HoldTimer;
            float[] coolArr = CooldownTimer;
            float[] latchedArr = LatchedPower;
            float[] curArr = CurrentPower;
            float[] lastSent = LastSentFx;

            for (int i = 0; i < count; i++)
            {
                float rawTrig = latestTrig[i];
                float rawVis = latestVis[i];
                float peakTrig = peakTrigArr[i];
                float peakVis = peakVisArr[i];

                // Consume inter-frame peak for next render frame
                peakTrigArr[i] = rawTrig;
                peakVisArr[i] = rawVis;

                byte st = states[i];
                float hold = holdArr[i];
                float cool = coolArr[i];
                float latched = latchedArr[i];
                float target;

                switch (st)
                {
                    case StateIdle:
                        if (peakTrig >= actThresh && peakVis > 0f)
                        {
                            latched = peakVis;
                            target = peakVis;
                            if (rawTrig >= deactThresh)
                            {
                                st = StateFiring;
                                hold = minOn;
                            }
                            else if (minOn > 0f)
                            {
                                // Brief sub-frame pulse: stretch to realistic minimum puff duration
                                st = StateHoldTail;
                                hold = minOn;
                            }
                            else
                            {
                                st = minOff > 0f ? StateCooldown : StateIdle;
                                cool = minOff;
                                hold = 0f;
                            }
                        }
                        else
                        {
                            target = 0f;
                        }
                        break;

                    case StateFiring:
                        if (hold > 0f)
                        {
                            hold -= dt;
                            if (hold < 0f)
                            {
                                hold = 0f;
                            }
                        }

                        if (rawTrig >= deactThresh && rawVis > 0f)
                        {
                            latched = rawVis;
                            target = rawVis;
                        }
                        else if (hold > 0f)
                        {
                            // Raw thrust ended early; finish minimum on-time puff cleanly
                            st = StateHoldTail;
                            target = latched;
                        }
                        else
                        {
                            if (minOff > 0f)
                            {
                                st = StateCooldown;
                                cool = minOff;
                            }
                            else
                            {
                                st = StateIdle;
                                cool = 0f;
                            }
                            target = 0f;
                        }
                        break;

                    case StateHoldTail:
                        hold -= dt;
                        if (hold > 0f)
                        {
                            target = latched;
                        }
                        else
                        {
                            hold = 0f;
                            if (minOff > 0f)
                            {
                                // Enforce clean pause between pulses so rapid SAS chatter cannot lock opposing nozzles ON
                                st = StateCooldown;
                                cool = minOff;
                                target = 0f;
                            }
                            else if (rawTrig >= actThresh && rawVis > 0f)
                            {
                                st = StateFiring;
                                hold = minOn;
                                latched = rawVis;
                                target = rawVis;
                            }
                            else
                            {
                                st = StateIdle;
                                target = 0f;
                            }
                        }
                        break;

                    case StateCooldown:
                        cool -= dt;
                        if (cool <= 0f)
                        {
                            cool = 0f;
                            if (peakTrig >= actThresh && peakVis > 0f)
                            {
                                latched = peakVis;
                                target = peakVis;
                                if (rawTrig >= deactThresh)
                                {
                                    st = StateFiring;
                                    hold = minOn;
                                }
                                else if (minOn > 0f)
                                {
                                    st = StateHoldTail;
                                    hold = minOn;
                                }
                                else
                                {
                                    st = minOff > 0f ? StateCooldown : StateIdle;
                                    cool = minOff;
                                    hold = 0f;
                                }
                            }
                            else
                            {
                                st = StateIdle;
                                target = 0f;
                            }
                        }
                        else
                        {
                            target = 0f;
                        }
                        break;

                    default:
                        st = StateIdle;
                        hold = 0f;
                        cool = 0f;
                        target = 0f;
                        break;
                }

                states[i] = st;
                holdArr[i] = hold;
                coolArr[i] = cool;
                latchedArr[i] = latched;

                // Realistic RCS envelope: fast concave solenoid attack + gradual exponential chamber-blowdown decay
                float cur = curArr[i];
                if (target > cur)
                {
                    if (attackAlpha >= 1f)
                    {
                        cur = target;
                    }
                    else
                    {
                        cur += (target - cur) * attackAlpha;
                        if (target - cur < 0.002f)
                        {
                            cur = target;
                        }
                    }
                }
                else if (target < cur)
                {
                    if (releaseAlpha >= 1f)
                    {
                        cur = target;
                    }
                    else
                    {
                        cur += (target - cur) * releaseAlpha;
                        if (target <= 0f)
                        {
                            // Keep main decay (1.0 .. 0.05) pure exponential blowdown; only apply tiny linear
                            // tail floor below 5% for smooth crossing of sharp 0.02 audio curves & clean snap-to-zero.
                            if (cur < 0.05f)
                            {
                                cur -= linearFloorDrop;
                            }
                            if (cur <= SnapZeroThreshold)
                            {
                                cur = 0f;
                            }
                        }
                        else if (cur - target < 0.001f)
                        {
                            cur = target;
                        }
                    }
                }

                curArr[i] = cur;

                if (cur > 0f)
                {
                    anyPositive = true;
                    anyActive = true;
                }
                else
                {
                    if (lastSent[i] > 0f)
                    {
                        anyTurningOff = true;
                    }
                    if (st != StateIdle || rawTrig >= actThresh)
                    {
                        anyActive = true;
                    }
                }
            }

            if (applyStockFx && (anyTurningOff || anyPositive))
            {
                ApplyStockFx(count, curArr, lastSent, anyTurningOff, anyPositive);
            }

            return anyActive;
        }

        private void ApplyStockFx(int count, float[] curArr, float[] lastSent, bool anyTurningOff, bool anyPositive)
        {
            if (Module == null || Module.part == null)
            {
                return;
            }

            if (ModuleFx != null)
            {
                Part part = ModuleFx.part;
                string effectName = ModuleFx.runningEffectName;
                if (string.IsNullOrEmpty(effectName))
                {
                    return;
                }

                // Pass 1: Send 0f for nozzles that just finished decaying.
                // Sending turn-offs FIRST ensures AudioMultiPooledFX always finishes the frame
                // with an active nozzle's pitch instead of being overwritten by a 0f nozzle.
                if (anyTurningOff)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (curArr[i] <= 0f && lastSent[i] > 0f)
                        {
                            part.Effect(effectName, 0f, i);
                            lastSent[i] = 0f;
                        }
                    }
                }

                // Pass 2: Send filtered power ONLY for active nozzles (eliminates O(N^2) idle nozzle spam).
                if (anyPositive)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float p = curArr[i];
                        if (p > 0f)
                        {
                            part.Effect(effectName, p, i);
                            lastSent[i] = p;
                        }
                    }
                }
            }
            else
            {
                // Legacy ModuleRCS using FXGroup particles
                var fxGroups = Module.thrusterFX;
                if (fxGroups == null || fxGroups.Count == 0)
                {
                    return;
                }

                int fxCount = count < fxGroups.Count ? count : fxGroups.Count;
                for (int i = 0; i < fxCount; i++)
                {
                    float p = curArr[i];
                    if (p > 0f)
                    {
                        FXGroup grp = fxGroups[i];
                        if (grp != null)
                        {
                            grp.Power = p;
                            grp.setActive(true);
                        }
                        lastSent[i] = p;
                    }
                    else if (lastSent[i] > 0f)
                    {
                        FXGroup grp = fxGroups[i];
                        if (grp != null)
                        {
                            grp.Power = 0f;
                            grp.setActive(false);
                        }
                        lastSent[i] = 0f;
                    }
                }
            }
        }
    }
}
