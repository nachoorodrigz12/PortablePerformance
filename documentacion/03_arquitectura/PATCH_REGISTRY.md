# PATCH_REGISTRY — dueño, target, guard y diagnóstico

Los parches viven en `Source/PortablePerformance/` (`Fish/*.cs` y `Features/*.cs`, cada archivo con su cabecera de licencia; los derivados de terceros viajan además en el paquete bajo `1.7/Assemblies/Source/` con índice en `SOURCES.md`). El dueño lógico se registra en `PatchRegistry.TryClaim` antes de instalar; si `Harmony.GetPatchInfo` muestra otro dueño (`Compat.HasForeignOwners`), la feature no se instala y el motivo queda en `Diagnostics`. Un dueño por método; el único par compartido entre features es `ListerBuildings.Add/Remove` (buildingsindex y el índice de deep-scanner, documentado).

## Parches núcleo (PatchAll, fuera del catálogo de 48)

| Parche | Target | Tipo | Guard |
|---|---|---|---|
| `ReservationDedup` | `ReservationManager.CanReserve` | Transpiler | exige exactamente 2 llamadas a `IsAlreadyReserved`; hoy falla honestamente la validación pre-sustitución (`SameCallInputs: False`) y queda OFF con WARN; vanilla corre |
| `QuestReserveFilter` | `QuestUtility.QuestReserves` | Prefix + índice | verifica target/método base/getter Historical; índice por identidad/versión; reentrada a vanilla |

## Subsistemas Fish (bootstrap, fuera del catálogo; toggles propios en Settings)

| Subsistema | Target(s) | Guard / invalidación |
|---|---|---|
| `FishAccessToolsCache` | `AccessTools.AllTypes` | reusa el arreglo mientras no cambien los assemblies; rebuild reentrante |
| `FishDeepScannerCache` | `DeepResourceGrid.AnyActiveDeepScannersOnMap` + `ListerBuildings.Add/Remove` | índice débil por Map; invalida en alta/baja de buildings |
| `FishStatCache` | `StatExtension.GetStatValueAbstract` (prefix) + `SetStatBaseValue` (postfix epoch) | memo por BuildableDef; epoch incrementado por el postfix y por `InvalidateAll()` en refresh; `Installed` (L11) expuesto a los dependientes |
| `FishReflectionLookupCache` | `RuntimeType.GetField/GetMethod/GetProperty` | solo tipos runtime no dinámicos; lookups exitosos; invalida al cargar assemblies |
| `FishDefDatabaseCache` | `DefDatabase<T>.GetNamed/GetByShortHash` (256 tipos) | prefix genérico unido por tipo; diccionario vivo |
| `FishCellGridOptimizations` | `GridsUtility.GetItemCount`, `StoreUtility.NoStorageBlockersIn` + `ThingGrid.Register/DeregisterInCell` | conteos por celda; membresía previa; inconsistencia invalida el mapa |
| `FishThingEvents` (bus) | `Thing.SpawnSetup/DeSpawn/Destroy` (+ pawn Destroy) | bus de eventos para cachés por thing |
| `FishCacheGc` | — | purga periódica de entradas muertas (main thread) |

## Catálogo avanzado (48 claves; una fila por `Key` del código)

