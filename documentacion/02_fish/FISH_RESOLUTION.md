# FISH_RESOLUTION

Fuente: `D:\Juegos\Steam\stream\Performance\Performance-Fish`, commit `a99972001e02d553a738611726cd9577ff41f86e`, licencia MPL-2.0 (ver `FISH_MAP.md`). Fecha: 2026-12-10. Una fila por cada fila de datos de `FISH_MAP.md`, en el mismo orden (110 filas contadas; el §Resumen de `FISH_MAP.md` dice 100). Clases: **A-PENDIENTE-VERIFY** = instalado, sin harness de paridad todavía; **B** = OFF, throttle/aproximado o cache exacta pendiente de portar (se aclara si el código aún no existe); **C** = cerrado por motor/infra o no aplica.

| archivo | target/destino | clase | motivo/evidencia |
|---|---|---|---|
| `Cache/ByReference.cs` | `FishCacheEngine.ByReference*` | A-PENDIENTE-VERIFY | PORTADO — API de cache por referencia, sin Fishery; usada por cell grids; instalado, sin harness de paridad todavía |
| `Cache/ByInt.cs` | `FishCacheEngine.ByInt` | A-PENDIENTE-VERIFY | PORTADO — cache por índice entero; instalado, sin harness de paridad todavía |
| `Cache/ByIndex.cs` | `FishCacheEngine.ByIndex` | A-PENDIENTE-VERIFY | PORTADO — cache por índice de celda; instalado, sin harness de paridad todavía |
| `Cache/ByMap.cs` | `FishCacheEngine.ByMap` | A-PENDIENTE-VERIFY | PORTADO — cache débil por Map; rechaza inicialización recursiva; instalado, sin harness de paridad todavía |
| `Cache/CellGrid.cs` | `FishCacheEngine.CellGrid<T>` | A-PENDIENTE-VERIFY | PORTADO — grilla densa por mapa; instalado, sin harness de paridad todavía |
| `Cache/BitCellGrid.cs` | `FishCacheEngine.BitCellGrid` | A-PENDIENTE-VERIFY | PORTADO — bits de “celda inicializada”; instalado, sin harness de paridad todavía |
| `Cache/Database.cs` | `FishCacheEngine.Database<T>` | A-PENDIENTE-VERIFY | PORTADO — diccionario de caches por clave; instalado, sin harness de paridad todavía |
| `Cache/ICacheable.cs` | `FishCacheEngine.IClearable` | A-PENDIENTE-VERIFY | PORTADO — contrato de invalidación explícita; instalado, sin harness de paridad todavía |
| `Cache/Utility.cs` | `FishCacheEngine.Utility` | A-PENDIENTE-VERIFY | PORTADO — helpers de clave; instalado, sin harness de paridad todavía |
| `Cache/Extensions.cs` | `FishCacheEngine.Extensions` | A-PENDIENTE-VERIFY | PORTADO — clear/invalidate; instalado, sin harness de paridad todavía |
| `CellIndex.cs` | `FishCacheEngine.CellIndex` | A-PENDIENTE-VERIFY | PORTADO — índice disperso de celdas; instalado, sin harness de paridad todavía |
| `Utility/CellIndexExtensions.cs` | `FishCacheEngine` | A-PENDIENTE-VERIFY | PORTADO — extensiones de CellIndex; instalado, sin harness de paridad todavía |
| `Utility/KeyedList.cs` | — | B | APAGADO — estructura de listas con claves mutable; no hay consumidor exacto en 1.7; B: pendiente de consumidor/punto exacto — OFF hasta medición; código aún no existe (destino `—` en FISH_MAP, sin toggle activo) |
| `Utility/PooledArray.cs` | — | B | APAGADO — pooling sin medición y con riesgo de reentrada; B: pendiente de guard de reentrada exacto y medición — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/TickHelper.cs` | — | B | APAGADO — helper de cadencia; ningún throttle entra sin medición; B: throttle — OFF hasta medición; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/ThingPositionComparer.cs` | — | B | APAGADO — solo útil para búsquedas reordenadas, prohibidas por semántica; B: aproximado (reorden) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/ThingHelper.cs` | — | B | APAGADO — helpers generales sin punto de aplicación exacto; B: pendiente de punto exacto — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/StringExtensions.cs` | — | B | APAGADO — micro-alloc; sin medición; B: pendiente de medición — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/ReflectionExtensions.cs` | — | C | APAGADO — depende de reflection cache ya cubierta por `ReflectionCaching`; C: sustituido por la capa propia — la reflection cache ya está en A (`System/ReflectionCaching.cs` → `FishReflectionLookupCache`); sin port separado |
| `Utility/CollectionExtensions.cs` | — | B | APAGADO — helpers sin impacto demostrable; B: pendiente de medición de impacto — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/Is.cs` | — | B | APAGADO — predicados sin target; B: pendiente de target exacto — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Utility/GUIHelper.cs` | — | C | NO APLICA — UI de Fish; C: UI de Fish fuera de alcance |
| `Utility/Exposable.cs` | — | C | NO APLICA — settings de Fish; C: settings de Fish fuera de alcance (settings propios en `PerformanceSettings`) |
| `Utility/DebugActions.cs` | — | C | NO APLICA — debug de Fish; C: debug de Fish fuera de alcance |
| `Utility/MiscExtensions.cs` | — | B | APAGADO — misceláneo sin consumidor; B: pendiente de consumidor exacto — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Listers/Things.cs` | — | B | APAGADO — cache de listas compartidas; expone listas mutables; B: cache exacta pendiente de portar — OFF hasta snapshot/versionado exacto (sin exponer listas mutables); código aún no existe (destino `—`, sin toggle activo) |
| `Listers/Haulables.cs` | — | B | APAGADO — idem, sin consumidor exacto; B: cache exacta pendiente de portar — OFF hasta consumidor y versionado exactos; código aún no existe (destino `—`, sin toggle activo) |
| `Listers/Mergeables.cs` | — | B | APAGADO — idem; B: cache exacta pendiente de portar — OFF hasta consumidor y versionado exactos; código aún no existe (destino `—`, sin toggle activo) |
| `Listers/Buildings.cs` | `FishDeepScannerCache` | A-PENDIENTE-VERIFY | RE-ENGANCHADO — hooks Add/Remove por Harmony 3; índice débil por Map; instalado, sin harness de paridad todavía |
| `Listers/ThingOwnerOptimization.cs` | — | B | APAGADO — owners mutables; invalidación incompleta; B: cache exacta pendiente de portar — OFF hasta invalidación exacta; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/GridsUtilityPatches.cs` | `FishCellGridOptimizations.GetItemCount` | A-PENDIENTE-VERIFY | PORTADO — conteo exacto por celda; lazy desde ThingGrid; instalado, sin harness de paridad todavía |
| `Hauling/StoreUtilityPrepatches.cs` | `FishCellGridOptimizations.NoStorageBlockersIn` | A-PENDIENTE-VERIFY | PORTADO — firma privada 1.7 verificada; conteo de blockers; instalado, sin harness de paridad todavía |
| `Events/ThingGridEvents.cs` | `FishCellGridOptimizations` | A-PENDIENTE-VERIFY | RE-ENGANCHADO — Register/Deregister por Harmony, sin bus de eventos Fishery; instalado, sin harness de paridad todavía |
| `Hauling/HaulDestinationManagerCache.cs` | — | B | APAGADO — estado de destinos compartido; invalidación amplia; B: cache exacta pendiente de portar — OFF hasta invalidación exacta; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/HaulDestinationManagerPatches.cs` | — | B | APAGADO — idem; B: cache exacta pendiente de portar — OFF hasta invalidación exacta; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/SlotGroupExtensions.cs` | — | B | APAGADO — orden/prioridad de slots; cambia semántica; B: aproximado (orden) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/SlotGroupPrepatches.cs` | — | C | APAGADO — prepatch Fishery; C: cerrado por motor/infra — prepatch Fishery (Prepatcher/Fishery); evidencia `PerformanceFish`/dump 1.7, sin re-enganche Harmony 3 exacto verificado |
| `Hauling/StorageDistrict.cs` | — | B | APAGADO — distritos de storage con invalidación múltiple; B: cache exacta pendiente de portar — OFF hasta invalidación exacta por distrito; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/StorageExtensions.cs` | — | B | APAGADO — aceptación de storage cacheada; riesgo de estado obsoleto; B: cache exacta pendiente de portar — OFF hasta versionado exacto; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/StorageSettingsPatches.cs` | — | B | APAGADO — idem; B: cache exacta pendiente de portar — OFF hasta versionado exacto; código aún no existe (destino `—`, sin toggle activo) |
| `Hauling/LwmCompCacheValue.cs` | — | C | NO APLICA — integración con LWM; C: glue/integración con mod concreto, fuera de alcance |
| `Hauling/RimfactoryExtensionCacheValue.cs` | — | C | NO APLICA — integración con RimFactory; C: glue/integración con mod concreto, fuera de alcance |
| `StatCaching.cs` | `FishStatCache` | A-PENDIENTE-VERIFY | PORTADO — memo por BuildableDef; invalidación por SetStatBaseValue; instalado, sin harness de paridad todavía |
| `Defs/DefDatabasePatches.cs` | `FishDefDatabaseCache` | A-PENDIENTE-VERIFY | PORTADO — 256 `GetNamed` + 256 `GetByShortHash` instalados (0 skipped) con método genérico en clase no genérica; lee diccionarios vivos; instalado, sin harness de paridad todavía |
| `AccessToolsCaching.cs` | `FishAccessToolsCache` | A-PENDIENTE-VERIFY | PORTADO — AllTypes reusado hasta cambiar el número de assemblies; instalado, sin harness de paridad todavía |
| `System/ReflectionCaching.cs` | `FishReflectionLookupCache` | A-PENDIENTE-VERIFY | PORTADO — GetField/GetMethod/GetProperty con guard por thread; instalado, sin harness de paridad todavía |
| `System/EqualityComparerOptimization.cs` | — | B | APAGADO — comparadores genéricos; riesgo de identidad; B: pendiente de semántica exacta de identidad y medición — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `GenTypesPatches.cs` | — | C | APAGADO — generación de tipos; no hay gancho exacto 1.7; C: cerrado por motor — sin gancho exacto en 1.7 e IL no verificable; evidencia `PerformanceFish`/dump 1.7 |
| `GenLocalDateCaching.cs` | — | B | APAGADO — cache por día; sin punto caliente demostrado; B: cache exacta pendiente de portar — OFF hasta medición de punto caliente; código aún no existe (destino `—`, sin toggle activo) |
| `ModListerPatches.cs` | — | B | APAGADO — estado de mods al inicio; no es hot path de tick; B: pendiente de medición de hot path — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `ModsConfigPatches.cs` | — | B | APAGADO — idem; B: pendiente de medición de hot path — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Defs/RecipeDefCaching.cs` | — | B | APAGADO — recetas mutables por mods; invalidación no exacta; B: cache exacta pendiente de portar — OFF hasta invalidación exacta; código aún no existe (destino `—`, sin toggle activo) |
| `Defs/ThingDefPatches.cs` | — | B | APAGADO — parches de defs de Fish sin target 1.7 verificado; B: pendiente de verificación exacta contra dump 1.7 — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Defs/WorkGiverDefFixes.cs` | — | C | NO APLICA — fixes de contenido, no rendimiento; C: defs/contenido fuera de alcance |
| `Defs/IncidentDefFixes.cs` | — | C | NO APLICA — fixes de contenido; C: defs/contenido fuera de alcance |
| `Defs/DefPair.cs`, `DefThingPair.cs`, `FishDefOf.cs` | — | C | NO APLICA — glue de Defs de Fish; C: glue de defs de Fish fuera de alcance |
| `GetCompCaching.cs` | — | B | APAGADO — cache de comps por Thing; invalidación al agregar/quitar comps no exacta; B: cache exacta pendiente de portar — OFF hasta invalidación exacta al agregar/quitar comps; código aún no existe (destino `—`, sin toggle activo) |
| `ThingCompCaching.cs` | — | B | APAGADO — idem; B: cache exacta pendiente de portar — OFF hasta invalidación exacta al agregar/quitar comps; código aún no existe (destino `—`, sin toggle activo) |
| `ThingPatches.cs` | — | B | APAGADO — parches de Thing sin beneficio exacto; B: pendiente de beneficio exacto/medición — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `ThingFilterPatches.cs` | — | B | APAGADO — filtros mutables; B: cache exacta pendiente de portar — OFF hasta versionado exacto de filtros; código aún no existe (destino `—`, sin toggle activo) |
| `ThingOwnerUtilityCaching.cs` | — | B | APAGADO — owners mutables; B: cache exacta pendiente de portar — OFF hasta invalidación exacta; código aún no existe (destino `—`, sin toggle activo) |
| `MassUtilityCaching.cs` | — | B | APAGADO — masa cambia con hediffs/gear; B: cache exacta pendiente de portar — OFF hasta versionado por hediffs/gear; código aún no existe (destino `—`, sin toggle activo) |
| `MeditationUtilityCaching.cs` | — | B | APAGADO — estado de meditación cambia por tick; B: cache exacta pendiente de portar — OFF hasta versionado por tick/estado; código aún no existe (destino `—`, sin toggle activo) |
| `IdeoUtilityCaching.cs` | — | B | APAGADO — ideología mutable; B: cache exacta pendiente de portar — OFF hasta versionado exacto; código aún no existe (destino `—`, sin toggle activo) |
| `IdeoBuildingPresenceDemandOptimization.cs` | — | B | APAGADO — demanda de ideo; sin verificación 1.7; B: pendiente de verificación exacta contra dump 1.7 — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `ThoughtWorker_Precept_AltarSharingOptimization.cs` | — | B | APAGADO — pensamiento específico de ideo; B: cache exacta pendiente de portar — OFF hasta versionado exacto/medición; código aún no existe (destino `—`, sin toggle activo) |
| `GeneTrackerOptimization.cs` | — | B | APAGADO — genes mutables; B: cache exacta pendiente de portar — OFF hasta versionado exacto de genes; código aún no existe (destino `—`, sin toggle activo) |
| `RoomOptimizations.cs` | — | B | APAGADO — rooms se recalculan; cache no exacta; B: cache exacta pendiente de portar — OFF hasta invalidación por recálculo de rooms; código aún no existe (destino `—`, sin toggle activo) |
| `DesignationManagerCaching.cs` | — | B | APAGADO — designaciones mutables; B: cache exacta pendiente de portar — OFF hasta versionado exacto; código aún no existe (destino `—`, sin toggle activo) |
| `MapPawnsPatches.cs` | — | B | APAGADO — listas de pawns compartidas; B: cache exacta pendiente de portar — OFF hasta snapshot/versionado exacto; código aún no existe (destino `—`, sin toggle activo) |
| `MapPrepatches.cs` | — | C | APAGADO — prepatch Fishery; C: cerrado por motor/infra — prepatch Fishery (Prepatcher/Fishery); evidencia `PerformanceFish`/dump 1.7, sin re-enganche Harmony 3 exacto verificado |
| `TickManagerPatches.cs` | — | B | APAGADO — cadencia global; prohibido sin medición; B: throttle/aproximado (cadencia global) — OFF hasta medición; código aún no existe (destino `—`, sin toggle activo) |
| `MiscOptimizations.cs` | — | B | APAGADO — misceláneo sin target exacto; B: pendiente de target exacto/medición — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `DeepResourceGridOptimization.cs` | `FishDeepScannerCache` | A-PENDIENTE-VERIFY | PORTADO — índice de buildings con comp de escáner; overlay actual; instalado, sin harness de paridad todavía |
| `Rendering/ContentFinderCaching.cs` | — | B | APAGADO — cache de contenido; requiere invalidación por reload; B: cache exacta pendiente de portar — OFF hasta invalidación por reload; código aún no existe (destino `—`, sin toggle activo) |
| `Rendering/DynamicDrawManagerPatches.cs` | — | C | APAGADO — pipeline multithread de render; no portable sin mapear Waylith; C: cerrado por motor — threads/paralelo + render sin mapear en Waylith; evidencia `PerformanceFish`/dump 1.7 |
| `Rendering/GraphicPatches.cs` | — | C | APAGADO — cambios visuales, no fast path; C: cerrado en alcance render/visual (`Rendering/`); evidencia `PerformanceFish`/dump 1.7, no es cache/throttle de tick |
| `Rendering/PawnCacheRendererPatches.cs` | — | C | APAGADO — código original comentado; C: cerrado en alcance render — sin código original activo que portar (`Rendering/`); evidencia `PerformanceFish`/dump 1.7 |
| `Rendering/PrintImprovements.cs` | — | C | APAGADO — mejoras visuales; C: cerrado en alcance render/visual (`Rendering/`); evidencia `PerformanceFish`/dump 1.7, no es cache/throttle de tick |
| `Rendering/TextureLoadingPatches.cs` + `DDSLoader.cs` | — | C | NO APLICA — carga de texturas/DDS; fuera de alcance; C: texturas/DDS fuera de alcance |
| `ParallelNoAlloc.cs` | — | C | APAGADO — threads/paralelismo prohibidos; C: cerrado por motor — threads/paralelo prohibidos; evidencia `PerformanceFish`/dump 1.7 |
| `Experimental/*` | — | B | APAGADO — experimental/inestable; B: aproximado/experimental — OFF hasta medición y estabilización; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/Toils_BedOptimization.cs` | — | B | APAGADO — throttle de 64 ticks aproximado; default OFF; B: throttle/aproximado — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/GenClosestPatches.cs` | — | B | APAGADO — heurística de búsqueda cambia orden de candidatos; B: aproximado (heurística de orden) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/JobGiver_HaulOptimization.cs` | — | B | APAGADO — reordena/haul especializado; B: aproximado (reorden) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/JobGiver_WorkPatches.cs` | — | B | APAGADO — reescritura de workgivers; B: aproximado (reescritura sin equivalencia exacta demostrada) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/WorkGiver_DoBillOptimization.cs` | — | C | APAGADO — delegate generado + Cecil; C: cerrado por motor/infra — Cecil (Cecil no lee Waylith); evidencia `PerformanceFish`/dump 1.7 |
| `JobSystem/WorkGiver_HaulOptimization.cs` | — | B | APAGADO — orden de búsqueda; B: aproximado (orden de búsqueda) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/WorkGiver_MergeOptimization.cs` | — | B | APAGADO — orden de búsqueda; B: aproximado (orden de búsqueda) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `JobSystem/DisabledWorkTypesOptimization.cs` | — | C | APAGADO — cache 1.4-only; C: cerrado por motor — 1.4-only; evidencia `PerformanceFish`/dump 1.7 |
| `Hediffs/HealthTrackerOptimization.cs` | — | C | APAGADO — fuente compilada fuera en Fish; C: cerrado por motor — sin fuente verificable en el checkout citado e IL/código no verificable para re-enganche exacto; evidencia `PerformanceFish`/dump 1.7 |
| `Hediffs/HediffSetCaching.cs` | — | B | APAGADO — listas mutables/versiones privadas; B: cache exacta pendiente de portar — OFF hasta versionado exacto verificado; código aún no existe (destino `—`, sin toggle activo) |
| `Hediffs/HediffWithCompsOptimization.cs` | — | B | APAGADO — condicional sin uso; B: pendiente de consumidor exacto — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `Hediffs/ImmunityHandlerCaching.cs` | — | B | APAGADO — ventana stale de 128 ticks; B: throttle/aproximado (ventana stale) — OFF; código Fish aún no existe (destino `—`, sin toggle activo) |
| `Hediffs/Pawn_PsychicEntropyTrackerOptimization.cs` | — | B | APAGADO — estado mutable de entropy; B: cache exacta pendiente de portar — OFF hasta versionado exacto de entropy; código aún no existe (destino `—`, sin toggle activo) |
| `Hediffs/HediffComp_PsychicHarmonizer_Bugfix.cs` | — | C | NO APLICA — bugfix de contenido; C: contenido fuera de alcance |
| `Planet/WorldPawnsOptimization.cs` | — | B | APAGADO — listas compartidas de world pawns; B: cache exacta pendiente de portar — OFF hasta snapshot/versionado exacto; código aún no existe (destino `—`, sin toggle activo) |
| `Planet/WorldPawnGCOptimization.cs` | — | B | APAGADO — retención de pawns cambia progresión; B: aproximado (retención) — OFF, no activar sin medición/paridad; código aún no existe (destino `—`, sin toggle activo) |
| `Planet/MothballOptimization.cs` | — | B | APAGADO — mothball altera simulación; B: aproximado/throttle de simulación — OFF, no activar sin medición/paridad; código aún no existe (destino `—`, sin toggle activo) |
| `Planet/WorldObjectsOptimization.cs` | — | B | APAGADO — tick selectivo de world objects; B: throttle/aproximado (tick selectivo) — OFF; código aún no existe (destino `—`, sin toggle activo) |
| `GasGridOptimization.cs` | — | C | NO APLICA — gas/parallel grids y Defs de gas, fuera de alcance; C: gas fuera de alcance |
| `GasGridExtensions.cs`, `GasDef.cs`, `GasDefOf.cs` | — | C | NO APLICA — idem; C: gas fuera de alcance |
| `Events/MapEvents.cs` | — | C | APAGADO — bus de eventos Fish; solo se re-engancharon los hooks de ThingGrid; C: cerrado por infra — bus de eventos Fish no recreado (solo ThingGrid re-enganchado, fila A); evidencia `PerformanceFish`/dump 1.7 |
| `Events/StaticEvents.cs` | — | C | APAGADO — idem; C: cerrado por infra — bus de eventos Fish no recreado (solo ThingGrid re-enganchado, fila A); evidencia `PerformanceFish`/dump 1.7 |
| `Events/ThingEvents.cs` | — | C | APAGADO — idem; C: cerrado por infra — bus de eventos Fish no recreado (solo ThingGrid re-enganchado, fila A); evidencia `PerformanceFish`/dump 1.7 |
| `Patching/*`, `Prepatching/*` | — | C | INFRA — reemplazado por Harmony 3 + `PatchRegistry` + guardas de compatibilidad; C: Prepatcher/Fishery reemplazado por Harmony 3 propio |
| `OnStartup.cs`, `OnModuleLoaded.cs`, `OnAssembliesLoaded.cs` | — | C | INFRA — ciclo de vida propio en `PortablePerformanceMod`; C: ciclo de vida Fish reemplazado por Harmony 3 propio |
| `FishSettings.cs`, `PerformanceFishMod.cs` | — | C | INFRA — settings propios en `PerformanceSettings`; C: ciclo de vida/settings de Fish reemplazados por la capa propia |
| `ModCompatibility/*` | — | C | NO APLICA — glue de mods concretos (VEF, RIMMSqol, PerformanceOptimizer); C: glue de mods concretos fuera de alcance |
| `Log*.cs`, `Debug*.cs`, `AnalyzerFixes.cs`, `AllocationProfiling.cs` | — | C | NO APLICA — diagnóstico de Fish; C: diagnóstico/debug de Fish fuera de alcance |

