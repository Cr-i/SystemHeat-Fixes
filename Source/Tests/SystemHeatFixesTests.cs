using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using SystemHeat;
using SystemHeatFixes;

public static class SystemHeatFixesTests
{
    private static int passed = 0;
    private static int failed = 0;

    private static void Assert(bool cond, string name, string detail = "")
    {
        if (cond)
        {
            passed++;
            Console.WriteLine("  [PASS] " + name + (string.IsNullOrEmpty(detail) ? "" : " (" + detail + ")"));
        }
        else
        {
            failed++;
            Console.WriteLine("  [FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " (" + detail + ")"));
        }
    }

    private static readonly FieldInfo CachedPtrField =
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr");

    private static T MakeMockUnityObject<T>() where T : UnityEngine.Object
    {
        var obj = (T)FormatterServices.GetUninitializedObject(typeof(T));
        if (CachedPtrField != null)
            CachedPtrField.SetValue(obj, new IntPtr(1));
        return obj;
    }

    private static HeatLoop MakeTestLoop(float startTemp, float nominalTemp, float netFlux, float volume)
    {
        // Construct HeatLoop without invoking Unity/KSP scene globals
        var loop = (HeatLoop)FormatterServices.GetUninitializedObject(typeof(HeatLoop));
        loop.ID = 0;
        loop.Temperature = startTemp;
        loop.NominalTemperature = nominalTemp;
        loop.Volume = volume;
        loop.CoolantType = new CoolantType
        {
            Name = "Basic Coolant",
            Density = 1000f,
            HeatCapacity = 4f
        };

        var mod = MakeMockUnityObject<ModuleSystemHeat>();
        mod.moduleUsed = true;
        mod.volume = volume;
        mod.totalSystemFlux = netFlux;
        mod.systemNominalTemperature = nominalTemp;
        mod.ignoreTemperature = false;

        var list = new List<ModuleSystemHeat> { mod };
        AccessTools.Field(typeof(HeatLoop), "modules").SetValue(loop, list);
        return loop;
    }

    private static bool SkipProfilerCtor() => false;
    private static bool FakeInternalHeatFactor(ref double __result) { __result = 0.025; return false; }
    private static bool FakeEnvTemp(ref float __result) { __result = 2.7f; return false; }

    public static int Main(string[] args)
    {
        Console.WriteLine("=== SystemHeatFixes Runtime Harmony Test Suite ===");

        // Stub Unity native ProfilerMarker icall for headless Mono testing
        var testHarnessHarmony = new Harmony("com.cr-i.SystemHeatFixes.TestStubs");
        var profilerCtor = AccessTools.Constructor(typeof(Unity.Profiling.ProfilerMarker), new[] { typeof(string) });
        if (profilerCtor != null)
            testHarnessHarmony.Patch(profilerCtor, prefix: new HarmonyMethod(typeof(SystemHeatFixesTests), "SkipProfilerCtor"));
        var profilerBegin = AccessTools.Method(typeof(Unity.Profiling.ProfilerMarker), "Begin", Type.EmptyTypes);
        if (profilerBegin != null)
            testHarnessHarmony.Patch(profilerBegin, prefix: new HarmonyMethod(typeof(SystemHeatFixesTests), "SkipProfilerCtor"));
        var profilerEnd = AccessTools.Method(typeof(Unity.Profiling.ProfilerMarker), "End", Type.EmptyTypes);
        if (profilerEnd != null)
            testHarnessHarmony.Patch(profilerEnd, prefix: new HarmonyMethod(typeof(SystemHeatFixesTests), "SkipProfilerCtor"));
        var physFactor = AccessTools.PropertyGetter(typeof(PhysicsGlobals), "InternalHeatProductionFactor");
        if (physFactor != null)
            testHarnessHarmony.Patch(physFactor, prefix: new HarmonyMethod(typeof(SystemHeatFixesTests), "FakeInternalHeatFactor"));
        var envTempM = AccessTools.Method(typeof(HeatLoop), "GetEnvironmentTemperature");
        if (envTempM != null)
            testHarnessHarmony.Patch(envTempM, prefix: new HarmonyMethod(typeof(SystemHeatFixesTests), "FakeEnvTemp"));

        // Avoid KSP scene access inside GetEnvironmentTemperature by keeping HighLogic.LoadedScene = EDITOR
        // (GetEnvironmentTemperature checks HighLogic.LoadedSceneIsEditor first and returns SpaceTemperature = 2.7f)
        AccessTools.Field(typeof(HighLogic), "LoadedScene").SetValue(null, GameScenes.EDITOR);
        SystemHeatSettings.SpaceTemperature = 2.7f;

        MethodInfo simIter = AccessTools.Method(typeof(HeatLoop), "SimulateIteration", new[] { typeof(float) });
        Assert(simIter != null, "Located HeatLoop.SimulateIteration(float)");

        // 1. Reproduce vanilla SystemHeat #179 BEFORE Harmony patching
        var vanillaLoop = MakeTestLoop(startTemp: 305f, nominalTemp: 300f, netFlux: -5f, volume: 0.5f);
        for (int i = 0; i < 5000; i++)
            simIter.Invoke(vanillaLoop, new object[] { 0.02f });

        Assert(vanillaLoop.Temperature > 300.0f,
            "Reproduced upstream #179 stall BEFORE patch",
            "stalled at " + vanillaLoop.Temperature.ToString("F8") + " K > 300.0 K after 5000 ticks");

        // 2. Apply our Harmony patches LIVE onto SystemHeat.dll
        var harmony = new Harmony(SystemHeatFixesAddon.HarmonyId);
        harmony.PatchAll(typeof(SystemHeatFixesAddon).Assembly);

        int patchedCount = 0;
        foreach (var m in harmony.GetPatchedMethods())
        {
            patchedCount++;
            Console.WriteLine("  [PATCHED] " + m.DeclaringType.FullName + "." + m.Name);
        }
        Assert(patchedCount == 8, "All 8 target methods patched cleanly", "count=" + patchedCount);

        // 3. Re-run exact same #179 scenario AFTER Harmony patching
        var fixedLoop = MakeTestLoop(startTemp: 305f, nominalTemp: 300f, netFlux: -5f, volume: 0.5f);
        int ticksToConverge = -1;
        for (int i = 1; i <= 5000; i++)
        {
            simIter.Invoke(fixedLoop, new object[] { 0.02f });
            if (fixedLoop.Temperature <= 300.0f && ticksToConverge < 0)
            {
                ticksToConverge = i;
                break;
            }
        }
        Assert(fixedLoop.Temperature == 300.0f && ticksToConverge > 0 && fixedLoop.LoopModules[0].currentLoopTemperature == 300.0f,
            "Fixed #179: loop & module converge to exact 300.00000000 K",
            "temp=" + fixedLoop.Temperature.ToString("F8") + " K, modTemp=" + fixedLoop.LoopModules[0].currentLoopTemperature.ToString("F8") + " K in " + ticksToConverge + " ticks (" + (ticksToConverge * 0.02f).ToString("F2") + " s)");

        // 4. Verify overheating (NetFlux > 0) still works identically
        var hotLoop = MakeTestLoop(startTemp: 300f, nominalTemp: 300f, netFlux: +10f, volume: 0.5f);
        for (int i = 0; i < 100; i++)
            simIter.Invoke(hotLoop, new object[] { 0.02f });
        Assert(hotLoop.Temperature > 305.0f,
            "Overheating physics (NetFlux > 0) preserved",
            "temp=" + hotLoop.Temperature.ToString("F2") + " K");

        // 5. Verify IsPartResourcePresent null guard prevents NRE on undefined resource
        var fakeTank = MakeMockUnityObject<ModuleSystemHeatCryoTank>();
        bool resPresent = true;
        bool threw = false;
        try
        {
            resPresent = fakeTank.IsPartResourcePresent("AluminiumLOX", null);
        }
        catch (Exception ex)
        {
            threw = true;
            Console.WriteLine("  Unexpected exception: " + ex);
        }
        Assert(!threw && !resPresent, "IsPartResourcePresent('AluminiumLOX', null) returns false without NRE");

        // 6. Verify ResolveHeat epsilon tolerance (300.01 K -> false, 305.0 K -> true)
        var fakeHeat = MakeMockUnityObject<ModuleSystemHeat>();
        fakeHeat.moduleUsed = true;
        fakeHeat.currentLoopTemperature = 300.01f;
        var fluxesField = AccessTools.Field(typeof(ModuleSystemHeat), "fluxes");
        var tempsField = AccessTools.Field(typeof(ModuleSystemHeat), "temperatures");
        if (fluxesField != null) fluxesField.SetValue(fakeHeat, new Dictionary<string, float>());
        if (tempsField != null) tempsField.SetValue(fakeHeat, new Dictionary<string, float>());

        var fuel = (BoiloffFuel)FormatterServices.GetUninitializedObject(typeof(BoiloffFuel));
        fuel.fuelName = "LqdHydrogen";
        fuel.cryoTemperature = 300f;
        fuel.coolingHeatCost = 0.1667f;
        fuel.fuelPresent = true;

        fakeTank.CoolingAllowed = true;
        fakeTank.CoolingEnabled = true;
        fakeTank.moduleID = "CryoModule";
        AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "heatModule").SetValue(fakeTank, fakeHeat);
        AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "fuels").SetValue(fakeTank, new List<BoiloffFuel> { fuel });
        AccessTools.Field(typeof(ModuleSystemHeatCryoTank), "finalCoolingHeatCost").SetValue(fakeTank, 1.0);

        bool boilsAt300_01 = fakeTank.ResolveHeat();
        Assert(!boilsAt300_01, "ResolveHeat epsilon suppresses phantom boiloff at 300.01 K");

        fakeHeat.currentLoopTemperature = 305.0f;
        bool boilsAt305 = fakeTank.ResolveHeat();
        Assert(boilsAt305, "ResolveHeat still triggers real boiloff at 305.0 K");

        // 7. Verify reflection fields for #186 and #176 exist on real DLLs
        Assert(AccessTools.Field(typeof(ModuleSystemHeatRadiator), "lastTemperatureCurveTemperature") != null,
            "#186 field ModuleSystemHeatRadiator.lastTemperatureCurveTemperature verified");
        Assert(AccessTools.Field(typeof(ModuleActiveRadiator), "_depRad") != null,
            "#176 field ModuleActiveRadiator._depRad verified");

        Console.WriteLine("\nSummary: " + passed + " passed, " + failed + " failed.");
        return failed == 0 ? 0 : 1;
    }
}
