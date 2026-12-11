# Auditoría completa Performance-Fish → PortablePerformance (condensado del informe)

Fuente: `Performance X mod\Performance-Fish` (121 archivos, ~107 con código; solo 1.4/1.5) y port `Source/PortablePerformance` (33 archivos). Lectura completa de ambos. Fecha 2026-12-10.

## 1. Fish: qué es y de qué depende
- `About/About.xml:6-8,31-57`: solo 1.4/1.5; dependencias duras Harmony + **Prepatcher** + **Fishery**; incompatibles RimThreaded/NoLaggyBed/MothballedAndDeadPawns.
- `README.md:5,9,16`: MPL-2.0; requiere Prepatcher/Fishery; toggles inmediatos; nada en savefiles.
- Build `net48`, publicizer, Prepatcher (`Directory.Build.props:9,30,34`; `1.5.csproj:14-19`).
- Entrada: `PerformanceFishMod.cs` (Harmony `bs.performance`, descubrimiento por reflexión, `Parallel.ForEach`); `OnAssembliesLoaded.cs` (ReflectionCaching, compat, PatchAll paralelo); `FreePatchEntry.cs` → `PrepatchManager.Start`.
- **Prepatches (Cecil)**: `Prepatching/*` (~1.100 líneas): reimplementa Harmony sobre IL, inyecta campos, retarget de `ret`, `InitLocals=false` global, reescritura global de LINQ (`Where+First`→`List.Find`, `get_AllDefs`→`AllDefsListForReading`), `FishStash` en memoria no administrada, campo `FishStashHandle` inyectado en `Verse.Log`.
- **Capa Harmony propia**: `Patching/*` (descubrimiento por atributos, unpatch al desactivar, benchmark por método).

## 2. Inventario Fish por subsistema (archivos activos)
- **Cachés/infra**: `Cache/{ByReference,ByInt,ByIndex,ByMap,Database,CellGrid,BitCellGrid,Utility}`; `Cache/Utility` incluye **GC incremental de caches** disparado por `ThingEvents.Destroyed` (rate 1000 ticks) — el port no lo tiene.
- **Listers**: `Listers/Things.cs` (576 l., reemplazo de `ListerThings.Add/Remove/Contains/Clear/GetThingsOfType` con `IndexedFishSet` + mapas por def/grupo), `Listers/Buildings.cs` (337 l., 10 métodos), `Haulables`, `Mergeables`, `ThingOwnerOptimization`, `ListerThingsExtensions`.
- **Eventos**: `ThingEvents` (bus estático + campo por Thing), `ThingGridEvents` (IL tras `List.Add/Remove`), `MapEvents`, `StaticEvents`.
- **Hauling** (la joya): `GridsUtilityPatches` (item count por celda), `StoreUtilityPrepatches` (525 l.: `NoStorageBlockersIn`, `TryFindBestBetterStoreCellForWorker/For`, `TryFindBestBetterStorageFor`, `GetSlotGroup`, `CurrentHaulDestinationOf`), `StorageDistrict` (partición + `FreeSlots` + `StoredThingsOfDef`), `StorageSettingsPatches` (`AllowedToAccept`, throttle 2048), `SlotGroupPrepatches`, `HaulDestinationManagerCache`, integraciones LWM/RimFactory.
- **Stats/Defs/reflection/comps**: `StatCaching`, `DefDatabasePatches`, `ThingDefPatches` (campo `FishHash` + `BaseMarketValue`), `RecipeDefCaching`, `AccessToolsCaching`, `System/ReflectionCaching` (GetField/s/Method/Property/Invoke/Activator/FullName/atributos), `GetCompCaching` (`GetComp<T>`, `GetCompProperties<T>`, `HasComp`), `ThingCompCaching`, `ThingPatches` (`Spawned`, `MapHeld`, `InitializeComps`), `ThingOwnerUtilityCaching`, `ThingFilterPatches`, `MassUtilityCaching`, `MeditationUtilityCaching`, `IdeoUtilityCaching`, `IdeoBuildingPresenceDemand`, `ThoughtWorker_Precept_AltarSharing`, `RoomOptimizations`, `GeneTrackerOptimization`, `GenTypesPatches`, `GenLocalDateCaching`, fixes ModLister/ModsConfig/Map.
- **Misc**: `MiscOptimizations` (`GenList.ListFullCopy`, `GenCollection.FirstOrDefault`, `GenGrid.InBounds`, `WindManager` sway 1×/frame, `CompRottable` throttle 256, `RitualObligationTrigger_Date`), `DeepResourceGridOptimization`, `UtilityPatches/Prepatches` (`Game.FinalizeInit`, `MemoryUtility.ClearAllMapsAndWorld`).
- **Hediffs/jobs/mundo/render/gas**: `HediffSetCaching`, `ImmunityHandlerCaching`, `Pawn_PsychicEntropyTracker` (Psylink 128 t), `HealthTrackerOptimization` (`#if false`), `HediffWithCompsOptimization` (`#if useless`), `PsychicHarmonizer` (`#if V1_4`), `WorkGiver_Merge/Haul`, `JobGiver_Haul`, `GenClosestPatches`, `Toils_Bed` (throttle 64), `WorkGiver_DoBill` (Cecil + `KeyedList`), `JobGiver_WorkPatches` (**todo comentado**), `DisabledWorkTypes` (`#if V1_4`), `WorldPawnsOptimization`, `MothballOptimization`, `WorldObjectsOptimization`, `WorldPawnGCOptimization`, `ContentFinderCaching`, `DynamicDrawManagerPatches` (Unity.Jobs), `GraphicPatches`, `PrintImprovements`, `TextureLoadingPatches` + `DDSLoader`, `PawnCacheRendererPatches` (**comentado**), `GasGridOptimization` + `GasGridExtensions` + GasDefs + threading, `ParallelNoAlloc` (threads).
- **Muerto/condicionado**: gran parte del catálogo (`#if false/disabled/useless/V1_3/V1_4/notWorking` o comentado).

