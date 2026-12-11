# FISH_MAP — barrido de Performance-Fish

> **Resolución completa:** cada fila está clasificada A/B/C en `FISH_RESOLUTION.md` (A: 21, B: 57, C: 32, total 110).

Fuente: `D:\Juegos\Steam\stream\Performance\Performance-Fish`, commit `a99972001e02d553a738611726cd9577ff41f86e`, licencia MPL-2.0. El checkout solo tiene `1.4/` y `1.5/`; el código se trata como 1.6-era y cada firma se verificó contra los DLL 1.7 instalados. Destino de los portes: `Fish/*.cs` + `Features/*.cs` bajo `Source/PortablePerformance/`, un archivo por área con su cabecera MPL (los derivados viajan además en el paquete bajo `1.7/Assemblies/Source/`; ver `SOURCES.md`).

Estados: **PORTADO** (comportamiento exacto re-enganchado a Harmony 3), **RE-ENGANCHADO** (hook que dependía de Fishery/Prepatcher/Cecil, rehecho), **APAGADO** (no se instala; motivo), **INFRA** (pieza de infraestructura reemplazada por nuestra capa), **NO APLICA** (gas/defs/texturas/glue).

## Cachés espaciales y motor
| Archivo original | Destino | Estado | Motivo / evidencia |
|---|---|---|---|
| `Cache/ByReference.cs` | `FishCacheEngine.ByReference*` | PORTADO | API de cache por referencia, sin Fishery; usada por cell grids |
| `Cache/ByInt.cs` | `FishCacheEngine.ByInt` | PORTADO | cache por índice entero |
| `Cache/ByIndex.cs` | `FishCacheEngine.ByIndex` | PORTADO | cache por índice de celda |
| `Cache/ByMap.cs` | `FishCacheEngine.ByMap` | PORTADO | cache débil por Map; rechaza inicialización recursiva |
| `Cache/CellGrid.cs` | `FishCacheEngine.CellGrid<T>` | PORTADO | grilla densa por mapa |
| `Cache/BitCellGrid.cs` | `FishCacheEngine.BitCellGrid` | PORTADO | bits de “celda inicializada” |
| `Cache/Database.cs` | `FishCacheEngine.Database<T>` | PORTADO | diccionario de caches por clave |
| `Cache/ICacheable.cs` | `FishCacheEngine.IClearable` | PORTADO | contrato de invalidación explícita |
| `Cache/Utility.cs` | `FishCacheEngine.Utility` | PORTADO | helpers de clave |
| `Cache/Extensions.cs` | `FishCacheEngine.Extensions` | PORTADO | clear/invalidate |
| `CellIndex.cs` | `FishCacheEngine.CellIndex` | PORTADO | índice disperso de celdas |
| `Utility/CellIndexExtensions.cs` | `FishCacheEngine` | PORTADO | extensiones de CellIndex |
| `Utility/KeyedList.cs` | — | APAGADO | estructura de listas con claves mutable; no hay consumidor exacto en 1.7 |
| `Utility/PooledArray.cs` | — | APAGADO | pooling sin medición y con riesgo de reentrada |
| `Utility/TickHelper.cs` | — | APAGADO | helper de cadencia; ningún throttle entra sin medición |
| `Utility/ThingPositionComparer.cs` | — | APAGADO | solo útil para búsquedas reordenadas, prohibidas por semántica |
| `Utility/ThingHelper.cs` | — | APAGADO | helpers generales sin punto de aplicación exacto |
| `Utility/StringExtensions.cs` | — | APAGADO | micro-alloc; sin medición |
| `Utility/ReflectionExtensions.cs` | — | APAGADO | depende de reflection cache ya cubierta por `ReflectionCaching` |
| `Utility/CollectionExtensions.cs` | — | APAGADO | helpers sin impacto demostrable |
| `Utility/Is.cs` | — | APAGADO | predicados sin target |
| `Utility/GUIHelper.cs` | — | NO APLICA | UI de Fish |
| `Utility/Exposable.cs` | — | NO APLICA | settings de Fish |
| `Utility/DebugActions.cs` | — | NO APLICA | debug de Fish |
| `Utility/MiscExtensions.cs` | — | APAGADO | misceláneo sin consumidor |
| `Listers/Things.cs` | — | APAGADO | cache de listas compartidas; expone listas mutables |
| `Listers/Haulables.cs` | — | APAGADO | idem, sin consumidor exacto |
| `Listers/Mergeables.cs` | — | APAGADO | idem |
| `Listers/Buildings.cs` | `FishDeepScannerCache` | RE-ENGANCHADO | hooks Add/Remove por Harmony 3; índice débil por Map |
| `Listers/ThingOwnerOptimization.cs` | — | APAGADO | owners mutables; invalidation incompleta |

