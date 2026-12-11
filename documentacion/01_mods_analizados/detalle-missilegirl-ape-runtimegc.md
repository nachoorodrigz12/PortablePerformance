# MissileGirl + APE + RuntimeGC — análisis (condensado)

## MissileGirl (EPL-2.0; fork de RocketMan; 1.7.0.0 declara 1.6/1.7; solo concepto)
- **Framework:** `IPatchInfo` con `Prepare/Prefix/Postfix/Transpiler/Finalizer/TargetMethods`, prioridades, detección de tipos anidados, log de válidos/inválidos. Loader con flags por atributo (`OnDefsLoaded`, `OnTickRare`).
- **Buckets de tick:** acciones rare/long repartidas en rotación para evitar picos (`Main.cs:381-460`).
- **Stats:** transpiler sobre `StatWorker.GetValue` que sustituye `GetValueUnfinalized` por caché con clave stat+request+firma y TTL adaptativo (`StatWorker_Patch.cs:167-246`); firma de Thing por hash + dirty explícito (`SignatureUtility.cs`).
- **Invalidación dirty:** postfijos en cambios de apparel/equipo/salud marcan el Thing (`Pawn_Notify_Patch.cs:16-106`).
- **Temperatura:** caché por tick de `ComfortableTemperatureRange`.
- **Alertas:** transpiler de `AlertsReadout*` con throttle 30 frames, EMA por `Stopwatch`, auto-off >35 ms y lista de alertas críticas.
- **Gagarin (XML cache):** desactivado en 1.7 por el autor; rutas de plugins a `1.6/Plugins`.
- **Soyuz:** transpiler de `WorldPawns.DefPreventingMothball` para permitir mothball de adicciones/tolerancias.
- **Otros:** `CorpsesTracker` con presupuesto 1 ms escaneo/10 ms borrado; `WarmUpMapComponent` con bug (compara posición consigo misma); reglas XML `IgnoreMe`/incompatibilidad; DDS loader; `DuplicateHelper`.

## APE — Axen's Performance Enhancements (GPL-3.0; 1.7 nativo; solo concepto)
- `net10`, Cecil **en build**, `IgnoresAccessChecksTo`; probado en 1.7.4990 rev1069 (≠ 5028).
- **Aislamiento por feature:** un `Harmony(id)` por optimización; si falla, se desparchea sola.
- **GuardReplacement (patrón estrella):** si otro mod puso un transpiler en el método a reemplazar, retira su prefix (`StartupChecks.cs:15-23`); comprobación tardía tras todos los `[StaticConstructorOnStartup]`.
- **World tick por buckets de 15** con `ConditionalWeakTable` (`WorldTickDispatch.cs`), incompatible con nuestro `SettlementFastTickOptimization` (se autodesactiva si detecta parches en `WorldObject.DoTick`).
- **Gas disperso** con bitset de celdas activas + modo denso >1/16.
- **Reservas:** índice `Target→List<Reservation>` con `_version`, reescribe IL de `CanReserve`/`IsAlreadyReserved` (colisión directa con PP).
- **RoomGroups:** counting sort estable con `ArrayPool`; **PathDag:** jobs independientes; **CameraRegistry**: caché de cámaras; **CombatLine**: evita `ShotReport.HitReportFor`.
- Varias features quedaron en `deprecated/` por no mostrar beneficio: sin benchmarks.

## RuntimeGC (sin licencia; solo concepto)
- GC de world pawns por grafo de referencias con flags y expansión de relaciones (`WorldPawnCleaner.cs:139-201`).
- Limpieza de memoria estática (`ModMetaData` inactivos, idiomas, `DefPackage`) + `GC.Collect(2)`; `Mute` por detour de código máquina; herramientas manuales de filth/cadáveres/nieve/battle log/archivo; monitor de memoria.
- Nada de esto es seguro en CoreCLR/1.7: `Mute` puede corromper el proceso; `Toolbox` rompe invariantes; el README del propio repo prohíbe limpiezas automáticas.

## Adoptar (concepto)
1. Guard de conflicto `GetPatchInfo` antes/después + desparcheo por feature.
2. Registro de parches con `Prepare`/`TargetMethods`/prioridad/log.
3. Buckets de tick y presupuesto por frame con `Stopwatch`.
4. Caché por tick de `ComfortableTemperatureRange`.
5. Allowlist XML de `alwaysAllowMothball` (si 1.7 conserva el campo).
6. Reglas XML `IgnoreMe`/incompatibilidad por packageId/defName.
7. Caché de stats con firma+TTL **sin transpiler**.
8. Invalidación dirty por postfix en lista exacta de métodos.
9. Herramientas manuales opt-in de limpieza de save.
10. Reporte de defs duplicadas como diagnóstico.
11. Throttle de alertas por EMA solo con prefix/postfix exactos.

## Descartar
- Transpilers de stats, alertas, mothball, world tick, reservas, gas, rooms, path DAG, cámara.
- Caché XML de Gagarin (frágil y desactivada).
- `Mute`/detour, `GC.Collect`, vaciado de listas internas.
- Warm-up con reflexión (bug) y limpieza automática de cadáveres por defecto.

## Colisiones con PP
- `StatWorker.GetValue` (MissileGirl vs `Ports.cs:2138`/`wealthmemo`).
- `AlertsReadoutUpdate` (MissileGirl transpiler vs `UnspawnedPawnsOptimization`).
- `WorldObject.DoTick`/asentamientos (APE vs `SettlementFastTickOptimization`).
- `ReservationManager.CanReserve`/`IsAlreadyReserved` (APE vs PP).
- World pawns/mothball (MissileGirl Soyuz + RuntimeGC vs bookkeeping PP).
- Conclusión: MissileGirl/APE incompatibles de cargar con PP en stats/alertas/asentamientos/reservas; RuntimeGC peligroso. Se aprovechan patrones, no código.
