# PerformanceOptimizer (optimizer)

- **Licencia / versión:** MIT (`LICENSE`). Máximo 1.6 (`About/About.xml`; carpetas 1.5/1.6).
- **Commit:** `cbea30c94a9076e0ceb8e2b2bebdf9f663e8bd57`.
- **Técnicas:**
  - Auto-descubrimiento de subclases de `Optimization` por reflexión.
  - Patch/unpatch en caliente por checkbox.
  - Cachés con refresco periódico (`CacheWithRefresh`).
  - Throttling por ticks (plantas, roles ideológicos, hostilidad).
  - UI diferida (controles ocultos hasta hover).
  - Reemplazo de `GetComp` y supresión global de spam de errores.
  - Auto-perfilado con `Stopwatch` y log de ganancia.
- **Métodos parcheados:** `Need_Beauty.CurrentInstantBeauty`; `PawnUtility.IsTeetotaler`; `SkillRecord.LearnRateFactor`; `Frame.get_WorkToBuild`; `Pawn.get_DrawPos`; `Pawn_InteractionsTracker.get_CurrentSocialMode`; `QuestUtility.IsQuestLodger`; `MoodThresholdExtensions.CurrentMoodThresholdFor`; `MentalBreaker.get_BreakThresholdExtreme`; `IdeoUtility.GetStyleDominance`; `Plant.TickLong`; `WindManager.WindManagerTick`; `GlobalControlsUtility.DoPlaySettings`/`DoTimespeedControls`; `AlertsReadout.AlertsReadoutOnGUI`; `MainButtonsRoot.DoButtons`; `ResourceReadout.ResourceReadoutOnGUI`; `LetterStack.LettersOnGUI`; `SoundRoot.Update`; `SoundStarter.PlayOneShot`; `MouseoverSounds.ResolveFrame`; `GizmoGridDrawer.DrawGizmoGridFor`; `StatWorker_MarketValue.CalculableRecipe`; `InvisibilityUtility.IsPsychologicallyInvisible`.
- **Dependencias:** solo Harmony.
- **Defaults:** ON; OFF en `DisableSounds` y base de UI tweaks.
- **Copiable:** SÍ (MIT). Útil la base de toggle y refresco; no se copió nada sin verificar 1.7.
- **Riesgos 1.7:** parchea por nombre de cadena, falla silencioso si renombraron; UI/tick candidatos a cambio; la supresión de errores oculta fallos; el profiler añade overhead.
