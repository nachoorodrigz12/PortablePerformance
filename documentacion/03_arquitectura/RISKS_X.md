# Riesgos de la expansión X

## FreePerformance ports
- **Solar**: depende de `RoofGrid.SetRoof/RemoveRoofUnsafe`; si 1.7 cambió la firma, Install deja Off. Cache por comp/mapa/posición/rotación/versión.
- **Wealth**: `ForceRecount`/`CalculatedBaseMarketValue` deben existir; memo solo dentro del recount. Parches ajenos → Off.
- **Music**: el nombre del parámetro `p` debe coincidir con 1.7; si no, Harmony no inyecta. `InstrumentDef` getter.
- **Overseer**: muchos campos privados (`effect`, `debugDisableNeedsOverseerEffect`, `_version`); cualquier rename → Off.
- **Settlement**: `tickDelta`/`comps` privados; skip solo para `Settlement` no-intervalo sin stock/comps no vacíos.
- **Unspawned**: `allPawnsUnspawnedResult` compartido; memo solo dentro de un update UI.
- **Delivery**: `HasJobOnThing` de Frames/Blueprints; `CanGetResources_NewTemp`/`FirstBlockingThing`; sin guard en `CanConstruct` (razón MIT).
- **Alert**: registro de pawns por WeakReference; 5 alertas y campos privados; si algo no calza → Off.
- **PawnBook**: transpiler de `Pawn.Tick` (5), `TickInterval` (2), `PostTickVisuals` (1); si 1.7 cambió el IL, `TranspilerUtil` deja vanilla.
- **Contents**: transpiler de `Thing.DoTick` (1 `ContentsSuspended`); hash 250/2000.
- **Haulables**: dos transpilers; lista filtrada de destinos; contadores de celdas.
- **Merge**: índice por def; transpiler de `HeldThings`; orden exacto.

## Kingfisher
- **ListerThings.Remove**: reemplazo de cuerpo; `LastIndexOf`; si el cuerpo 1.7 difiere, no parchear.
- **Immunity**: lista reutilizada; `hediffs._version`; no devolver copia.
- **Refuel**: lista por mapa, rebuild 250 ticks + 6 hooks; si falta un hook → Off.
- **BuildingsIndex**: índice por def; Add/Remove compartidos con deep scanner; no reclamar el método por registry; devolver copia.

## RimTurbo
- **Reservas negativas**: solo responde `false/null` si la lista privada está vacía; si >0, vanilla. Sin cache.
- Reachability/comp schedule/lookups: pendientes; requieren validación runtime.

## Reglas
- Sin tests hasta autorización. Cualquier target no resuelto = status Off, nunca force-fix.
- Los OFF por defecto no se activan sin verificación.
