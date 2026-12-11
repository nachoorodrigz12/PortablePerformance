# HUECOS — oportunidades que los 7 repos no cubren

Ranking por `(impacto × escalado con modlist) / esfuerzo`. Sin harness propio no se declara ganancia numérica: cada ítem está implementado, bloqueado con motivo o marcado como fase posterior.

| # | Hueco | Impacto | Esfuerzo | Riesgo | Estado |
|---|---|---|---|---|---|
| 1 | Costo de ticks de comps de mods ajenos (puertas genéricas `ThingCompTickGate` / `HediffCompTickGate`) | Alto en colonias grandes con muchos comps | Medio | Alto | **BLOQUEADO** para esta corrida |
| 2 | Stutter de percentil 99 en búsqueda de trabajo/quests | Alto en picos, bajo en promedio | Alto | Alto | Parcial: quest filter y cell grids; resto BLOQUEADO |
| 3 | Superficie de render Waylith (draw items, meshes, culling) | Muy alto en FPS | Muy alto | Muy alto | **BLOQUEADO**; requiere mapa de call sites y medición |
| 4 | Optimizaciones 1.6 de PerformanceOptimizer nunca portadas | Medio | Medio | Medio | Parcial: solo se portó lo exacto; resto BLOQUEADO |
| 5 | Libro de costos con auto-apagado por parche | Medio (seguridad) | Alto | Medio | **BLOQUEADO**: sin harness no se puede atribuir mejora |
| 6 | Dilation de pawns quietos | Muy alto | Muy alto | Muy alto | **FASE POSTERIOR** (excluida) |
| 7 | Perfilado de save/load y GC | Bajo-medio | Medio | Bajo | **FASE POSTERIOR** |
| 8 | DefDatabase para subtipos Def de mods | Medio en modlists grandes | Bajo | Bajo | **CUBIERTO**: 256+256 métodos con prefix genérico |
| 9 | Cell grids exactas en 1.7 (item counts + storage blockers) | Medio-alto en hauling | Medio | Bajo | **CUBIERTO** (nuevo re-enganche) |

## Detalle de los bloqueos

### 1. Puertas genéricas de comps
La idea: enumerar tipos cargados que heredan `ThingComp`/`HediffComp`, detectar overrides de `CompTick` cuyo cuerpo sea exactamente `ret`, y saltarlos con un prefix. Problemas:
- `CompTick` es virtual: parchear la base no afecta overrides; habría que parchear cada tipo derivado, incluidos tipos de mods cargados después.
- Harmony sobre miles de métodos añade overhead de prefix; sin medición el balance puede ser negativo.
- Un cuerpo “vacío” puede tener efectos por atributos, transpilers de otros mods o IL generado.
- Requiere un registro de tipos al inicio y negociación de dueño por tipo.
Queda como fase posterior con medición A/B. No entra nada aproximado.

### 2. p99 de búsqueda de trabajo
La evidencia 1.6 dice ~2% promedio pero 12-18 ms en el 1% más lento. Los rewrites de `GenClosest`, `JobGiver_Work`, `WorkGiver_Haul/DoBill/Merge` cambian orden de candidatos o dependen de delegates generados/Cecil. Se apagan. Lo exacto que sí entra: índice de quests y cell grids.

### 3. Render Waylith
No existe mapa sistemático de `DrawItemFactory.TryMake`, `FinalDrawItem.Rent` ni `MeshDrawSubmission` en este entorno. SimplyMoreFPS es DXGI/C++ y no aplica a Vulkan. Sin medición ni call-site map, cualquier hook es una apuesta. Bloqueado.

### 4. Optimizer 1.6
Solo se acepta lo que tiene target y semántica verificables en 1.7. Caches de stats/UI/tick con refresh por intervalo quedan fuera por aproximados.

### 5. Libro de costos
Se puede contar invocaciones, pero no atribuir milisegundos a un parche sin harness. Un auto-apagado por conteo sería arbitrario. Se documenta como límite real.

### 6. Dilation
Salto de ticks de pawns quietos: demasiado delicado sin red de medición y sin garantía de identidad. Excluido por regla 9.

## Huecos cubiertos por esta corrida
- **DefDatabase de subtipos de mods**: `GetNamed` y `GetByShortHash` instalados para 256+256 tipos con prefix genérico en clase no genérica, leyendo diccionarios vivos.
- **Cell grids 1.7**: `GetItemCount` y `NoStorageBlockersIn` con inicialización lazy desde `ThingGrid` e invalidación en registro/remoción, re-enganchados sin Fishery.
- **Dueño y fallback**: registry + guardas de compatibilidad por target, con diagnóstico por optimización.
