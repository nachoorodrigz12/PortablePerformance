# Estado final — Portable Performance (cierre L14)

Actualizado: 2026-12-11. Base: commit `f92a70c` (L13) + lote L14 (eliminación
de 2 features, ver §1 y §4). La limpieza L12 solo reorganizó documentación y
rutas de herramientas; no tocó `Source/` ni `About/` (ver §4).

## 1. Features registradas: 48 (37 ON / 11 OFF por defecto)

Contador del registro de optimizaciones avanzadas (47 en el load-check L14;
48 desde la configuración recomendada, que añade la llave maestra
`purepatcher`). Son las 48 claves del catálogo avanzado; aparte corren los
parches núcleo (bootstrap Fish: cell-grids, stats, DefDatabase, reflection,
AccessTools, deep-scanner) y los dos parches `PatchAll`
(`ReservationDedup`, `QuestReserveFilter`).

### ON por defecto (37 desde la configuración recomendada; eran 41 en L14)

36 ON previas (exactas): `alertskip`, `basemarketvalue`, `buildingsindex`,
`contentsskip`, `deliveryearly`, `fishhediffset`, `fishhediffsetlists`,
`fishimmunitymass`, `haulables`, `hauldestcache`, `ideopresence`,
`immunitycache`, `listerqueries`, `mergeindex`, `musiccheck`, `overseer`,
`pawnbook`, `pawnversions`, `predraw`, `refuelcand`, `recipeusers`, `resneg`,
`settlementtick`, `solar`, `statpawncache`, `storagedistrict`,
`storecellsearch`, `tempcache`, `unspawnedmemo`, `wealthmemo`, `windsway`,
`worldpawns`, `worldpawnscontains`, `plantfallcolors`, `possibleimmunity`,
`calculablerecipe`.

De las 5 de L13 que permanecían ON, la configuración recomendada baja a OFF
por defecto 4 peligrosas y deja 1 ON: `listerthings` (reemplazo de cuerpo de
remoción; riesgo de divergencia si vanilla cambia), `fishgetcomp` (memo por
thing: coste de memoria), `genmicro` (ruteo genérico no ejercitado en
runtime) y `meleeanimationidle` (depende de la forma de un mod ajeno) quedan
OFF; `inbounds` sigue ON (su ruta Harmony con la llave PurePatcher apagada).
Las otras 2 activadas en L13 (`noopgates` y `bedforbids`) se eliminaron en
L14 (ver «Borradas en L14»). Ninguna feature asume otra activa por código
(verificado: ningún `GetAdvanced` cruzado sobre estas claves); los perfiles
con toggles guardados conservan su valor — los nuevos defaults aplican a
perfiles nuevos o al resetear ajustes.

### OFF por defecto (11 = 6 aproximadas + 4 peligrosas + llave maestra)

`allowedtoaccept`, `calmflee`, `gatherablebatching`, `itemaccessibility`,
`penfoodcache`, `preceptrolethrottle` (aproximadas, sin cambio), más
`listerthings`, `fishgetcomp`, `genmicro`, `meleeanimationidle` (bajadas por
la configuración recomendada) y `purepatcher` (llave maestra nueva, OFF: con
ella OFF los cuerpos PurePatcher de inbounds/tempcache/statpawncache actúan
compute-only y sus rutas Harmony instalan normal — `HarmonyOwnsCache=true`).
Solo se activan bajo responsabilidad del usuario.

### Borradas en L13 (11: 8 cerradas + 3 instrumentos; 0 SKIP quedan)

Cerradas eliminadas del código: `slotgroup`/`hauldestof` (A*01/A*02, vanilla
ya O(1) vía `groupGrid`), `thingspawned` (BP-14), `gentypes`/`thingfilter`
(BP-18/19), `roomroleowners` (BP-38), `meditationstyledominance` (BP-39) y
`componentcache` (BP-58, solo esa parte de `PoExactCaches`; BP-54/55/56
quedan). Instrumentos eliminados con sus referencias: `perfharness`,
`verifymode` (incluidos los runners de verify en `listerqueries`/`fishgetcomp`
y `EnableVerifyMode`) y `smfbudgetmeter`. Las menciones históricas de estas
claves se conservan en auditoría (`07_auditoria/`) y bitácoras previas, pero
ninguna clave borrada vive en `Source/`.

