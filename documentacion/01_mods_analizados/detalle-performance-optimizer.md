# PerformanceOptimizer 1.6 (Taranchuk) — análisis (condensado)

Fuente: `Performance X mod\PerformanceOptimizer`, MIT, máximo 1.6, 54 `.cs`. Commit `cbea30c94a9076e0ceb8e2b2bebdf9f663e8bd57`.

## Arquitectura
- `PerformanceOptimizerMod`: Harmony id `PerformanceOptimizer.Main`, `PatchAll` en el constructor; 12 hooks de reset como prefijo de `ResetStaticData`; aplicación diferida al postfijo de `StaticConstructorOnStartupUtility.CallAll`.
- `Optimization` (base): registro `MethodBase → List<MethodInfo>`, `Apply/UnPatchAll`, auto-profiler opcional (`Stopwatch`, alterna ON/OFF cada 250 ticks; parchea sus propios prefijos).
- `Optimization_RefreshRate`: escribe el campo estático literal `refreshRateStatic` por reflexión (frágil).
- Contenedores: `CachedValueTick`/`CachedObjectTick` (refresco por tick), `CachedValueUpdate` (por frame).
- 21 clases de caché idénticas (prefix `Priority.MaxValue`, postfix `Priority.MinValue`): `ThoughtHandler.TotalMoodOffset` 500t, `SkillRecord.LearnRateFactor` 300t, `QuestUtility.IsQuestLodger` 30t, `PlantFallColors.GetFallColorFactor` 4000t, `CurrentSocialMode` 30t, `Pawn.DrawPos` 10f, `IsTeetotaler` 500t, `IsPsychologicallyInvisible` 60t, `PawnCollisionPosOffsetFor` 30t, `CurrentInstantBeauty` 600t, `CurrentMoodThresholdFor` 30t, `BreakThresholdExtreme` 300t, `GizmoGridDrawer` 30f, `GetStyleDominance` 4000t, `GetPlayerGravEngine` 60t, `CurCelestialSunGlow` 60t, `Frame.WorkToBuild` 60t, `ForbidUtility.IsForbidden` 30t, `CreateReverseDesignationGizmo` 30t, `CompOverseerSubject.CanGoFeral` 30t, `FindAllowedDesignator` 120t.
- Exactas sin timer: `StatWorker_MarketValue.CalculableRecipe` (dict), `HediffDef.PossibleToDevelopImmunityNaturally` (dict ushort), `PsychicEntropy` (transpiler `-1→60` + `cacheable`).
- Throttle: `Precept_RoleSingle/Multi.RecacheActivity` 30t, `Plant.TickLong` 6000t (transpiler), `JobGiver_ConfigurableHostilityResponse` 30t, `WindManagerTick` early-ret si `!Prefs.PlantWindSway`.
- `FasterGetCompReplacement`: escanea IL de todos los assemblies, transpiler masivo `GetComp*` + `ComponentCache`; oculta sus transpilers de HugsLib. Incompatible con Harmony 3/Waylith.
- UI: 7 tweaks (ResourceReadout, MainButtonsRoot, DoPlaySettings/DoTimespeedControls, LetterStack, AlertsReadout, MapInterface, DrawIcons) + `DisableSounds` (OFF).

## Fallos de diseño detectados
- Caché por timer en valores de gameplay (mood 500t, break 300t, beauty 600t, social 30t, feral 30t) sin invalidación al cambiar el estado subyacente.
- Diccionarios con clave `Pawn`/`Frame` sin poda → fugas y datos obsoletos tras muerte/despawn; solo `Clear()` global.
- `GravshipUtility`: condición `OR` deja caché vieja si el motor está en otro mapa.
- Hooks de reset como prefijo de 12 métodos; conviene prefijo en Deinit y postfijo en LoadGame/AddMap.
- Código muerto: `Startup.cs`, `Stats.cs`, `Logging.cs`.
- `CompareTo` de UI mezcla orden alfabético y entero.

## Qué portar
1. `PlantFallColors.GetFallColorFactor` memo por `(lat, dayOfYear)` (exacto, S).
2. `PossibleToDevelopImmunityNaturally` (exacto, S; coordinar con `immunitycache`).
3. `CalculableRecipe` (exacto, S; YaOpt probable dueño).
4. `Frame.WorkToBuild` memo con invalidación en `SetStatValueInList` (M).
5. `GetPlayerGravEngine` multi-mapa con invalidación correcta (M).
6. `FindAllowedDesignator` (M).
7. `ForbidUtility.IsForbidden` acotado a `CheckCurrentToilEndOrFail` con reentrada `Interlocked` (M).
8. `Precept_Role*.RecacheActivity` throttle 30t (S).
9. `GetStyleDominance` memo por `(thing, ideo)` (M).
10. `CurCelestialSunGlow` por tick (S; YaOpt dueño).
11. Contenedores `CachedValueTick/CachedObjectTick` como plantilla (S).
12. `ComponentCache` para nuestro código, sin transpiler global (S).
13. Registro `patchedMethods` + `UnPatchAll` + hooks de reset (S).

## Qué NO portar
- `FasterGetCompReplacement` (IL masivo; Harmony 2).
- Supresión de errores (`Log_Error_Patch`, finalizer de AllowTool).
- Refrescos por timer en gameplay sin invalidación.
- Cachés con clave referencia sin poda.
- UITweaks y `DisableSounds` (UX, no rendimiento).
- Auto-profiler (Stopwatch estático, parches sobre parches).
- Transpilers (`WindManagerTick`, `Plant.TickLong`, `PsychicEntropy`, `GizmoGrid`).

## Solapamiento con PP/YaOpt
`ForbidUtility.IsForbidden` (zona de YaOpt `DriverConditionCadence`), `CalculableRecipe` (PP `wealthmemo`), `PossibleToDevelopImmunityNaturally` (PP `immunitycache`), `CurCelestialSunGlow`/`Frame.WorkToBuild`/`IsTeetotaler`/`IsQuestLodger`/`IsPsychologicallyInvisible`/`PsychicEntropy` (YaOpt dueño). `WindManagerTick` (YaOpt), `Plant.TickLong` (adyacente a `GrowerScanThrottle`).

## Riesgos 1.7
Harmony 2 APIs (`PatchProcessor.GetOriginalInstructions`, `Traverse`), DLC-gated (`GravshipUtility`, `PsychicEntropy`), nombres `_NewTemp`, lambdas generadas por compilador (`GizmoGridDrawer`), campos privados de UI. Verificar cada firma con ILSpy antes de codificar.
