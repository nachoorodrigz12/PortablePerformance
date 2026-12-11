# YaOpt — helpers/settings (condensado)

## Patrones clave
- **Stamp `(lista, List._version)`** para reutilizar planes por objeto; cubre toda mutación vanilla. Validar por sonda runtime (`GetUninitializedObject`) antes de activar.
- **Caché por `Def.index` en arrays planos** (StatIntervalTable, TerrainBeauty, BeautyFastPath) en vez de diccionarios.
- **Huella de forma (FNV)** de la BD para reconstruir índices; append incremental manteniendo orden vanilla.
- **Epoch + tabla direct-mapped** (MapDrawItemCache) e invalidación O(1) en release de malla.
- **Bitmaps ulong de fases** para comps/hediffs/world objects; arrays de punteros cuando hay pocos objetos.
- **Gate latchada + `Applied`** (snapshot por pasada de parcheo) en cuerpos calientes.
- **Detección de conflictos por tipo/prioridad** con whitelists por `owner+type+method`; defaults degradados (`SetDefaultOff`) y bans duros desde `CompatibilityDef`.
- **Culling de filas de settings** por viewport y cache de label.
- **Prewarm** de workers/stats/defs en arranque; timing opt-in.
- **Un solo escritor por caché**; lectores en render nunca escriben; facts inmutables + validación rotativa.
- **Hints consultivos** con red de seguridad (RegionQueryFast: un frame de antigüedad, nunca dato inválido).
- **Pool por fase** `TransientPool` con lock 64B y panic ante deadlock.
- **XML gates** idempotentes + `CompatibilityDef` declarativo.

## Ideas nuevas
1. Perfil de objeto unificado (un campo con sub-estados).
2. Registro central de stamps con diagnóstico (quién/por qué reconstruyó).
3. Helper `IStampable` común.
4. Tabla declarativa de ventanas de stat.
5. Gate de fases genérico (`PhaseMask<T>`).
6. Presupuesto de reconstrucción global.
7. Modo “explain” por opción.
8. Auditoría de cobertura de conflictos.
9. Reachability memo por pawn/destino/tick + epoch.
10. Índice espacial reusable grid→lista.
11. Validación rotativa genérica.
12. Pool por fase extendido.
13. XML generado desde tabla de intervalos.
14. Telemetría de coste por opción.
15. Throttle adaptativo por coste medido.
16. Snapshot de opciones por generación.
17. `IsUsable` en cada caché.
18. Hash de contenido opcional de defs.
19. Preflight por grupo de opciones.
20. Validador CI de arquitectura (LINQ/closures/Applied).

## Árbol propuesto
`Core/`, `Configuration/`, `Compatibility/{Conflict,Mods}`, `Caching/{Stamps,Pools,Indexes,Lifecycle}`, `Domains/{Tick,Body,Map,Stats,Render,Pawns,World}`, `Patching/{Patches,Prepatch}`, `Diagnostics/`, `Xml/`. Una caché = Cache + Gate + Patch; stamps/índices centralizados; compatibilidad fuera de dominios; XML mapeado a opción/dominio.