### Borradas en L14 (2)

- `noopgates`: aplicaba 0 gates (131 candidatos `body-nonret` en el load-check
  L13); ganancia nula más el escaneo de arranque. Eliminada por completo
  (archivo `Features/NoOpTickGatesOptimization.cs` borrado; nunca tuvo entrada
  en `DeploySources`).
- `bedforbids` (BP-23): cacheaba el veredicto de `IdeoligionForbids` validado
  solo por versiones de lista, con riesgo de servir stale tras cambios de
  ideología/rol sin hook exacto en 1.7; beneficio chico, riesgo real.
  Eliminada la porción BP-23 de `Fish/FishListerBuildings.cs`; BP-21
  (`buildingsindex`) y BP-22 (`ideopresence`) quedan intactos en el mismo
  archivo y el método vanilla corre sin cache.

## 2. L8a / L8b: bloqueados, pendientes de verificación

No implementados a propósito; quedan documentados, no forzados. Estas ideas
ya existen en otros mods, pero no se portaron por firma/verificación: sin
firma cerrada verificable en 1.7 ni sesión real que las valide, portarlas
sería inventar arquitectura.

- **L8a** (opt-ins de mundo/throttles: `WorldObjects`, `WorldPawnGC`,
  `Toils_Bed`/`CompRottable`/`Psylink`, `WindManager`, `GeneTracker`,
  `GenClosest`): aproximadas y de alto riesgo; requieren sesión de juego y
  A/B. BP-46 se solapa con BP-29 (`windsway`) y BP-48 cambia el orden de
  elección.
- **L8b** (`TickBudget`, `GasGridFastPath`, `HediffTickPlan`,
  `PawnTimeDilation`): transpilers/FieldRef de alto riesgo con firmas
  PENDIENTE-VERIFY; sin partida real no son validables.

## 3. L7 A/B e instrumentos: cerrados por decisión en L13

Los instrumentos `verifymode` y `perfharness` se eliminaron en L13 (§1), así
que los ítems históricos (a) verify end-to-end y (c) A/B alternado quedan
cerrados por borrado, no por medición. Lo que sí quedó ejercitado en el
load-check L13:

- (b) `noopgates` (eliminada en L14): el desglose por causa quedó ejercitado
  en L13 (`131 candidates, 0 gated, 131 skipped, 0 failed (body-null 0, body-nonret 131, body-threw 0)`);
  con 0 gates aplicados, la feature se eliminó en L14.
- (d) Probes genéricos: `fishgetcomp`/`genmicro` conservan su sonda de ruteo
  en Install como red de seguridad (auto-off/desinstalación con motivo).
- (e) `listerthings`: la divergencia de orden desapareció en L13 al pasar a
  primera ocurrencia (`IndexOf` + swap-with-last), la semántica vanilla.

Pendiente solo del usuario: sesión de colonia larga observando telemetría
(hit/miss por slot en Diagnostics) si quiere evidencia de ganancia; ya no hay
harness A/B ni modo verify en el mod.

## 4. Build / DLL / load-check finales

- Build Release: **0 advertencias, 0 errores** (verificado en L11 F1-F5, SDK portable; último build final de F5 idéntico al de F4).
- DLL: **446.464 B**, git `hash-object` `cd9336ce70d1fc6afcac3799b3e78374e1c686ee`
  (último código en F4 `b48bf35`; el build final de F5 reproduce el mismo
  hash). Difiere de los 450.048 B de L10 por los fixes F1-F4 de L11.
