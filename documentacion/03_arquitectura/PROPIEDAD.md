# PROPIEDAD — quién parchea cada método

Mapa de solapamientos entre los 7 repos y PortablePerformance. “Dueño” significa el mod que instala el parche de optimización. Nuestro registry reclama antes de instalar y cede si hay dueño externo; el parche propio se apaga con diagnóstico.

## Métodos que PortablePerformance parchea
| Método | PortablePerformance | Fish (1.6) | YaOpt (1.7) | Modular (1.7) | Optimizer (1.6) | APE (GPL) | MissileGirl (EPL) |
|---|---|---|---|---|---|---|---|
| `ReservationManager.CanReserve` | Transpiler (dedup) | no | no | no | no | sí (reservas) | no |
| `Quest.QuestReserves(Pawn)` | Prefix + índice | no | no | no | no | no | no |
| `AccessTools.AllTypes()` | Cache | sí | no | no | no | no | no |
| `DeepResourceGrid.AnyActiveDeepScannersOnMap` | Cache | sí | no | no | no | no | no |
| `ListerBuildings.Add/Remove` | Invalidación deep scanner | sí | **sí** (cache de buildings) | no | no | no | no |
| `StatExtension.GetStatValueAbstract(BuildableDef,...)` | Cache | sí | no (usa BedRestStatCache en otro call site) | no | parcial (stats) | no | sí (stat caches) |
| `StatExtension.SetStatBaseValue` | Invalidación | sí | no | no | no | no | no |
| `RuntimeType.GetField/GetMethod/GetProperty` | Cache | sí | no | no | no | no | no |
| `DefDatabase<T>.GetNamed(string,bool)` | Prefix (todos los T) | sí (vanilla T) | no | no | no | no | no |
| `DefDatabase<T>.GetByShortHash(ushort)` | Prefix (todos los T) | sí (vanilla T) | no | no | no | no | no |
| `GridsUtility.GetItemCount(IntVec3,Map)` | Cache por celda | sí | no | no | no | no | no |
| `StoreUtility.NoStorageBlockersIn(IntVec3,Map,Thing)` | Cache por celda | sí | no | no | no | no | no |
| `ThingGrid.RegisterInCell/DeregisterInCell` | Invalidación | sí (eventos) | no | no | no | no | no |

## Métodos que otros ya optimizan (no duplicar)
| Método / área | Dueño externo | Evidencia |
|---|---|---|
| `ThinkTreeKeyAssigner.AssignSingleKey/Reset` | YaOpt | `Source/YaOpt/Patches/Early/Verse_ThinkTreeKeyAssigner_AssignSingleKey.cs` |
| `GenLocalDate.DayTick/HourInteger/DayPercent/Season` | YaOpt | `Source/YaOpt/Patches/MultiTargets_GenLocalDate.cs` |
| `FoodUtility` (nutrition y best food source) | YaOpt | `Patches/RimWorld_FoodUtility_NutritionForEater.cs`, `..._PlantBfs.cs` |
| `Frame.WorkToBuild` (getter) | YaOpt | `Patches/RimWorld_Frame_WorkToBuild.cs` |
| `ResearchProjectDef.UnlockedDefs` / `RecipeDef.AllRecipeUsers` | YaOpt | `Patches/Early/Verse_ResearchProjectDef_UnlockedDefs.cs`, `..._RecipeDef_AllRecipeUsers_Index.cs` |
| `Building_TurretGun.TryFindNewTarget` | YaOpt | `Patches/RimWorld_Building_TurretGun_TryFindNewTarget.cs` |
| `Pawn_HealthTracker.RemoveHediff`, `HediffSet.AddDirect/Clear/ExposeData` | YaOpt | `Patches/MultiTargets_ShamblerStateEvents.cs` |
| `ContentFinder<Texture2D>.Get` | YaOpt | `Patches/WorldMap/Verse_ContentFinder_TextureGet.cs` |
| Ticks de comps gatherables | Modular | `GatherableBatchingTweak.cs` |
| Escaneo de enemigos | Modular | `EnemyScanTweak.cs` |
| Flee de animales | Modular | `CalmFleeTweak.cs` |
| Accesibilidad de ítems | Modular | `ItemAccessibilityTweak.cs` |
| Animación idle de melee | Modular | `MeleeAnimationIdleTweak.cs` |
| Comida de corral | Modular | `PenFoodCacheTweak.cs` |
| Generación de apparel | Modular | `ApparelPickTweak.cs` |
| Varias decenas de call sites vanilla | YaOpt | `Source/YaOpt/Patches/**` (60+ atributos verificados) |
| Tick de plantas, stats, UI | Optimizer 1.6 | `1.6/Source/PerformanceOptimizer/Optimizations/**` |
| Reservas, gas sparse, world ticks | APE (GPL) | `Source/AxensPerformanceEnhancements/**`; solo idea |
| Stats, alerts, world pawns | MissileGirl (EPL) | `Source/Cosmodrome|Proton|Soyuz/**`; solo idea |

## Política de colisión
1. `Harmony.GetPatchInfo` antes de `harmony.Patch`.
2. Si el dueño no es `PortablePerformance.Main`, no se instala y se registra `Diagnostics.Mark...Skipped`.
3. Si el dueño aparece después (otro mod carga más tarde), el guard de compatibilidad se invalida en `AssemblyLoad` y el prefix cae a vanilla en la próxima llamada.
4. Nunca se remueve un parche ajeno ni se reclama un método ya optimizado.
5. Los toggles propios solo afectan nuestros parches; apagar uno no toca a otros mods.
