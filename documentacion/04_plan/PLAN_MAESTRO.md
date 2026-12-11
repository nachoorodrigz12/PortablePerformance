# Plan Maestro — Portable Performance 1.7

Proyecto: `D:\Juegos\Steam\stream\rimworld\PortablePerformance` · RimWorld 1.7.5028 rev893 · Waylith · .NET 10 · Harmony mod 3.0.4.0 (librería `0Harmony` 3.0.0-rc.7; `loadcheck.txt:18`, `REQUISITOS.md:9`) · build Release 0/0 · deploy OK · load-check limpio (`../06_reportes/logs/loadcheck.txt:8`).
Autor: arquitecto (rol `planes/ENCARGO_ARQUITECTO.md`). Fecha: 2026-12-10. Entradas leídas completas: `ENCARGO_ARQUITECTO.md`, `docs_raw/{fish_auditoria_completa,simplymorefps,yaopt_helpers,yaopt_patches,rimturbo_kingfisher,performance_optimizer,missilegirl_ape_runtimegc,freeperformance_modular}.md`, `WEB_RESEARCH.md`, `FISH_RESOLUTION.md`, `FISH_MAP.md`, `censo_x.csv` (muestreo), `ARCH_MASIVA.md`, `FEATURES.md`, `PATCH_REGISTRY.md`, `PROPIEDAD.md`, `REQUISITOS.md`, `ARBOL.md`, `estado_proyecto.md`, `HUECOS.md`, `RISKS_X.md`, `X_MAP.md`, `ROADMAP_X.md`, `logs/loadcheck.txt`, código `Source/PortablePerformance/**` (29 fuentes; `Ports.cs` por secciones 1-460, 457-576, 1030-1669), `THIRD_PARTY_NOTICES.md`, `documentacion/00_INDICE.md`.
Este documento no implementa código; firma/pseudocódigo solo donde aclara diseño. Todo target nuevo exige verificación ILSpy contra los DLL 1.7.5028 reales; si no hay evidencia, se marca **PENDIENTE-VERIFY**.

---

## Resumen ejecutivo

Fish está porteado al 21 A de su infraestructura base (cachés, cell grids, DefDatabase 256+256, stats, reflection, deep scanner; `FISH_RESOLUTION.md:119`), pero **~75-80 % de sus optimizaciones activas de valor no existe** en el mod (`fish_auditoria_completa.md:39-40`). El plan define "Fish completo 1.7" como paridad funcional de las 21 filas A verificadas + 17 promociones B→A* (hauling, hediffs, listers, comps, evicción) + cada B decidido con medición + cada C cerrado por motor ≈ 60-65 % del valor real (`fish_auditoria_completa.md:76`). Incorpora las 6 optimizaciones exactas ausentes de FreePerformance (tempcache, windsway, predraw + PawnVersions prerrequisito; dilation y hediffplan como opt-in tardíos), lo seguro de PerformanceOptimizer, el meter FPS/TPS y la auto-pausa trasladables de SimplyMoreFPS como opt-in (BP-60; el renderer nativo queda fuera), y patrones (no código) de YaOpt/RimTurbo/APE/MissileGirl. Reordena las 29 fuentes planas en 6 módulos sin cambiar lógica, añade la infraestructura que falta (bus de eventos lite, evicción de cachés — hoy fuga progresiva, stamps `(lista,_version)` centralizados, modo verify, harness A/B, telemetría), corrige 3 contradicciones de defaults/noticias, y consolida la documentación en `documentacion/`. Todo en 16 lotes ≤1 día (11 familias L0-L10), cada uno con build 0/0 + deploy + load-check + commit y rollback por revert.

---

## Decisiones de arquitectura