- Deploy: **exit 0** en F5 (paquete regenerado con el DLL L11, notice vigente
  de `05_legal/`, `LICENSE.MPL-2.0` y árbol de fuentes con las cabeceras
  MPL completas de los derivados de Kingfisher; sin `planes/`, sin
  `.git/obj/bin/PDB/deps.json`).
- Load-check final L11: **OK** (`../06_reportes/logs/loadcheck_L11.txt`, PID
  15108, 2026-12-11): `advanced features registered: 60`, sin
  `install failed` ni Exception del mod, sin WARN A*01/A*02 (cerrados en F1).
  WARN preexistentes y conocidos fuera de alcance: ReservationDedup
  shortcut off (`SameCallInputs: False`) y BP-26 parcial (GearMass por
  firma). Evidencias por lote: `loadcheck_L11_F4.txt` y
  `loadcheck_L11_F2_dueno_ajeno.txt` (dueño ajeno simulado sobre stats).
- Limpieza L12 (2026-12-11, re-auditoría LISTO CON PENDIENTES, sin P0/P1):
  solo documentación y rutas de herramientas; `Source/` intacto (DLL
  idéntico: 446.464 B, `hash-object cd9336ce70d1fc6afcac3799b3e78374e1c686ee`).
  Arreglos N1–N5: `CLIHelp` escribe en
  `documentacion/06_reportes/opencode_run_help.txt`; skills repatheadas a
  `documentacion/06_reportes/{bitacora,APRENDIZAJES}.md`; conteos del deploy
  en `ARBOL.md` corregidos a **23 Fish / 17 Features** (40, contra
  `SOURCES.md` desplegado y `DeploySources`); texto generado de `SOURCES.md`
  veraz (los 17 Features indexados sí viajan); título de este estado a L11.
  Inventario `.md`: fuera de `documentacion/` solo quedan las 5 skills de
  `.opencode/skills/*/SKILL.md` (las lee OpenCode); sin `.md` en raíz,
  `tools/` ni `Source/`; nada que borrar ni mover; `planes/`, `PLAN.md`,
  `REPORTE.md` y `THIRD_PARTY_NOTICES.md` raíz no existen.
  Builds Release **0/0** (mod, PPTool y CLIHelp); deploy exit 0;
  load-check L12 **OK** (`../06_reportes/logs/loadcheck_L12.txt`, PID 16568,
  2026-12-11): `advanced features registered: 60`, sin `install failed` ni
  Exception del mod, sin WARN nuevo (solo los conocidos ReservationDedup y
  BP-26).
- L13 (2026-12-11, sobre `7e86ced`): poda de 11 claves (8 cerradas + 3
  instrumentos) y activación de 7 pendientes (§1); 8 `.cs` borrados (63 en
  total), entradas `DeploySources` retiradas (deploy: 34 fuentes indexadas),
  textos de verify/harness retirados de descripciones ajenas. Builds Release
  **0/0** (mod y PPTool); DLL **395.776 B**; deploy exit 0; load-check L13
  **OK** (`../06_reportes/logs/loadcheck_L13.txt`, PID 4508, 2026-12-11):
  `advanced features registered: 49`, sin `install failed` ni Exception del
  mod, sin WARN nuevo (solo los conocidos ReservationDedup y BP-26 GearMass).
- L14 (2026-12-11, sobre `f92a70c`): eliminación de 2 features (§1:
  `noopgates` con 0 gates; `bedforbids`/BP-23 con riesgo stale sin hook
  exacto) y poda de la porción BP-23 en `FishListerBuildings.cs` conservando
  BP-21/BP-22; 62 `.cs` en `Source/PortablePerformance/` (63 − 1). Builds
  Release **0/0** (mod y PPTool); DLL **384.512 B**; deploy exit 0;
  load-check L14 **OK** (`../06_reportes/logs/loadcheck_L14.txt`, PID 12908,
  2026-12-11): `advanced features registered: 47`, sin `install failed` ni
  Exception del mod, sin WARN nuevo (solo los conocidos ReservationDedup y
  BP-26 GearMass); la línea `noopgates:` ya no aparece.

