# Kingfisher (MPL-2.0 / MIT, 1.6)

- **Repo:** `Performance X mod\Kingfisher`; `About` solo 1.6; depende de Harmony + **PurePatcher/Prepatcher**; `net48`.
- **Licencia mixta:** archivos Fish-relacionados MPL-2.0 (ListerBuildings, ImmunityHandler), resto MIT (Thoughts, ListerThings, Combat, Refuel, Profiling).
- **Inventario:**
  - `Hediffs/ImmunityHandlerRewrite`: cachea `NeededImmunitiesNow` por `hediffs._version`.
  - `Buildings/ListerBuildingsRewrite` + Add/Remove: índice `ThingDef -> List<Building>` para `AllBuildingsColonistOfDef`, `ColonistsHaveBuilding`, `...WithPowerOn`.
  - `Things/ListerThingsRewrite`: `ListerThings.Remove` con `LastIndexOf`.
  - `Combat/AttackTargetFinderRewrite`: reescritura completa de `BestAttackTarget` (343 líneas), desactivada con CE.
  - `Jobs/RefuelWorkCandidatesRewrite`: lista de candidatos por mapa, rebuild 250 ticks + invalidación.
  - `Thoughts/*`: reescritura de pensamientos por muerte (401 líneas).
  - `Profiling/*`: instrumentación DEBUG/muerta.
- **Defaults:** todo ON al arrancar; único guard CE. Sin toggles.
- **Riesgos 1.7:** `[ReplaceMethod]`/`[AddField]`/`[BindComponent]` no existen sin Prepatcher; copias de cuerpo 1.6 son frágiles; `List._version` requiere FieldRef; el buffer compartido de ListerBuildings es reentrante-peligroso.
- **Top candidatos:** índice de ListerBuildings (exacto, invalidación simple), cache de ImmunityHandler, Refuel candidates, `ListerThings.Remove`, `AttackTargetFinder` (solo si 1.7 calza).
- **Integración:** reimplementar con `ConditionalWeakTable`/`Dictionary` + postfix Add/prefix Remove; devolver copia del buffer; toggles OFF hasta validación runtime.