## 3. Qué está realmente portado (Ports.cs, 2.459 l.)
| Bloque | Líneas | Origen | Estado |
|---|---|---|---|
| `ReservationDedup` | 23-280 | no Fish | transpiler `CanReserve` (2 sitios exactos); validación escrita **nunca invocada** (`:137-261`) |
| `QuestReserveFilter` | 282-455 | no Fish | prefix `Quest.QuestReserves`; exacto |
| `FishCacheEngine` | 457-1028 | `Cache/*` | portado simplificado; **sin GC/evicción** |
| `FishPatchBootstrap` | 1030-1063 | `OnAssembliesLoaded` | 6 subsistemas, try/catch |
| `FishCellGridOptimizations` | 1065-1596 | `GridsUtility` + `NoStorageBlockersIn` + `ThingGridEvents` | portado |
| `FishDefDatabaseCache` | 1598-1799 | `DefDatabasePatches` | portado |
| `FishAccessToolsCache` | 1801-1905 | `AccessToolsCaching` | portado |
| `FishDeepScannerCache` | 1907-2053 | `DeepResourceGridOptimization` + ListerBuildings parcial | portado |
| `FishStatCache` | 2055-2197 | `StatCaching` | portado con diferencias (sin BaseStatsCache, sin handlers) |
| `FishReflectionLookupCache` | 2199-2459 | `ReflectionCaching` | parcial (solo Field/Method/Property) |

`Optimizations/` (19): AlertEarlyOut, ContentsTickSkip, DeliveryEarlyOut, HaulablesFastPath, ImmunityCache, ListerThings, MusicListening, NoOpTickGates, OverseerState, PawnTickBookkeeping, PerfHarness, RefuelCandidates, ReservationNegative, SettlementFastTick, SolarRoof, UnspawnedPawns, WealthRecount, MergeIndex, BuildingsIndex. Procedencia: FreePerformance (12), Kingfisher (4), RimTurbo (1), propio (2). **Solo 3-4 son ideas de Fish.**

