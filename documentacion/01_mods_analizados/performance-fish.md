# Performance-Fish (fish)

- **Licencia / versión:** MPL-2.0 (`README.md:16`, cabeceras de `Source/PerformanceFish/*`). Máximo 1.5; no hay 1.6/1.7 (`About/About.xml`; `1.4/Assemblies`, `1.5/Assemblies`).
- **Commit:** `a99972001e02d553a738611726cd9577ff41f86e`.
- **Técnicas:**
  - Prepatches (inyección de campos, reemplazo de cuerpo) + Harmony normal.
  - Campos inyectados con `[PrepatcherField]`/`[ValueInitializer]` en `ListerThings`, `Map`, `Thing`.
  - Caché por `thingIDNumber` invalidada por `List<T>._version`.
  - Caché de stats, `ContentFinder<Texture2D>.Get`, DefDatabase.
  - Índices paralelos de listers (Things/Haulables/Mergeables/Buildings).
  - Prepatch de almacenamiento/hauling; caché de texturas; world pawns/mothball; gas grid.
- **Métodos parcheados:** `ThingWithComps.GetComp`; `StatExtension.SetStatBaseValue`/`GetStatValueAbstract`; `ContentFinder<Texture2D>.Get`; `DefDatabase<Def>.GetNamed`/`GetByShortHash`; `GenClosest.ClosestThingReachable`; `StoreUtility.NoStorageBlockersIn`/`TryFindBestBetterStoreCellFor`/`TryFindBestBetterStorageFor`; `GridsUtility.GetItemCount`; `ThingOwnerUtility.GetAllThingsRecursively<Thing>`; `Printer_Plane.PrintPlane`; `GenTypes.AllSubclasses*`; `ModsConfig.AreAllActive`; `IdeoUtility.GetStyleDominance`.
- **Dependencias:** Harmony, Prepatcher y Fishery (`About/About.xml`); Mono.Cecil vía Prepatcher.
- **Defaults:** toggle por patch (`Patching/FishPatch.cs`); ON global salvo reflection cache (`System/ReflectionCaching.cs`) y algunas utilidades.
- **Copiable:** SÍ con MPL por archivo, pero el diseño Prepatcher/Cecil no aplica; se portan las ideas y se re-enganchan con Harmony 3. Estado real en `../02_fish/FISH_MAP.md`.
- **Riesgos 1.7:** prepatches y campos inyectados no existen; firmas 1.4/1.5 cambiaron; `List<T>._version` requiere publicizer; IL de transpilers no es portable.
