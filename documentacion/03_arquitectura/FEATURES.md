# FEATURES — catálogo de optimizaciones avanzadas (48)

Regenerado en L14 contra el catálogo real del código (`Key = "..."` en `Source/`): 41 ON / 6 OFF / 0 SKIP = 47. Actualizado por la configuración recomendada (2026-12-11): **37 ON / 11 OFF = 48** (nueva llave `purepatcher` OFF + 4 avanzadas peligrosas bajadas a OFF; ver nota final de la tabla). L13 eliminó las 8 closures y los 3 instrumentos (sin claves registradas ya); L14 eliminó además 2 claves (`noopgates`: 0 gates aplicados de 131 candidatos, ganancia nula con escaneo en arranque; `bedforbids`: veredicto cacheado con riesgo stale tras cambios de ideología/rol sin hook exacto en 1.7, vanilla intacto); toda clave viva es un toggle real.

| Key | Label | Fuente | Exacta | Default | Estado |
|---|---|---|---|---|---|
| `allowedtoaccept` | Storage AllowedToAccept cache | Propia (concepto Fish Hauling/StorageSettings) | Aproximada | OFF | OFF (pendiente de evidencia) |
| `alertskip` | Skip alert searches that can't find anything | FreePerformance | Sí | ON | PORTADO |
| `basemarketvalue` | ThingDef.BaseMarketValue memo | Performance-Fish | Sí | ON | PORTADO (L11: exige FishStatCache.Installed) |
| `buildingsindex` | Index colonist buildings by def/group/type | Kingfisher (porción de índice) + Fish | Sí | ON | PORTADO |
| `calculablerecipe` | StatWorker_MarketValue.CalculableRecipe | PerformanceOptimizer (patrón memo) | Sí | ON | PORTADO |
| `calmflee` | Calm-animal flee throttle | ModularPerformanceTweaks | Aproximada (250t) | OFF | OFF (pendiente de A/B) |
| `contentsskip` | Skip idle contents ticking | FreePerformance | Sí | ON | PORTADO |
| `deliveryearly` | Skip blueprints whose materials don't exist | FreePerformance | Sí | ON | PORTADO |
| `fishgetcomp` | ThingDef.HasComp/GetCompProperties memo | Performance-Fish | Sí | OFF | PORTADO (L13; sonda de ruteo con auto-off de la mitad genérica; OFF por defecto desde config recomendada: coste de memoria del memo) |
| `fishhediffset` | HediffSet.GetFirstHediffOfDef/HasHediff index | Performance-Fish | Sí | ON | PORTADO |
| `fishhediffsetlists` | HediffSet missing-part/count/recent queries | Performance-Fish | Sí | ON | PORTADO |
| `fishimmunitymass` | ImmunityRecordExists index + gear/inventory memo | Performance-Fish | Sí | ON | PORTADO (L11: masa exige FishStatCache.Installed) |
| `gatherablebatching` | Gatherable body-resource batching | ModularPerformanceTweaks | Aproximada (60t) | OFF | OFF (pendiente de A/B) |
| `genmicro` | GenGrid/GenList micro-patches | Performance-Fish | Sí | OFF | PORTADO (L13; sonda de ruteo, desinstala si Harmony no enruta; OFF por defecto desde config recomendada: ruteo genérico no ejercitado en runtime) |
| `haulables` | Faster hauling bookkeeping | FreePerformance | Sí | ON | PORTADO |
| `hauldestcache` | Haul destination counts by priority | Performance-Fish | Sí | ON | PORTADO |
| `ideopresence` | IdeoBuildingPresenceDemand via building index | Performance-Fish | Sí | ON | PORTADO |
| `immunitycache` | Cache needed immunities per pawn | Kingfisher | Sí | ON | PORTADO |
| `inbounds` | GenGrid.InBounds reimplementation | Performance-Fish | Sí | ON | PORTADO (L13; riesgo residual de despacho §2.1-5) |
| `itemaccessibility` | Item accessibility per-def sums | ModularPerformanceTweaks | Aproximada (ventana) | OFF | OFF (pendiente de A/B) |
| `listerqueries` | ListerThings.Contains + GetThingsOfType | Performance-Fish | Sí | ON | PORTADO |
| `listerthings` | Faster thing removal from map lists | Kingfisher | Sí | OFF | PORTADO (L13; IndexOf primera ocurrencia + swap-with-last, semántica vanilla; OFF por defecto desde config recomendada: reemplazo de cuerpo, riesgo de divergencia si vanilla cambia) |
| `meleeanimationidle` | Melee Animation idle skip | ModularPerformanceTweaks | Aproximada (con ese mod) | OFF | OFF por defecto desde config recomendada (L13 lo encendió; depende de la forma de un mod ajeno; auto-off visible si el mod no está) |
| `purepatcher` | PurePatcher bodies master switch (inbounds/tempcache/statpawncache) | Propia | — (llave, sin parche propio) | OFF | Llave maestra opt-in: OFF ⇒ cuerpos compute-only + ruta Harmony en las 3 migradas; ON + cuerpo aplicado ⇒ ruta PurePatcher |
| `mergeindex` | Faster 'merge stacks' search | FreePerformance | Sí | ON | PORTADO |
| `musiccheck` | Skip the 'listening to music' search | FreePerformance | Sí | ON | PORTADO |
| `overseer` | Cache mech control state | FreePerformance | Sí | ON | PORTADO |
| `pawnbook` | Faster pawn bookkeeping | FreePerformance | Sí | ON | PORTADO |
| `pawnversions` | Pawn change versions (infra) | FreePerformance | Sí | ON | PORTADO |
| `penfoodcache` | Pen food 'none found' cache | ModularPerformanceTweaks | Aproximada (TTL) | OFF | OFF (pendiente de A/B) |
| `plantfallcolors` | Plant fall-color factor memo | PerformanceOptimizer (patrón memo) | Sí | ON | PORTADO |
| `possibleimmunity` | PossibleToDevelopImmunityNaturally memo | PerformanceOptimizer (patrón memo) | Sí | ON | PORTADO |
| `predraw` | Skip dead pawn PreDraw colour write | FreePerformance | Sí | ON | PORTADO |
| `preceptrolethrottle` | Precept role RecacheActivity throttle | PerformanceOptimizer | Aproximada (30t) | OFF | OFF (decisión documentada) |
| `recipeusers` | RecipeDef.AllRecipeUsers cache | Performance-Fish | Sí | ON | PORTADO |
| `refuelcand` | Refuel candidates per map | Kingfisher | Sí | ON | PORTADO |
| `resneg` | Skip reservation scans when none exist | RimTurbo (idea) | Sí | ON | PORTADO |
| `settlementtick` | Skip idle settlement ticks | FreePerformance | Sí | ON | PORTADO |
| `solar` | Cache solar panel roof coverage | FreePerformance | Sí | ON | PORTADO |
| `statpawncache` | Whitelisted pawn stats | FreePerformance (StatCache) | Sí | ON | PORTADO |
| `storagedistrict` | Storage districts FreeSlots/StoredThingsOfDef | Performance-Fish | Sí | ON | PORTADO |
| `storecellsearch` | Store-cell search district prune | Performance-Fish | Sí | ON | PORTADO |
| `tempcache` | Comfortable temperature range per pawn | FreePerformance | Sí | ON | PORTADO |
| `unspawnedmemo` | Reuse held-pawn search in UI update | FreePerformance | Sí | ON | PORTADO |
| `wealthmemo` | Faster colony wealth recount | FreePerformance | Sí | ON | PORTADO |
| `windsway` | Skip plant-sway shader writes | FreePerformance + PerformanceOptimizer (patrón) | Sí | ON | PORTADO |
| `worldpawns` | WorldPawns.AllPawnsAlive(OrDead) snapshot | Performance-Fish | Sí | ON | PORTADO |
| `worldpawnscontains` | WorldPawns.Contains snapshot | Performance-Fish | Sí | ON | PORTADO |

