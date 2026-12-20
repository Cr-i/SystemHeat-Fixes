using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSP.Localization;
using UnityEngine;

namespace SystemHeatFixes
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class SystemHeatFixesAddon : MonoBehaviour
    {
        public const string HarmonyId = "com.cr-i.SystemHeatFixes";
        private static bool patched;
        private static bool localizationFixed;

        private void Awake()
        {
            ApplyHarmonyPatches();
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLoad);
        }

        private void OnDestroy()
        {
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoad);
        }

        public static void ApplyHarmonyPatches()
        {
            if (patched)
                return;

            try
            {
                var harmony = new Harmony(HarmonyId);
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                patched = true;
                Debug.Log("[SystemHeatFixes] Applied Harmony patches for SystemHeat successfully.");
            }
            catch (Exception ex)
            {
                Debug.LogError("[SystemHeatFixes] Failed to apply Harmony patches: " + ex);
            }
        }

        /// <summary>
        /// Called automatically by ModuleManager after database patching completes.
        /// </summary>
        public static void ModuleManagerPostLoad()
        {
            FixCryoTankLocalizationUnits();
        }

        private void OnSceneLoad(GameScenes scene)
        {
            if (!localizationFixed && (scene == GameScenes.MAINMENU || scene == GameScenes.SPACECENTER))
            {
                FixCryoTankLocalizationUnits();
            }
        }

        /// <summary>
        /// Fixes upstream SystemHeat localization unit typo where ModuleSystemHeatCryoTank
        /// cooling cost is displayed as "W" even though internal values are in "kW".
        /// </summary>
        public static void FixCryoTankLocalizationUnits()
        {
            try
            {
                var inst = Localizer.Instance;
                if (inst == null)
                    return;

                FieldInfo tagValuesField = AccessTools.Field(typeof(Localizer), "tagValues");
                if (tagValuesField == null)
                    return;

                var dict = tagValuesField.GetValue(inst) as Dictionary<string, string>;
                if (dict == null || dict.Count == 0)
                    return;

                string[] keys =
                {
                    "#LOC_SystemHeat_ModuleSystemHeatCryoTank_PartInfoBoiloff",
                    "#LOC_SystemHeat_ModuleSystemHeatCryoTank_Field_CoolingStatus_Editor",
                    "#LOC_SystemHeat_ModuleSystemHeatCryoTank_Field_CoolingStatus_Cooling"
                };

                int updated = 0;
                for (int i = 0; i < keys.Length; i++)
                {
                    string key = keys[i];
                    string val;
                    if (!dict.TryGetValue(key, out val) || string.IsNullOrEmpty(val))
                        continue;

                    string fixedVal = val
                        .Replace("<<3>>W", "<<3>> kW")
                        .Replace("<<1>>W", "<<1>> kW");

                    if (!string.Equals(fixedVal, val, StringComparison.Ordinal))
                    {
                        dict[key] = fixedVal;
                        updated++;
                    }
                }

                localizationFixed = true;
                if (updated > 0)
                {
                    Debug.Log("[SystemHeatFixes] Fixed 'W' -> 'kW' unit typo in " + updated + " SystemHeat CryoTank localization strings.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SystemHeatFixes] Could not patch localization units: " + ex.Message);
            }
        }
    }
}
