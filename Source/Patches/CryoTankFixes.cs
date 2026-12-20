using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSP.Localization;
using SystemHeat;
using UnityEngine;

namespace SystemHeatFixes.Patches
{
    /// <summary>
    /// Runtime fixes for ModuleSystemHeatCryoTank:
    /// 1. Adds a 0.05 K float32 epsilon guard in ResolveHeat() and Update() so microscopic
    ///    floating-point rounding noise above CryocoolerTemperature never causes phantom
    ///    boiloff or "Uncooled" UI flicker (#179 defense-in-depth).
    /// 2. Null-guards IsPartResourcePresent() and prunes undefined resources in GetInfo()
    ///    so typo'd / missing RESOURCE_DEFINITION names (e.g. IFS AluminiumLOX) never throw
    ///    uncaught NullReferenceExceptions every frame.
    /// 3. Subscribes to GameEvents.onPartResourceListChange in Flight so in-flight fuel
    ///    switching (InterstellarFuelSwitch / B9PartSwitch) immediately refreshes
    ///    HasAnyBoiloffResource, maxFuelAmount, and finalCoolingHeatCost without reload.
    /// </summary>
    internal static class CryoTankReflection
    {
        public const float TempEpsilon = 0.05f;

        public static readonly FieldInfo HeatModuleField =
            AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "heatModule");
        public static readonly FieldInfo FuelsField =
            AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "fuels");
        public static readonly FieldInfo MaxFuelAmountField =
            AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "maxFuelAmount");
        public static readonly FieldInfo FinalCoolingHeatCostField =
            AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "finalCoolingHeatCost");
        public static readonly PropertyInfo HasAnyBoiloffResourceProp =
            AccessTools.Property(typeof(ModuleSystemHeatCryoTank), "HasAnyBoiloffResource");
        public static readonly MethodInfo GetMaxSourceTempMethod =
            AccessTools.Method(typeof(ModuleSystemHeatCryoTank), "GetMaxSourceTemperature");
        public static readonly MethodInfo GetTotalMaxResMethod =
            AccessTools.Method(typeof(ModuleSystemHeatCryoTank), "GetTotalMaxResouceAmount");
        public static readonly MethodInfo GetTotalCoolingCostMethod =
            AccessTools.Method(typeof(ModuleSystemHeatCryoTank), "GetTotalCoolingCost");
        public static readonly MethodInfo IsCoolableMethod =
            AccessTools.Method(typeof(ModuleSystemHeatCryoTank), "IsCoolable");
        public static readonly MethodInfo ClearHeatMethod =
            AccessTools.Method(typeof(ModuleSystemHeatCryoTank), "ClearHeat");

        public static void RefreshFlightResources(ModuleSystemHeatCryoTank tank)
        {
            if (tank == null || tank.part == null)
                return;

            var fuels = FuelsField.GetValue(tank) as List<BoiloffFuel>;
            var heatModule = HeatModuleField.GetValue(tank) as ModuleSystemHeat;
            if (fuels == null || heatModule == null)
                return;

            bool hasAny = false;
            for (int i = 0; i < fuels.Count; i++)
            {
                var fuel = fuels[i];
                if (fuel != null && tank.IsPartResourcePresent(fuel.fuelName, tank.part))
                {
                    hasAny = true;
                    fuel.Initialize();
                }
                else if (fuel != null)
                {
                    fuel.fuelPresent = false;
                }
            }

            if (HasAnyBoiloffResourceProp != null && HasAnyBoiloffResourceProp.GetSetMethod(true) != null)
            {
                HasAnyBoiloffResourceProp.GetSetMethod(true).Invoke(tank, new object[] { hasAny });
            }

            if (!hasAny)
            {
                tank.Events["Disable"].guiActive = false;
                tank.Events["Enable"].guiActive = false;
                tank.Fields["BoiloffStatus"].guiActive = false;
                tank.Fields["CoolingStatus"].guiActive = false;
                MaxFuelAmountField.SetValue(tank, 0d);
                FinalCoolingHeatCostField.SetValue(tank, 0d);
                tank.currentCoolingHeatCost = 0d;
                if (ClearHeatMethod != null)
                    ClearHeatMethod.Invoke(tank, null);
                heatModule.SetSystemHeatModuleEnabled(false);
                return;
            }

            double maxFuel = (double)GetTotalMaxResMethod.Invoke(tank, null);
            float totalCost = (float)GetTotalCoolingCostMethod.Invoke(tank, null);
            MaxFuelAmountField.SetValue(tank, maxFuel);

            if (totalCost > 0f)
            {
                double finalCost = maxFuel / 1000.0 * totalCost;
                FinalCoolingHeatCostField.SetValue(tank, finalCost);
                tank.Events["Disable"].guiActive = true;
                tank.Events["Enable"].guiActive = true;
                heatModule.SetSystemHeatModuleEnabled(true);
            }
            else
            {
                FinalCoolingHeatCostField.SetValue(tank, 0d);
                heatModule.SetSystemHeatModuleEnabled(false);
            }
        }
    }

    internal sealed class CryoTankResourceSyncBehaviour : MonoBehaviour
    {
        private ModuleSystemHeatCryoTank tank;

        public void Bind(ModuleSystemHeatCryoTank target)
        {
            if (tank == target)
                return;

            if (tank == null)
                GameEvents.onPartResourceListChange.Add(OnPartResourceListChange);

            tank = target;
        }

        private void OnDestroy()
        {
            GameEvents.onPartResourceListChange.Remove(OnPartResourceListChange);
            tank = null;
        }

        private void OnPartResourceListChange(Part changedPart)
        {
            if (tank == null || !HighLogic.LoadedSceneIsFlight)
                return;

            if (changedPart == tank.part)
            {
                CryoTankReflection.RefreshFlightResources(tank);
            }
        }
    }

    [HarmonyPatch(typeof(ModuleSystemHeatCryoTank), "IsPartResourcePresent")]
    internal static class CryoTankNullGuardPatch
    {
        private static bool Prefix(string resourceName, Part p, ref bool __result)
        {
            if (string.IsNullOrEmpty(resourceName) || p == null || PartResourceLibrary.Instance == null)
            {
                __result = false;
                return false;
            }

            if (PartResourceLibrary.Instance.GetDefinition(resourceName) == null)
            {
                __result = false;
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(ModuleSystemHeatCryoTank), "GetInfo")]
    internal static class CryoTankGetInfoNullGuardPatch
    {
        private static void Prefix(ModuleSystemHeatCryoTank __instance)
        {
            if (PartResourceLibrary.Instance == null)
                return;

            var fuels = CryoTankReflection.FuelsField.GetValue(__instance) as List<BoiloffFuel>;
            if (fuels == null || fuels.Count == 0)
                return;

            for (int i = fuels.Count - 1; i >= 0; i--)
            {
                var fuel = fuels[i];
                if (fuel == null || string.IsNullOrEmpty(fuel.fuelName) ||
                    PartResourceLibrary.Instance.GetDefinition(fuel.fuelName) == null)
                {
                    string partName = __instance.part != null ? __instance.part.name : "unknown";
                    string fname = fuel != null ? fuel.fuelName : "null";
                    Debug.LogWarning("[SystemHeatFixes] Removed undefined BOILOFFCONFIG fuel '" + fname + "' on part '" + partName + "' to prevent NullReferenceException.");
                    fuels.RemoveAt(i);
                }
            }
        }
    }

    [HarmonyPatch(typeof(ModuleSystemHeatCryoTank), "ResolveHeat")]
    internal static class CryoTankResolveHeatEpsilonPatch
    {
        private static void Postfix(ModuleSystemHeatCryoTank __instance, ref bool __result)
        {
            if (!__result || !__instance.CoolingEnabled)
                return;

            var heatModule = CryoTankReflection.HeatModuleField.GetValue(__instance) as ModuleSystemHeat;
            if (heatModule == null)
                return;

            float maxSourceTemp = (float)CryoTankReflection.GetMaxSourceTempMethod.Invoke(__instance, null);
            if (maxSourceTemp > 0f && heatModule.LoopTemperature <= maxSourceTemp + CryoTankReflection.TempEpsilon)
            {
                __result = false;
            }
        }
    }

    [HarmonyPatch(typeof(ModuleSystemHeatCryoTank), "Update")]
    internal static class CryoTankUpdateEpsilonPatch
    {
        private static void Postfix(ModuleSystemHeatCryoTank __instance)
        {
            if (!HighLogic.LoadedSceneIsFlight || !__instance.HasAnyBoiloffResource || !__instance.CoolingEnabled)
                return;

            if (__instance.part == null || !__instance.part.IsPAWVisible())
                return;

            var heatModule = CryoTankReflection.HeatModuleField.GetValue(__instance) as ModuleSystemHeat;
            if (heatModule == null)
                return;

            if (!(bool)CryoTankReflection.IsCoolableMethod.Invoke(__instance, null))
                return;

            float maxSourceTemp = (float)CryoTankReflection.GetMaxSourceTempMethod.Invoke(__instance, null);
            if (maxSourceTemp > 0f &&
                heatModule.LoopTemperature > maxSourceTemp &&
                heatModule.LoopTemperature <= maxSourceTemp + CryoTankReflection.TempEpsilon)
            {
                double finalCost = (double)CryoTankReflection.FinalCoolingHeatCostField.GetValue(__instance);
                __instance.BoiloffStatus = Localizer.Format("#LOC_SystemHeat_ModuleSystemHeatCryoTank_Field_BoiloffStatus_Insulated");
                __instance.CoolingStatus = Localizer.Format("#LOC_SystemHeat_ModuleSystemHeatCryoTank_Field_CoolingStatus_Cooling", finalCost.ToString("F2"));
            }
        }
    }

    [HarmonyPatch(typeof(ModuleSystemHeatCryoTank), "Start")]
    internal static class CryoTankFlightSyncPatch
    {
        private static void Postfix(ModuleSystemHeatCryoTank __instance)
        {
            if (!HighLogic.LoadedSceneIsFlight || __instance == null || __instance.gameObject == null)
                return;

            var sync = __instance.gameObject.GetComponent<CryoTankResourceSyncBehaviour>();
            if (sync == null)
                sync = __instance.gameObject.AddComponent<CryoTankResourceSyncBehaviour>();

            sync.Bind(__instance);
        }
    }
}