## Hauling y consultas de celda
| Archivo original | Destino | Estado | Motivo / evidencia |
|---|---|---|---|
| `Hauling/GridsUtilityPatches.cs` | `FishCellGridOptimizations.GetItemCount` | PORTADO | conteo exacto por celda; lazy desde ThingGrid |
| `Hauling/StoreUtilityPrepatches.cs` | `FishCellGridOptimizations.NoStorageBlockersIn` | PORTADO | firma privada 1.7 verificada; conteo de blockers |
| `Events/ThingGridEvents.cs` | `FishCellGridOptimizations` | RE-ENGANCHADO | Register/Deregister por Harmony, sin bus de eventos Fishery |
| `Hauling/HaulDestinationManagerCache.cs` | — | APAGADO | estado de destinos compartido; invalidación amplia |
| `Hauling/HaulDestinationManagerPatches.cs` | — | APAGADO | idem |
| `Hauling/SlotGroupExtensions.cs` | — | APAGADO | orden/prioridad de slots; cambia semántica |
| `Hauling/SlotGroupPrepatches.cs` | — | APAGADO | prepatch Fishery |
| `Hauling/StorageDistrict.cs` | — | APAGADO | distritos de storage con invalidación múltiple |
| `Hauling/StorageExtensions.cs` | — | APAGADO | aceptación de storage cacheada; riesgo de estado obsoleto |
| `Hauling/StorageSettingsPatches.cs` | — | APAGADO | idem |
| `Hauling/LwmCompCacheValue.cs` | — | NO APLICA | integración con LWM |
| `Hauling/RimfactoryExtensionCacheValue.cs` | — | NO APLICA | integración con RimFactory |

