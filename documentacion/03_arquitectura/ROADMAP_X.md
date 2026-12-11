# ROADMAP X — expansión ultra completa (2026-12-10)

Objetivo: integrar ideas exactas y de alto impacto de los 11 mods de `D:\Juegos\Steam\stream\Performance X mod` en Portable Performance 1.7, sin tests hasta que el usuario lo autorice. Solo build/compilación como verificación.

## Reglas
- 1.7 nativo = solo lectura (reimplementar). Máx. 1.6 = copiar/adaptar con licencia.
- Sin threads nuevos, sin render nativo, sin save writes.
- Cada feature: toggle, guard de dueño, fallback vanilla, diagnóstico, invalidación exacta.
- Nada aproximado entra como ON. Lo experimental queda OFF y documentado.

## Fases
| Fase | Fuente | Contenido | Estado |
|---|---|---|---|
| X0 | X mods | Censo/fichas de FreePerformance, Kingfisher, RimTurbo, RuntimeGC | EN CURSO |
| X1 | FreePerformance (MIT 1.6) | Reservas, quests, solar roof, temperature range, wealth/unspawned memo, haulables/merge, contents skip, music, overseer, settlement, alert/delivery | PENDIENTE |
| X2 | Kingfisher (MPL/MIT 1.6) | ListerBuildings/ListerThings, ImmunityHandler, AttackTargetFinder, RefuelWorkCandidates, thoughts | PENDIENTE |
| X3 | RimTurbo (MIT 1.7, solo lectura) | Caches O(1) de reservas/lookups, stat cache con versiones, índices espaciales, delta path grid | PENDIENTE |
| X4 | RuntimeGC (legacy) | Limpieza manual de memoria/world pawns; nunca automática por tick | PENDIENTE |
| X5 | Propio | Cost ledger, gates de comps, perfilado opt-in, docs y settings | PENDIENTE |

## Criterio de aceptación por feature
- Target y firma verificados contra 1.7 (build o metadatos).
- Guard de reentrada y dueño externo.
- Invalidación documentada y probada por inspección.
- Toggle + entrada en PATCH_REGISTRY + FISH_MAP/X_MAP.
- Build Release 0 errores.
