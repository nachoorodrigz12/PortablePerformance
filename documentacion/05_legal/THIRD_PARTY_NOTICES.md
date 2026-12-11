# Third-party notices (actualizado 2026-12-10)

Portable Performance se distribuye bajo MIT (`LICENSE`), salvo los archivos derivados de Performance-Fish/Kingfisher marcados MPL-2.0. La fuente de los archivos derivados de terceros viaja en `1.7/Assemblies/Source/` (índice en `SOURCES.md`) y en las cabeceras de cada archivo derivado.

## Performance-Fish — MPL-2.0
Repo: https://github.com/bbradson/Performance-Fish
Commit: `a99972001e02d553a738611726cd9577ff41f86e`
Uso: cachés base, cell grids, DefDatabase, stats, reflection, AccessTools, deep scanner. Ver `documentacion/02_fish/FISH_MAP.md`.

## FreePerformance — MIT
Repo: https://github.com/BrageEvjen/FreePerformance (original `ParallelTick`; packageId `brage.paralleltick`)
Commit: `eac1a0611d16ba5f355875e1f3b5ee26ec40c9ac`
© 2026 Brage Evjen.
Uso: se adaptaron ideas/código exacto de `Optimizations/SolarRoofCache`, `WealthRecountMemo`, `MusicListeningShortcut`, `OverseerStateCache`, `SettlementFastTick`, `DeliveryEarlyOut`, `UnspawnedPawnsMemo`, `HaulablesFastPath`, `MergeIndex`, `AlertEarlyOut`, `PawnTickBookkeeping`, `ContentsTickSkip`, `ReservationDedup`, `QuestReserveFilter`, `PawnVersions`, `TemperatureRangeCache`, `StatCache` (como `StatPawnCache`, solo whitelist de pawns), `PawnPreDrawSkip` y `WindSwayDeferral` (patrón de early-ret de PerformanceOptimizer; no se implementa su diferido SetFloat 1×/frame). Cabecera de atribución en cada archivo derivado. Pendiente, todavía NO adaptado (sin código ni archivo derivado en `Source/`): `GasGridFastPath` (plan L8); no debe listarse como adaptado hasta que exista.

## Kingfisher — MPL-2.0 / MIT
Repo: https://github.com/realloon/Kingfisher (ver `About/About.xml`, packageId `Vortex.Kingfisher`)
Commit: `7271525e464b018723abe2bc62db95906abdb176`
Uso (adaptado): `Features/ImmunityCacheOptimization.cs`, `Features/ListerThingsOptimization.cs` y `Features/RefuelCandidatesOptimization.cs` derivan de código de Kingfisher y viajan con cabecera MPL-2.0 completa; la porción de índice de edificios de `Fish/FishListerBuildings.cs` es mixta Performance-Fish/Kingfisher (ver `SOURCES.md`). El resto de archivos del mod queda MIT.

## RimTurbo — MIT (solo lectura por versión 1.7)
Repo: https://github.com/Arthur32132/RimTurbo
Commit: `1de5e883936b803b9a62b640d6309c6f3f35be68`
Uso: **solo ideas**; se reimplementan Reachability cache, índice negativo de reservas, schedule de comps y lookups O(1). No se copia código.

## RuntimeGC — sin licencia
Repo: https://github.com/user19990313/RimWorld-RuntimeGC
Commit: `a6bec48e8e2316c7961c46c81c307fa2f8ef496e`
Uso: **ninguno**; solo lectura conceptual. Sin LICENSE = todos los derechos reservados. No se copia ni deriva.

## Otros repos ya citados
PerformanceOptimizer (MIT 1.6, `cbea30c…`), ModularPerformanceTweaks (MIT 1.7, `e1f5e1b…`), YaOpt (MIT 1.7, `8ba85c1…`), APE (GPL-3.0, `89ff67e…`, solo lectura), MissileGirl (EPL-2.0, `4d843c7…`, solo lectura), SimplyMoreFPS (MIT, `0a826c9…`, solo conceptos).
