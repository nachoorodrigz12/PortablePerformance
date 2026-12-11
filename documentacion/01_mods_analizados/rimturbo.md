# RimTurbo (MIT, 1.7, solo lectura)

- **Repo:** `Performance X mod\RimTurbo`; MIT © 2026 Arthur32132; `modVersion 1.2.0`; depende de Harmony; incompatible RimThreaded/Multiplayer.
- **Técnica:** motor paralelo P-cores + caches/índices + herramientas UI. Los benchmarks son del autor, no reproducidos.
- **Inventario exacto single-thread:**
  - `FastReservationCache`: `HashSet<LocalTargetInfo>` por manager; solo responde negativos, positivos a vanilla.
  - `FastWorkAndSearchPatches`: cache de `Reachability.CanReach` con clave región/destino/modo/pawn + epoch; negativo de scanners.
  - `FastThingCompPatches`: `DefCompSchedule` por `shortHash` con índices que overridean.
  - `FastModdedLookupsPatches`: O(1) por `Def.index` para HediffSet/GeneTracker/SkillTracker/NeedsTracker con `List._version`.
  - `FastPathFinderPatches`: delta-clear de `CalcGrid` y re-ejecución por celda.
  - `WorldPawnGC` pre-index O(P+M).
  - `SpatialChunkIndex`: chunks 16×16 para culling/GenClosest (render).
- **Paralelo/no portable:** `TurboSpinPool`, `ParallelPreTickEngine`, `WorkerThreadSafetyAuditor`, L2 SeqLock de stat cache, render nativo, speed unlock.
- **Defaults:** todo ON; guards `HasExternalHarmonyPatch` por target; SafeInstall.
- **Riesgos 1.7:** muchos miembros privados/UnsafeAccessor, IL y layout; cualquier cambio rompe silencioso. Conflictos con nuestros targets (reservas, ThingGrid, stat).
- **Top candidatos:** Reachability cache, índice negativo de reservas, DefCompSchedule, lookups O(1), delta path-grid (condicional).
- **Integración:** reimplementar, no copiar; empezar por Reachability y reservas; mantener toggles OFF hasta validación.
