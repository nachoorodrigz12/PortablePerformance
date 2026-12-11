# X_MAP — integración de Performance X mod

Fuente: `D:\Juegos\Steam\stream\Performance X mod` (11 repos). Regla: 1.7 nativo solo lectura; máx. 1.6 copiable con licencia.

| Fuente | Archivo | Target 1.7 | Destino | Estado | Motivo |
|---|---|---|---|---|---|
| FreePerformance | `SolarRoofCache.cs` | `CompPowerPlantSolar.RoofedPowerOutputFactor` | `SolarRoofOptimization` | PORTADO | exacto, versión de RoofGrid |
| FreePerformance | `WealthRecountMemo.cs` | `WealthWatcher.ForceRecount`, `StatWorker_MarketValue.CalculatedBaseMarketValue` | `WealthRecountOptimization` | PORTADO | exacto, memo por recount |
| FreePerformance | `MusicListeningShortcut.cs` | `ThoughtWorker_...CurrentStateInternal` | `MusicListeningOptimization` | PORTADO | exacto |
| FreePerformance | `OverseerStateCache.cs` | `CompOverseerSubject` | `OverseerStateOptimization` | PORTADO | exacto |
| FreePerformance | `SettlementFastTick.cs` | `WorldObject.DoTick` | `SettlementFastTickOptimization` | PORTADO | exacto |
| FreePerformance | `DeliveryEarlyOut.cs` | `WorkGiver_ConstructDeliverResources*` | `DeliveryEarlyOutOptimization` | PORTADO | exacto |
| FreePerformance | `UnspawnedPawnsMemo.cs` | `MapPawns.AllPawnsUnspawned` | `UnspawnedPawnsOptimization` | PORTADO | exacto UI |
| FreePerformance | `AlertEarlyOut.cs` | alertas | `AlertEarlyOutOptimization` | PORTADO | exacto UI |
| FreePerformance | `PawnTickBookkeeping.cs` | `Pawn.Tick/TickInterval/PostTickVisuals` | `PawnTickBookkeepingOptimization` | PORTADO | exacto, transpiler |
| FreePerformance | `ContentsTickSkip.cs` | `Thing.DoTick` | `ContentsTickSkipOptimization` | PORTADO | exacto, transpiler |
| FreePerformance | `HaulablesFastPath.cs` | `StoreUtility`, `ListerHaulables` | `HaulablesFastPathOptimization` | PORTADO | exacto, 2 transpilers |
| FreePerformance | `MergeIndex.cs` | `WorkGiver_Merge`, `JobGiver_Work` | `MergeIndexOptimization` | PORTADO | exacto, transpiler |
| FreePerformance | `GasGridFastPath.cs` | `GasGrid.Tick` | — | BLOQUEADO | copia de bucle 1.6; verificar 1.7 |
| Kingfisher | `ListerBuildingsRewrite.cs` | `ListerBuildings` | `BuildingsIndexOptimization` | PORTADO | índice por def |
| Kingfisher | `ImmunityHandlerRewrite.cs` | `ImmunityHandler.NeededImmunitiesNow` | `ImmunityCacheOptimization` | PORTADO | cache por versión |
| Kingfisher | `ListerThingsRewrite.cs` | `ListerThings.Remove` | `ListerThingsOptimization` | PORTADO OFF | experimental por orden |
| Kingfisher | `RefuelWorkCandidatesRewrite.cs` | `WorkGiver_Refuel` | `RefuelCandidatesOptimization` | PORTADO | lista por mapa |
| RimTurbo | `FastReservationCache.cs` | `ReservationManager`/`PhysicalInteraction...` | `ReservationNegativeOptimization` | PORTADO | reimplementado: negativo con lista vacía |
| RimTurbo | `FastWorkAndSearchPatches.cs` | `Reachability.CanReach` | — | BLOQUEADO | validar Region/District 1.7 |
| RimTurbo | `FastThingCompPatches.cs` | `ThingWithComps.Tick` | — | BLOQUEADO | reimplementación pendiente |
| RimTurbo | `FastModdedLookupsPatches.cs` | HediffSet/Gene/Needs | — | BLOQUEADO | reimplementación pendiente |
| RuntimeGC | — | — | — | NO APLICA | sin licencia; solo concepto |
