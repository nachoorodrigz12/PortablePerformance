# YaOpt — patches (condensado)

## Inventario por áreas
- **Early/carga:** `ThinkTreeKeyAssigner`, `StaticConstructorOnStartupUtility.CallAll`, research/recipe/biome defs, `PlayDataLoader.HotReloadDefs/ClearAllPlayData`, `LoadedModManager.ApplyPatches/ClearCachedPatches`, XPath cache, PatchOperation Single/Multi/Snapshot, `AccessTools.AllTypes`.
- **TPS/listas:** `ListerThings.Remove/Add/Contains/Clear/ctor`, `TickList.Tick`, `ThingOwner.*`, `ThingOwnerUtility.GetAllThingsRecursively`, `MapPawns.FreeColonistsAndPrisoners`, `ColonistBar.CheckRecacheEntries`, `PawnsFinder`, `ChildcareUtility.FindAutofeedBaby`, `Room` stats/things, `ThingFilter.AllStorableThingDefs`.
- **Ticks/fases:** `Thing.DoTick`, `GenTicks.IsTickInterval`, `Gen.HashOffset*`, `ThingWithComps.*`, `HediffWithComps.PostTick`, `WorldObject.*`, `Pawn_GeneTracker.GeneTrackerTick`, `VerbTracker.VerbsTick`, `Ideo.IdeoTick`, `IdeoManager`, `Projectile.UpdateRateTicks`, `Thing.Spawned`, `WorldPawnsUtility.IsWorldPawn`, `Pawn.Suspended`.
- **Pathfinding/IA:** `PathFinder.*` (10 archivos), `PathFinderMapData.GatherData`, `PathFinderJob`, `GenClosest`, `ConnectivitySource.UpdateIncrementally`, `JobGiver_Work`, `WorkGiver_Grower/Sow/Harvest`, `ConstructDeliverResources`, `RefuelWorkGiverUtility/WorkCandidates`, `AttackTargetFinder`, `GenHostility`, `JobDriver/JobGiver` varios.
- **Stats/salud/ideo:** `StatWorker.GetValue` interval cache, MoveSpeed, TerrainBeauty, `Frame.WorkToBuild`, `ThingDef.BaseStats`, `HediffSet`/`Hediff_MissingPart`/`Hediff_Injury`, `ImmunityHandler`, `FilthRate`, `ComfortableTemperature`, `PsychicEntropy`, Ideo precepts, death thoughts, drug policy, quest lodger, backstory, work tags, apparel, invisibility, shambler.
- **Render/waylith:** `DynamicDrawManager`, `PawnRenderTree`, `PawnRenderNodeWorker`, `Graphic_Multi`, flecks, sound, `GlowGrid`, `GasGrid`, mesh dirty, `GenMapUI`, `ColoredText`, silhouettes, overlays, portraits, float menu; radix sort transparent depth, snapshot sort, `DrawItemFactory` cache/profiling; world map textures/submeshes/regrowth/landforms.

## Patrones
- Transpilers defensivos: materializar IL, validar operandos exactos y labels/blocks, si ≠1 devolver original; rollback transaccional de grupos.
- Cambiar sólo operando `Call` reduce riesgo.
- `Prepare()` (instalación) vs `Applied`/latch `static readonly` (cuerpo caliente); requiresRestart.
- Caché por `(lista,_version)` + epoch; hints de limpieza mantenidos por writer hooks.
- Early patching para precalentar índices antes de `StaticConstructorOnStartup` ajenos.
- Prepatcher free patches para reemplazos de cuerpo y campos inyectados (no disponible en nuestro stack).
- Auto-bloqueo ante parche ajeno; ban por `CompatibilityDef`.
- Diagnóstico `ErrorOnce`, timing opt-in.

## Solapamientos con PP (crítico)
`ListerThings.Remove`, `ListerBuildings.*`, `WorkGiver_Scanner.PotentialWorkThingsGlobal`, `CompRefuelable.*`, `ImmunityHandler.NeededImmunitiesNow`, `ThingOwner.DoTick`, `Thing.DoTick`, `Pawn.Suspended`/`IsWorldPawn`/`GeneTrackerTick`/`WorldObject.DoTick`, `ConstructDeliverResources`, `AlertsReadoutUpdate`. En varios hay **transpilers dobles** y dos índices del mismo dato.

## Mejores ideas para portar
1. `TickCache` + especialización `IsTickInterval` divisores 15/1.
2. `Thing.DoTick` por countdown + fase cacheada.
3. `Thing.Spawned` inlineable con log `NoInlining`.
4. Planes por instancia para comps/hediffs/genes/verbs vacíos.
5. `ListerThings.Remove` O(1) con swap + reparación de índice.
6. `ThingOwner.spawnedThings` con Thing→index.
7. Region query fast path + hint de grid limpio.
8. `GlowGrid` combine por secciones.
9. `ConnectivitySource` sin `Clear` de 160K.
10. GenLocalDate snapshots tick-local.
11. Intervalos de stats por evento + XML `cacheable`.
12. `HediffDef.StageAtSeverity` binary search.
13. Missing parts index.
14. Ideo tick skip por override real.
15. Índices de Def (research/recipe/biome).
16. XPath cache para PatchOperation.
17. Traducciones O(N) en vez de O(N²).
18. Radix sort transparente / snapshot sort.
19. Memo `DrawItemFactory.TryResolveMesh` con invalidación.
20. Caché de textura/submesh world map con auto-bloqueo.

## Riesgos
Prepatcher corre antes de settings; cuerpos reemplazados no tienen `Prepare`, sólo `Applied`; `patched` no prueba cuerpo; genéricos cerrados no parchear; dos Harmony IDs; conflictos por transpilers dobles; `ContentFinder` auto-bloqueo; early prefix puede no correr; sólo Release.