## 5. Veredicto honesto sobre Fish

De las 110 filas del mapa (`02_fish/FISH_MAP.md` + `FISH_RESOLUTION.md`):

- **21 filas A** implementadas e instaladas (sin harness de paridad en
  partida — el instrumento se eliminó en L13 —; incluye las A* de L3 que
  resolvieron exactas; las A* sin firma 1.7 o ya O(1) en vanilla eran las
  closures eliminadas en L13, §1).
- **57 filas B** decididas OFF: throttles/aproximadas o cachés pendientes de
  consumidor exacto, invalidación exacta o medición; en su mayoría el código
  Fish aún no existe como parche (destino `—`), a propósito.
- **32 filas C** fuera por motor/infra o alcance: prepatch Fishery, Cecil
  (no lee Waylith), threads/render sin mapear, 1.4-only, y UI/debug/settings/
  glue de mods concretos.

No es «Fish portado entero»: es el subconjunto exacto y verificable contra
los DLL 1.7.5028 rev893, con todo lo demás decidido y documentado fila a fila.
L12 no alteró este veredicto (limpieza documental sin tocar Fish); L13 solo
poda closures/instrumentos y activa pendientes ya implementadas (§1, §4);
L14 solo elimina `noopgates` y `bedforbids` (§1).

## 6b. Migración PurePatcher selectiva (M1 `inbounds`, código+build)

Base `52ebd8b` (L15) + docs del plan (`73f8153`). Alcance ejecutado el
2026-12-11: `Core/PurePatcherGate.cs` (detector D4 por hashes + flags
volátiles `Enabled`/`HarmonyOwnsCache`/`ForeignBlocked`), core único
`InBoundsCore` en `Fish/FishMicroPatches.cs` con prefijo Harmony y cuerpo
`[ReplaceMethod]` como wrappers, referencia `PurePatcher.Annotations`
`Private=false`, `loadAfter Vortex.PurePatcher` sin `modDependencies`.
Build Release **0/0**, DLL del repo 393.728 B. Sonda del core ejecutada
fuera del juego contra el DLL compilado: `(0,0)` true, `(-1,0)` false,
`(size.x,0)` false, `(0,size.z)` false, `map==null` → NRE (5/5).
**Pendiente (sin GO):** RimWorld estaba abierto durante toda la tanda
(PID 19384 desde las 15:01, assembly de Sesión B parcheado
`947BDD1B…`), así que no se restauró vanilla, no se borró
`Mods\ScratchPureReplace`, no hubo deploy (HARD FAIL con juego abierto)
ni loadchecks en 2 configuraciones; el contador 47 y el fingerprint
aplicado quedan por verificar con el juego cerrado. Harmony queda
intacto como fallback en todos los caminos.

**M2a `tempcache` (código+build, 2026-12-11, sin lanzar el juego):** spike
offline en Temp verde (4 `[AddField]` primitivos en `Pawn` + `[ReplaceMethod]`
registrados por metadata; `StatDefOf.ComfyTemperatureMin/Max` confirmados por
compilación). Cuerpo `[ReplaceMethod]` de
`GenTemperature.ComfortableTemperatureRange(Pawn)` con 4 campos en `Pawn`
(selloVersion/selloTick codificados +1, min, max; vacío=0, sin
`[DefaultValue]`), guards únicos compartidos con la ruta Harmony (CWT
intacta), miss vía `GetStatValue(p, ComfyTemperatureMin/Max, true, 1)` en
orden IL, gate `PurePatcherGate.TempCacheGate` (compute-only si
`HarmonyOwnsCache`/bloqueado/OFF). Build Release **0/0**, DLL 396.800 B.
Pendiente del usuario (juego abierto, sin deploy): menú estable con fork,
hits>0 en telemetría, save/load en ambas direcciones y A/B. Conteos sin
cambio: **47 claves**.

