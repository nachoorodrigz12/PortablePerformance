# ARCH_MASIVA — diseño de la corrida masiva

## 1. Invalidación completa
Cada cache mutable se invalida por **writer hooks**, nunca por timer. Patrón: `CacheKey -> Entry(Version/Generation)`; el writer incrementa una generación o marca dirty; el lector compara y, si no coincide, cae a vanilla y reconstruye.

| Cache | Writer hooks exactos | Estado |
|---|---|---|
| Comps por Thing | `ThingWithComps.InitializeComps`, add/remove comp, `Thing.SpawnSetup/DeSpawn` | pendiente |
| Hediffs | `HediffSet.AddDirect`, `RemoveHediff`, `DirtyCache`, `ExposeData` | pendiente |
| Genes | `Pawn_GeneTracker.Notify_GenesChanged`, add/remove gene | pendiente |
| Rooms | `Room.Notify_RoomShapeOrContainedBedsChanged`, region rebuild | pendiente |
| World pawns | `WorldPawns.PassToWorld`, `RemovePawn`, `Discard` | pendiente |
| Designations | `DesignationManager.AddDesignation`, `RemoveDesignation` | pendiente |
| Mass | apparel/equipment `_version`, inventory list version | pendiente |
| Meditation | ideo/psylink/focus object changes | pendiente |
| Ideo | ideo change events, role changes | pendiente |

## 2. Puertas genéricas
La puerta genérica de overrides no-op (escaneo por reflexión de `Tick`/`CompTick`/`HealthTick`/`VerbsTick` con IL exactamente `{0x2A}`) se eliminó en L14: en el load-check L13 aplicó 0 gates (131 candidatos, todos `body-nonret`), ganancia nula con escaneo en arranque. No hay calle viva de ese patrón; el historial queda en los reportes de L7/L13.

## 3. Harness verify/A-B
`PerfHarnessOptimization` (OFF) mide `TickManager.DoSingleTick`:
- `Stopwatch` + `GC.GetTotalMemory(false)` por tick;
- ventana de 600 ticks, `avg_ms`, `p99_ms`, `kb_per_tick`, master ON/OFF;
- log `[Portable Performance] perf: ...`.
Pendiente para auto-promoción real:
1. modo `Verify` por feature: ejecutar vanilla y cache lado a lado y contar diferencias;
2. A/B por feature: alternar un toggle cada N ticks, medir ambos bloques;
3. promover OFF→ON solo con `differences==0` y ms/tick no peor; si falla, dejar OFF y registrar.
Sin esto, las 18 features quedan OFF por cuarentena.

## 4. Backlog por lotes
| Lote | Contenido | Criterio |
|---|---|---|
| M1 | Invalidation de comps/hediffs/genes + PawnVersions | build 0, loadcheck, commit |
| M2 | Rooms/world pawns/designations | build 0, loadcheck, commit |
| M3 | Mass/meditation/ideo | build 0, loadcheck, commit |
| M4 | Verify por feature + A/B | build 0, loadcheck, commit |
| M5 | Promoción de features con paridad | loadcheck limpio |
| M6 | FISH_RESOLUTION A/B/C completa y THIRD_PARTY | docs |

## 5. Límites
- Sin threads nuevos; el harness mide en main thread.
- Toggles solo en frontera de tick; nunca a mitad de una mutación.
- Render Waylith y prepatches Fish: C.
- Toda fila B/C con motivo visible en FISH_RESOLUTION.
