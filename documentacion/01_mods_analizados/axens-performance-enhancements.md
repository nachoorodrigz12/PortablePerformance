# Axen's Performance Enhancements (ape)

- **Licencia / versión:** GPL-3.0 (`LICENSE`). Solo 1.7 (`About/About.xml`; `modVersion v1.1.1`).
- **Commit:** `89ff67ead9184cd1c909123bb4569d016a248f84`.
- **Técnicas:**
  - 9 features independientes, cada una con su `Harmony(id)` y fallback aislado.
  - Memoria de salida de pathfinding sin reservar de más.
  - Gas disperso: omite difusión/disipación con poca cobertura.
  - Despacho de world objects con intervalo y callback preservado.
  - Índice de reservas para `ReservationManager.CanReserve`; reutilización de entropía psíquica.
  - Línea de disparo para friendly fire sin `ShotReport` completo.
  - Índice de cámaras por mundo y planificación DAG de grids de pathfinding en paralelo.
  - Agrupación de distritos/rooms.
- **Métodos parcheados:** `Pawn_PsychicEntropyTracker.EntropyToRelativeValue`; `AttackTargetFinder.FriendlyFireConeTargetScoreOffset`; `ShotReport.HitReportFor`; `ReservationManager.CanReserve`/`IsAlreadyReserved`; `GasGrid.Tick`/`ClearCellUnsafe`/`Notify_ThingSpawned`/`ExposeData`; `WorldObjectsHolder.WorldObjectsHolderTick`; `Settlement.TickInterval`; `UnityWorld.RegisterComponent`/`DestroyNow`/`FindObjectsByType`; `PathFinder.ScheduleGridJobs`; `RegionAndRoomUpdater.CreateOrAttachToExistingDistricts`/`Rooms`; `PathFinder.Initialize`.
- **Dependencias:** Harmony 1.7, Waylith + `Waylith.UnityCompat`, Mono.Cecil solo en build, net10.0.
- **Defaults:** 9 features ON, incluidas experimentales (CameraRegistry, PathDag, RoomGroups, CombatLine); requieren reinicio.
- **Copiable:** NO. GPL-3.0 contamina; solo ideas no expresivas, reimplementadas limpiamente.
- **Riesgos:** miembros privados vía publicizer; experimentales ON; `PathDag` introduce paralelismo donde el tick es serial; `UnpatchAll` puede dejar parches a medias; coincide en `CanReserve`.