**M2b `statpawncache` (código+build, 2026-12-11, sin lanzar el juego):**
spike offline verde (holder por referencia en `Pawn` + `[ReplaceMethod]`
registrados por metadata, mismo scratch que M2a). Cuerpo `[ReplaceMethod]`
de `StatExtension.GetStatValue(Thing,StatDef,bool,int)` con holder en
`Pawn` (`StatPawnHolder`: diccionario por `StatKey` actual, sellos
codificados +1), guards en orden actual y whitelist de 7 intacta; miss
solo vía `stat.Worker.GetValue(...)`; purger CWT solo en ruta Harmony;
con `HarmonyOwnsCache` el cuerpo ni lee ni escribe el holder. Gate
`PurePatcherGate.StatPawnGate`. Inspección de metadata del DLL real:
5 `[AddField]` + 3 `[ReplaceMethod]` (inbounds incluido) con targets
exactos. Build Release **0/0**, DLL 399.360 B. Pendiente del usuario:
menú estable con fork, hits>0, mismatch vía invalidación
apparel/genes/hediff (`PawnVersions`), save/load en ambas direcciones y
A/B. Conteos sin cambio: **47 claves** (al cierre de M2b).

**Configuración recomendada por defecto (2026-12-11, código+build, sin
juego):** llave maestra `purepatcher` nueva (OFF por defecto; con OFF,
compute-only + Harmony en las 3 migradas) y 4 bajadas a OFF por defecto
(`listerthings`, `fishgetcomp`, `genmicro`, `meleeanimationidle`). La UI de
avanzadas se agrupa en «Recomendado (encendido por defecto)» /
«Avanzado (apagado por defecto)». Conteo final contra el código (grep de
`Key =` / `DefaultOn = false`): **48 claves, 37 ON / 11 OFF**. Build Release
0/0; sin deploy (RimWorld abierto durante la tanda) ni loadcheck. Los
toggles guardados por el usuario en su perfil conservan su valor: los
nuevos defaults aplican a perfiles nuevos o al resetear ajustes. Existe el
botón «Restablecer configuración recomendada» en la ventana principal de
ajustes (y en la avanzada) que limpia los toggles guardados, restaura los
defaults legacy y reaplica en vivo (`ResetToRecommended` en `Core/Mod.cs`).

**Fix de congelamiento al togglear (2026-12-11, código+build, sin juego):**
los toggles ya no refrescan por clic — snapshot al abrir y aplicación única
diferida al cerrar (`Window.PostClose` / `Mod.WriteSettings` →
`LongEventHandler.ExecuteWhenFinished`; `ExecuteWhileLoading` no existe en
1.7, verificado por metadata). `RefreshPatches` compara el snapshot legacy:
sin cambios legacy salta `FishPatchBootstrap` completo,
`FishPatchBootstrap.InvalidateCaches` y `Compat.InvalidateAll` (desinstala
solo claims no-bootstrap y reinstala el catálogo) y loguea siempre la
duración por fase (unpatch/bootstrap/installAll). Pendiente de confirmación
con el log del usuario toggling en su partida.

## 6. Cierre documental (L10)

Toda la documentación vive ahora en `documentacion/` (ver `../00_INDICE.md`).
Se movieron plan maestro, estado, verify_L7, arquitectura, reportes, logs y
censo; las copias duplicadas idénticas se eliminaron de `planes/` y los
documentos de trabajo ya volcados se borraron. `THIRD_PARTY_NOTICES.md` raíz
divergía de la copia en `05_legal/` (la raíz era la versión vigente: incluía
PawnVersions/tempcache/statpawncache/predraw/windsway ya adaptados); se
conservó la de la raíz en `05_legal/` y se copió además `LICENSE.MPL-2.0`
del paquete desplegado. Los assets `preview.gif`/`preview.mp4` del usuario
no se tocaron.