## Conteos
A: 21, B: 57, C: 32, total: 110

## Bloqueados B/C destacados
- B — `JobSystem/Toils_BedOptimization.cs`: throttle aproximado de 64 ticks, default OFF y sin código activo; `TickManagerPatches.cs`/`Utility/TickHelper.cs`: cadencia global sin medición; `Hediffs/ImmunityHandlerCaching.cs`: ventana stale de 128 ticks.
- B — heurísticas que cambian orden de candidatos/búsqueda: `JobSystem/GenClosestPatches.cs`, `JobSystem/JobGiver_HaulOptimization.cs`, `JobSystem/WorkGiver_HaulOptimization.cs`, `JobSystem/WorkGiver_MergeOptimization.cs` (OFF, sin equivalencia exacta demostrada).
- B — caches con invalidación no exacta, pendientes de versionado/invalidación exacta y medición: `GetCompCaching.cs`, `ThingCompCaching.cs`, `Defs/RecipeDefCaching.cs`, `RoomOptimizations.cs`, `MassUtilityCaching.cs`, `MeditationUtilityCaching.cs`, `IdeoUtilityCaching.cs`, `GeneTrackerOptimization.cs`, más las listas compartidas mutables de `Listers/Things.cs`, `Listers/Haulables.cs`, `Listers/Mergeables.cs` y `MapPawnsPatches.cs`; en todas el código aún no existe (destino `—`).
- C (motor/infra) — `Hauling/SlotGroupPrepatches.cs` y `MapPrepatches.cs`: prepatch Fishery; `JobSystem/WorkGiver_DoBillOptimization.cs`: Cecil; `JobSystem/DisabledWorkTypesOptimization.cs`: cache 1.4-only; `ParallelNoAlloc.cs`: threads/paralelo prohibidos.
- C (motor/render) — `Rendering/DynamicDrawManagerPatches.cs`: pipeline multithread de render sin mapear en Waylith; `Rendering/GraphicPatches.cs`, `Rendering/PrintImprovements.cs` y `Rendering/PawnCacheRendererPatches.cs` (código original comentado): alcance render/visual; `GenTypesPatches.cs`: sin gancho exacto 1.7; `Hediffs/HealthTrackerOptimization.cs`: fuente compilada fuera de Fish.
- C (infra no recreada) — `Events/MapEvents.cs`, `Events/StaticEvents.cs` y `Events/ThingEvents.cs`: bus de eventos Fish no recreado (solo los hooks de ThingGrid quedaron re-enganchados en A); las tres filas INFRA (`Patching/*`, `Prepatching/*`, ciclo de vida y settings de Fish) quedan reemplazadas por Harmony 3 propio.