| ID | Decisión | Motivo | Alternativas descartadas |
|---|---|---|---|
| D-01 | "Fish completo 1.7" = paridad funcional A+A* + B decididos; el literal es imposible | Prepatching/* (Cecil, ~1.100 líneas), reescritura global LINQ, FishStash, ParallelNoAlloc, DynamicDrawManager (Unity.Jobs), threading de gas, DDS quedan C por motor (`fish_auditoria_completa.md:48`, `FISH_RESOLUTION.md:82-87`, skill waylith) | Portar Cecil/Prepatcher: roto en 1.7 (`WEB_RESEARCH.md:30`) |
| D-02 | Defaults: exacta→ON, aproximada→OFF con motivo, conflicto con otro mod→auto-off visible | Reconcilia el defecto "toggles ON" del usuario con la regla "exacto o OFF" (`ENCARGO_ARQUITECTO.md:30`); `PROPIEDAD.md:45-50` ya define la política de colisión | Todo ON a ciegas (riesgo de semántica); todo OFF (rompe el pedido del usuario) |
| D-03 | `listerthings` y `noopgates` pasan a default OFF hasta promoción con evidencia | Contradicción código/docs: `ListerThingsOptimization.cs:29-30` dice "OFF hasta validación runtime" con `DefaultOn=true`; `PATCH_REGISTRY.md:44` ya decía OFF; `noopgates`: 0 gated/131 skipped = ganancia no probada (`loadcheck.txt:75`) y su prefix `false` puede saltar prefijos ajenos sobre overrides vacíos (`freeperformance_modular.md:21`) | Dejar ON (documentación miente); eliminar código (pierde la vía de promoción) |
| D-04 | `PawnVersions` (FP, MIT) se porta ANTES de StatCache por-pawn y TemperatureRangeCache | FP lo declara prerrequisito de ambas (`freeperformance_modular.md:9`); hoy el aviso legal lo atribuye sin que exista (`THIRD_PARTY_NOTICES.md:14`, grep 0) | StatCache sin versionado (mismos bugs de PO: caches sin invalidación) |
| D-05 | Un dueño por método (`PatchRegistry.TryClaim`, `Registry.cs:11-30`) + un archivo por feature: caché+gate+parche juntos | Ya es la convención real del repo (`PATCH_REGISTRY.md:3`, `yaopt_helpers.md:41` "una caché = Cache + Gate + Patch"); evita dos índices del mismo dato (`yaopt_patches.md:22`) | Catálogo monolítico (Ports.cs 2.459 líneas ya es señal de deuda) |
| D-06 | `Ports.cs` se divide por subsistema; el deploy pasa a llevar TODAS las fuentes MPL en `1.7/Assemblies/Source/` | MPL-2.0 exige fuente de los derivados; hoy solo viaja `Ports.cs` (`ARBOL.md:13-14`); la división permite cabecera de licencia correcta por bloque (tabla de orígenes en `fish_auditoria_completa.md:24-35`) | Mantener Ports.cs único (mezcla MPL/MIT en un archivo, imposible de atribuir por bloque) |
| D-07 | Infraestructura antes que features nuevas con clave `Thing`: bus `ThingEventsLite` + evicción de cachés en L2 | El port nunca purga entradas de things muertos → fuga progresiva (`fish_auditoria_completa.md:54`, gema 4); Fish alimenta sus cachés con `ThingEvents.Destroyed` (ídem `:59`) | Añadir más cachés con fugas encima de la fuga existente |
| D-08 | Modo verify (FP `OptMode`) como único camino de promoción OFF→ON; nunca auto-promoción silenciosa | `ARCH_MASIVA.md:32-36` exige "promover solo con differences==0 y ms/tick no peor"; FP cuenta Hits/Misses/Checks/Mismatches (`freeperformance_modular.md:7`) | Promoción por confianza (lo que hizo PO con sus 21 cachés por timer: `performance_optimizer.md:16-20`) |
| D-09 | Transpilers solo contra Assembly-CSharp/RimWorld con patrón único + fallback (SafeTranspile, `TranspilerUtil`); prohibidos contra IL de Waylith | Restricción dura del encargo (`ENCARGO_ARQUITECTO.md:29`) y del skill; `WEB_RESEARCH.md:16-17` exige patrón verificado; el repo ya opera así (`RISKS_X.md:12-14`) | CodeMatcher posicional (frágil entre versiones); MethodBodyUpdater/WaylithClr (runtime-only, sin contrato) |
| D-10 | `About.xml` declara `<incompatible>` con Performance-Fish y RimThreaded; conflicto con 1.7-native mods = auto-off por guard, no bloqueo | Cargar Fish+PP duplica AccessTools/DefDatabase/stats/reflection/cell grids (`PROPIEDAD.md:6-20`); RimThreaded ya era incompatible para Fish (`fish_auditoria_completa.md:6`); con YaOpt/Modular/RimTurbo conviven por auto-off | Force-claim sobre mods ajenos (prohibido por `PROPIEDAD.md:49`) |
| D-11 | YaOpt/RimTurbo/APE/MissileGirl/Modular-1.7 = concepto, nunca código copiado | Regla de proyecto "1.7 nativo = solo lectura" (`X_MAP.md:3`, `ROADMAP_X.md:6`); APE GPL y MissileGirl EPL además lo impiden (skill licencias); RuntimeGC sin licencia = descartado (`THIRD_PARTY_NOTICES.md:26-29`) | Copiar código MIT 1.7 (permitido por licencia pero prohibido por regla de proyecto) |
| D-12 | `perfharness` y verify mode permanecen OFF; son instrumentos, no carga | x2 de coste en verify (`ARCH_MASIVA.md:33`); harness mide en main thread sin threads (`ARCH_MASIVA.md:49`) | Harness siempre ON (falsificaría las mediciones) |
| D-13 | Sin GameComponent nuevo; todo estado es transitorio y se purga en `RefreshPatches` | Evita escritura en save y la necesidad del SaveCompat de FP (`freeperformance_modular.md:8`, riesgo `:27`); `Mod.cs:119-162` ya resetea todo | GameComponent serializado (rompería "nada en savefiles", `fish_auditoria_completa.md:7`) |
| D-14 | Purga de cachés por evento (Destroy/DeSpawn) + purga perezosa en frontera de reconstrucción; sin cadencia global nueva ni `GC.Collect` | Evita un parche nuevo a `TickManager` y el `GC.Collect` prohibido; Fish usaba rate 1000 ticks (`fish_auditoria_completa.md:14`) pero exigiría un hook de tick global | Timer global (nuevo punto de fallo); GC.Collect (prohibido) |
| D-15 | Tabla viva única de paridad Fish = `FISH_RESOLUTION.md` (110 filas); `FISH_MAP.md` resumen se corrige a 110 | `FISH_MAP.md:140` dice 100 pero `FISH_RESOLUTION.md:119` cuenta 110 (21 A / 57 B / 32 C); FISH_RESOLUTION tiene una fila por fila de datos y clase explícita | Dos tablas divergentes (estado actual del repo) |

---

## 1. Veredicto Fish

### 1.1 Qué significa "completo" en 1.7 (criterio honesto)

**Fish completo 1.7** = cumplir los cinco puntos:
1. **21/21 filas A** en estado VERIFIED (instalada + verify mismatches==0) o SKIP-DOCUMENTADO (la firma/shape 1.7 falló y el diagnóstico lo registra).
2. **17/17 promociones A\*** (ver 1.3) decididas igual: ON verificado o SKIP/DOCUMENTADO.
3. **Cada fila B** decidida: portada como opt-in ON solo con medición A/B favorable y paridad 0, o OFF con motivo escrito.
4. **Cada fila C** cerrada con evidencia de motor (Prepatcher/Cecil/threads/render/gas/DDS).
5. Harness de cierre: build 0/0, load-check limpio, memoria estable 30 min, save round-trip idéntico con PP ON y OFF.

Equivale a **~60-65 % del valor funcional de Fish** (`fish_auditoria_completa.md:76`); el 100 % literal es inalcanzable sin Prepatcher/Cecil/hilos/render nativo, que están prohibidos por motor y por encargo (`ENCARGO_ARQUITECTO.md:28-29`).

### 1.2 Tabla A definitiva (21 filas, ya instaladas → a VERIFIED en L2/L7)

Todas están ON por defecto y "A-PENDIENTE-VERIFY" (`FISH_RESOLUTION.md:7-18,35-39,49-52,80`); el load-check demuestra instalación real (cell grids `loadcheck.txt:23-36`, AccessTools `:37`, deep scanner `:44`, stats `:51`, reflection `:58`, DefDatabase 256+256 `:65`). El lote L7 les da harness; L2 añade la evicción que les falta (gema 4). Sin cambios de clase.

### 1.3 Promociones B→A\* (17 filas; mecanismo exacto, hooks verificados en 1.7 por proyectar)

La auditoría de código reclasifica como exactas-vía-hooks piezas que `FISH_RESOLUTION.md` dejó en B solo porque "el código aún no existe" (`fish_auditoria_completa.md:45` vs `FISH_RESOLUTION.md:63-74`). El plan las trata como **A\***: portables con prefijo/postfijo/reimplementación con guardas, cada una con firma ILSpy 1.7 antes de escribir.

| # | Pieza Fish | Target 1.7 (verificar ILSpy) | Mecanismo exacto | Lote |
|---|---|---|---|---|
| A*01 | `StoreUtility.GetSlotGroup` | `RimWorld.StoreUtility.GetSlotGroup(Building)` | prefix con CWT por Building | L3a |
| A*02 | `StoreUtility.CurrentHaulDestinationOf` | `CurrentHaulDestinationOf(ISlotGroupParent)` | prefix con índice por mapa | L3a |
| A*03 | `GenGrid.InBounds` | `Verse.GenGrid.InBounds(IntVec3, Map)` | reimplementación con `Size` cacheado | L3a |
| A*04 | `GenList.ListFullCopy` + `GenCollection.FirstOrDefault` | genéricos Verse | reemplazo de cuerpo con shape-check | L3a |
| A*05 | `Thing.Spawned/MapHeld` | getters `Verse.Thing` | CWT-lite; sin campo inyectado (Fish usaba PrepatcherFields → C) | L3a |
| A*06 | `ThingDef.BaseMarketValue` | `Verse.BuildableDef`/`ThingDef` | memo CWT por def; invalidación por SetStatBaseValue ya enganchada (`Ports.cs` StatCache) | L3b |
| A*07 | `RecipeDef.AllRecipeUsers` | `RimWorld.RecipeDef.AllRecipeUsers` | índice + guard YaOpt (`PROPIEDAD.md:29`) | L3b |
| A*08 | `WorldPawns.AllPawnsAlive/AliveOrDead` | `Verse.WorldPawns` | snapshot versionado por lista `_version` | L3b |
| A*09 | `ThingFilter.AllowedThingDefs` | `Verse.ThingFilter` | snapshot + version de filtros | L3b |
| A*10 | `GenTypes.AllTypes` lock | `Verse.GenTypes` | reuso con guard de FishAccessToolsCache | L3b |
| A*11 | `ListerThings.Contains/GetThingsOfType` | `Verse.ListerThings` | CWT por ListerThings; sin exponer listas mutables (motivo del B original, `FISH_RESOLUTION.md:32`) | L3c |
| A*12 | `ListerBuildings` completo | `OfClass/OfGroup/OfType/...ResearchBench` | índice por def/grupo; **unifica** con `BuildingsIndexOptimization` existente | L3c |
| A*13 | `IdeoBuildingPresenceDemand.BuildingPresent` | `RimWorld.IdeoBuildingPresenceDemand` | índice por ideo+def | L3c |
| A*14 | `CompAssignableToPawn_Bed.IdeoligionForbids` | `RimWorld.CompAssignableToPawn_Bed` | sin throttle (Fish lo dejaba exacto) | L3c |
| A*15 | `HasComp(Type)` + `GetCompProperties` | `Verse.ThingWithComps.HasComp(Type)` | memo por Thing; `GetComp<T>` genérico queda C (frágil, `fish_auditoria_completa.md:51,79`) | L3d |
| A*16 | `HediffSet.GetFirstHediffOfDef/HasHediff/GetNotMissingParts` | `Verse.HediffSet` | índice O(1) por `hediffs._version` (RimTurbo/Kingfisher idea) | L3d |
| A*17 | `ImmunityRecordExists/TryAddImmunityRecord` + `MassUtility` exacta | `Verse.ImmunityHandler`, `Verse.MassUtility` | memo versionada; sin ventana stale (por eso el B de `FISH_RESOLUTION.md:100` queda cubierto por camino exacto) | L3d |

A*04, A*05 y A*15 (BP-13/14/24) son exactos pero su guard puede costar más que la ruta vanilla o inflar memoria: default OFF hasta promoción en L7 con `mismatches==0 && ms/tick no peor` (§2.1-5, §4.7).

`ThingOwnerUtility.GetAllThingsRecursively<T>` (auditoría `:45`) queda **B con PENDIENTE-VERIFY**: genérico cerrado en Harmony 3 (pregunta abierta `:79`); si el experimento de L7 lo valida, se promueve.

### 1.4 B restantes (~40 filas) y C (32)

- **B activables solo como opt-in medido** (L6/L8): StorageDistrict+FreeSlots, `AllowedToAccept` (ventana 2048), HaulDestinationManagerCache, `TryFindBestBetterStoreCellFor(Worker)`, Room.Role/Owners, MeditationUtility, StyleDominance, AltarSharing, Psylink 128t, GeneTracker, WorldObjects tick selectivo, WorldPawnGC, Mothball, Toils_Bed 64t, CompRottable 256t, WindManager 1×/frame, GenClosest/Haul/Merge reorden, ContentFinder, GenLocalDate, ModLister/ModsConfig, RecipeDef mutable, ThingPatches, ThingOwnerUtility, DesignationManager, MapPawns, TickHelper/KeyedList/PooledArray, ImmunityHandler stale, PsychicEntropy, HediffSet (vía A*16 se cubre sin stale), EqualityComparer, ThingCompCaching (cubierto por A*15), Experimental/*.
- **C sin discusión** (32 filas, `FISH_RESOLUTION.md:82-116,125-127`): `Patching/*`+`Prepatching/*`, SlotGroupPrepatches, MapPrepatches, WorkGiver_DoBill (Cecil), DisabledWorkTypes (1.4-only), HealthTrackerOptimization (fuente fuera), ParallelNoAlloc, DynamicDrawManager, GraphicPatches, PawnCacheRenderer, PrintImprovements, TextureLoading+DDS, GasGrid+GasDef (la versión Fish con grillas paralelas; el concepto FP de early-out es distinto → ver BP-53), GenTypesPatches, bus de eventos Fish (se reemplaza por ThingEventsLite), ciclo de vida/settings Fish, Log*/FishStash, ModCompatibility/*, debugging Fish.

### 1.5 Fuera por motor (declarado, no negociable)

Prepatcher roto en 1.7; Cecil no lee IL de Waylith; hilos propios prohibidos; render Waylith sin call-site map (`HUECOS.md:30-31`); `GC.Collect` y escrituras en save prohibidas. Evidencia: `WEB_RESEARCH.md:29-30`, skill `rimworld-17-waylith`, `ENCARGO_ARQUITECTO.md:28-29`.

---

## 2. Backlog priorizado

### 2.1 Reglas de default (reconciliación con el pedido "toggles ON")

1. Feature **exacta** (paridad demostrable por construcción + verify) → **ON** por defecto tras verificación de firma; si un lote termina antes del verify, queda ON solo si su mecanismo es de paridad estructural (cachés con invalidación por writer-hook), y el verify de L7 lo confirma.
2. Feature **aproximada** (throttle/ventana/reorden/retención/cadencia) → **OFF** por defecto con motivo visible en el toggle y en `PATCH_REGISTRY`.
3. **Conflicto** con mod externo → auto-off visible (`Diagnostics.Mark...Skipped`), nunca force-install (`PROPIEDAD.md:46-49`).
4. Ítems marcados PENDIENTE-VERIFY no se activan hasta resolver la verificación.
5. Defaults condicionales ("ON tras verify + A/B"): micro-reemplazos cuyo propio guard (CWT/prefix/memo) puede costar más que la ruta vanilla o inflar memoria (BP-13, BP-14, BP-24) inician **OFF** y solo se promueven en L7 con `mismatches==0 && ms/tick no peor` medido por el harness A/B (§4.7).

### 2.2 Tabla de backlog

Columnas: **I**=impacto (A alto, M medio, B bajo), **S**=seguridad (A alta, M, B baja), **E**=esfuerzo (B bajo, M, A alto). Verificación estándar para todo ítem nuevo: firma ILSpy 1.7 anotada en `documentacion/04_plan/verify_Lxx.md` + install-status en log + verify mismatches==0 + telemetría hits>0; excepciones anotadas. **Promoción de todo default condicional** ("ON tras verify+A/B"): exige `mismatches==0 && ms/tick no peor` (§4.7); sin A/B favorable, el ítem queda OFF documentado.

| ID | Ítem | Origen | Target exacto | Exactitud | Default | I/S/E | Dep | Lote |
|---|---|---|---|---|---|---|---|---|
| BP-01 | `listerthings`→OFF + descripción honesta | propio (fix) | `ListerThingsOptimization.cs:30` | exacta (orden de lista = experimental) | **OFF** | M/A/B | — | L0 |
| BP-02 | `noopgates`→OFF + diagnosticar 131 skipped | propio (fix) | `NoOpTickGatesOptimization.cs:31`; `loadcheck.txt:75` | exacta en teoría, ganancia no probada | **OFF** | B/M/B | — | L0 |
| BP-03 | Corregir `THIRD_PARTY_NOTICES.md` (GasGrid/PawnVersions no adaptados aún) | propio (fix) | `THIRD_PARTY_NOTICES.md:14` | — | — | B/A/B | — | L0 |
| BP-04 | FISH_MAP resumen 100→110 + semántica de FISH_RESOLUTION (paridad Fish ≠ cobertura PP) | propio (fix) | `FISH_MAP.md:140`; `FISH_RESOLUTION.md:100` vs `ImmunityCacheOptimization.cs` | — | — | B/A/B | — | L0 |
| BP-05 | Bus `ThingEventsLite` (CWT por Thing; Spawn/DeSpawn/Destroy) | Fish concepto (`fish_auditoria_completa.md:53`) | `ThingGrid.Register/Deregister` ya parcheados + `Thing.Destroy` PENDIENTE-VERIFY | exacta | ON (infra) | M/A/M | L1 | L2 |
| BP-06 | Evicción de cachés (registro `IPurgeable` + purga por evento y perezosa) | Fish `Cache/Utility.cs:31-60` | corrige fuga `fish_auditoria_completa.md:54` | exacta | ON (infra) | A/A/M | BP-05 | L2 |
| BP-07 | `Stamps.cs` central `(lista,_version)` + sonda runtime | YaOpt (`yaopt_helpers.md:4`) | ya usado en `Ports.cs:328,352` | exacta | ON (infra) | M/A/B | — | L2 |
| BP-08 | PatchRegistry extendido: categoría + whitelist declarativa | APE GuardReplacement concepto (`missilegirl_ape_runtimegc.md:16-17`) | `Registry.cs:11-30` | — | — | M/A/B | — | L2 |
| BP-09 | Telemetría base por feature (hits/misses, `Interlocked`, sin allocs) | propio + YaOpt `:33` | `Diagnostics.cs` | — | opt-in | M/A/B | — | L2 |
| BP-10 | GetSlotGroup | Fish A*01 | `StoreUtility.GetSlotGroup` | exacta | ON | M/A/B | — | L3a |
| BP-11 | CurrentHaulDestinationOf | Fish A*02 | `StoreUtility.CurrentHaulDestinationOf` | exacta | ON | M/A/B | — | L3a |
| BP-12 | GenGrid.InBounds | Fish A*03 | `GenGrid.InBounds` | exacta | ON | M/A/B | — | L3a |
| BP-13 | GenList/GenCollection micro | Fish A*04 | `GenList.ListFullCopy`, `GenCollection.FirstOrDefault` | exacta (el guard puede costar > vanilla) | **ON tras verify+A/B** (OFF hasta L7, §2.1-5) | B/A/B | — | L3a |
| BP-14 | Thing.Spawned/MapHeld | Fish A*05 | `Thing.Spawned`/`Thing.MapHeld` vía CWT (el CWT puede costar > getter vanilla) | exacta | **ON tras verify+A/B** (OFF hasta L7, §2.1-5) | B/A/B | — | L3a |
| BP-15 | BaseMarketValue memo | Fish A*06 | `ThingDef` | exacta | ON | M/A/B | — | L3b |
| BP-16 | RecipeDef.AllRecipeUsers | Fish A*07 (+guard YaOpt `PROPIEDAD.md:29`) | `RecipeDef.AllRecipeUsers` | exacta | ON (auto-off YaOpt) | M/A/B | — | L3b |
| BP-17 | WorldPawns snapshot | Fish A*08 | `WorldPawns.AllPawnsAlive(OrDead)` | exacta | ON | M/A/M | BP-07 | L3b |
| BP-18 | ThingFilter.AllowedThingDefs | Fish A*09 | `ThingFilter` | exacta | ON | B/A/B | BP-07 | L3b |
| BP-19 | GenTypes.AllTypes lock | Fish A*10 | `GenTypes` | exacta | ON | B/A/B | — | L3b |
| BP-20 | ListerThings.Contains/GetThingsOfType CWT | Fish A*11 | `ListerThings` | exacta | ON | M/A/M | BP-07 | L3c |
| BP-21 | ListerBuildings completo (unifica BuildingsIndex) | Fish A*12 + Kingfisher | `ListerBuildings.OfClass/OfGroup/...` | exacta | ON | M/A/M | — | L3c |
| BP-22 | IdeoBuildingPresence.BuildingPresent | Fish A*13 | `IdeoBuildingPresenceDemand` | exacta | ON | B/A/B | BP-21 | L3c |
| BP-23 | Bed.IdeoligionForbids | Fish A*14 | `CompAssignableToPawn_Bed` | exacta | ON | B/A/B | — | L3c |
| BP-24 | HasComp(Type)+GetCompProperties | Fish A*15 (`fish_auditoria_completa.md:51`) | `ThingWithComps.HasComp(Type)` memo por Thing (puede inflar memoria) | exacta | **ON tras verify+A/B** (OFF hasta L7, §2.1-5; purga BP-06 obligatoria) | **A**/A/M | BP-06 | L3d |
| BP-25 | HediffSet índice O(1) | Fish A*16 + RimTurbo idea (`rimturbo_kingfisher.md:5,11`) | `HediffSet.GetFirstHediffOfDef/HasHediff` | exacta | ON (auto-off YaOpt/RimTurbo) | **A**/A/M | BP-06,07 | L3d |
| BP-26 | ImmunityRecord + MassUtility exactas | Fish A*17 | `ImmunityHandler`, `MassUtility` | exacta | ON | M/A/M | BP-25 | L3d |
| BP-27 | PawnVersions | FreePerformance MIT (`freeperformance_modular.md:9`) | invalidación apparel/hediffs/genes/traits/lifestage | exacta | ON (infra) | **A**/A/M | — | L4 |
| BP-28 | TemperatureRangeCache (tempcache) | FP ausente `:14` | `ComfortableTemperatureRange` por pawn | exacta (vía PawnVersions) | ON | M/A/B | BP-27 | L4 |
| BP-29 | WindSwayDeferral (windsway) | FP ausente | `WindManager` early-ret si `!Prefs.PlantWindSway` (PO `performance_optimizer.md:12`); **no** el SetFloat 1×/frame (aproximado) | exacta condicional | ON | M/A/B | — | L4 |
| BP-30 | PawnPreDrawSkip (predraw) | FP ausente | `PawnRenderTree.Draw` / `PawnRenderNodeWorker.PreDraw` (targets reales de FP 1.6) — **PENDIENTE-VERIFY** contra DLL 1.7 | exacta | ON | M/M/B | — | L4 |
| BP-31 | StatCache por pawn (el PP actual solo cachea abstract, `freeperformance_modular.md:13`) | FP | `StatExtension.GetStatValue(Thing, StatDef, bool)` con PawnVersions — call-site DISTINTO del `StatWorker.GetValue` de MissileGirl (§5); si 1.7 no permite separar la firma → **OFF** (PENDIENTE-VERIFY) | exacta | ON | **A**/A/M | BP-27, BP-06 | L4 |
| BP-32 | StorageDistrict + FreeSlots + StoredThingsOfDef | Fish gema 2 (`fish_auditoria_completa.md:52,55`) | índices por distrito | exacta (esfuerzo alto) | ON tras verify | **A**/M/**A** | BP-05 | L5a |
| BP-33 | TryFindBestBetterStoreCellForWorker/For | Fish `:17,61` | métodos privados 1.7 PENDIENTE-VERIFY | exacta | ON tras verify | **A**/M/**A** | BP-32 | L5b |
| BP-34 | AllowedToAccept (ventana 2048) | Fish `:17` | `StorageSettings.AllowedToAccept` | aproximada (ventana) | **OFF** | A/B/A | BP-32 | L5c |
| BP-35 | HaulDestinationManagerCache | Fish | grupos de destinos por mapa | exacta si versionada | ON tras verify | M/M/M | BP-32 | L5c |
| BP-36 | HediffSetCaching completa (listas de hediffs cacheadas) | Fish `:55` gema 5 | `HediffSet` | exacta por `_version` | ON | M/A/M | BP-25 | L6 |
| BP-37 | WorldPawns versionado (tick) | Fish `:56` gema 6 | listas compartidas snapshot | exacta | ON | M/A/M | BP-17 | L6 |
| BP-38 | Room.Role/Owners memo | Fish B `:47` | `Room` con invalidación por `Notify_RoomShapeOrContainedBedsChanged` (`ARCH_MASIVA.md:11`) | exacta por writer-hooks | ON tras verify | M/M/M | BP-06 | L6 |
| BP-39 | Meditation/StyleDominance memo | Fish B `:47` | writer-hooks ideo/psylink (`ARCH_MASIVA.md:15-16`) | exacta por writer-hooks | ON tras verify | M/M/M | BP-06 | L6 |
| BP-40 | Verify mode + OptStats | FP `:7`, `freeperformance_modular.md:7` | runner por feature | — | **OFF** (instrumento) | A/A/M | L3-L6 features | L7 |
| BP-41 | Harness A/B por feature (alternar en frontera de tick) | `ARCH_MASIVA.md:28-36` | extensión `PerfHarnessOptimization` | — | **OFF** | A/A/M | BP-40 | L7 |
| BP-42 | Promoción/descarte definitivo: `listerthings`, `noopgates`, genéricos Harmony 3, `ListerThings.Remove` vanilla hash (preguntas abiertas `fish_auditoria_completa.md:78-84`) | propio | — | — | por evidencia | M/A/M | BP-40,41 | L7 |
| BP-43 | WorldObjects tick selectivo | Fish B | `WorldObject.DoTick` no-intervalo | aproximada | **OFF** | M/B/M | — | L8 |
| BP-44 | WorldPawnGC (retención) | Fish B + RuntimeGC/MissileGirl concepto | retención cambia progresión | aproximada | **OFF** | M/B/A | BP-37 | L8 |
| BP-45 | Toils_Bed 64t / CompRottable 256t / Psylink 128t | Fish B `:122` | throttles | aproximada | **OFF** | B/B/B | — | L8 |
| BP-46 | WindManager 1×/frame (solo si ni YaOpt ni PO presentes) | Fish/PO/YaOpt | cadencia de sway | aproximada | **OFF** | B/B/B | — | L8 |
| BP-47 | GeneTrackerTick planes | YaOpt `yaopt_patches.md:6` | `Pawn_GeneTracker.GeneTrackerTick` | aproximada | **OFF** | M/B/M | BP-07 | L8 |
| BP-48 | GenClosest CSR 16×16 | RimTurbo `:5,22` | tie-break cambia orden | aproximada | **OFF** | M/B/A | — | L8 |
| BP-49 | TickBudget/FrameBudget (presupuesto de frame) | FP `TickBudget` + SMF `simplymorefps.md:13` | transpiler de patrón único sobre `TickManagerUpdate` (Verse, no Waylith) **PENDIENTE-VERIFY IL** | aproximada | **OFF** | M/B/M | — | L8 |
| BP-50 | GasGridFastPath (early-out celdas vacías, NO el threading Fish) | FP ausente `:14`; FEATURES.md:13 lo bloquea | firma 1.7 **PENDIENTE-VERIFY** | exacta condicional | **OFF** hasta verify | M/M/B | — | L8 |
| BP-51 | HediffTickPlan (plan de hediffs + effecters) | FP ausente | PENDIENTE-VERIFY ~20 `FieldRefAccess` (`freeperformance_modular.md:24`) | exacta | **OFF** hasta verify | **A**/M/**A** | BP-25 | L8 |
| BP-52 | PawnTimeDilation (la mayor ganancia de FP) | FP ausente `:14`; `HUECOS.md:12` fase posterior | 5 sitios `Pawn.Tick` (`RISKS_X.md:12`), `Part` flags + verificador | exacta solo con verify duro | **OFF** | **A**/B/**A** | BP-40,41, BP-27 | L8 (opcional, gating duro) |
| BP-53 | Modular opt-ins: GatherableBatching/PenFoodCache/ItemAccessibility/MeleeAnimationIdle/CalmFlee (concepto, reimplementación propia) | Modular 1.7 `freeperformance_modular.md:33,48` | — | aproximadas | **OFF** | B/B/B | — | L8 |
| BP-54 | PlantFallColors.GetFallColorFactor memo (lat,dayOfYear) | PO `performance_optimizer.md:25` | exacta | ON | B/A/B | — | L9 |
| BP-55 | PossibleToDevelopImmunityNaturally dict | PO `:26` (coordinar `immunitycache`) | exacta | ON | B/A/B | BP-26 | L9 |
| BP-56 | StatWorker_MarketValue.CalculableRecipe dict | PO `:27` (guard con `wealthmemo`/YaOpt) | exacta | ON | B/A/B | — | L9 |
| BP-57 | Precept_Role*.RecacheActivity 30t | PO `:32` | aproximada | **OFF** | B/B/B | — | L8 |
| BP-58 | ComponentCache propio (sin transpiler global) | PO `:36` | exacta (uso interno) | ON (infra) | M/A/B | BP-06 | L9 |
| BP-59 | Cierre de documentos y estado (`estado_proyecto.md` DLL 68.608→168.448 B desactualizado, `estado_proyecto.md:15` vs `ENCARGO_ARQUITECTO.md:7`) | propio | — | — | — | B/A/B | todos | L10 |
| BP-60 | Meter FPS/TPS honesto + auto-pausa del presupuesto durante `LongEventHandler`/carga/estado incompatible | SimplyMoreFPS trasladable (`simplymorefps.md:10,12,28`) | medición por conteo (presentador vs simulación) + auto-pausa solo en estados no-jugables; **sin hooks DXGI/GLX/Metal ni cámara desacoplada** (fuera por motor, `simplymorefps.md:29-31`) | instrumento + aproximada | **OFF** | M/A/M | BP-49 | L8 |

Descartes con motivo (no entran): `FasterGetCompReplacement` (IL masivo, `performance_optimizer.md:39`), transpilers de PO (`:46`), cachés por timer de gameplay (`:16-17`), `AttackTargetFinder`/`ShamblerTargetSearch` Kingfisher (reemplazo/aproximado, `rimturbo_kingfisher.md:12`), `Frame.WorkToBuild`/`ForbidUtility`/`CurCelestialSunGlow`/`FoodUtility`/`GenLocalDate` (dueño YaOpt, `PROPIEDAD.md:24-29,48-49`), `EnemyScan` (ya 1.7-native, `freeperformance_modular.md:33`), `ApparelPick` (cambia orden de `Rand`, `:48`), Gravship/`GetPlayerGravEngine` (Odyssey no activo: ModsConfig core+Ideology+Biotech, skill waylith), RuntimeGC entero (sin licencia), hooks DXGI/GLX/Metal de SMF (`simplymorefps.md:29`).

---

## 3. Arquitectura de código

### 3.1 Árbol destino (29 fuentes actuales → 6 módulos + crecimiento planificado)

```text
Source/PortablePerformance/
├── Core/                                  (MIT salvo indicado)
│   ├── Mod.cs                  ← raíz (entrada, PatchAll, RefreshPatches: Mod.cs:20-36,119-162)
│   ├── Settings.cs             ← raíz (toggles legacy + diccionario avanzado)
│   ├── FeatureDef.cs           ← OptimizationDef/IAdvancedOptimization (desde OptimizationCatalog.cs:8-21)
│   ├── FeatureCatalog.cs       ← OptimizationCatalog + AdvancedFeatures (registro por reflexión)
│   ├── PatchRegistry.cs        ← Registry.cs:7-30 (+categoría/whitelist, BP-08)
│   ├── PatchGuard.cs           ← Compat.cs:8-111 (CompatibilityGuard + HasForeignOwners)
│   ├── TranspilerUtil.cs       ← raíz (SafeTranspile: reemplazo con conteo exacto)
│   └── Stamps.cs               (NUEVO, BP-07: (lista,_version) + sonda runtime)
├── Fish/                                  (MPL-2.0, cabecera bradson + fuente en deploy)
│   ├── FishCacheEngine.cs      ← Ports.cs:457-1028 (ByReference/ByInt/ByIndex/ByMap/CellGrid/BitCellGrid/Database/IClearable/CellIndex)
│   ├── FishPatchBootstrap.cs   ← Ports.cs:1030-1063 (+ InvalidateCaches ampliado)
│   ├── FishCellGridOptimizations.cs ← Ports.cs:1065-1596
│   ├── FishDefDatabaseCache.cs  ← Ports.cs:1598-1799 (incluye FishDefDatabasePatch)
│   ├── FishAccessToolsCache.cs  ← Ports.cs:1801-1905
│   ├── FishDeepScannerCache.cs  ← Ports.cs:1907-2053
│   ├── FishStatCache.cs         ← Ports.cs:2055-2197
│   ├── FishReflectionLookupCache.cs ← Ports.cs:2199-2459
│   ├── FishThingEvents.cs      (NUEVO, BP-05: bus CWT Spawn/DeSpawn/Destroy)
│   ├── FishCacheGc.cs          (NUEVO, BP-06: registro IPurgeable + purga)
│   ├── FishStoreUtility.cs     (NUEVO, BP-10/11)
│   ├── FishMicroPatches.cs     (NUEVO, BP-12/13/14)
│   ├── FishThingDefCache.cs    (NUEVO, BP-15)
│   ├── FishRecipeDefCache.cs   (NUEVO, BP-16)
│   ├── FishWorldPawns.cs       (NUEVO, BP-17/37)
│   ├── FishThingFilter.cs      (NUEVO, BP-18)
│   ├── FishGenTypes.cs         (NUEVO, BP-19)
│   ├── FishListerQueries.cs    (NUEVO, BP-20)
│   ├── FishListerBuildings.cs  (NUEVO, BP-21/22/23; absorbe BuildingsIndex)
│   ├── FishGetCompCache.cs     (NUEVO, BP-24)
│   ├── FishHediffSetCache.cs   (NUEVO, BP-25/36)
│   ├── FishImmunityMass.cs     (NUEVO, BP-26)
│   ├── FishStorageDistrict.cs  (NUEVO, BP-32/35)
│   └── FishStoreCellSearch.cs  (NUEVO, BP-33)
├── Features/                              (MIT; Kingfisher-derived MPL)
│   ├── ReservationDedup.cs      ← Ports.cs:22-280   (FreePerformance; recolocar cabecera MIT+crédito)
│   ├── QuestReserveFilter.cs    ← Ports.cs:282-455  (idem)
│   ├── SolarRoofOptimization.cs ... (los 19 Optimizations/*.cs existentes se mueven SIN renombrar)
│   ├── BuildingsIndexOptimization.cs   (se FUSIONA con FishListerBuildings en L3c; archivo se elimina al fusionar)
│   ├── PawnVersions.cs          (NUEVO, BP-27)
│   ├── TemperatureRangeCache.cs (NUEVO, BP-28)
│   ├── WindSwayDeferral.cs      (NUEVO, BP-29)
│   ├── PawnPreDrawSkip.cs       (NUEVO, BP-30)
│   ├── StatPawnCache.cs         (NUEVO, BP-31)
│   ├── AllowedToAcceptCache.cs  (NUEVO, BP-34, OFF)
│   ├── WorldObjectsFastTick.cs  (NUEVO, BP-43, OFF)
│   ├── WorldPawnRetention.cs    (NUEVO, BP-44, OFF)
│   ├── ThrottleOptimizations.cs (NUEVO, BP-45/46/47/57, OFF)
│   ├── GenClosestCsr.cs         (NUEVO, BP-48, OFF)
│   ├── TickBudgetOptimization.cs(NUEVO, BP-49, OFF)
│   ├── GasGridFastPath.cs       (NUEVO, BP-50, OFF)
│   ├── HediffTickPlan.cs        (NUEVO, BP-51, OFF)
│   ├── PawnTimeDilation.cs      (NUEVO, BP-52, OFF)
│   ├── ModularOptIns.cs         (NUEVO, BP-53, OFF)
│   ├── PoExactCaches.cs         (NUEVO, BP-54/55/56/58)
│   └── SettlementConflictNote.cs (documental: SettlementFastTick ↔ APE WorldTickDispatch, ver §5)
├── Compat/
│   └── ConflictMatrix.cs       (NUEVO, BP-08: tabla declarativa packageId→métodos→política claim/auto-off/whitelist)
├── Diagnostics/
│   ├── Diagnostics.cs           ← raíz (estado por optimización)
│   ├── Telemetry.cs             (NUEVO, BP-09)
│   ├── VerifyMode.cs            (NUEVO, BP-40)
│   └── PerfHarness.cs           ← Optimizations/PerfHarnessOptimization.cs (+A/B, BP-41)
└── UI/
    ├── ModSettingsWindow.cs     (extracción de Mod.DoSettingsWindowContents, Mod.cs:40-115)
    └── AdvancedSettingsUI.cs    ← raíz (ventana avanzada + master)
```

Regla de ARBOL: `planes/ARBOL.md:2-3` exige actualizar la tabla de fuentes con cada alta; el plan lo hace por lote en `documentacion/03_arquitectura/ARBOL.md` (trasladado).

### 3.2 Reglas de fusión (una caché = cache + gate + patch)

1. Una feature = un archivo en `Features/` o `Fish/`, con su `OptimizationDef` (Key, Label, Description, DefaultOn, Install, Reset — `OptimizationCatalog.cs:8-16`), su `CompatibilityGuard` y su invalidación. Prohibido repartir una caché entre dos archivos (evita `yaopt_patches.md:22`: dos índices del mismo dato).
2. Toda caché con clave `Thing`/`Pawn` se registra en `FishCacheGc` (BP-06) y se suscribe a `ThingEventsLite`.
3. Toda invalidación por lista usa `Stamps` (BP-07); prohibido releer `List<T>._version` con `AccessTools.FieldRefAccess` inline (centralizar para la sonda).
4. `FishPatchBootstrap.InvalidateCaches` (`Ports.cs:1055-1062`) se convierte en el único punto de purga: enumera todos los `IPurgeable` registrados.
5. Cabecera de licencia POR ARCHIVO según origen (Fish/Kingfisher → MPL-2.0; FP/PO/propio → MIT con crédito), usando la tabla de orígenes `fish_auditoria_completa.md:24-35`.
6. `AdvancedFeatures.RegisterAll` (`AdvancedFeatures.cs:8-24`) sigue siendo el único mecanismo de registro (por reflexión `IAdvancedOptimization`); ningún feature nuevo se registra a mano.

### 3.3 Migración sin romper el build (L1)

- Namespace único `PortablePerformance` **sin cambios** → mover archivos entre carpetas no toca código.
- `csproj` globbing incluye todo `**/*.cs` (SDK-style) → sin ediciones de proyecto.
- Orden de instalación se mantiene EXACTO: ctor `Mod` → `PatchAll` → `FishPatchBootstrap.Install` → `AdvancedFeatures.RegisterAll` → `OptimizationCatalog.InstallAll` (`Mod.cs:26-35`); `RefreshPatches` conserva la secuencia UnpatchAll→InvalidateAll→InvalidateCaches→ResetAll→reinstall (`Mod.cs:119-162`).
- Deploy: `1.7/Assemblies/Source/` pasa a llevar todos los archivos MPL (`Fish/*.cs` + `Features/*Kingfisher*.cs`) + `SOURCES.md` índice; PPTool (ARBOL.md:61-66) se actualiza en el mismo lote.
- Criterio anti-regresión: diff del `Player.log` del load-check contra `planes/logs/loadcheck.txt` (mismas líneas INFO por subsistema: cell grids, AccessTools, deep, stats, reflection, DefDB 256/256, 19 features, noopgates stats).

### 3.4 Fusiones y eliminaciones concretas

| Archivo actual | Acción | Detalle |
|---|---|---|
| `Ports.cs` (2.459 l.) | **dividir** | 10 archivos Fish + 2 Features según §3.1; cabeceras por bloque (`fish_auditoria_completa.md:24-35`) |
| `OptimizationCatalog.cs` | dividir | `FeatureDef.cs` + `FeatureCatalog.cs` |
| `Registry.cs`, `Compat.cs` | mover+extender | → `Core/PatchRegistry.cs`, `Core/PatchGuard.cs` |
| `Optimizations/BuildingsIndexOptimization.cs` | **fusionar** en `Fish/FishListerBuildings.cs` | un índice por def/grupo; un dueño para `ListerBuildings.Add/Remove` (hoy ya compartidos con deep scanner, `PATCH_REGISTRY.md:4-5`) |
| `Optimizations/PerfHarnessOptimization.cs` | mover+extender | → `Diagnostics/PerfHarness.cs` (+A/B) |
| `Mod.cs` | extraer UI | `UI/ModSettingsWindow.cs`; Mod queda como entrada |
| `THIRD_PARTY_NOTICES.md` (raíz) | corregir en L0, mover en L10 | → `documentacion/05_legal/` |

---

## 4. Diseño de infraestructura

### 4.1 Bus de eventos `ThingEventsLite` (BP-05)

- Firma conceptual: `static event Action<Thing> OnSpawned/OnDeSpawned/OnDestroyed` + `ConditionalWeakTable<Thing, SubToken>` para despachar por thing sin campo inyectado.
- Hooks: los prefijos/postfijos de `ThingGrid.RegisterInCell/DeregisterInCell` ya instalados (`Ports.cs:1247-1252`); añade prefijo en `Thing.Destroy(DestroyMode)`/`DeSpawn` — **PENDIENTE-VERIFY** firmas 1.7 antes de parchear.
- Reemplaza funcionalmente el bus Fish `Events/ThingEvents/MapEvents/StaticEvents` (C por infra en `FISH_RESOLUTION.md:109-111`) sin Fishery y sin IL-injection (`ThingGridEvents` Fish inyectaba tras `List.Add/Remove`, `fish_auditoria_completa.md:18`).
- Consumidores previstos: cell grids (ya), cachés L3d/L4/L5 (purga e invalidación), FishCacheGc.

### 4.2 Evicción de cachés `FishCacheGc` (BP-06)

- Interfaz `IPurgeable { void Purge(Thing removed); }` registrada en un `ConcurrentBag` similar a `FishCacheEngine.caches` (`Ports.cs:568`).
- Purga por evento (Destroy/DeSpawn) + purga perezosa al reconstruir una entrada cuyo dueño murió. Cadencia interna solo como ajuste de la purga perezosa; **sin** parche de tick global y **sin** `GC.Collect` (D-14).
- Cubre la gema 4 de Fish (`fish_auditoria_completa.md:54`): hoy `FishCacheEngine.ClearAll` solo limpia por toggle/AssemblyLoad, nunca por things muertos → fuga progresiva.
- Criterio: memoria estable 30 min en colonia con destrucción/creación masiva (cuerpos, construcciones, raids).

### 4.3 Stamps/epochs (BP-07, patrón YaOpt `yaopt_helpers.md:4`)

- `Stamps.Version<T>(List<T>)` con `FieldRef` cacheado por tipo cerrado; primera llamada por proceso ejecuta la **sonda**: crear `List<T>` vía `GetUninitializedObject`, mutar, verificar que `_version` cambia; si falla → flag global `Stamps.Unsafe` y toda feature stamp-dependiente cae a vanilla (reentrada a original).
- Epochs para índices planos (celdas, distritos): contador `int` por estructura, comparado en lectura; invalidación O(1) en writer-hooks (`yaopt_helpers.md:7`).
- Migración: `QuestReserveFilter` (`Ports.cs:328,352`) pasa a usar `Stamps` como único lector de `_version`.

### 4.4 Gates latchadas + registro de parches (BP-08)

- `PatchRegistry.TryClaim(MethodBase, string owner, PatchCategory cat)`; mantiene un dueño por método (`Registry.cs:11-30`) y añade: categoría (Cache/Filter/Gate/Transpile), prioridad Harmony declarada (before/after solo para dueños propios), y whitelist `(packageId, method)` de dueños externos tolerados (por defecto vacía; conceptos YaOpt `yaopt_helpers.md:10` y APE `missilegirl_ape_runtimegc.md:16-17`).
- `Prepare()` devuelve false si toggle OFF, target no resuelve, shape no matchea o hay dueño ajeno → vanilla intacta (`PATCH_REGISTRY.md:50`). Los gates calientes usan latch `static readonly` (patrón YaOpt `yaopt_patches.md:14`) solo en cuerpos de prefix propios, nunca en preparación.
- Auto-off visible: cada skip queda en `Diagnostics` y en el log con motivo (`Diagnostics.Mark...Skipped`, patrón `Ports.cs:1176`).

### 4.5 Guard de conflictos (ya existente, se endurece)

- `CompatibilityGuard` con check lazy + invalidación en `AssemblyLoad` (`Compat.cs:49-111`, `Mod.cs:17`) cubre dueños que aparecen tarde; se añade la re-chequeada "tardía" estilo APE `StartupChecks.cs:15-23` **sin** parchear `StaticConstructorOnStartupUtility.CallAll` (lo toca YaOpt, `PROPIEDAD.md` zona early): se implementa como re-chequeo en el primer uso tras `LongEventHandler` de carga completa, con flag de una sola pasada — PENDIENTE-VERIFY de un punto de enganche seguro; si no se encuentra, el lazy-check existente queda como solución y se declara el hueco.
- Política heredada de `PROPIEDAD.md:45-50`: nunca remover parches ajenos; nunca reclamar método ya optimizado; toggles propios no tocan a otros mods.

### 4.6 Modo verify (BP-40, patrón FreePerformance `OptMode.cs`/`Optimization.cs:152-169`)

- Por feature exacta: runner que ejecuta la ruta vanilla y la optimizada y compara `__result`/estado derivado; contadores `Hits/Misses/Checks/Mismatches`.
- Toggle global `EnableVerifyMode` **OFF** (coste x2); usado en sesiones de promoción (L7) y por el usuario curioso. Nunca en partida normal por defecto.

### 4.7 Harness A/B (BP-41, sobre `PerfHarnessOptimization` existente)

- Mantiene `TickManager.DoSingleTick` con `Stopwatch` + `GC.GetTotalMemory(false)`, ventana 600 ticks, avg/p99/kb (`ARCH_MASIVA.md:28-31`).
- Extensión: alternar UNA feature cada N ticks **solo en frontera de tick** (`ARCH_MASIVA.md:50`) y reportar avg/p99 por rama; promoción OFF→ON solo con `mismatches==0 && ms/tick no peor` (`ARCH_MASIVA.md:35`).
- Sin threads nuevos; mide en main thread (`ARCH_MASIVA.md:49`).

### 4.8 Telemetría por feature (BP-09)

- `Telemetry.Hit(key)/Miss(key)`: `Interlocked.Increment` sobre `long[]` por feature, sin allocs por llamada; dump bajo demanda en `Diagnostics.Draw`. Telemetría de coste (ms) solo opt-in (parón de `HUECOS.md:12`: sin harness no se declara ganancia; el harness llega en L7).

---

## 5. Matriz de conflictos

Política por celda: **dueño PP** (instala y reclama), **auto-off** (PP se apaga si el mod está presente, motivo visible), **no entrar** (PP no implementa), **incompat** (About.xml `<incompatible>`).

| Método / área | PP hoy | YaOpt | RimTurbo | Modular | PO 1.6 | MissileGirl | APE | Fish | Política PP |
|---|---|---|---|---|---|---|---|---|---|
| `ReservationManager.CanReserve`/`IsAlreadyReserved` | transpiler dedup (`Ports.cs:22-280`) | no | no | no | no | no | sí | no | dueño PP; auto-off si transpiler/prefix ajeno (guard ya exige 2 sitios, `Ports.cs:118-122`) |
| `Quest.QuestReserves` | prefix+índice | no | no | no | no | no | no | no | dueño PP |
| `AccessTools.AllTypes`, `RuntimeType.Get*`, `DefDatabase<T>.Get*` | sí (Fish ports) | no | no | no | no | no | no | sí | **incompat con Fish** (About) |
| `StatExtension.GetStatValueAbstract` | sí | no | no | no | parcial | getValue distinto | no | sí | dueño PP; coexistencia con MissileGirl en call-sites distintos (`missilegirl_ape_runtimegc.md:49`) |
| `StatWorker.GetValue` | no (wealthmemo toca `CalculatedBaseMarketValue`) | no | no | no | no | sí (transpiler) | no | no | **no entrar**; BP-31 opera sobre `StatExtension.GetStatValue(Thing,StatDef,bool)` (call-site distinto, PENDIENTE-VERIFY); si 1.7 no separa la firma, BP-31 queda OFF |
| `WorldObject.DoTick` (settlementtick) | sí | sí | no | no | no | no | sí (buckets) | no | auto-off PP si YaOpt/APE presentes |
| `AlertsReadout*` (alertskip, 5 alertas) | sí | sí (`yaopt_patches.md:22`) | no | no | no | sí (transpiler) | no | no | auto-off si YaOpt; coexistencia MissileGirl declarada de riesgo |
| `ListerThings.Remove/Add/Contains` | Remove (OFF exp) + BP-20 | sí | no | no | no | no | no | sí | auto-off si YaOpt; **incompat con Fish** |
| `ListerBuildings.*` | índice + hooks | sí | no | no | no | no | no | sí | auto-off si YaOpt; unificar índice interno (L3c) |
| `ThingGrid.Register/Deregister` | sí | no | no | no | no | no | no | sí | dueño PP; **incompat con Fish** |
| `Thing.DoTick` (contentsskip) | sí | sí | no | no | no | no | no | no | auto-off si YaOpt |
| `Pawn.Tick/TickInterval/PostTickVisuals` | transpilers 5/2/1 | sí | sí (unsafe) | no | no | no | no | no | shape-check天然 auto-skip si RimTurbo/YaOpt cambian el IL; documentar |
| `ImmunityHandler.NeededImmunitiesNow` | sí (Kingfisher) | sí | no | no | no | no | no | no | auto-off si YaOpt |
| `WorkGiver_Refuel/CompRefuelable` | sí | sí | no | no | no | no | no | no | auto-off si YaOpt |
| `WorkGiver_ConstructDeliverResources` | sí | sí | no | no | no | no | no | no | auto-off si YaOpt |
| `WorkGiver_Scanner.PotentialWorkThingsGlobal` | no | sí | no | no | no | no | no | no | **no entrar** |
| `StoreUtility.GetSlotGroup/CurrentHaulDestinationOf/NoStorageBlockersIn` | sí/plan L3a/L5 | no | no | no | no | no | no | sí | dueño PP; **incompat con Fish** |
| `HediffSet` queries (BP-25/36) | plan | sí | sí | no | no | no | no | no | auto-off si YaOpt/RimTurbo |
| `Pawn_GeneTracker.GeneTrackerTick` (BP-47) | plan OFF | sí | sí | no | no | no | no | no | no entra si YaOpt/RimTurbo presentes |
| `GenClosest` (BP-48) | plan OFF | sí | sí | no | no | no | no | no | **no entrar** mientras YaOpt exista; opt-in propio OFF |
| `Reachability` | bloqueado (`FEATURES.md:23`) | no | sí | no | no | no | no | no | fuera hasta validación Region/District 1.7 |
| `ContentFinder<T>.Get` | no | sí | no | no | no | no | no | B | **no entrar** |
| `Frame.WorkToBuild`, `ForbidUtility`, `CurCelestialSunGlow`, `FoodUtility`, `GenLocalDate`, `ThinkTreeKeyAssigner` | no | sí | no | no | sí/parcial | no | no | no | **no entrar** (dueño YaOpt) |
| `WindManager` (BP-46) | plan OFF | sí | no | no | sí | no | no | no | no entra si YaOpt/PO |
| Comps gatherables, flee, item-access, melee idle (BP-53) | plan OFF | no | no | sí | no | no | no | no | opt-in propio OFF; Modular presente = dejarle el área |
| `AttackTargetFinder` | no | no | sí (bbox) | no | no | no | no | no | **no entrar** (reescritura Kingfisher descartada) |
| World pawns/mothball/GC (BP-37/43/44) | plan | no | no | no | no | sí | no | no | coexistencia por dueño distinto; OFF por defecto |
| `GasGrid.Tick` (BP-50) | plan OFF | sí | no | no | no | no | sí (sparse) | C | opt-in OFF; auto-off si YaOpt/APE |

`About.xml`: añadir `<incompatible>` → packageId de Performance-Fish (**PENDIENTE-VERIFY** desde el About del repo Fish, `fish_auditoria_completa.md:6`) y RimThreaded. `Compat/ConflictMatrix.cs` codifica la tabla anterior como datos (packageId activo vía `ModLister`/`ModsConfig` + `GetPatchInfo`), con logs resumidos al cargar.

---

## 6. Lotes de implementación

Convención por lote: build Release (`dotnet build Source/PortablePerformance/PortablePerformance.csproj -c Release`) 0/0 → deploy (`1.7/Assemblies`) → load-check (`-savedatafolder` temporal + `-mod=...`, como `loadcheck.txt:5`) → commit `Lxx-<tag>`. Rollback = revert del commit. Cada lote ≤1 día.

| Lote | Objetivo | Archivos | Targets/entregables | Criterio de terminado |
|---|---|---|---|---|
| **L0** Verdad | Corregir contradicciones sin nueva feature | `ListerThingsOptimization.cs`, `NoOpTickGatesOptimization.cs`, `THIRD_PARTY_NOTICES.md`, `FISH_MAP.md`, `FEATURES.md`, `Diagnostics` (motivo de skip noopgates) | BP-01..04 | Build 0/0; load-check reporta listerthings/noopgates "Disabled in settings" (o skipped con motivo nuevo); notices sin atribuciones falsas; commit |
| **L1** Estructura | 29 fuentes → Core/Fish/Features/Compat/Diagnostics/UI sin cambio de lógica | §3.1 (mover/dividir Ports.cs y OptimizationCatalog; PPTool deploy) | árbol §3.1 ejecutado | Build 0/0; load-check con **las mismas** líneas INFO que `loadcheck.txt:23-75`; `1.7/Assemblies/Source/` con todos los MPL + SOURCES.md; commit |
| **L2** Infra | Eventos + evicción + stamps + registry/telemetría | `Fish/FishThingEvents.cs`, `Fish/FishCacheGc.cs`, `Core/Stamps.cs`, `Core/PatchRegistry.cs`, `Diagnostics/Telemetry.cs` | BP-05..09 | Build 0/0; load-check limpio; sesión 30 min: memoria sin crecimiento neto sostenido tras purga; todas las cachés existentes registradas en FishCacheGc; commit |
| **L3a** Micro A* | StoreUtility + micro gratis | `Fish/FishStoreUtility.cs`, `Fish/FishMicroPatches.cs` | BP-10..14 | Cada parche: firma ILSpy 1.7 en `documentacion/04_plan/verify_L3a.md`; install-status OK; verify mismatches=0; BP-13/14 implementados con default OFF (§2.1-5), promoción a ON solo en L7; commit |
| **L3b** Defs/world A* | BaseMarketValue, RecipeDef, WorldPawns, ThingFilter, GenTypes | `Fish/FishThingDefCache.cs`, `FishRecipeDefCache.cs`, `FishWorldPawns.cs`, `FishThingFilter.cs`, `FishGenTypes.cs` | BP-15..19 | Ídem L3a; BP-16 demuestra auto-off simulando dueño ajeno; commit |
| **L3c** Listers/ideo A* | ListerThings CWT + ListerBuildings unificado + ideo/bed | `Fish/FishListerQueries.cs`, `Fish/FishListerBuildings.cs` (absorbe `BuildingsIndexOptimization.cs`), `FishListerBuildings` extras BP-22/23 | BP-20..23 | Ídem; un único dueño de `ListerBuildings.Add/Remove`; telemetría hits>0 en colonia de prueba; commit |
| **L3d** Hediffs/comps A* | HasComp/GetCompProperties, HediffSet O(1), Immunity/Mass exactas | `Fish/FishGetCompCache.cs`, `FishHediffSetCache.cs`, `FishImmunityMass.cs` | BP-24..26 | Ídem L3a; BP-24 default OFF (memo por Thing: memoria) hasta A/B en L7; `GetComp<T>` genérico queda explícitamente NO parcheado (C) con motivo; commit |
| **L4** FP ausentes exactas | PawnVersions + tempcache + windsway + predraw + StatPawnCache | `Features/PawnVersions.cs`, `TemperatureRangeCache.cs`, `WindSwayDeferral.cs`, `PawnPreDrawSkip.cs`, `StatPawnCache.cs` | BP-27..31 | Ídem; BP-30 solo si `PawnRenderTree.Draw`/`PreDraw` matchea la firma 1.7 (si no, SKIP documentado); BP-31 solo si `StatExtension.GetStatValue(Thing,...)` se separa de `StatWorker.GetValue` (si no, OFF); StatPawnCache reutiliza whitelist empírica de FP re-verificada en 1.7 (`freeperformance_modular.md:28`); commit |
| **L5a** Hauling índices | StorageDistrict + FreeSlots + StoredThingsOfDef | `Fish/FishStorageDistrict.cs` | BP-32 | Paridad: misma celda/prioridad elegida OFF vs ON en colonia 200+ stacks × 3 prioridades; commit |
| **L5b** Hauling búsqueda | TryFindBestBetterStoreCellForWorker/For | `Fish/FishStoreCellSearch.cs` | BP-33 | Paridad `foundCell/foundPriority` en la misma colonia; firmas privadas 1.7 en verify doc; commit |
| **L5c** Hauling aceptación | AllowedToAccept (OFF) + HaulDestinationManagerCache | `Features/AllowedToAcceptCache.cs`, `Fish/FishStorageDistrict.cs` (extensión) | BP-34/35 | BP-34 queda OFF con motivo (ventana 2048); BP-35 verify mismatches=0; commit |
| **L6** Hediffs/mundo B medidos | HediffSetCaching completa, WorldPawns tick, Room, Meditation/StyleDominance | `Fish/FishHediffSetCache.cs` (extensión), `FishWorldPawns.cs` (extensión), features nuevas | BP-36..39 | Cada una: verify 0 + A/B no-peor; las que no superen A/B quedan OFF documentadas; commit |
| **L7** Verify + promoción | VerifyMode + harness A/B + cierre de preguntas abiertas | `Diagnostics/VerifyMode.cs`, `Diagnostics/PerfHarness.cs` | BP-40..42 | Las 21 A + las A* pasan a VERIFIED o SKIP-DOCUMENTADO en `FISH_RESOLUTION` actualizada; decisión final `listerthings`/`noopgates`/genéricos/`stateHashByGroup` con evidencia; commit |
| **L8** Opt-ins | Aproximadas OFF con toggle explícito | `Features/` nuevas OFF (BP-43..53, BP-60) | BP-43..53, BP-60 | Cada OFF tiene Description con motivo y PATCH_REGISTRY fila; BP-60 declarado sin hooks nativos ni cámara; BP-52 solo si el gating de verify lo autoriza, si no queda pendiente documentado; load-check limpio; commit |
| **L9** PO exactas | Fall colors, immunity dict, calculable recipe, ComponentCache | `Features/PoExactCaches.cs` | BP-54..58 | Ídem L3a; guards con wealthmemo/immunitycache; commit |
| **L10** Cierre | Docs consolidadas + estado final | `documentacion/**`, borrado `planes/`, `PLAN.md`, `REPORTE.md`, `THIRD_PARTY_NOTICES.md` raíz | BP-59 + §7 | Estructura §7 completa; FISH_RESOLUTION/FISH_MAP/PATCH_REGISTRY finales coherentes (110 filas); auditoría de memoria 30 min; save round-trip; commit final |

Dependencias: L2→L3d/L4/L5/L6 (evicción/stamps); BP-27→BP-28/31; BP-32→BP-33→BP-34/35; L7 después de L3-L6; L10 al final. L0 y L1 no tocan runtime (L0 sí cambia defaults: es su propósito, documentado en diff).

---

## 7. Plan de documentación

### 7.1 Estructura final de `documentacion/` (consolidación de X11, `estado_proyecto.md:31`)

```text
documentacion/
├── 00_INDICE.md                        (índice maestro, actualizado)
├── 01_mods_analizados/                 (11 fichas + análisis completos — YA PRODUCIDOS, L10 los CONSERVA)
│   ├── detalle-fish.md, detalle-fish-estado-port.md, detalle-simplymorefps.md
│   ├── detalle-yaopt-helpers.md, detalle-yaopt-patches.md, detalle-rimturbo-kingfisher.md
│   ├── detalle-performance-optimizer.md, detalle-missilegirl-ape-runtimegc.md
│   └── detalle-freeperformance-modular.md
├── 02_fish/
│   ├── FISH_RESOLUTION.md             ← planes/ (tabla viva A/B/A*/C, 110 filas)
│   └── FISH_MAP.md                     ← planes/ (resumen corregido a 110)
├── 03_arquitectura/
│   ├── ARBOL.md                        ← planes/ (árbol nuevo §3.1)
│   ├── ARCH_MASIVA.md                  ← planes/
│   ├── FEATURES.md                     ← planes/ (defaults reconciliados §2.1)
│   ├── PATCH_REGISTRY.md               ← planes/ (una fila por feature instalada)
│   ├── PROPIEDAD.md                    ← planes/
│   ├── WEB_RESEARCH.md                 (YA PRODUCIDO, L10 lo CONSERVA)
│   └── ARQUITECTURAS.md, HUECOS.md, X_MAP.md, RISKS_X.md, ROADMAP_X.md
├── 04_plan/
│   ├── plan_maestro.md                 ← planes/ (este documento)
│   ├── estado_proyecto.md              ← planes/ (refrescado: DLL 168.448 B)
│   └── verify_L*.md                    (NUEVO: firmas ILSpy por lote)
├── 05_legal/
│   ├── THIRD_PARTY_NOTICES.md          ← raíz (corregida L0)
│   └── LICENSE-MPL-2.0                 (NUEVO: texto MPL completo en el paquete)
├── 06_reportes/                        (reportes NUEVOS de ejecución por lote)
│   ├── bitacora.md, APRENDIZAJES.md, METODO.md, poda.md   ← planes/
│   └── logs/loadcheck_*.txt            ← planes/logs/
└── censo/
    ├── censo_x.csv, censo_raw.csv, INDICE.csv, revisions_x.txt, revisions.txt   ← planes/
