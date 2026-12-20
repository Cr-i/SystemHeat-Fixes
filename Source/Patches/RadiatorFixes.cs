using System.Reflection;
using HarmonyLib;
using SystemHeat;

namespace SystemHeatFixes.Patches
{
    /// <summary>
    /// Fixes upstream SystemHeat issue #186:
    /// ModuleSystemHeatRadiator initializes private field `lastTemperatureCurveTemperature`
    /// only in OnLoad(). When a radiator is placed from the VAB/SPH parts list, Unity clones
    /// the prefab without copying private non-serialized fields, leaving it at 0.
    /// This causes "Radiator Efficiency: Infinity%" (division by temperatureCurve.Evaluate(0) == 0)
    /// and breaks editor convective cooling.
    /// </summary>
    [HarmonyPatch(typeof(ModuleSystemHeatRadiator), "Start")]
    internal static class RadiatorLastTempCurveFix
    {
        private static readonly FieldInfo LastTempField =
            AccessTools.Field(typeof(ModuleSystemHeatRadiator), "lastTemperatureCurveTemperature");

        private static void Postfix(ModuleSystemHeatRadiator __instance)
        {
            if (__instance == null || LastTempField == null)
                return;

            var curve = __instance.temperatureCurve != null ? __instance.temperatureCurve.Curve : null;
            if (curve != null && curve.length > 0)
            {
                LastTempField.SetValue(__instance, curve[curve.length - 1].time);
            }
        }
    }

    /// <summary>
    /// Fixes upstream SystemHeat issue #176:
    /// When ForceStockRadiatorLogic is false (and Harvester + Converter patches are installed),
    /// ModuleSystemHeatRadiator.FixedUpdate() skips base.FixedUpdate() (ModuleActiveRadiator).
    /// Stock ModuleActiveRadiator.FixedUpdate() is responsible for syncing `IsCooling` with
    /// `_depRad.deployState == EXTENDED`; skipping it leaves foldable radiators stuck at
    /// IsCooling = false (0 kW heat flux) even when extended.
    /// </summary>
    [HarmonyPatch(typeof(ModuleSystemHeatRadiator), "FixedUpdate")]
    internal static class RadiatorDeployableSyncFix
    {
        private static readonly FieldInfo DepRadField =
            AccessTools.Field(typeof(ModuleActiveRadiator), "_depRad");

        private static void Prefix(ModuleSystemHeatRadiator __instance)
        {
            if (!HighLogic.LoadedSceneIsFlight || __instance == null || DepRadField == null)
                return;

            bool stockLogicSkipped = !SystemHeatSettings.ForceStockRadiatorLogic
                && SystemHeatSettings.HarvesterPatchesInstalled
                && SystemHeatSettings.ConverterPatchesInstalled;

            if (!stockLogicSkipped)
                return;

            var depRad = DepRadField.GetValue(__instance) as ModuleDeployableRadiator;
            if (depRad != null)
            {
                __instance.IsCooling = (depRad.deployState == ModuleDeployablePart.DeployState.EXTENDED);
            }
        }
    }
}
