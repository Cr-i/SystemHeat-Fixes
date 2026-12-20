# SystemHeat-Fixes

A lightweight **Harmony** runtime bugfix plugin for **SystemHeat (`0.9.x`)** in **Kerbal Space Program (`1.12.x`)**.

It patches `SystemHeat.dll` at runtime—**without modifying or redistributing `SystemHeat.dll`**—so it works cleanly alongside CKAN and any SystemHeat config packs (including `SystemHeat-CryoTanks` and [`SystemHeat-CryoTanks-KSPIE-Fix`](https://github.com/Cr-i/SystemHeat-CryoTanks-KSPIE-Fix)).

> **AI Disclosure / Yapay Zeka Bildirimi**
> This plugin, its runtime Harmony test harness, and this documentation were developed and verified with the assistance of AI (Google Antigravity / Gemini), using IL disassembly (`monodis`) of `SystemHeat.dll` v0.9.1 and `Assembly-CSharp.dll` plus live Mono + Harmony testing against the real assemblies.

---

## Bugs Fixed

### 1. Upstream `#179` — Float32 Asymptotic Stall (`300.0004 K / Uncooled` Permanent Boiloff)
* **Root cause (verified in `SystemHeat.dll` v0.9.1 IL):**
  In `HeatLoop.SimulateIteration(float simTimeStep)`, cooling from above `NominalTemperature` uses:
  ```csharp
  float scale = Mathf.Clamp01(Mathf.Abs(NominalTemperature - Temperature) / 50f);
  Temperature += deltaTemperatureIdeal * scale;
  ```
  If a loop **ever** rises above `NominalTemperature` (e.g., launching on a hot `> 300 K` Kerbin pad, extending folding radiators late, or temporary heating), `scale` approaches `0` asymptotically until `|deltaT * scale|` drops below `0.5 ULP` of IEEE-754 `float32` at `300 K`. The loop stalls forever at `~300.0004 K – 300.036 K`—even with 50× excess radiator capacity—while `ModuleSystemHeatCryoTank` uses strict `>` (`300.036 > 300.0 == true`), leaving cryogenic tanks permanently `"Uncooled"` and boiling off.
* **Fix (`HeatLoopAsymptoticFix.cs` + `CryoTankFixes.cs`):**
  * Adds a `5%` linear floor on cooling convergence toward `max(NominalTemperature, envTemp)` when `NetFlux <= 0`, snapping cleanly to exact `NominalTemperature` (`300.00000000 K`) once within `0.01 K` (without altering genuine overheating physics when `NetFlux > 0` or ambient thermal limits).
  * Adds a `0.05 K` float32 epsilon defense-in-depth guard in `ModuleSystemHeatCryoTank.ResolveHeat()` and `Update()` so microscopic rounding noise cannot trigger phantom boiloff or `"Uncooled"` flicker.

### 2. Upstream `#186` — Editor `Radiator Efficiency: Infinity%` & Broken Editor Convection
* **Root cause:** `ModuleSystemHeatRadiator` only sets private field `lastTemperatureCurveTemperature` inside `OnLoad()`. When a radiator is picked from the VAB/SPH parts list, Unity clones the prefab without copying private non-serialized fields, leaving it at `0`. Dividing by `temperatureCurve.Evaluate(0) == 0` yields `Infinity%` efficiency and disables editor convective cooling.
* **Fix (`RadiatorFixes.cs`):** Postfix on `ModuleSystemHeatRadiator.Start()` initializes `lastTemperatureCurveTemperature` from `temperatureCurve.Curve[length - 1].time`.

### 3. Upstream `#176` — Foldable Radiators Stuck at `0 kW` When `ForceStockRadiatorLogic = false`
* **Root cause:** When `ForceStockRadiatorLogic` is set to `false` (and Harvester + Converter patches are installed), `ModuleSystemHeatRadiator.FixedUpdate()` skips `base.FixedUpdate()` (`ModuleActiveRadiator`). Stock `ModuleActiveRadiator.FixedUpdate()` is responsible for syncing `IsCooling = (_depRad.deployState == EXTENDED)`, so foldable radiators stay stuck at `IsCooling = false` (`0 kW`).
* **Fix (`RadiatorFixes.cs`):** Prefix on `ModuleSystemHeatRadiator.FixedUpdate()` syncs `IsCooling` with `_depRad.deployState == EXTENDED` whenever stock radiator logic is bypassed.

### 4. `ModuleSystemHeatCryoTank` In-Flight Fuel Switching Desync (IFS / B9PartSwitch)
* **Root cause:** In Flight, `ModuleSystemHeatCryoTank` scans `part.Resources` only once in `Start()`. If a player switches fuel types in flight (e.g., `InterstellarFuelSwitch` with `availableInFlight = true`), `HasAnyBoiloffResource`, `maxFuelAmount`, and `finalCoolingHeatCost` stay stale until vessel reload.
* **Fix (`CryoTankFixes.cs`):** Attaches a lightweight `CryoTankResourceSyncBehaviour` in Flight listening to `GameEvents.onPartResourceListChange` (cleaned up on `OnDestroy`) to re-scan tank resources and cooling load immediately when the part's resources change.

### 5. Uncaught `NullReferenceException` on Undefined `BOILOFFCONFIG` Resources
* **Root cause:** `ModuleSystemHeatCryoTank.IsPartResourcePresent()` and `GetInfo()` dereference `PartResourceLibrary.Instance.GetDefinition(resourceName)` without a null check. Any mod patch with a missing/typo'd fuel name (e.g., IFS's `AluminiumLOX`) crashes with per-frame NREs.
* **Fix (`CryoTankFixes.cs`):** Safely returns `false` in `IsPartResourcePresent()` and prunes undefined `BoiloffFuel` entries with a clean log warning in `GetInfo()`.

### 6. Localization Unit Typo (`W` → `kW`) on Cryogenic Tanks
* **Root cause:** `SystemHeat`'s localization files (`en-us.cfg`, `zh-cn.cfg`) display `ModuleSystemHeatCryoTank` waste heat with a `"W"` unit label, even though internal values are in **kW** (matching the SystemHeat VAB loop panel).
* **Fix (`SystemHeatFixesAddon.cs`):** Patches `Localizer` tags at `ModuleManagerPostLoad` / menu load to replace `<<1>>W` / `<<3>>W` with `<<1>> kW` / `<<3>> kW` across all affected locales.

### Intentionally NOT Patched: Upstream `#163`
Upstream `#163` (*radiators keep cooling even if `ElectricCharge` hits `0`*) is **intentionally left untouched**: in stock KSP + KSPIE, high timewarp (`10,000×+`) can cause transient `ElectricCharge = 0` flickers, and shutting down `ModuleSystemHeatRadiator` on a 1-frame EC drop would re-introduce high-warp boiloff bugs.

---

## Requirements

- **Kerbal Space Program** `1.12.x`
- **SystemHeat** (`0.9.x`, tested on `0.9.1`)
- **Harmony 2** (`000_Harmony` / `HarmonyKSP` `2.2.1+`)

Companion config pack for KSPIE + IFS + CryoTanks: [`Cr-i/SystemHeat-CryoTanks-KSPIE-Fix`](https://github.com/Cr-i/SystemHeat-CryoTanks-KSPIE-Fix).

---

## Installation

1. Close KSP.
2. Copy `GameData/SystemHeatFixes` into your KSP `GameData/` directory:
   ```text
   <KSP>/GameData/SystemHeatFixes/
   ├── Plugins/
   │   └── SystemHeatFixes.dll
   └── Versioning/
       └── SystemHeatFixes.version
   ```
3. Launch KSP. Check `KSP.log` for `[SystemHeatFixes] Applied Harmony patches for SystemHeat successfully.`

---

## Building & Testing from Source

Requires `.NET SDK` (builds against KSP's own `KSP_x64_Data/Managed` assemblies—no Windows targeting pack required on Linux):

```bash
cd Source
dotnet build -c Release -p:KspDir="/path/to/Kerbal Space Program"
```

### Runtime Harmony Test Results
Verified live on Mono against real `SystemHeat.dll` v0.9.1 and `0Harmony.dll` v2.2.1 (`Source/Tests/SystemHeatFixesTests.cs`):
- Reproduced upstream `#179`: `HeatLoop` stalled at **`300.03580000 K > 300.0 K`** after 5,000 ticks before patching
- All **8** Harmony patches applied cleanly
- After patching: same loop & `ModuleSystemHeat` converged to exact **`300.00000000 K`** in 1,688 ticks (`33.76 s`)
- Overheating physics (`NetFlux > 0`) preserved (`300 K → 310 K`)
- `IsPartResourcePresent("AluminiumLOX", null)` returned `false` with zero NRE
- `ResolveHeat()` suppressed phantom boiloff at `300.01 K` and still triggered real boiloff at `305.0 K`
- **10 / 10 tests passed**

---

## Türkçe Özet

Bu mod, **Kerbal Space Program (1.12.x)** için **SystemHeat (`0.9.x`)** eklentisinin `SystemHeat.dll` dosyasını değiştirmeden **Harmony** üzerinden çalışma zamanında (runtime) düzelten hafif bir hata giderme eklentisidir:

- **`SystemHeat #179` (`300.0004 K / Uncooled` takılma bugı):** Sıcak kalkış veya radyatör geç açılması sonrası `HeatLoop`'un float32 yuvarlaması yüzünden `300 K` üstünde sonsuza kadar takılı kalıp tankları buharlaştırmasını kesin olarak çözer (döngü tam `300.00000000 K`'ya iner + `0.05 K` güvenlik toleransı ekler).
- **`SystemHeat #186` (`Radiator Efficiency: Infinity%`):** VAB'da yeni takılan radyatörlerde verimliliğin `Infinity%` görünmesini ve editör konveksiyon soğutmasının bozulmasını düzeltir.
- **`SystemHeat #176` (`ForceStockRadiatorLogic = false`):** Bu ayar kapalıyken açılır/kapanır radyatörlerin `0 kW` ısı atmasında takılı kalmasını düzeltir.
- **IFS / B9 uçuş içi yakıt değişimi senkronizasyonu:** Uçuş sırasında yakıt tipi değiştirildiğinde `ModuleSystemHeatCryoTank` soğutma yükünü gemiyi yeniden yüklemeden anında günceller.
- **Tanımsız yakıt `NullReferenceException` koruması** ve **SystemHeat arayüzündeki `W` → `kW` birim yazım hatası düzeltmesi** içerir.
- **Yapay Zeka Bildirimi:** Bu eklenti, Harmony test suite'i ve dokümantasyon; `SystemHeat.dll` ve `Assembly-CSharp.dll` IL analizi ile gerçek DLL'ler üzerinde çalışan canlı Harmony testleri kullanılarak yapay zeka (Google Antigravity / Gemini) desteğiyle geliştirilmiştir.

---

## License

Released under the **MIT License** (see [`LICENSE`](LICENSE)).
SystemHeat is created by **Chris Adderley (Nertea)** and maintained by **KSPModStewards**.
