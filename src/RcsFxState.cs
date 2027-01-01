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
        private const float MinPwmPulseQuantum = 0.020f;
        private const float PwmPreTriggerRatio = 0.15f;
        private const float PwmIdlePosBleedRate = 0.04f;
        private const float PwmIdleNegRecoverRate = 0.15f;
        private const float PwmAccumZeroEpsilon = 0.0001f;

        public readonly ModuleRCS Module;
        public readonly ModuleRCSFX ModuleFx;
        public readonly int InstanceId;

        public bool InActiveList;
        public int ActiveListIndex = -1;
        public int NozzleCount;
        public float SolenoidPulsePower = 1f;

        // Flat parallel per-nozzle arrays (zero per-frame GC)
        public float[] LatestRawVisual;
        public float[] LatestRawTrigger;
        public float[] PeakRawVisual;
        public float[] PeakRawTrigger;

        public byte[] NozzleState;
        public float[] HoldTimer;
        public float[] CooldownTimer;
        public float[] LatchedPower;
        public float[] PwmAccumulator;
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
                    Array.Clear(PwmAccumulator, oldCount, delta);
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
            ResizeArray(ref PwmAccumulator, oldLen, newCap);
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
            Array.Clear(PwmAccumulator, 0, NozzleCount);
            Array.Clear(CurrentPower, 0, NozzleCount);
            Array.Clear(LastSentFx, 0, NozzleCount);
        }

        public void ResetPwmAccumulator()
        {
            if (NozzleCount > 0 && PwmAccumulator != null)
            {
                Array.Clear(PwmAccumulator, 0, NozzleCount);
            }
        }

        /// <summary>
        /// Advances the per-nozzle rate limiter & envelope smoother by dt seconds (either
        /// Realistic Solenoid PWM / PWPF mode or Analog rate-limited mode),
        /// and pushes filtered FX to ModuleRCSFX / ModuleRCS if enabled.
        /// Returns true if any nozzle still has active FX, timers, impulse accumulator, or pending zero transitions.
        /// </summary>
        public bool Step(float dt, float attackAlpha, float releaseAlpha, float linearFloorDrop, bool applyStockFx, bool solenoidPwmMode)
        {
            if (solenoidPwmMode)
            {
                return StepSolenoidPwm(dt, attackAlpha, releaseAlpha, linearFloorDrop, applyStockFx);
            }
            return StepAnalog(dt, attackAlpha, releaseAlpha, linearFloorDrop, applyStockFx);
        }

        /// <summary>
        /// Realistic Solenoid PWM (PWPF / Leading-Edge Sigma-Delta Impulse Modulator):
        /// Translates analog SAS/MechJeb throttle (0..1) into full-power ON/OFF spacecraft solenoid pulses.
        /// - Low/medium throttle: exact impulse-conserving full-power puffs spaced by demand duty cycle.
        /// - Above cooldown saturation: automatically widens pulse duration to preserve average impulse without chatter.
        /// - High/manual throttle (>= PwmContinuousThreshold): instant 0-lag ignition and unbroken continuous burn.
        /// - Physics, thrustForces[], propellant flow, and SAS torques remain 100% untouched.
        /// </summary>
        private bool StepSolenoidPwm(float dt, float attackAlpha, float releaseAlpha, float linearFloorDrop, bool applyStockFx)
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
            float contThresh = RcsFxLimiterSettings.PwmContinuousThreshold;

            float pulseQuantum = minOn > MinPwmPulseQuantum ? minOn : MinPwmPulseQuantum;
            float preTrigger = pulseQuantum * PwmPreTriggerRatio;
            float maxAccum = pulseQuantum * 1.5f;
            float minAccum = -pulseQuantum * 1.25f;
            float basePulsePower = SolenoidPulsePower;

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
            float[] accumArr = PwmAccumulator;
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
                float accum = accumArr[i];

                float pulsePower = basePulsePower;
                if (rawVis > pulsePower)
                {
                    pulsePower = rawVis > 1f ? 1f : rawVis;
                }
                else if (peakVis > pulsePower)
                {
                    pulsePower = peakVis > 1f ? 1f : peakVis;
                }

                float target;

                switch (st)
                {
                    case StateIdle:
                    {
                        float cmd = (rawTrig > 0f && rawTrig >= actThresh) ? rawTrig : ((peakTrig > 0f && peakTrig >= actThresh) ? peakTrig : 0f);
                        if (cmd > 0f && pulsePower > 0f)
                        {
                            if (cmd >= contThresh)
                            {
                                // High/manual input: instant 0-lag solenoid ignition & continuous burn latch
                                st = StateFiring;
                                hold = pulseQuantum - dt;
                                if (hold < 0f) hold = 0f;
                                if (accum < preTrigger) accum = preTrigger;
                                latched = pulsePower;
                                target = pulsePower;
                            }
                            else
                            {
                                accum += cmd * dt;
                                if (accum > maxAccum) accum = maxAccum;

                                if (accum >= preTrigger)
                                {
                                    // Enough impulse accumulated: snap solenoid valve OPEN at full power
                                    st = StateFiring;
                                    hold = pulseQuantum - dt;
                                    if (hold < 0f) hold = 0f;
                                    accum -= dt;
                                    if (accum < minAccum) accum = minAccum;
                                    latched = pulsePower;
                                    target = pulsePower;
                                }
                                else
                                {
                                    target = 0f;
                                }
                            }
                        }
                        else
                        {
                            target = 0f;
                            // Quiet idle bleed back to zero so stale impulse clears and module sleeps at 0.000 ms
                            if (accum > 0f)
                            {
                                accum -= PwmIdlePosBleedRate * dt;
                                if (accum <= PwmAccumZeroEpsilon) accum = 0f;
                            }
                            else if (accum < 0f)
                            {
                                accum += PwmIdleNegRecoverRate * dt;
                                if (accum >= -PwmAccumZeroEpsilon) accum = 0f;
                            }
                        }
                        break;
                    }

                    case StateFiring:
                    {
                        float cmd = (rawTrig > 0f && rawTrig >= deactThresh) ? rawTrig : 0f;
                        if (hold > 0f)
                        {
                            hold -= dt;
                            if (hold < 0f) hold = 0f;
                        }

                        if (cmd >= contThresh && pulsePower > 0f)
                        {
                            // Continuous burn lock while high/manual demand persists
                            if (accum < preTrigger) accum = preTrigger;
                            latched = pulsePower;
                            target = pulsePower;
                        }
                        else
                        {
                            // Stay open while finishing Minimum Impulse Bit OR paying down surplus impulse
                            bool stayOpen = hold > 0f || (accum > 0f && cmd > 0f);
                            if (stayOpen)
                            {
                                accum += (cmd - 1f) * dt;
                                if (accum < minAccum) accum = minAccum;
                                else if (accum > maxAccum) accum = maxAccum;
                                if (pulsePower > latched) latched = pulsePower;
                                target = latched;
                            }
                            else
                            {
                                // Close solenoid valve cleanly into blowdown decay + valve lockout cooldown
                                if (cmd > 0f)
                                {
                                    accum += cmd * dt;
                                    if (accum > maxAccum) accum = maxAccum;
                                }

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
                        }
                        break;
                    }

                    case StateHoldTail:
                    {
                        // Graceful transition if user switched from Analog to Solenoid PWM mid-pulse
                        hold -= dt;
                        if (hold > 0f)
                        {
                            accum -= dt;
                            if (accum < minAccum) accum = minAccum;
                            target = latched;
                        }
                        else
                        {
                            hold = 0f;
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
                    }

                    case StateCooldown:
                    {
                        float cmd = (rawTrig > 0f && rawTrig >= actThresh) ? rawTrig : ((peakTrig > 0f && peakTrig >= actThresh) ? peakTrig : 0f);
                        if (cmd > 0f)
                        {
                            accum += cmd * dt;
                            if (accum > maxAccum) accum = maxAccum;
                        }

                        cool -= dt;
                        if (cool <= 0f)
                        {
                            cool = 0f;
                            if (cmd >= contThresh && pulsePower > 0f)
                            {
                                st = StateFiring;
                                hold = pulseQuantum - dt;
                                if (hold < 0f) hold = 0f;
                                if (accum < preTrigger) accum = preTrigger;
                                latched = pulsePower;
                                target = pulsePower;
                            }
                            else if (cmd > 0f && accum >= preTrigger && pulsePower > 0f)
                            {
                                st = StateFiring;
                                hold = pulseQuantum - dt;
                                if (hold < 0f) hold = 0f;
                                accum -= dt;
                                if (accum < minAccum) accum = minAccum;
                                latched = pulsePower;
                                target = pulsePower;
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
                    }

                    default:
                        st = StateIdle;
                        hold = 0f;
                        cool = 0f;
                        accum = 0f;
                        target = 0f;
                        break;
                }

                states[i] = st;
                holdArr[i] = hold;
                coolArr[i] = cool;
                latchedArr[i] = latched;
                accumArr[i] = accum;

                // Realistic RCS envelope: fast concave solenoid attack + gradual exponential chamber-blowdown decay
                float cur = AdvanceEnvelope(curArr[i], target, attackAlpha, releaseAlpha, linearFloorDrop);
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
                    if (st != StateIdle || (rawTrig > 0f && rawTrig >= actThresh) || accum > PwmAccumZeroEpsilon || accum < -PwmAccumZeroEpsilon)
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

        private bool StepAnalog(float dt, float attackAlpha, float releaseAlpha, float linearFloorDrop, bool applyStockFx)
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
                float cur = AdvanceEnvelope(curArr[i], target, attackAlpha, releaseAlpha, linearFloorDrop);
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
                    if (st != StateIdle || (rawTrig > 0f && rawTrig >= actThresh))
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

        private static float AdvanceEnvelope(float cur, float target, float attackAlpha, float releaseAlpha, float linearFloorDrop)
        {
            if (target > cur)
            {
                if (attackAlpha >= 1f)
                {
                    return target;
                }

                cur += (target - cur) * attackAlpha;
                if (target - cur < 0.002f)
                {
                    cur = target;
                }
                return cur;
            }

            if (target < cur)
            {
                if (releaseAlpha >= 1f)
                {
                    return target;
                }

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

            return cur;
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