Los 11 OFF por defecto son: las 6 aproximadas opt-in (ventana de staleness declarada en cada Description), 4 avanzadas peligrosas (`listerthings`, `fishgetcomp`, `genmicro`, `meleeanimationidle`) bajadas por la configuración recomendada, y la llave maestra `purepatcher`. Se activan bajo responsabilidad del usuario. Conteo actual contra el código: **37 ON / 11 OFF = 48** (verificado por grep de `Key =` y `DefaultOn = false` en `Source/`).

## Apéndice — ideas no implementadas (L8a/L8b, bloqueadas)

Claves que aparecían en catálogos previos sin código en `Source/`; NO forman parte de las 48:

- `gasgrid` (Fish `GasGridFastPath`): sin código ni archivo derivado; plan L8, pendiente. No debe listarse como adaptado hasta que exista.
- `reachcache` (Reachability, idea RimTurbo): bloqueada; requiere validación de Region/District 1.7.
- `compschedule` (DefCompSchedule, idea RimTurbo): bloqueada; pendiente de reimplementación.
- `moddedlookups` (O(1) hediff/gene/need lookups, idea RimTurbo): bloqueada; pendiente.
- L8a (throttles de mundo): `WorldObjects`, `WorldPawnGC`, `Toils_Bed`/`CompRottable`/`Psylink`, `WindManager`, `GeneTracker`, `GenClosest` — aproximadas, requieren sesión de juego y A/B.
- L8b: `TickBudget`, `GasGridFastPath`, `HediffTickPlan`, `PawnTimeDilation` — transpilers/FieldRef de alto riesgo con firmas PENDIENTE-VERIFY.
- Nota L13: estas ideas ya existen en otros mods, pero no se portaron por firma/verificación en 1.7.
