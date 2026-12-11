# RimTurbo + Kingfisher — análisis (condensado)

## RimTurbo (MIT, 1.7 nativo; solo lectura)
- Nativo Waylith, net8, `UnsafeAccessor` masivo, Harmony 3, SafeInstall por módulo.
- **Exacto/reimplementable single-thread:** índice O(1) HediffSet/GeneTracker/NeedsTracker/SkillTracker por `_version`; `FastReservationCache` (HashSet sombra, negativos); `DefCompSchedule` por `def.shortHash`; CSR 16×16 + anillos para `GenClosest` (tie-break por índice); `Reachability` cache por región/TTL 90/epochs; `EmptyScannerCache`; bounding-box de hostiles; `PawnCountPerCell`; `AttackTargetFinder.CanSee` cache; `AverageBeautyPerceptible`; `SpacePerceptibleNow`; `GenTicks.GetCameraUpdateRate`.
- **Descartar:** TurboSpinPool/P-cores, ParallelPreTickEngine, WorkerThreadSafetyAuditor, `DynamicMethod` sobre campos privados, transpiler de path grid, reescrituras completas de ticks vanilla (consumen `Rand`), render/overlays nativos.
- **Riesgos:** 943 líneas de `UnsafeAccessor` dependen de nombres privados; solapa Pawn.Tick, GenClosest, AttackTarget, Reachability; su detección de parches ajenos no ve PurePatcher.

## Kingfisher (MPL/MIT, 1.6)
- `net48`, PurePatcher (`[ReplaceMethod]`, `[AddField]`, `[BindComponent]`), Harmony 2.4.2, publicizer.
- **Reimplementable con CWT:** `ListerBuildings` por def (`AllBuildingsColonistOfDef`, `ColonistsHaveBuilding`, `...WithPowerOn`), cache `ImmunityHandler.NeededImmunitiesNow` por `_version`, `RefuelWorkCandidates` por mapa (rebuild 250 t + 6 hooks), `ListerThings.Remove` por grupos aplicables.
- **Matices:** `AttackTargetFinder.BestAttackTarget` es reemplazo completo de vanilla; `PawnDiedOrDownedThoughts` aporta barrido radial 12; `ShamblerTargetSearch` es aproximado (descartar).
- **Riesgos:** `[ReplaceMethod]` invisible a `Harmony.GetPatchInfo`; `_version` de `List<T>` no es contrato público; `LastIndexOf` vs `Remove`; guard CE.

## Prioridades
1. Índices Hediff/Gene/Need/Skill.
2. ListerBuildings por def.
3. Immunity cache.
4. Refuel candidates.
5. ListerThings.Remove.
6. DefCompSchedule.
7. CSR 16×16 para GenClosest.
8. Reachability cache.
9. Reservation negative index.
10. Hostile bbox/PawnCountPerCell.