```

### 7.2 Movimientos y borrados (solo en L10, tras commit de L9)

| Origen | Destino | Acción |
|---|---|---|
| `planes/FISH_RESOLUTION.md`, `FISH_MAP.md` | `02_fish/` | mover |
| `planes/{ARCH_MASIVA,FEATURES,PATCH_REGISTRY,PROPIEDAD,ARBOL,ARQUITECTURAS,HUECOS,X_MAP,RISKS_X,ROADMAP_X}.md` | `03_arquitectura/` | mover |
| `planes/plan_maestro.md`, `estado_proyecto.md` | `04_plan/` | mover |
| `THIRD_PARTY_NOTICES.md` (raíz) | `05_legal/` | mover (deploy mantiene copia) |
| `PLAN.md`, `REPORTE.md` (raíz) | — | **borrar** (requisito del usuario: fuera los `.md` viejos, solo queda `documentacion/` con lo nuevo; `06_reportes/` queda para reportes NUEVOS de ejecución, bitácora y logs) |
| `planes/{bitacora,APRENDIZAJES,METODO,poda}.md`, `planes/logs/` | `06_reportes/` | mover |
| `planes/censo_*.csv`, `INDICE.csv`, `revisions*.txt` | `censo/` | mover |
| `planes/docs_raw/`, `planes/fichas/`, `planes/drafts/` | — | **borrar** (ya copiados a `01_mods_analizados/detalle-*.md` y `03_arquitectura/WEB_RESEARCH.md`; sin pérdida) |
| `planes/` completo tras vaciado | — | **borrar** (X11) |
| `THIRD_PARTY_NOTICES.md` raíz tras copia | — | **borrar** (queda en 05_legal y en deploy) |

`documentacion/04_plan/` y `06_reportes/` hoy están "pendiente de poblar" (`documentacion/00_INDICE.md:6,8`) — L10 los llena.

**Conservación explícita**: los análisis ya producidos — los 9 `documentacion/01_mods_analizados/detalle-*.md` (fish, fish-estado-port, simplymorefps, yaopt-helpers, yaopt-patches, rimturbo-kingfisher, performance-optimizer, missilegirl-ape-runtimegc, freeperformance-modular) y `documentacion/03_arquitectura/WEB_RESEARCH.md`, 10 documentos en total — **no se mueven ni se borran en L10**; el borrado de `planes/docs_raw/` y `planes/fichas/` no pierde nada porque ya están copiados allí. Igual regla para lo ya copiado en `02_fish/`, `03_arquitectura/` y `05_legal/`: "mover" = verificar copia idéntica y borrar el original de `planes/`/raíz.

### 7.3 Trazabilidad continua

- Feature key ↔ fila FEATURES ↔ fila PATCH_REGISTRY ↔ archivo fuente ↔ toggle (`Settings.GetAdvanced`, `Settings.cs:20-30`). Un PR que añade feature sin las tres filas queda fuera de criterio (`ROADMAP_X.md:21-26`).
- `FISH_RESOLUTION` es la única tabla de paridad Fish (D-15); `verify_L*.md` guarda la evidencia ILSpy por lote (firma, firma esperada, resultado).
- `estado_proyecto.md` se refresca por lote (X8→X10, `estado_proyecto.md:28-31`); el valor DLL actual (168.448 B, `ENCARGO_ARQUITECTO.md:7`) corrige el desactualizado (`estado_proyecto.md:15`).

---

## 8. Riesgos y mitigaciones

| Riesgo | Prob. | Impacto | Mitigación |
|---|---|---|---|
| Fuga de memoria por cachés sin purga (hoy real: `fish_auditoria_completa.md:54`) | Alta | Alto | L2 antes que L3d/L4/L5; `IPurgeable` obligatorio; medición 30 min por lote con caché nueva |
| Transpilers dobles con RimTurbo/YaOpt sobre `Pawn.Tick`/`CanReserve` | Media | Alto | Shape-check con conteo exacto (`Ports.cs:118-122`); auto-off; matriz §5; `GetPatchInfo` por método |
| Genéricos en Harmony 3 (`GetComp<T>`, `GetAllThingsRecursively<T>`; pregunta `fish_auditoria_completa.md:79`) | Media | Medio | Experimento controlado en L7 (BP-42); si no parchea, fila C documentada; `GetComp(Type)`/`HasComp(Type)` ya cubren el hot path |
| `List<T>._version` no es contrato público (.NET 10) | Baja-Media | Medio | Sonda runtime en `Stamps` (D-07/BP-07); flag `Stamps.Unsafe` degrada a vanilla todo el árbol stamp-dependiente |
| `Pawn.Tick` cambia en un hotfix de Ludeon (5 sitios, `RISKS_X.md:12`) | Media | Alto | SafeTranspile cuenta sitios exactos → vanilla + diagnóstico; version lock documentada (1.7.5028 rev893) |
| Refactor L1 rompe orden de parches | Media | Alto | L1 puramente mecánico; diff de Player.log contra `loadcheck.txt`; namespace intacto |
| Cargar Fish además de PP (duplicación total) | Baja | Fatal | `About.xml <incompatible>` (D-10); `PROPIEDAD.md:6-20` demuestra el solape |
| `noopgates` salta prefijos ajenos sobre overrides vacíos | Media | Medio | Default OFF (D-03); al promover: exigir `GetPatchInfo` vacío por método y conteo de llamadas >0 |
| IL de Waylith ilegible para diagnóstico (`GetMethodBody` nulo; pregunta `:84`) | Alta | Bajo | No depender de leer IL de Waylith; noopgates queda OFF si no puede probar el cuerpo; diagnóstico del motivo en L0 |
| Escritura accidental en save | Baja | Alto | Sin GameComponent (D-13); save round-trip en L10; sin ExposeData propio salvo settings |
| Coste x2 del verify degradando partidas | Alta | Bajo | Verify OFF por defecto (D-12); solo sesiones de promoción |
| `SettlementFastTick` ↔ APE `WorldTickDispatch` colisionan (`missilegirl_ape_runtimegc.md:51`) | Media | Medio | APE ya se autodesactiva ante parches en `WorldObject.DoTick`; PP añade auto-off simétrico vía ConflictMatrix |
| Parche de juego (rev nueva) invalida firmas | Media | Medio | Todo Prepare/shape falla a vanilla con skip visible; `verify_L*.md` permite re-auditar contra DLL nuevos |

---

## 9. Criterios de éxito medibles

- [ ] **Build**: `dotnet build -c Release` con 0 errores / 0 warnings en cada commit de lote (estado actual conservado: `ENCARGO_ARQUITECTO.md:7`).
- [ ] **Load-check**: `RimWorld.exe -savedatafolder <temporal> -mod=...` con marca del mod en Player.log, 0 errores de PP, y las líneas INFO de subsistemas presentes (formato `loadcheck.txt:23-75`); se ejecuta por lote salvo indicación contraria del usuario en el momento (`REQUISITOS.md:10` registra la reserva).
- [ ] **Registro**: cada feature nueva aparece en FEATURES + PATCH_REGISTRY + toggle + `Diagnostics`, con default según §2.1.
- [ ] **Verify**: por feature exacta, `mismatches == 0` en sesión de prueba (modo verify opt-in); las 21 A + A* promocionadas quedan VERIFIED o SKIP-DOCUMENTADO (§1.1).
- [ ] **Harness A/B**: avg y p99 ms/tick con feature ON no peores que OFF (o Δ documentado y aceptado); p99 relevado como métrica objetivo (stutter, `HUECOS.md:7`).
- [ ] **Memoria**: 30 min de partida con eventos de destrucción; crecimiento neto tras estabilización < 5% y sin `GC.Collect` propio.
- [ ] **Toggles**: encender/apagar cualquier feature desde la ventana refleja el cambio en Diagnostics y reaplica parches (`Mod.cs:119-162`); OFF garantiza ruta vanilla.
- [ ] **Conflictos**: con un mod externo de prueba sobre un método reclamado, PP queda auto-off visible, sin errores en log (matriz §5).
- [ ] **Save**: partida de prueba guarda/carga idéntica con PP ON y con PP OFF; sin claves nuevas en el XML.
- [ ] **Legal**: `THIRD_PARTY_NOTICES` exacto por archivo y commit (BP-03); fuentes MPL de todos los derivados Fish/Kingfisher dentro del paquete (`1.7/Assemblies/Source/`).
- [ ] **Docs**: estructura §7 completa y coherente; `planes/`, `PLAN.md`, `REPORTE.md` y notices raíz ya no existen; índice `00_INDICE.md` al día.
- [ ] **Fish completo (definición honesta §1.1)**: 21/21 A + 17/17 A* decididas; B con decisión ON-medida u OFF-motivo; 32/32 C con evidencia; ≈60-65 % del valor funcional declarado como techo alcanzable.

---

## 10. Cambios sobre mods existentes

| Mod | Acción | Detalle |
|---|---|---|
| Performance-Fish | **unificar (completar port A/A\*)** | MPL-2.0; §1.2-1.3; cabeceras por archivo; evicción como gema crítica; C declarado por motor |
| FreePerformance | **parchear/portar restos** | 6 ausentes (`freeperformance_modular.md:14`): tempcache/windsway/predraw en L4, dilation/hediffplan/gasgrid en L8 opt-in; PawnVersions prerrequisito (BP-27); conceptos verify/PatchGuard/TickBudget; corregir la atribución falsa de `THIRD_PARTY_NOTICES.md:14` |
| Kingfisher | **conservar 4 ports, fusionar 1** | buildingsindex se fusiona en FishListerBuildings (L3c); descartar AttackTargetFinder/Shambler/PawnDiedOrDowned (reescritura/aproximado, `rimturbo_kingfisher.md:12`) |
| RimTurbo | **concepto** (1.7 nativo, solo lectura) | ya aportó resneg; índices O(1) HediffSet/Gene (BP-25/47) como reimplementación propia con auto-off si RimTurbo presente |
| PerformanceOptimizer | **portar 5 exactas + plantillas** | BP-54..58; contenedores CachedValueTick como patrón solo con invalidación; NO: FasterGetComp, transpilers, timers de gameplay (`performance_optimizer.md:39-46`) |
| MissileGirl | **concepto** (EPL) | guard de conflicto, buckets internos de purga, invalidación dirty por postfix exacto (`missilegirl_ape_runtimegc.md:29-40`); nada de código |
| APE | **concepto** (GPL) | GuardReplacement como patrón de re-chequeo; desparcheo por feature; nada de código (`:16-17`) |
| RuntimeGC | **descartar** | sin licencia (`THIRD_PARTY_NOTICES.md:26-29`); `GC.Collect`/Mute prohibidos |
| SimplyMoreFPS | **concepto** (MIT pero nativo) | presupuesto de frame (BP-49) + meter FPS/TPS y auto-pausa trasladables como BP-60 (OFF); renderer DXGI/GLX/Metal y cámara nativa fuera por motor (`simplymorefps.md:29-31`) |
| YaOpt | **solo lectura, dueño preferido** | sus stamps/epochs/gates inspiran Core (D-07/08); en conflictos, PP cede (§5) |
| Modular | **concepto** (1.7 nativo) | 6 opt-ins reimplementados OFF (BP-53); ApparelPick/EnemyScan descartados |

---

## 11. Conflictos resueltos (entre entradas)

| Conflicto | Resolución | Evidencia |
|---|---|---|
| `FISH_MAP` resumen dice 100 filas vs `FISH_RESOLUTION` cuenta 110 | adoptar 110 (21 A/57 B/32 C); corregir resumen en L0 | `FISH_MAP.md:140`; `FISH_RESOLUTION.md:3,119` |
| `listerthings` "OFF hasta validación" en descripción pero `DefaultOn=true` | default OFF hasta promoción L7 | `ListerThingsOptimization.cs:27-30`; `PATCH_REGISTRY.md:44` |
| `noopgates` "experimental" con `DefaultOn=true` y 0 gated | default OFF; diagnosticar 131 skipped antes de cualquier promoción | `NoOpTickGatesOptimization.cs:24-34`; `loadcheck.txt:75` |
| `THIRD_PARTY_NOTICES` atribuye GasGrid/PawnVersions sin código | corregir notice en L0; portarlos de verdad (BP-27/50) | `THIRD_PARTY_NOTICES.md:14`; `freeperformance_modular.md:15`; `FEATURES.md:13` |
| Auditoría clasifica A piezas que `FISH_RESOLUTION` dejó B ("código no existe") | clase **A\*** (promo condicional a firma 1.7 + verify); tabla §1.3 | `fish_auditoria_completa.md:45` vs `FISH_RESOLUTION.md:63-74` |
| `FISH_RESOLUTION:100` "ImmunityHandler: código Fish aún no existe" vs PP ya tiene `immunitycache` | la tabla mide **paridad con Fish**, no cobertura PP; semántica aclarada en L0 y en la cabecera de la tabla | `FISH_RESOLUTION.md:100`; `Optimizations/ImmunityCacheOptimization.cs` |
| `REQUISITOS` dice load-check "PENDIENTE por instrucción del usuario" vs `loadcheck.txt` OK reciente | load-check requerido por lote; la reserva del usuario se respeta si la reitera en el momento | `REQUISITOS.md:10`; `planes/logs/loadcheck.txt:8` |
| DLL 168.448 B (encargo) vs 68.608 B (estado E8, ciclo 4) | docs de estado desactualizados; refrescar en L0/L10 | `ENCARGO_ARQUITECTO.md:7`; `estado_proyecto.md:15` |
| "Fish 21 A instaladas" vs "~75-80 % no existe" | ambos ciertos: el A cubre la infra base; el valor (hauling, comps, hediffs, listers, evicción) sigue ausente → backlog L3-L6 | `FISH_RESOLUTION.md:119`; `fish_auditoria_completa.md:39-40` |
| `ReservationDedup` con validación jamás invocada (`Ports.cs:137-261`) | conectar al verify mode en L7 o eliminar el validador muerto; decisión por evidencia de paridad | `fish_auditoria_completa.md:26`; `Ports.cs:137-261` |

Preguntas abiertas declaradas (huecos, no inventos): paquete IL de `TickManagerUpdate` (BP-49); firma `GasGrid.Tick` 1.7 (BP-50); genéricos Harmony 3 (`fish_auditoria_completa.md:79`); `stateHashByGroup` vanilla (`:83`); packageId de Fish para About (`fish_auditoria_completa.md:6`); motivo real de los 131 skipped de noopgates (`loadcheck.txt:75`); punto de enganche seguro para re-chequeo tardío de dueños (§4.5). Todas se cierran en L0/L7 con evidencia o quedan OFF documentadas.

---

## Checklist de lotes

- [ ] **L0** Verdad y consistencia — BP-01..04 — build/load-check/commit `L0-truth`
- [ ] **L1** Migración a módulos — §3.1 — build + load-check idéntico/commit `L1-modules`
- [ ] **L2** Infra (eventos, evicción, stamps, registry, telemetría) — BP-05..09 — memoria 30 min/commit `L2-infra`
- [ ] **L3a** Micro A* (StoreUtility, InBounds, GenList, Thing.Spawned) — BP-10..14 — verify 0/commit
- [ ] **L3b** Defs/world A* (BaseMarketValue, RecipeDef, WorldPawns, ThingFilter, GenTypes) — BP-15..19 — verify 0/commit
- [ ] **L3c** Listers/ideo A* (ListerThings CWT, ListerBuildings unificado, BuildingPresent, Bed) — BP-20..23 — verify 0/commit
- [ ] **L3d** Hediffs/comps A* (HasComp, HediffSet O(1), Immunity/Mass) — BP-24..26 — verify 0/commit
- [ ] **L4** FP ausentes exactas (PawnVersions, tempcache, windsway, predraw, StatPawnCache) — BP-27..31 — verify 0/commit
- [ ] **L5a** StorageDistrict + FreeSlots — BP-32 — paridad hauling/commit
- [ ] **L5b** TryFindBestBetterStoreCellFor — BP-33 — paridad foundCell/commit
- [ ] **L5c** AllowedToAccept (OFF) + HaulDestinationManager — BP-34/35 — commit
- [ ] **L6** Hediffs/mundo B medidos — BP-36..39 — A/B por feature/commit
- [ ] **L7** Verify + harness + promociones y descartes — BP-40..42 — A/A* VERIFIED/commit
- [ ] **L8** Opt-ins aproximados OFF — BP-43..53, BP-60 — toggles + motivos/commit
- [ ] **L9** PO exactas — BP-54..58 — verify 0/commit
- [ ] **L10** Cierre: docs consolidadas, auditoría de memoria, save round-trip, tablas finales — BP-59 + §7 — commit final

---

## Resumen (10 líneas)

1. Fish está al 21 A de infraestructura pero sin su valor real: hauling, hediffs, listers, comps, evicción y mundo siguen ausentes (~75-80 %).
2. "Fish completo 1.7" = 21 A verificadas + 17 promociones A\* + B decididos con medición + C cerrados por motor ≈ 60-65 % del valor: ese es el techo honesto.
3. Tres contradicciones se corrigen en L0 (listerthings/noopgates ON falsos; notices que atribuyen GasGrid/PawnVersions inexistentes).
4. Se portan las 6 exactas ausentes de FreePerformance — PawnVersions primero, que hoy falta pese al aviso legal —, 5 exactas de PerformanceOptimizer y el meter/auto-pausa trasladable de SimplyMoreFPS (BP-60, OFF; renderer nativo y cámara desacoplada fuera).
5. La infraestructura que falta (bus ThingEventsLite, evicción de cachés, stamps, verify, harness A/B, telemetría) va en L2, antes de cualquier caché nueva con clave Thing.
6. Las 29 fuentes planas se reordenan en Core/Fish/Features/Compat/Diagnostics/UI sin cambiar namespace ni lógica, con load-check diff-igual como red de seguridad.
7. Defaults reconciliados: exactas ON, aproximadas OFF con motivo, conflicto auto-off visible; verify mode es el único camino de promoción.
8. Matriz de conflictos contra YaOpt/RimTurbo/Kingfisher/PO/MissileGirl/APE/Modular/Fish con política por método; Fish y RimThreaded pasan a `<incompatible>` en About.
9. 16 lotes ≤1 día en 11 familias (L0-L10), cada uno con build 0/0, deploy, load-check y commit revertible; preguntas abiertas declaradas como PENDIENTE-VERIFY, nunca inventadas.
10. El cierre (L10) consolida toda la documentación en `documentacion/`, borra `planes/` y los ficheros raíz obsoletos, y deja `FISH_RESOLUTION` como tabla viva única de paridad.