| Key | Target(s) | Default | Dueño (TryClaim) | Guard / invalidación | Diagnóstico |
|---|---|---|---|---|---|
| `allowedtoaccept` | AllowedToAccept de almacenamiento | OFF | `AllowedToAcceptCache` (Cache) | aproximada (ventana); motivo visible; no entra sin evidencia | Dict avanzado |
| `alertskip` | ctor de `Pawn` + `CurrentStateInternal` de 5 alertas (LowBabyFood, AbandonedBabies, Withdrawal, Ghouls, Starving) | ON | `AlertEarlyOutOptimization` (6 claims) | solo si la alerta no puede encontrar nada; si no, vanilla | Dict avanzado |
| `basemarketvalue` | `ThingDef.get_BaseMarketValue` | ON | `FishThingDefCache` (Cache) | memo por def; invalida con el epoch de FishStatCache; reentrada por def; L11 exige `FishStatCache.Installed` (auto-off documentado) | Dict avanzado |
| `buildingsindex` | queries de `ListerBuildings` por def/grupo/tipo | ON | `FishListerBuildings` (Cache) | índice invalidado en `ListerBuildings.Add/Remove` (par compartido con deep-scanner) | Dict avanzado |
| `calculablerecipe` | `StatWorker_MarketValue.CalculableRecipe` | ON | `PoExactCaches` (Cache) | stamps de `DefDatabase<RecipeDef>` + CostList + CostStuffCount; auto-off con dueño ajeno | Dict avanzado |
| `calmflee` | throttle de huida de animales calmados | OFF | `ModularOptIns` (Gate) | aproximada (250t quieto, peligros refrescados); OFF hasta A/B | Dict avanzado |
| `contentsskip` | `Thing.DoTick` de contenidos inactivos | ON | `ContentsTickSkipOptimization` | skip solo cuando el contenido no necesita tick | Dict avanzado |
| `deliveryearly` | `WorkGiver_ConstructDeliverResources` (frames + blueprints) | ON | `DeliveryEarlyOutOptimization` (2 claims) | materiales inexistentes → vanilla | Dict avanzado |
| `fishgetcomp` | `ThingDef.HasComp` / `GetCompProperties` | OFF | `FishGetCompCache` (Cache) | versión de lista comps; sonda de ruteo (L13): si falla, auto-off de la mitad genérica con motivo; OFF por defecto desde config recomendada (memo por thing: coste de memoria) | Dict avanzado |
| `fishhediffset` | `HediffSet.GetFirstHediffOfDef` / `HasHediff` | ON | `FishHediffSetCache` (Cache) | índice por def; invalidación por eventos de hediffs | Dict avanzado |
| `fishhediffsetlists` | queries missing-part/count/recent del índice BP-25 | ON | `FishHediffSetCache` (Cache) | servidas desde el índice BP-25 | Dict avanzado |
| `fishimmunitymass` | `ImmunityHandler.ImmunityRecordExists` + `TryAddImmunityRecord` + `MassUtility.GearMass`/`InventoryMass` | ON | `FishImmunityMass` (4 claims) | índice true-from-list; masa por snapshot exacto + epoch; L11 exige `FishStatCache.Installed` para la masa (skip parcial documentado; GearMass ya salta por firma en 1.7.5028) | Dict + WARN parcial |
| `gatherablebatching` | `CompTick` de gatherables | OFF | `ModularOptIns` (Gate) | batching 60t aproximado; ganancia vanilla verificada por IL | Dict avanzado |
| `genmicro` | `GenGrid.InBounds` + `GenList.ListFullCopy` + `FirstOrDefault` | OFF | `FishMicroPatches` (Filter, 3 claims) | micro-parches exactos; sonda de ruteo (L13): si Harmony no enruta, desinstala ambos parches y registra el motivo; OFF por defecto desde config recomendada (ruteo genérico no ejercitado en runtime) | Dict avanzado |
| `haulables` | `StoreUtility` + `ListerHaulables` | ON | `HaulablesFastPathOptimization` (2 claims) | fast-path de bookkeeping de hauling | Dict avanzado |
| `hauldestcache` | conteos de `HaulDestinationManager` por prioridad | ON | `FishHaulDestinationCache` (Cache) | versionado por lista | Dict avanzado |
| `ideopresence` | `IdeoBuildingPresenceDemand.BuildingPresent` | ON | `FishListerBuildings` (Cache) | resuelto vía buildingsindex | Dict avanzado |
| `immunitycache` | `ImmunityHandler.NeededImmunitiesNow` | ON | `ImmunityCacheOptimization` | memo por pawn coordinada con possibleimmunity | Dict avanzado |
| `inbounds` | `GenGrid.InBounds` | ON | `GenGridInBounds` (Filter) + gate PurePatcher (M1) | dual: core único `InBoundsCore` servido por prefijo Harmony (sin fork aplicado) o cuerpo `[ReplaceMethod]` horneado (con fork, pathState: Harmony no instala prefijo); detección por hashes D4 (`PurePatcherGate`), dueño ajeno bloqueante L15 ⇒ cuerpo compute-only; sonda de casos borde en Install; riesgo residual de despacho solo en ruta Harmony (§2.1-5, L13). Loadchecks/deploy pendientes al 2026-12-11 (proceso del usuario abierto) | Dict avanzado + gate |
| `itemaccessibility` | sumas por def de `Accessible`/`PossiblyAccessible` | OFF | `ModularOptIns` (Cache) | ventana frame/tick; aproximada | Dict avanzado |
| `listerqueries` | `ListerThings.Contains` + `GetThingsOfType<T>` | ON | `FishListerQueries` (3 claims) | snapshot versionado | Dict avanzado |
| `listerthings` | `ListerThings.Remove` | OFF | `ListerThingsOptimization` | `IndexOf` primera ocurrencia + swap-with-last (semántica vanilla exacta, L13); sin `LastIndexOf`; OFF por defecto desde config recomendada (reemplazo de cuerpo: riesgo de divergencia si vanilla cambia) | Dict avanzado |
| `meleeanimationidle` | `CompTick` idle (con Melee Animation presente) | OFF | `ModularOptIns` (Gate) | resuelto por TypeByName estricto; auto-off visible si el mod no está (L13); OFF por defecto desde config recomendada (depende de la forma de un mod ajeno) | Dict avanzado |
| `purepatcher` | — (llave maestra, sin target) | OFF | `PurePatcherMasterOptimization` (sin claim) | sincroniza `PurePatcherGate.MasterEnabled` desde settings; OFF ⇒ cuerpos compute-only + Harmony instala en las 3 migradas (`HarmonyOwnsCache=true`); ON + cuerpo aplicado por hashes ⇒ ruta PurePatcher de cada lote | Dict avanzado + gate |
| `mergeindex` | `WorkGiver_Merge` + `JobGiver_Work` | ON | `MergeIndexOptimization` (2 claims) | índice de búsquedas de merge | Dict avanzado |
| `musiccheck` | `ThoughtWorker_MusicListening.CurrentStateInternal` | ON | `MusicListeningOptimization` | nadie tocando → sin búsqueda | Dict avanzado |
| `overseer` | `CompOverseerSubject.State` + `CompTick` | ON | `OverseerStateOptimization` (2 claims) | cache del estado de control mech | Dict avanzado |
| `pawnbook` | `Pawn.Tick` / `TickInterval` / `PostTickVisuals` | ON | `PawnTickBookkeepingOptimization` (3 claims) | bookkeeping por intervalos | Dict avanzado |
| `pawnversions` | hooks de cambio de pawn (infraestructura) | ON | `PawnVersionsOptimization` (Cache) | versiones por pawn; consumidas por statpawncache/tempcache | Dict avanzado |
| `penfoodcache` | negativos de `BestFoodSourceOnMap` | OFF | `ModularOptIns` (Cache) | TTL configurable (60-2500t); clear-on-spawn | Dict avanzado |
| `plantfallcolors` | `PlantFallColors.GetFallColorFactor(float,int)` | ON | `PoExactCaches` (Cache) | memo por (latitude,day) validado por FallSlope/Begin/End | Dict avanzado |
| `possibleimmunity` | `HediffDef.PossibleToDevelopImmunityNaturally` | ON | `PoExactCaches` (Cache) | por shortHash + stamps de comps; coordinado con immunitycache | Dict avanzado |
| `predraw` | `Pawn` PreDraw (color de muertos) | ON | `PawnPreDrawSkip` (Filter) | skip del write de color en pawns muertos | Dict avanzado |
| `preceptrolethrottle` | `Precept_RoleSingle/Multi.RecacheActivity` | OFF | `ThrottleOptimizations` (Gate) | aproximada (30t); OFF por decisión | Dict avanzado |
| `recipeusers` | `RecipeDef.AllRecipeUsers` | ON | `FishRecipeDefCache` (Cache) | versionado por lista | Dict avanzado |
| `refuelcand` | candidatos de `WorkGiver_Refuel` | ON | `RefuelCandidatesOptimization` | cache por mapa | Dict avanzado |
| `resneg` | scans de `ReservationManager` con listas vacías | ON | `ReservationNegativeOptimization` | índice negativo de reservas | Dict avanzado |
| `settlementtick` | `WorldObject.DoTick` de settlements | ON | `SettlementFastTickOptimization` | skip de settlements idle | Dict avanzado |
| `solar` | `CompPowerPlantSolar.RoofedPowerOutputFactor` + `RoofUtil` set/remove | ON | `SolarRoofOptimization` (3 claims) | invalida al cambiar techos | Dict avanzado |
| `statpawncache` | `StatExtension.GetStatValue(Thing,StatDef,bool,int)` (whitelist 7) | ON | `StatPawnCache` (Cache) + gate PurePatcher (M2b) | dual: guards actuales y whitelist intactos; ruta Harmony CWT intacta (purger solo ahí); ruta PurePatcher: holder por referencia en `Pawn` (`StatPawnHolder`, diccionario por StatKey, sellos +1), miss solo vía `stat.Worker.GetValue(...)`, con `HarmonyOwnsCache` el cuerpo ni lee ni escribe el holder; dueño ajeno bloqueante L15 ⇒ compute-only. Pendiente de prueba en juego del usuario (sin loadcheck en esta tanda: juego abierto) | Dict avanzado + gate |
| `storagedistrict` | districts: `FreeSlots` + `StoredThingsOfDef` | ON | `FishStorageDistrict` (Cache) | distritos de almacenamiento versionados | Dict avanzado |
| `storecellsearch` | búsqueda de celda de almacenamiento | ON | `FishStoreCellSearch` (Filter) | prune por distrito | Dict avanzado |
| `tempcache` | `GenTemperature.ComfortableTemperatureRange(Pawn)` | ON | `TemperatureRangeCache` (Cache) + gate PurePatcher (M2a) | dual: guards únicos compartidos (main/Playing/PawnVersions/StatGuard/Vef); ruta Harmony CWT intacta (sin fork aplicado o HarmonyOwnsCache); ruta PurePatcher: 4 campos en `Pawn` (selloV/selloTick codificados +1, min, max), hit por sellos, miss vía `GetStatValue(p, ComfyTemperatureMin/Max, true, 1)` en orden IL; dueño ajeno bloqueante L15 ⇒ compute-only. Pendiente de prueba en juego del usuario (sin loadcheck en esta tanda: juego abierto) | Dict avanzado + gate |
| `unspawnedmemo` | `MapPawns.AllPawnsUnspawned` | ON | `UnspawnedPawnsOptimization` | reuso dentro de un update de UI | Dict avanzado |
| `wealthmemo` | `WealthWatcher.ForceRecount` + `CalculatedBaseMarketValue` | ON | `WealthRecountOptimization` (2 claims) | memo por recount; complementario con calculablerecipe | Dict avanzado |
| `windsway` | tick de sway de plantas | ON | `WindSwayDeferral` (Gate) | skip de writes de shader con sway deshabilitado | Dict avanzado |
| `worldpawns` | `WorldPawns.AllPawnsAlive(OrDead)` | ON | `FishWorldPawns` (2 claims) | snapshot versionado | Dict avanzado |
| `worldpawnscontains` | `WorldPawns.Contains` | ON | `FishWorldPawns` (1 claim) | snapshot versionado | Dict avanzado |

