# FreePerformance + Modular Performance Tweaks — análisis (condensado)

## FreePerformance (MIT, 1.6, `brage.paralleltick`, net472)
21 optimizaciones exactas, single-thread, sin save writes. Infra madura:
- **SafeTranspile**: solo reescribe si el conteo de sitios coincide exacto; si no, deja el método y loguea (`Infra.cs:179-202`).
- **PatchGuard**: lista blanca de parches ajenos aceptados + `ForeignOwners`/`ReplacedBodyProblem`/`PartlyVanilla` (`Infra.cs:39-101`).
- **Modo Verify**: ejecuta vanilla y ruta optimizada y cuenta mismatches (`OptMode.cs`, `Optimization.cs:152-169`); `OptStats` Hits/Misses/Checks/Mismatches.
- **SaveCompat**: saca su `GameComponent` de `Game.components` al guardar (`ExposeSmallComponents`), no escribe save.
- **PawnVersions**: contador por pawn invalidado por apparel/hediffs/genes/traits/lifestage (prerrequisito de StatCache/TemperatureRangeCache).

### Estado del port en PP (auditoría archivo por archivo)
- **Portadas (14):** solar, musiccheck, deliveryearly, mergeindex, overseer, haulables, pawnbook, reservedup, contentsskip, questreserve, unspawnedmemo, alertskip, settlementtick, wealthmemo.
- **Parcial (1):** statcache (PP cachea `GetStatValueAbstract`, no `GetStatValue(Thing)` por pawn).
- **Ausentes (6):** `tempcache` (ComfortableTemperatureRange), `windsway` (SetFloat 1×/frame), `dilation` (PawnTimeDilation, la mayor ganancia), `hediffplan` (plan de hediffs + effecters), `gasgrid` (GasGridFastPath), `predraw` (PawnPreDrawSkip).
- **Dependencias declaradas pero inexistentes:** `PawnVersions` y `GasGridFastPath` no están en `PP/Source` (grep 0), aunque `THIRD_PARTY_NOTICES.md:14` dice que sí. Además `THIRD_PARTY_NOTICES` cita Modular como evaluado sin código.
- **TickBudget** (presupuesto de frame 45.4545 ms) no portado.

### Discrepancias de PP detectadas
1. `ListerThingsOptimization.cs:26-33`: dice «exact»/«OFF hasta validación» pero `DefaultOn = true`.
2. `NoOpTickGatesOptimization.cs:24-34`: «experimental» con `DefaultOn = true`; prefix `false` sobre overrides vacíos puede saltarse prefijos ajenos.
3. `THIRD_PARTY_NOTICES` atribuye GasGrid/PawnVersions sin código.

### Riesgos de portar a 1.7
- ~20 `FieldRefAccess` en `PawnTimeDilation`; campos privados (`drawer`, `effecters`, `pairs`, `hypnotisedPawns`, `CompMechanoid.active`).
- Suposiciones IL: WindSway (secuencia exacta + 1 SetFloat), PawnBookkeeping (expected 5/2/1), ReservationDedup (2 llamadas), ContentsTickSkip (1 `ContentsSuspended`).
- Harmony 3: `PatchProcessor.GetSortedPatchMethods`, `Patch.owner/PatchMethod` — si cambian, el guard bloquea todo.
- SaveCompat parchea `Game.ExposeSmallComponents` privado; si falla, el componente se serializa y el mod pasa a ser dependencia de save.
- StatCache nació de whitelist empírico con 2 stats retirados por mismatch; re-verificar en 1.7.

## Modular Performance Tweaks (MIT, 1.6+1.7, `Zzyxzz.ColonyPerformanceTweaks`)
7 tweaks, 3 solo 1.7 (`#if !NET`): ApparelPick, EnemyScan, ItemAccessibility.
- **Framework `Tweak`**: `TryApply` con `Problem`, `Active`, `On`, `ClearGame`; un fallo aísla el tweak (`ColonyPerformanceTweaksMod.cs:26-114`).
- `PenFoodCache` (TTL 60-2500 t, aproximada), `GatherableBatching` (60 t), `MeleeAnimationIdle`, `CalmFlee` (peligros 15 t/quieto 250 t), `EnemyScan` (reimplementa `EnemiesAreNearby`, ya 1.7), `ApparelPick` (reimplementa generador, cambia orden de `Rand`), `ItemAccessibility` (ventana frame/tick).
- Chequeo de conflictos por `Harmony.GetPatchInfo` (transpilers y prefijos que tocan `__result`/`__runOriginal`).
- Sin verify mode ni contadores de mismatch.

## Prioridades para PP
1. `GasGridFastPath` (exacta, esfuerzo 1).
2. `HediffTickPlan` (alto, 2).
3. `PawnTimeDilation` con `Part` flags + verificador (muy alto, 3).
4. `StatCache` + `PawnVersions` (2).
5. `TemperatureRangeCache` (1).
6. `WindSwayDeferral` (2) y `PawnPreDrawSkip` (1).
7. Modo verify + OptStats en PP (habilitador).
8. `PatchGuard.Harmless`/`PartlyVanilla` en PP.
9. `TickBudget` como opción explícita.
10. `SaveCompat` si PP añade GameComponent.
11. Modular: GatherableBatching, PenFoodCache, ItemAccessibility, MeleeAnimationIdle, CalmFlee, EnemyScan; ApparelPick solo con default OFF.
12. Endurecer `FishStatCache` (StatGuard.ForeignParts) y corregir los 3 riesgos de defaults de PP.

## Solapamientos FP↔PP (no coexisten hoy; riesgo al portar)
`CanReserve`, `QuestReserves`, `CompOverseerSubject`, `Pawn.Tick/TickInterval`, `Thing.DoTick`, `WorkGiver_Merge`, `StoreUtility`/`ListerHaulables`, `MapPawns.AllPawnsUnspawned`/`AlertsReadout`, `WorldObject.DoTick`, `WealthWatcher`, `SolarRoof`, `MusicListening`, 5 alertas, `JobGiver_Work`. Regla: migrar solo las 6 ausentes + `PawnVersions`, no duplicar las 14 ya portadas; usar `PatchRegistry.TryClaim` y `Compat.HasForeignOwners`.
