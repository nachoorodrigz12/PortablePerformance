# MissileGirl (missilegirl)

- **Licencia / versión:** EPL-2.0 (cabeceras SPDX en `Source/Proton/Core`). 1.6 y 1.7 (`About/About.xml`, `LoadFolders.xml`).
- **Commit:** `4d843c79ccecb6ea3cee1d51ef17a99ef98585f6`.
- **Técnicas:**
  - Cuatro ensamblados: Cosmodrome (framework/settings/stat cache), Gagarin (caché XML por hash), Proton (alertas), Soyuz (jobs/world pawns/hediffs).
  - Framework propio `IPatch`/`IPatchInfo` (`SoyuzPatch`, `ProtonPatch`, `GagarinPatch`, `RocketPatch`).
  - Caché XML con hashes persistidos y reconstrucción si cambian assets.
  - Alert throttling con presupuesto de tiempo y desactivación por alerta.
  - Job throttling y tracking de hediffs.
  - `RocketRules` XML para invalidación por otros mods.
- **Métodos parcheados:** `AlertsReadout.AlertsReadoutOnGUI`/`AlertsReadoutUpdate`; constructor `AlertsReadout`; `WorldPawns.DefPreventingMothball`; `LoadedModManager.LoadModXML`/`CombineIntoUnifiedXML`/`ApplyPatches`/`ParseAndProcessXML`/`ClearCachedPatches`; `TKeySystem.Parse`; `DirectXmlToObjectNew.DefFromNodeNew`; `ModContentPack.LoadDefs`; `ModsConfig.Reset`; `XmlInheritance.Resolve`; `StatWorker.GetValue`; `BeautyUtility.FillBeautyRelevantCells`; `Pawn_NeedsTracker.NeedsTrackerTickInterval`; `GenTemperature.ComfortableTemperatureRange`; `CompDeepDrill.CanDrillNow`; `Lord.Notify_PawnDamaged`; `Pawn_TimetableTracker.GetAssignment`; `ListerBuildingsRepairable.UpdateBuilding`; `MapGenerator.GenerateMap`; `Game.UpdatePlay`.
- **Dependencias:** Harmony 3, Waylith/UnityStubs en `1.7/Plugins/Stable`; XmlDiffPatch solo 1.6.
- **Defaults:** `executionTimeLimit=35f`, `minInterval=2.5f`; alertas por tipo.
- **Copiable:** NO (EPL). Solo conceptos.
- **Riesgos:** exige ser último mod; reemplaza caches globales (choca con YaOpt/PO/Fish); caché XML en disco; duplica `Waylith.dll` como plugin; coincide en stats/alertas.
