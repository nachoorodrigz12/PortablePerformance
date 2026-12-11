# RimWorld-ModularPerformanceTweaks (modular)

- **Licencia / versión:** MIT (`README.md:22`, `LICENSE`). Soporta 1.6 y 1.7; build 1.7 con .NET 10 (`README.md:7,18`).
- **Commit:** `e1f5e1b4778bb0e6ba02a5eb1543de21c61b2ac2`.
- **Técnicas:**
  - Caché negativo de comida en corrales con TTL (`PenFoodCacheTweak`).
  - Batching de `CompHasGatherableBodyResource.CompTick` cada 60 ticks.
  - Salto de animación idle de melee.
  - Throttle de huida animal (250 ticks sin peligro; lista cada 15).
  - Reimplementación de escaneo de enemigos por región.
  - Selección de apparel inicial con cachés por generación.
  - Sumas precalculadas de accesibilidad por frame/tile/tick.
  - Guardas `Harmony.GetPatchInfo` antes de reemplazar vanilla.
- **Métodos parcheados:** `FoodUtility.BestFoodSourceOnMap`; `Thing.SpawnSetup`; setter `CompForbiddable.Forbidden`; `CompHasGatherableBodyResource.CompTick`; `JobGiver_AnimalFlee.TryGiveJob` (+ Zoology); `PawnUtility.EnemiesAreNearby`; `PawnApparelGenerator.GenerateStartingApparelFor`/`Reset`; `PlayerItemAccessibilityUtility.Accessible`/`PossiblyAccessible`; `MemoryUtility.ClearAllMapsAndWorld`.
- **Dependencias:** Harmony, .NET 10; soft-deps Melee Animation, Zoology, AnimalsLogic.
- **Defaults:** todos ON; `penFoodRememberTicks = 500`.
- **Copiable:** SÍ (MIT), pero al ser 1.7 nativo la regla de la misión manda solo lectura: se reimplementan ideas, no se copia.
- **Riesgos 1.7:** tres tweaks bajo `#if !NET` dependen de campos privados frágiles (`workingSet`, `allApparelPairs`, `cachedAccessibleThingsForFrame`); cambian balance (shamblers, apparel requirements).