## Stats, Defs, reflection
| Archivo original | Destino | Estado | Motivo / evidencia |
|---|---|---|---|
| `StatCaching.cs` | `FishStatCache` | PORTADO | memo por BuildableDef; invalidación por SetStatBaseValue |
| `Defs/DefDatabasePatches.cs` | `FishDefDatabaseCache` | PORTADO | 256 `GetNamed` + 256 `GetByShortHash` instalados (0 skipped) con método genérico en clase no genérica; lee diccionarios vivos |
| `AccessToolsCaching.cs` | `FishAccessToolsCache` | PORTADO | AllTypes reusado hasta cambiar el número de assemblies |
| `System/ReflectionCaching.cs` | `FishReflectionLookupCache` | PORTADO | GetField/GetMethod/GetProperty con guard por thread |
| `System/EqualityComparerOptimization.cs` | — | APAGADO | comparadores genéricos; riesgo de identidad |
| `GenTypesPatches.cs` | — | APAGADO | generación de tipos; no hay gancho exacto 1.7 |
| `GenLocalDateCaching.cs` | — | APAGADO | cache por día; sin punto caliente demostrado |
| `ModListerPatches.cs` | — | APAGADO | estado de mods al inicio; no es hot path de tick |
| `ModsConfigPatches.cs` | — | APAGADO | idem |
| `Defs/RecipeDefCaching.cs` | — | APAGADO | recetas mutables por mods; invalidación no exacta |
| `Defs/ThingDefPatches.cs` | — | APAGADO | parches de defs de Fish sin target 1.7 verificado |
| `Defs/WorkGiverDefFixes.cs` | — | NO APLICA | fixes de contenido, no rendimiento |
| `Defs/IncidentDefFixes.cs` | — | NO APLICA | fixes de contenido |
| `Defs/DefPair.cs`, `DefThingPair.cs`, `FishDefOf.cs` | — | NO APLICA | glue de Defs de Fish |
| `GetCompCaching.cs` | — | APAGADO | cache de comps por Thing; invalidación al agregar/quitar comps no exacta |
| `ThingCompCaching.cs` | — | APAGADO | idem |
| `ThingPatches.cs` | — | APAGADO | parches de Thing sin beneficio exacto |
| `ThingFilterPatches.cs` | — | APAGADO | filtros mutables |
| `ThingOwnerUtilityCaching.cs` | — | APAGADO | owners mutables |
| `MassUtilityCaching.cs` | — | APAGADO | masa cambia con hediffs/gear |
| `MeditationUtilityCaching.cs` | — | APAGADO | estado de meditación cambia por tick |
| `IdeoUtilityCaching.cs` | — | APAGADO | ideología mutable |
| `IdeoBuildingPresenceDemandOptimization.cs` | — | APAGADO | demanda de ideo; sin verificación 1.7 |
| `ThoughtWorker_Precept_AltarSharingOptimization.cs` | — | APAGADO | pensamiento específico de ideo |
| `GeneTrackerOptimization.cs` | — | APAGADO | genes mutables |
| `RoomOptimizations.cs` | — | APAGADO | rooms se recalculan; cache no exacta |
| `DesignationManagerCaching.cs` | — | APAGADO | designaciones mutables |
| `MapPawnsPatches.cs` | — | APAGADO | listas de pawns compartidas |
| `MapPrepatches.cs` | — | APAGADO | prepatch Fishery |
| `TickManagerPatches.cs` | — | APAGADO | cadencia global; prohibido sin medición |
| `MiscOptimizations.cs` | — | APAGADO | misceláneo sin target exacto |

## Deep scanner y render
| Archivo original | Destino | Estado | Motivo / evidencia |
|---|---|---|---|
| `DeepResourceGridOptimization.cs` | `FishDeepScannerCache` | PORTADO | índice de buildings con comp de escáner; overlay actual |
| `Rendering/ContentFinderCaching.cs` | — | APAGADO | cache de contenido; requiere invalidación por reload |
| `Rendering/DynamicDrawManagerPatches.cs` | — | APAGADO | pipeline multithread de render; no portable sin mapear Waylith |
| `Rendering/GraphicPatches.cs` | — | APAGADO | cambios visuales, no fast path |
| `Rendering/PawnCacheRendererPatches.cs` | — | APAGADO | código original comentado |
| `Rendering/PrintImprovements.cs` | — | APAGADO | mejoras visuales |
| `Rendering/TextureLoadingPatches.cs` + `DDSLoader.cs` | — | NO APLICA | carga de texturas/DDS; fuera de alcance |
| `ParallelNoAlloc.cs` | — | APAGADO | threads/paralelismo prohibidos |
| `Experimental/*` | — | APAGADO | experimental/inestable |

