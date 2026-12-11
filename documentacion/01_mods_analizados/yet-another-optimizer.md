# YetAnotherOptimizer (yaopt)

- **Licencia / versión:** MIT. Solo 1.7 (`README.md`; `Source/YaOpt/YaOpt.csproj` referencia `Waylith.dll`).
- **Commit:** `8ba85c17567b27579b6785903a6e095c007f71dd`.
- **Técnicas:**
  - Dos instancias Harmony (`YetAnotherOptimizer`, `.Early`).
  - Prepatcher propio vía `RimWorldWaylith.PrepatcherCompat`.
  - Gates de tick: `ThingCompTickGate`, `HediffCompTickGate`, `GeneTickGate`, `VerbTickGate`, `WorldObjectTickGate`, `AllMeleeVerbGate`.
  - Cachés de stats con XML condicionado por setting.
  - Aceleración de carga (XML/defs/ResearchProjectDef/RecipeDef/DefInjectionPackage).
  - Transpilers defensivos con fallback al IL original.
  - Throttles: alertas cada 60 frames, idle, meditation, map mesh 300 ticks.
- **Métodos parcheados:** `Alert.Recalculate`; `AlertsReadout.AlertsReadoutUpdate`; `PawnUtility.EnemiesAreNearby`; `BeautyUtility.AverageBeautyPerceptible`; `Building_TurretGun.TryFindNewTarget`; `ColonistBar.CheckRecacheEntries`; `GenMapUI.PawnLabel`; `PawnApparelGenerator.GenerateStartingApparelFor`; `ThinkTreeKeyAssigner.AssignSingleKey`; `StaticConstructorOnStartupUtility.CallAll`; `PlayDataLoader.ClearAllPlayData`/`HotReloadDefs`; `Frame.WorkToBuild`; `FoodUtility`; `GenLocalDate.*`; `ListerBuildings`; `ResearchProjectDef.UnlockedDefs`; `RecipeDef.AllRecipeUsers`.
- **Dependencias:** Harmony, Waylith + `Waylith.UnityCompat`, `Krafs.Publicizer`, PrepatcherCompat, shim nativo `YaOpt.NativeVEH.dll`.
- **Defaults:** ON; OFF en diagnóstico; auto-OFF si detecta parche ajeno.
- **Copiable:** NO (1.7 nativo, regla de versión). Es la referencia arquitectónica más alineada con Waylith.
- **Riesgos:** depende de PrepatcherCompat; transpilers atados al IL 1.7.4990/5028; early patching altera orden de carga; solapa `ListerBuildings` con nuestro deep scanner (nuestro guard cede).
