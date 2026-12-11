# FreePerformance (MIT, 1.6)

- **Repo:** `Performance X mod\FreePerformance`; commit pendiente de `git rev-parse`; licencia MIT (`LICENSE`, © 2026 Brage Evjen); depende solo de Harmony; **sin hilos ni Cecil** en `Optimizations/`.
- **Técnica general:** prefijos/postfijos/transpilers exactos; cada optimización tiene guard por dueño, verificación y stats. No escribe saves.
- **Inventario:** `SolarRoofCache` (techo de panel solar), `WealthRecountMemo` (memo por def/stuff en recuento), `MusicListeningShortcut` (instrumento tocado), `OverseerStateCache` (estado de mech), `HaulablesFastPath` (destinos no-slot + celdas), `MergeIndex` (índice por def), `ContentsTickSkip` (walk de contenidos inerte), `GasGridFastPath` (celdas vacías), `ReservationDedup`, `QuestReserveFilter`, `UnspawnedPawnsMemo`, `AlertEarlyOut`, `SettlementFastTick`, `DeliveryEarlyOut`, `StatCache`, `PawnVersions`, `PawnTickBookkeeping`, `HediffTickPlan`, `PawnTimeDilation`, `WindSwayDeferral`, `PawnPreDrawSkip`, `TemperatureRangeCache` (~aprox.).
- **Defaults:** ON; guards por `Harmony.GetPatchInfo`; transpilers se auto-descartan si el conteo de sitios no matchea (`SafeTranspile`).
- **Riesgos 1.7:** los transpilers/copias de cuerpo son snapshots 1.6; nombres de campos privados (`_version`, `moving`, `plantMaterials`) pueden cambiar. Portar solo lo exacto y dejar que el guard apague si no matchea.
- **Top candidatos:** `PawnTickBookkeeping`, `SolarRoof`, `WealthRecountMemo`, `ContentsTickSkip`, `HaulablesFastPath`, `MergeIndex`, `SettlementFastTick`, `DeliveryEarlyOut`, `OverseerStateCache`, `MusicListeningShortcut`, `UnspawnedPawnsMemo`, `AlertEarlyOut`, `GasGridFastPath`.
- **Integración:** framework `OptimizationCatalog` con toggles; atribución MIT por archivo; `FISH_MAP`/`X_MAP`.
