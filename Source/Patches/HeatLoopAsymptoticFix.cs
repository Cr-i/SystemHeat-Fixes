using System.Reflection;
using HarmonyLib;
using SystemHeat;
using UnityEngine;

namespace SystemHeatFixes.Patches
{
    /// <summary>
    /// Fixes upstream SystemHeat issue #179:
    /// In HeatLoop.SimulateIteration(), cooling from above NominalTemperature uses
    ///   Temperature += deltaTemperatureIdeal * Mathf.Clamp01(Mathf.Abs(NominalTemperature - Temperature) / 50f)
    /// Because the damping factor approaches 0 asymptotically as Temperature -> NominalTemperature,
    /// IEEE-754 float32 rounding stalls Temperature permanently above NominalTemperature
    /// (e.g. ~300.0004 K - 300.017 K > 300.0 K), leaving ModuleSystemHeatCryoTank stuck
    /// in "Uncooled" boiloff forever at 1x speed even with massive excess radiator capacity.
    ///
    /// Fix: Enforce a 5% linear floor on cooling convergence toward max(NominalTemperature, envTemp)
    /// when NetFlux <= 0, snapping cleanly to the target once within 0.01 K.
    /// </summary>
    [HarmonyPatch(typeof(HeatLoop), "SimulateIteration")]
    internal static class HeatLoopAsymptoticFix
    {
        private const float MinCoolingScale = 0.05f;
        private const float SnapEpsilon = 0.01f;

        private static readonly MethodInfo GetEnvTempMethod =
            AccessTools.Method(typeof(HeatLoop), "GetEnvironmentTemperature");

        private static void Prefix(HeatLoop __instance, out float __state)
        {
            __state = __instance.Temperature;
        }

        private static void Postfix(HeatLoop __instance, float simTimeStep, float __state)
        {
            // Only intervene when loop started above NominalTemperature, is net-cooling,
            // and remained above NominalTemperature after vanilla's damped step.
            if (__instance.NetFlux > 0f)
                return;

            float nominal = __instance.NominalTemperature;
            if (__state <= nominal || __instance.Temperature <= nominal)
                return;

            float envTemp = SystemHeatSettings.SpaceTemperature;
            if (GetEnvTempMethod != null)
            {
                try
                {
                    envTemp = (float)GetEnvTempMethod.Invoke(__instance, null);
                }
                catch
                {
                    envTemp = SystemHeatSettings.SpaceTemperature;
                }
            }

            float targetTemp = Mathf.Max(nominal, envTemp);
            if (__instance.Temperature <= targetTemp)
                return;

            float newTemp = __instance.Temperature;

            if (__instance.NetFlux < 0f && __instance.CoolantType != null && __instance.Volume > 0f)
            {
                float heatCap = __instance.Volume * __instance.CoolantType.Density * __instance.CoolantType.HeatCapacity;
                if (heatCap > 0f)
                {
                    float unscaledDeltaT = __instance.NetFlux * 1000f / heatCap * simTimeStep; // negative
                    float flooredTemp = __state + unscaledDeltaT * MinCoolingScale;
                    if (flooredTemp < newTemp)
                        newTemp = flooredTemp;
                }
            }

            // Clamp to targetTemp and snap cleanly when within epsilon or if float32 ULP stalled
            if (newTemp <= targetTemp + SnapEpsilon)
            {
                newTemp = targetTemp;
            }
            else if (newTemp >= __state && __instance.NetFlux < 0f)
            {
                // Guaranteed monotonic progress if float32 ULP still absorbed the step
                newTemp = Mathf.Max(targetTemp, __state - SnapEpsilon);
            }

            if (newTemp < __instance.Temperature)
            {
                __instance.Temperature = newTemp;

                var mods = __instance.LoopModules;
                if (mods != null)
                {
                    for (int i = 0; i < mods.Count; i++)
                    {
                        var mod = mods[i];
                        if (mod != null && mod.moduleUsed)
                        {
                            mod.UpdateSimulationValues(nominal, newTemp, __instance.NetFlux);
                        }
                    }
                }
            }
        }
    }
}
