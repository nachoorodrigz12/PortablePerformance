# ARBOL — árbol cerrado del proyecto

Regla: ningún archivo fuente fuera de este árbol sin actualizar este documento con motivo. Regenerado en L14 contra el árbol real (62 `.cs` en `Source/PortablePerformance/`); verificado con `glob Source/**/*.cs`. L13 borró 8 `.cs`: `Diagnostics/PerfHarness.cs`, `Diagnostics/VerifyMode.cs`, `Features/MeditationStyleDominanceMemo.cs`, `Features/RoomRoleOwnersMemo.cs`, `Features/SmfBudgetMeter.cs`, `Fish/FishGenTypes.cs`, `Fish/FishThingFilter.cs` y `Fish/FishStoreUtility.cs` (71 − 8 = 63). L14 borró 1 `.cs`: `Features/NoOpTickGatesOptimization.cs` (63 − 1 = 62); la porción BP-23 de `Fish/FishListerBuildings.cs` se eliminó conservando BP-21/BP-22 en el mismo archivo.

## Paquete (deploy)
```text
Mods/PortablePerformance/
|-- About/
|   |-- About.xml
|   |-- Preview.gif
|   `-- Preview.png
|-- 1.7/
|   `-- Assemblies/
|       |-- PortablePerformance.dll
|       `-- Source/                     (fuentes de terceros que viajan; 34 archivos)
|           |-- SOURCES.md             (índice archivo -> origen/licencia/commit)
|           |-- Fish/*.cs              (20, MPL-2.0; Performance-Fish + índice Kingfisher en FishListerBuildings.cs)
|           `-- Features/*.cs          (14; 3 Kingfisher MPL-2.0, resto MIT con cabecera de procedencia)
|-- LoadFolders.xml                    (v1.7 -> carpeta 1.7)
|-- LICENSE                            (MIT)
|-- LICENSE.MPL-2.0                    (texto oficial, copiado de documentacion/05_legal/)
`-- THIRD_PARTY_NOTICES.md             (copia de documentacion/05_legal/, la vigente)
```
El deploy lo genera `tools/PPTool` (`deploy`): valida TODOS los orígenes antes de borrar el destino, y nunca copia `.git/`, `obj/`, `bin/`, PDB ni `deps.json`.

Sobrante declarado (raíz del repo, no viaja en el paquete): `preview.gif` es un asset del usuario/Workshop; el deploy usa `About/Preview.gif`. Se deja intacto a propósito (decisión L11-F5).

## Fuentes (63 `.cs`, todos en `Source/PortablePerformance/`)
| Carpeta | Archivos | Responsabilidad | Licencia |
|---|---|---|---|
| `Core/` (10) | `Mod.cs`, `Settings.cs`, `FeatureDef.cs`, `FeatureCatalog.cs`, `FeatureRegistry.cs`, `PatchRegistry.cs`, `PatchGuard.cs`, `Stamps.cs`, `TranspilerUtil.cs`, `PurePatcherGate.cs` | entrada/instalación/refresh, toggles + master, def del catálogo, registro de 48 features por reflexión, dueño por `MethodBase`, dueños externos y guardas, stamps de versionado, reemplazo IL con conteo, gate/detección PurePatcher + llave maestra | MIT |
| `Diagnostics/` (2) | `Diagnostics.cs`, `Telemetry.cs` | estado por optimización, hit/miss por slot | MIT |
| `UI/` (2) | `ModSettingsWindow.cs`, `AdvancedSettingsUI.cs` | ventana de settings, scroll de avanzadas + master | MIT |
| `Features/` (27) | `AlertEarlyOut`, `AllowedToAccept`, `ContentsTickSkip`, `DeliveryEarlyOut`, `HaulablesFastPath`, `ImmunityCache`, `ListerThings`, `MergeIndex`, `ModularOptIns`, `MusicListening`, `OverseerState`, `PawnPreDrawSkip`, `PawnTickBookkeeping`, `PawnVersions`, `PoExactCaches`, `ReservationDedup`, `ReservationNegative`, `RefuelCandidates`, `SettlementFastTick`, `SolarRoof`, `StatPawnCache`, `TemperatureRangeCache`, `ThrottleOptimizations`, `UnspawnedPawns`, `WealthRecount`, `WindSwayDeferral` + `QuestReserveFilter` | features avanzadas del catálogo (FreePerformance/Kingfisher/PO/Modular derivados y propias) | MIT propias; `ImmunityCache`, `ListerThings`, `RefuelCandidates` MPL-2.0 (Kingfisher); resto derivadas MIT con cabecera de procedencia |
| `Fish/` (22) | `FishCacheEngine`, `FishCacheGc`, `FishCellGridOptimizations`, `FishAccessToolsCache`, `FishDeepScannerCache`, `FishDefDatabaseCache`, `FishStatCache`, `FishReflectionLookupCache`, `FishPatchBootstrap`, `FishThingEvents`, `FishGetCompCache`, `FishThingDefCache`, `FishRecipeDefCache`, `FishHediffSetCache`, `FishImmunityMass`, `FishListerBuildings`, `FishListerQueries`, `FishHaulDestinationCache`, `FishMicroPatches`, `FishStoreCellSearch`, `FishStorageDistrict`, `FishWorldPawns` | bootstrap + cachés base y parches Fish para 1.7 | MPL-2.0 (derivados de Performance-Fish; porción de índice de `FishListerBuildings.cs` mixta con Kingfisher) |

Las 48 features avanzadas se registran por reflexión (`FeatureRegistry`/`AdvancedFeatures` → `OptimizationCatalog.All`); cada `Def` declara `Key`, `Label`, `Description`, `DefaultOn` y `Install`/`Reset`. Los archivos con cabecera MPL conservan la atribución y viajan en el paquete (`SOURCES.md` los indexa).

## Documentación (no se despliega)
```text
documentacion/
|-- 00_INDICE.md, 00_GUIA_SIMPLE.md
|-- 01_mods_analizados/   fichas <mod>.md + detalle-*.md (análisis de referencia)
|-- 02_fish/              FISH_RESOLUTION.md (110 filas: 21 A / 57 B / 32 C) y FISH_MAP.md
|-- 03_arquitectura/      ARCH_MASIVA, ARQUITECTURAS, FEATURES, PATCH_REGISTRY, PROPIEDAD,
|                         ARBOL, HUECOS, RISKS_X, ROADMAP_X, X_MAP, WEB_RESEARCH
|-- 04_plan/              PLAN_MAESTRO, ESTADO_FINAL, estado_proyecto, verify_L7
|-- 05_legal/             THIRD_PARTY_NOTICES.md (vigente) y LICENSE.MPL-2.0
|-- 06_reportes/          bitacora, APRENDIZAJES, METODO, poda, CORRECCIONES_DETECTADAS,
|   `-- logs/             OPT_FRAMEWORK y loadcheck_L*.txt (evidencia por lote)
|-- 07_auditoria/         AUDITORIA_FINAL.md, PLAN_FIX_L11.md (archivo L11, ex planes/)
`-- censo/                censo_x.csv, censo_raw.csv, INDICE.csv, revisions_x.txt, revisions.txt
```

## Herramienta de desarrollo (fuera del paquete)
```text
tools/PPTool/
|-- PPTool.csproj
`-- Program.cs        inventory/inventoryx/status/stop/poda/deploy/sourcecopy/loadcheck
tools/CLIHelp/
|-- CLIHelp.csproj
`-- Program.cs        captura la ayuda del CLI en documentacion/06_reportes/opencode_run_help.txt
```
No se copian al deploy. Se ejecutan con el SDK portable (`dotnet.exe`); `bin/` y `obj/` están fuera del árbol versionado (`.gitignore`).

## Configuración portable
```text
.opencode/skills/{rimworld-17-waylith,entorno-portable,licencias-mods,cuota-go,ruteo-modelos}/SKILL.md
```