## 4. Veredicto
**Fish NO está completamente porteado**: ~55 optimizaciones activas; el port reproduce 12-14 comportamientos y 3 adaptaciones. **~75-80 % no existe**: todo el hauling con distritos/FreeSlots, `TryFindBestBetterStoreCellFor(Worker)`, `AllowedToAccept`, `GetCompCaching`, `MassUtility`, `HediffSetCaching`, `WorldPawns`, `WorldObjects`, `WorldPawnGC`, `RecipeDef`, `ThingOwnerUtility`, `Room`, `Ideo/Meditation`, `GeneTracker`, hash/market value de def, `GenGrid.InBounds`, `GenList/GenCollection`, `ContentFinder`, DDS, GasGrid, fixes de defs.
Los docs de estado se contradicen con el código: `FISH_MAP.md:121-125` marca Immunity/Haulables como apagados, pero `Optimizations/ImmunityCacheOptimization.cs` y `HaulablesFastPathOptimization.cs` los implementan. `FISH_RESOLUTION.md` marca B "código no existe" en piezas que sí existen.

## 5. Clasificación de lo no portado
**A — exacto con hooks (prefijo/postfijo/reimplementación con guardas):**
`StoreUtility.GetSlotGroup` y `CurrentHaulDestinationOf` (reducción de instrucciones); `GenGrid.InBounds`; `BuildableDef.GetHashCode` vía CWT (no igual de rápido); `ThingDef.BaseMarketValue`; `RecipeDef.AllRecipeUsers`; `WorldPawns.AllPawnsAlive/AllPawnsAliveOrDead`; `GenTypes.AllTypes` lock; `ThingOwnerUtility.GetAllThingsRecursively<T>` (genérico, verificar Harmony 3); `CompAssignableToPawn_Bed.IdeoligionForbids` sin throttle; `MassUtility.GearMass/InventoryMass` sin throttle; `HediffSet.GetFirstHediffOfDef/HasHediff/GetNotMissingParts`; `ImmunityRecordExists/TryAddImmunityRecord`; `ListerBuildings` completo (OfClass/OfGroup/OfType/ResearchBench); `ListerThings.Contains/GetThingsOfType` vía CWT; `ThingFilter.AllowedThingDefs`; `IdeoBuildingPresenceDemand.BuildingPresent`; `Cache.Utility` GC/evicción.
**B — aproximado o decisión de producto (OFF hasta medir):**
distritos de storage + `FreeSlots` (exacto en teoría, gran esfuerzo); `AllowedToAccept` con ventana 2048; `Room.Role/Owners`, `IdeoUtility.GetStyleDominance`, `MeditationUtility`, `AltarSharing`, `Psylink` (throttles); `GeneTrackerTick` (overrides); `WorldObjectsHolderTick` (whitelist); `Mothball`; `WorldPawnGC`; `WorkGiver_DoBill`; `GenClosest`/`Haul` reorden; `Toils_Bed` 64; `ContentFinder`; DDS; `CompRottable` 256; `WindManager`; `RitualObligationTrigger_Date`.
**C — imposible/cerrado:** todo `Prepatching/*` (Cecil), reescritura global LINQ, `PrepatcherFields` (campos inyectados), `GetComp<T>` genérico (frágil; `HasComp(Type)` sí es A), `LogPatches/FishStash`, `ParallelNoAlloc`, threading de gas, `DynamicDrawManager` (Unity.Jobs/render), GasGrid con grillas paralelas y GasDef propios, `ThingDef.GetHashCode` con campo inyectado, fixes Cecil de ModLister/ModsConfig, `PrintImprovements`, `JobGiver_WorkPatches`/`MapPawnsPatches` (muertos).

## 6. Gemas ausentes que valen la pena
1. `GetCompCaching` (hot path universal; empezar por `HasComp(Type)` y `GetCompProperties`, dejar genéricos tras validar Harmony 3).
2. Distritos de storage + `FreeSlots` (mayor ahorro real en colonias grandes).
3. Bus `ThingEvents` (CWT-lite) para añadir caches sin parchear cada sitio.
4. **Evicción/GC de caches** (`Cache/Utility.cs:31-60`): el port nunca purga entradas de things muertos → fuga progresiva.
5. `HediffSetCaching`; 6. `WorldPawns` versionado; 7. `RecipeDef.AllRecipeUsers`; 8. `ThingOwnerUtility.GetAllThingsRecursively`; 9. `MassUtility`; 10. micro gratis (`GenGrid.InBounds`, `GenList.ListFullCopy`, `GenCollection.FirstOrDefault`, `Thing.Spawned/MapHeld`); 11. `ListerBuildings` completo + `IdeoBuildingPresence`; 12. `ContentFinder`/DDS (carga/VRAM, fase aparte).