Criterio L14: cada una de las 48 claves del código (`Key = "..."` en `Source/`) aparece exactamente una vez arriba; grep cruzado Source↔tabla sin filas de más ni de menos. Las 11 claves eliminadas en L13 (8 cerradas + 3 instrumentos) y las 2 eliminadas en L14 (`noopgates`, `bedforbids`) ya no tienen fila. Desde la configuración recomendada: 37 ON / 11 OFF por defecto (6 aproximadas + 4 avanzadas peligrosas + llave maestra `purepatcher`).

## Reglas de instalación
- `Install` no parchea si el toggle está OFF, el target no resuelve exacto, el shape no matchea, hay dueño ajeno (`Compat.HasForeignOwners`) o el claim local falla (`PatchRegistry.TryClaim`): queda vanilla con motivo en `Diagnostics`.
- `FishPatchBootstrap.Install` corre tras `PatchAll` y antes de `OptimizationCatalog.InstallAll`; los dependientes del epoch de stats comprueban `FishStatCache.Installed` (L11).
- Al cambiar cualquier toggle: `UnpatchAll(HarmonyId)`, `PatchRegistry.Reset()` (L11: limpia claims), invalidar caches y guardas, y reinstalar.
- Ningún parche modifica estado serializado, ordena jobs ni cambia el cadence de ticks.