## Jobs, hediffs, world, gas, eventos
| Archivo original | Destino | Estado | Motivo / evidencia |
|---|---|---|---|
| `JobSystem/Toils_BedOptimization.cs` | — | APAGADO | throttle de 64 ticks aproximado; default OFF |
| `JobSystem/GenClosestPatches.cs` | — | APAGADO | heurística de búsqueda cambia orden de candidatos |
| `JobSystem/JobGiver_HaulOptimization.cs` | — | APAGADO | reordena/haul especializado |
| `JobSystem/JobGiver_WorkPatches.cs` | — | APAGADO | reescritura de workgivers |
| `JobSystem/WorkGiver_DoBillOptimization.cs` | — | APAGADO | delegate generado + Cecil |
| `JobSystem/WorkGiver_HaulOptimization.cs` | — | APAGADO | orden de búsqueda |
| `JobSystem/WorkGiver_MergeOptimization.cs` | — | APAGADO | orden de búsqueda |
| `JobSystem/DisabledWorkTypesOptimization.cs` | — | APAGADO | cache 1.4-only |
| `Hediffs/HealthTrackerOptimization.cs` | — | APAGADO | fuente compilada fuera en Fish |
| `Hediffs/HediffSetCaching.cs` | — | APAGADO | listas mutables/versiones privadas |
| `Hediffs/HediffWithCompsOptimization.cs` | — | APAGADO | condicional sin uso |
| `Hediffs/ImmunityHandlerCaching.cs` | — | APAGADO | ventana stale de 128 ticks |
| `Hediffs/Pawn_PsychicEntropyTrackerOptimization.cs` | — | APAGADO | estado mutable de entropy |
| `Hediffs/HediffComp_PsychicHarmonizer_Bugfix.cs` | — | NO APLICA | bugfix de contenido |
| `Planet/WorldPawnsOptimization.cs` | — | APAGADO | listas compartidas de world pawns |
| `Planet/WorldPawnGCOptimization.cs` | — | APAGADO | retención de pawns cambia progresión |
| `Planet/MothballOptimization.cs` | — | APAGADO | mothball altera simulación |
| `Planet/WorldObjectsOptimization.cs` | — | APAGADO | tick selectivo de world objects |
| `GasGridOptimization.cs` | — | NO APLICA | gas/parallel grids y Defs de gas, fuera de alcance |
| `GasGridExtensions.cs`, `GasDef.cs`, `GasDefOf.cs` | — | NO APLICA | idem |
| `Events/MapEvents.cs` | — | APAGADO | bus de eventos Fish; solo se re-engancharon los hooks de ThingGrid |
| `Events/StaticEvents.cs` | — | APAGADO | idem |
| `Events/ThingEvents.cs` | — | APAGADO | idem |
| `Patching/*`, `Prepatching/*` | — | INFRA | reemplazado por Harmony 3 + `PatchRegistry` + guardas de compatibilidad |
| `OnStartup.cs`, `OnModuleLoaded.cs`, `OnAssembliesLoaded.cs` | — | INFRA | ciclo de vida propio en `PortablePerformanceMod` |
| `FishSettings.cs`, `PerformanceFishMod.cs` | — | INFRA | settings propios en `PerformanceSettings` |
| `ModCompatibility/*` | — | NO APLICA | glue de mods concretos (VEF, RIMMSqol, PerformanceOptimizer) |
| `Log*.cs`, `Debug*.cs`, `AnalyzerFixes.cs`, `AllocationProfiling.cs` | — | NO APLICA | diagnóstico de Fish |

## Resumen
- Filas: 110 (una por fila de `FISH_RESOLUTION.md`: 21 A, 57 B, 32 C).
- Nota de alcance: `FISH_RESOLUTION` mide paridad con Fish, no cobertura de Portable Performance: Immunity y Haulables ya están cubiertos aquí por `Source/PortablePerformance/Optimizations/ImmunityCacheOptimization.cs` y `HaulablesFastPathOptimization.cs`, aunque las filas Fish correspondientes (`Hediffs/ImmunityHandlerCaching.cs`, `Listers/Haulables.cs`) sigan APAGADO en este mapa.
- PORTADO: 14 familias (cachés, cell grids, DefDatabase, stats, reflection, AccessTools, deep scanner).
- RE-ENGANCHADO: 2 (ListerBuildings y ThingGrid).
- APAGADO/NO APLICA: el resto, con motivo por fila.
- Sin dependencias de Fishery, Prepatcher ni Cecil. Cada target se resuelve por firma exacta y, si falla, el parche no se instala.
