# ¿Fish está completamente porteado?

**No.** El estado real está en `FISH_RESOLUTION.md` (110 filas): **21 A**, **57 B**, **32 C**.

## Portado y activo (A)
- Motor de cachés (`Cache/*`, `CellIndex`, `CellIndexExtensions`).
- `GridsUtility.GetItemCount` y `StoreUtility.NoStorageBlockersIn` con hooks de `ThingGrid`.
- `DefDatabase.GetNamed/GetByShortHash` para 256+256 tipos, incluyendo Defs de mods.
- `StatExtension.GetStatValueAbstract` y `SetStatBaseValue`.
- Reflection cache (`RuntimeType.GetField/GetMethod/GetProperty`), `AccessTools.AllTypes`, deep scanner y `ListerBuildings`.
- `ReservationDedup` y `QuestReserveFilter` (adaptados).
- `HediffSet`/`HediffWithComps`/`HealthTracker` no: quedaron en B/C.

## No portado (B/C)
- **Job system/workgivers**: `GenClosest`, `JobGiver_Work`, `WorkGiver_DoBill/Haul/Merge`, `Toils_Bed`, `DisabledWorkTypes`.
- **Hediffs**: `HealthTracker`, `HediffSet`, `ImmunityHandler`, `PsychicEntropy`, `HediffWithComps`.
- **Gas**: `GasGridOptimization/Extensions`, Defs de gas.
- **World**: `WorldPawns`, `WorldPawnGC`, `Mothball`, `WorldObjects`.
- **Render**: `DynamicDrawManager`, `ContentFinder`, `Graphic/Print`, texturas/DDS, `PawnCacheRenderer`.
- **Storage**: `HaulDestinationManager`, `SlotGroup`, `StorageDistrict/Extensions/Settings`.
- **Comps/owners/defs**: `GetCompCaching`, `ThingCompCaching`, `ThingOwnerUtilityCaching`, `RecipeDef`, `ThingDef`.
- **Cache/stats**: `EqualityComparer`, `GenTypes`, `GenLocalDate`, `ModLister/ModsConfig`, `Mood/Meditation/Ideo/Mass`, `DesignationManager`, `RoomOptimizations`, `MapPawns`, `TickManager`.
- **Infra Fish**: prepatching, Fishery events, Cecil, threads, settings/UI.

## Por qué
- Fish es 1.5/1.6 y su valor depende de Prepatcher/Fishery/Cecil en muchos casos.
- Waylith 1.7 cambia IL/firmas; los transpilers 1.6 no se pueden asumir.
- Varias caches requieren hooks de escritura que no existen en 1.7 sin re-derivar.
- Render nativo/paralelo está fuera de nuestras reglas.

## Próximo paso
Completar B con writer hooks exactos y reimplementar A restantes; C queda documentado. El plan maestro prioriza: hediffs, comps, room/designations, storage, job candidates y un verify A/B por feature.