## 7. Dependencias clave
- Prepatch → runtime vía `FishStash`; `OnAssembliesLoaded` consulta qué prepatches quedaron activos.
- `ThingEvents` alimenta cell grids, store utility, storage settings, GC de caches y thing grid.
- `PrepatcherFields` alimenta listers, buildings, stats, distritos, deep scanner.
- Hauling encadenado: `TryFindBestBetterStoreCellForWorker` → `SlotGroupPrepatches` + `AllowedToAccept`; `TryFindBestBetterStorageFor` → `TryFindBestBetterStoreCellFor` + `Haulables.TickPatch`.
- Settings de Fish: scribe por clase, `FishPatch.Enabled` encadena `LinkedPatches`, `ActiveMods` condiciona compat.
- Port: `Mod` ctor → PatchAll → `FishPatchBootstrap.Install` → `AdvancedFeatures.RegisterAll` → `OptimizationCatalog.InstallAll`; `PatchRegistry.TryClaim` + `Compat.GetGuard`; `RefreshPatches` reaplica todo; `FishPatchBootstrap.InvalidateCaches` debe limpiar toda cache nueva.

## 8. Plan de port por fases (propuesto por la auditoría)
- **F0 Verdad y medición**: corregir `FISH_MAP`/`FISH_RESOLUTION` contra el código; 4 estados (exacto/aproximado OFF/no portado/imposible); instrumentar por parche; harness ON/OFF.
- **F1 A triviales**: GetSlotGroup, CurrentHaulDestinationOf, GenGrid.InBounds, BaseMarketValue, AllRecipeUsers, WorldPawns.AllPawns*, ThingFilter.AllowedThingDefs, GenTypes.AllTypes lock. Verificar cada firma en 1.7.5028.
- **F2 Infra**: bus `ThingEventsLite` (Spawn/DeSpawn/Destroy/Register/Deregister) + evicción de caches; memoria estable 30 min sin allocs/tick.
- **F3 Comps/defs**: `HasComp(Type)`, `GetCompProperties`, `GetComp<T>` solo si el genérico se parchea; `ListerBuildings` completo; `IdeoBuildingPresence`.
- **F4 Hauling**: `FreeSlots`/`StoredThingsOfDef`, `TryFindBestBetterStoreCellForWorker/For`, `AllowedToAccept`; paridad de `foundCell`/`foundPriority` en save con 200+ stacks y 3 prioridades.
- **F5 Hediffs/mundo/stats**: HediffSet, Immunity records, MassUtility, Meditation, StyleDominance, Altar, Psylink, GeneTracker.
- **F6 Mundo/jobs B** (OFF por defecto): WorldObjects, WorldPawnGC, DoBill, GenClosest/Haul, Toils_Bed.
- **F7 Carga/render**: ContentFinder, DDS, Graphic fix; DynamicDrawManager solo si se mapea Waylith.
- **F8 Cierre**: auditoría de memoria, paridad de saves, THIRD_PARTY_NOTICES por archivo/commit, FISH_MAP/PATCH_REGISTRY finales.

**Criterio de "Fish completo":** literalmente inalcanzable (Prepatcher/Cecil/threads/gas/render). Objetivo honesto: paridad funcional de todo lo A + B aprobados por medición ≈ 60-65 % del valor de Fish.

## 9. Preguntas abiertas
- ¿Harmony 3 parchea definiciones genéricas (`GetComp<T>`, `GetAllThingsRecursively<T>`)?
- ¿`List<T>._version` conserva nombre en .NET 10/Waylith? (el port ya lo usa).
- ¿`Pawn.Tick` conserva los 5 sitios que `PawnTickBookkeeping` espera?
- ¿`ListerThings.Remove` vanilla incrementa `stateHashByGroup`?
- ¿`ReservationDedup` es equivalente? (validación no invocada; conectar o eliminar).
- ¿`NoOpTickGates` puede leer IL de Waylith (`GetMethodBody()` no nulo)?
