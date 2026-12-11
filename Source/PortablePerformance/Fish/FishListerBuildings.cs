// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-21/BP-22,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*12/A*13). Concept and target
// selection come from Performance-Fish Listers/Buildings and
// IdeoBuildingPresenceDemandOptimization; the index
// portion (BP-21) also absorbs the former Features/
// BuildingsIndexOptimization.cs, adapted from Kingfisher (MPL-2.0/MIT) -
// that file is merged here so there is a single owner of
// ListerBuildings.Add/Remove across this mod's advanced features and a
// single index (by def / group / type / research bench / non-colonist
// def) per ListerBuildings. The reimplementations below are written from
// the verified vanilla 1.7 IL (no Performance-Fish or Kingfisher source
// line is copied), and the exact-signature resolution, generic-routing
// probe, stamp validation and skip diagnostics are original code.
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l3c.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   ListerBuildings.AllBuildingsColonistOfClass<T>(): IEnumerable<T>;
//     iterador <AllBuildingsColonistOfClass>d__24`1::MoveNext: filtro
//     isinst T sobre allBuildingsColonist.
//   ListerBuildings.AllColonistBuildingsOfType<T>(): IEnumerable<T>;
//     iterador <AllColonistBuildingsOfType>d__25`1: mismo filtro isinst T.
//   ListerBuildings.AllBuildingsColonistOfGroup(ThingRequestGroup):
//     List<Building> en buffer estatico; filtro
//     ThingListGroupHelper.Includes(group, building.def) sobre
//     allBuildingsColonist (Undefined -> false, no incluye nada).
//   ListerBuildings.AllBuildingsNonColonistOfDef(ThingDef):
//     IEnumerable<Building>; iterador <AllBuildingsNonColonistOfDef>d__26:
//     filtro def == sobre allBuildingsNonColonist.
//   ListerBuildings.ColonistsHaveResearchBench(): bool; 2 llamadas
//     (consulta generica de tipo + Any): verdadero sii existe un edificio
//     colonist is Building_ResearchBench (OfClass y OfType son el mismo
//     filtro isinst, verificado en ambos MoveNext).
//   ColonistsHaveBuilding(ThingDef) / (Func<Thing,bool>): escaneo lineal;
//     solo la sobrecarga por def es indexable de forma exacta - la de
//     predicado arbitrario queda vanilla a proposito.
//   ColonistsHaveBuildingWithPowerOn(ThingDef): escanea
//     AllBuildingsColonistOfDef y acepta el primero sin CompPowerTrader
//     o con PowerOn.
//   ListerBuildings.Add: roca natural fuera; jugador ->
//     allBuildingsColonist, resto -> allBuildingsNonColonist (+ listas
//     aux). Remove: quita de ambas listas base.
//   IdeoBuildingPresenceDemand.BuildingPresent(Map): bool;
//     map.listerThings.ThingsOfDef(parent.ThingDef).Any(t =>
//       t is Building b && b.StyleSourcePrecept == parent
//       && b.Faction == Faction.OfPlayer)
//     (<>c__DisplayClass19_0::<BuildingPresent>b__0 verificado).
//   BP-23 (cache de veredicto de cama por ideo) fue eliminada en L14
//   por riesgo de veredicto stale tras cambios de ideologia/rol sin
//   hook exacto en 1.7; ese metodo queda vanilla, sin cache.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Unified per-ListerBuildings index (BP-21 engine, also consumed by
/// BP-22 at runtime). Built lazily from the vanilla colonist /
/// non-colonist lists on first query per key and then maintained by the
/// single Add(postfix)/Remove(prefix) owner in
/// <see cref="FishListerBuildingsOptimization"/>. State lives in a
/// ConditionalWeakTable keyed by the ListerBuildings instance, so it dies
/// with the map's lister and needs no FishCacheGc registration (no Thing
/// keys). <see cref="Active"/> is the runtime dependency latch for BP-22:
/// it is set only while the BP-21 feature is installed.
/// </summary>
internal static class FishListerBuildingsIndex
{
    internal sealed class State
    {
        internal readonly Dictionary<ThingDef, List<Building>> ColonistByDef = new();
        internal readonly Dictionary<ThingDef, List<Building>> NonColonistByDef = new();
        internal readonly Dictionary<ThingRequestGroup, List<Building>> ColonistByGroup = new();
        internal readonly Dictionary<Type, List<Building>> ColonistByType = new();
        internal List<Building> ResearchBenches;
    }

    private static ConditionalWeakTable<ListerBuildings, State> caches = new();

    internal static bool Active { get; private set; }

    internal static void Activate()
    {
        caches = new ConditionalWeakTable<ListerBuildings, State>();
        Active = true;
    }

    internal static void Deactivate()
    {
        Active = false;
        caches = new ConditionalWeakTable<ListerBuildings, State>();
    }

    private static State GetState(ListerBuildings lister)
        => caches.GetValue(lister, static _ => new State());

    internal static List<Building> GetColonistByDef(ListerBuildings lister, ThingDef def)
    {
        var state = GetState(lister);
        if (state.ColonistByDef.TryGetValue(def, out var buildings))
            return buildings;

        buildings = new List<Building>();
        var source = lister.allBuildingsColonist;
        if (source == null)
            return buildings;

        for (var i = 0; i < source.Count; i++)
        {
            var building = source[i];
            if (building != null && building.def == def)
                buildings.Add(building);
        }

        state.ColonistByDef.Add(def, buildings);
        return buildings;
    }

    internal static List<Building> GetNonColonistByDef(ListerBuildings lister, ThingDef def)
    {
        var state = GetState(lister);
        if (state.NonColonistByDef.TryGetValue(def, out var buildings))
            return buildings;

        buildings = new List<Building>();
        var source = lister.allBuildingsNonColonist;
        if (source == null)
            return buildings;

        for (var i = 0; i < source.Count; i++)
        {
            var building = source[i];
            if (building != null && building.def == def)
                buildings.Add(building);
        }

        state.NonColonistByDef.Add(def, buildings);
        return buildings;
    }

    internal static List<Building> GetColonistByGroup(ListerBuildings lister, ThingRequestGroup group)
    {
        var state = GetState(lister);
        if (state.ColonistByGroup.TryGetValue(group, out var buildings))
            return buildings;

        buildings = new List<Building>();
        var source = lister.allBuildingsColonist;
        if (source == null)
            return buildings;

        for (var i = 0; i < source.Count; i++)
        {
            var building = source[i];
            if (building != null && building.def != null
                && ThingListGroupHelper.Includes(group, building.def))
            {
                buildings.Add(building);
            }
        }

        state.ColonistByGroup.Add(group, buildings);
        return buildings;
    }

    /// <summary>
    /// Buildings assignable to <paramref name="type"/> (the vanilla
    /// <c>isinst T</c> filter). Returns null for interface types: the
    /// class-ancestor index cannot answer those, so the caller falls
    /// back to vanilla instead of serving a wrong list.
    /// </summary>
    internal static List<Building> GetColonistByType(ListerBuildings lister, Type type)
    {
        if (type == null || type.IsInterface)
            return null;

        var state = GetState(lister);
        if (state.ColonistByType.TryGetValue(type, out var buildings))
            return buildings;

        buildings = new List<Building>();
        var source = lister.allBuildingsColonist;
        if (source == null)
            return buildings;

        for (var i = 0; i < source.Count; i++)
        {
            var building = source[i];
            if (building != null && type.IsAssignableFrom(building.GetType()))
                buildings.Add(building);
        }

        state.ColonistByType.Add(type, buildings);
        return buildings;
    }

    internal static bool HasResearchBench(ListerBuildings lister)
    {
        var state = GetState(lister);
        if (state.ResearchBenches == null)
        {
            var benches = new List<Building>();
            var source = lister.allBuildingsColonist;
            if (source != null)
            {
                for (var i = 0; i < source.Count; i++)
                {
                    if (source[i] is Building_ResearchBench bench)
                        benches.Add(bench);
                }
            }

            state.ResearchBenches = benches;
        }

        return state.ResearchBenches.Count > 0;
    }

    /// <summary>
    /// BP-22 serve: true iff some colonist building of the precept's def
    /// carries this precept as its style source. Matches the verified
    /// vanilla lambda (Building + StyleSourcePrecept == parent + player
    /// faction; the colonist index already implies the faction and the
    /// def). Null means "cannot serve, run vanilla" (null map/parent/def
    /// or index inactive), preserving vanilla's exceptions on those paths.
    /// </summary>
    internal static bool? TryBuildingPresent(IdeoBuildingPresenceDemand demand, Map map)
    {
        if (!Active || demand == null || map == null || demand.parent == null)
            return null;

        var def = demand.parent.ThingDef;
        var lister = map.listerBuildings;
        if (def == null || lister == null)
            return null;

        var buildings = GetColonistByDef(lister, def);
        for (var i = 0; i < buildings.Count; i++)
        {
            if (buildings[i].StyleSourcePrecept == demand.parent)
                return true;
        }

        return false;
    }

    private static bool IsNaturalRock(Building building)
    {
        var def = building.def;
        return def != null && def.building != null && def.building.isNaturalRock;
    }

    internal static void OnAdded(ListerBuildings lister, Building building)
    {
        if (!Active || lister == null || building == null || building.def == null)
            return;

        // Vanilla Add returns early for natural rock before touching any
        // base list, so such buildings are never in the sources either.
        if (IsNaturalRock(building))
            return;

        var state = GetState(lister);
        if (building.Faction == Faction.OfPlayer)
        {
            if (state.ColonistByDef.TryGetValue(building.def, out var byDef))
                byDef.Add(building);

            foreach (var entry in state.ColonistByGroup)
            {
                if (ThingListGroupHelper.Includes(entry.Key, building.def))
                    entry.Value.Add(building);
            }

            // Walk every ancestor (not just up to Building): OfType<T> is
            // unconstrained in 1.7, so a built list may be keyed by any
            // ancestor type of the building (Thing, object, ...).
            for (var type = building.GetType(); type != null; type = type.BaseType)
            {
                if (state.ColonistByType.TryGetValue(type, out var byType))
                    byType.Add(building);
            }

            if (state.ResearchBenches != null && building is Building_ResearchBench bench)
                state.ResearchBenches.Add(bench);
        }
        else if (state.NonColonistByDef.TryGetValue(building.def, out var nonByDef))
        {
            nonByDef.Add(building);
        }
    }

    internal static void OnRemoved(ListerBuildings lister, Building building)
    {
        if (!Active || lister == null || building == null || building.def == null)
            return;

        if (IsNaturalRock(building))
            return;

        var state = GetState(lister);
        if (building.Faction == Faction.OfPlayer)
        {
            if (state.ColonistByDef.TryGetValue(building.def, out var byDef))
                RemoveLast(byDef, building);

            foreach (var entry in state.ColonistByGroup)
            {
                if (ThingListGroupHelper.Includes(entry.Key, building.def))
                    RemoveLast(entry.Value, building);
            }

            for (var type = building.GetType(); type != null; type = type.BaseType)
            {
                if (state.ColonistByType.TryGetValue(type, out var byType))
                    RemoveLast(byType, building);
            }

            if (state.ResearchBenches != null && building is Building_ResearchBench bench)
                RemoveLast(state.ResearchBenches, bench);
        }
        else if (state.NonColonistByDef.TryGetValue(building.def, out var nonByDef))
        {
            RemoveLast(nonByDef, building);
        }
    }

    private static void RemoveLast(List<Building> list, Building building)
    {
        var index = list.LastIndexOf(building);
        if (index >= 0)
            list.RemoveAt(index);
    }
}

/// <summary>
/// A*12 (plan section 1.3, BP-21): completes the former buildings-index
/// feature into the full ListerBuildings surface - OfClass/OfType
/// (generic, type index), OfGroup (group index), OfDef (def index),
/// NonColonistOfDef (non-colonist def index), ColonistsHaveResearchBench,
/// ColonistsHaveBuilding(def) and ColonistsHaveBuildingWithPowerOn -
/// served from the single unified index in
/// <see cref="FishListerBuildingsIndex"/>, maintained by the single
/// Add/Remove owner of this feature. List-returning queries answer a
/// fresh copy per call instead of vanilla's shared static result buffers
/// (and instead of exposing the index lists), following the established
/// buildings-index precedent. The predicate overload of
/// ColonistsHaveBuilding is deliberately not patched: an arbitrary
/// predicate cannot be indexed exactly, so it stays vanilla.
///
/// The settings key stays "buildingsindex" (the merged feature's legacy
/// key) so existing user toggles keep their meaning. Add/Remove are
/// deliberately not claimed in PatchRegistry: FishDeepScannerCache
/// (installed by the Fish bootstrap under this mod's Harmony id) already
/// owns them there - only foreign (other-mod) owners block the install.
/// </summary>
internal sealed class FishListerBuildingsOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "buildingsindex",
        Label = "Index colonist buildings by def/group/type  (exact)",
        Description = "Lookups for whether colonists have a building of a given kind, class, group, def, research " +
                      "bench or powered building used to scan every colonist building on the map. Now one unified " +
                      "index per map (by def, group and type, plus non-colonist buildings by def) is built once " +
                      "and kept up to date on building add/remove. Exact; the arbitrary-predicate overload of " +
                      "ColonistsHaveBuilding stays vanilla.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishListerBuildings";
    private const string HarmonyId = "PortablePerformance.Main";

    private static int telemetrySlot = -1;
    private static bool installed;

    // Probe-only counters for the generic-routing probe (BP-13 pattern).
    private static bool probeActive;
    private static int probeHits;

    private static bool Enabled()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
    }

    private static bool EnabledOnMainThread()
        => Enabled() && UnityData.IsInMainThread;

    private static void Off(string reason)
    {
        Diagnostics.SetAdvancedStatus(Def.Key, "Off: " + reason);
    }

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; unified ListerBuildings index (already installed).");
            return;
        }

        if (!Enabled())
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var ofClass = StrictGenericEnumerable(nameof(ListerBuildings.AllBuildingsColonistOfClass), requireBuilding: true);
        var ofType = StrictGenericEnumerable(nameof(ListerBuildings.AllColonistBuildingsOfType), requireBuilding: false);
        var ofGroup = StrictMethod(
            nameof(ListerBuildings.AllBuildingsColonistOfGroup),
            typeof(List<Building>), typeof(ThingRequestGroup));
        var ofDef = StrictMethod(
            nameof(ListerBuildings.AllBuildingsColonistOfDef), typeof(List<Building>), typeof(ThingDef));
        var nonOfDef = StrictMethod(
            nameof(ListerBuildings.AllBuildingsNonColonistOfDef),
            typeof(IEnumerable<Building>), typeof(ThingDef));
        var haveBench = StrictMethod(
            nameof(ListerBuildings.ColonistsHaveResearchBench), typeof(bool));
        var haveDef = StrictMethod(
            nameof(ListerBuildings.ColonistsHaveBuilding), typeof(bool), typeof(ThingDef));
        var havePower = StrictMethod(
            nameof(ListerBuildings.ColonistsHaveBuildingWithPowerOn), typeof(bool), typeof(ThingDef));
        var add = StrictMethod(nameof(ListerBuildings.Add), typeof(void), typeof(Building));
        var remove = StrictMethod(nameof(ListerBuildings.Remove), typeof(void), typeof(Building));

        if (ofClass == null || ofType == null || ofGroup == null || ofDef == null || nonOfDef == null
            || haveBench == null || haveDef == null || havePower == null || add == null || remove == null)
        {
            Off("a ListerBuildings query/Add/Remove did not resolve to the exact 1.7 signature " +
                "(OfClass<T>/OfType<T>/OfGroup/OfDef/NonColonistOfDef/HaveResearchBench/HaveBuilding(def)/" +
                "HaveBuildingWithPowerOn/Add/Remove).");
            Log.Warning("[Portable Performance] a ListerBuildings target did not resolve to the exact 1.7 " +
                "signature; the unified buildings index was not installed (SKIP-DOCUMENTADO, BP-21).");
            return;
        }

        var methods = new MethodBase[]
        {
            ofClass, ofType, ofGroup, ofDef, nonOfDef, haveBench, haveDef, havePower, add, remove,
        };
        foreach (var method in methods)
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Off($"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}");
                return;
            }
        }

        // Add/Remove are deliberately not claimed: FishDeepScannerCache
        // already owns them in PatchRegistry (see the class doc). Every
        // query method is claimed exclusively.
        var queries = new MethodBase[]
        {
            ofClass, ofType, ofGroup, ofDef, nonOfDef, haveBench, haveDef, havePower,
        };
        foreach (var method in queries)
        {
            if (!PatchRegistry.TryClaim(method, Owner, PatchCategory.Cache))
            {
                Off($"{method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch.");
                return;
            }
        }

        FishListerBuildingsIndex.Activate();
        telemetrySlot = Telemetry.Register(Def.Key);

        harmony.Patch(ofDef,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(AllBuildingsColonistOfDefPrefix)));
        harmony.Patch(haveDef,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(ColonistsHaveBuildingPrefix)));
        harmony.Patch(havePower,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(ColonistsHaveBuildingWithPowerOnPrefix)));
        harmony.Patch(ofGroup,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(AllBuildingsColonistOfGroupPrefix)));
        harmony.Patch(nonOfDef,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(AllBuildingsNonColonistOfDefPrefix)));
        harmony.Patch(haveBench,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(ColonistsHaveResearchBenchPrefix)));
        harmony.Patch(add,
            postfix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(AddPostfix)));
        harmony.Patch(remove,
            prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(RemovePrefix)));

        var genericsPatched = TryPatchGenerics(harmony, ofClass, ofType)
            && ProbeRouting(harmony, ofClass, ofType);
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key, genericsPatched
            ? "Installed; unified per-map index by def/group/type + research benches, maintained on add/remove."
            : "Installed (non-generic queries only); the generic OfClass/OfType patches did not patch/route and " +
              "were removed - those two forms stay vanilla (see WARN in the log).");
    }

    private static void Reset()
    {
        installed = false;
        Volatile.Write(ref probeActive, false);
        Volatile.Write(ref probeHits, 0);
        FishListerBuildingsIndex.Deactivate();

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    private static bool TryPatchGenerics(Harmony harmony, MethodInfo ofClass, MethodInfo ofType)
    {
        try
        {
            harmony.Patch(ofClass,
                prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(AllBuildingsColonistOfClassPrefix)));
        }
        catch (Exception ex)
        {
            Log.Warning("[Portable Performance] AllBuildingsColonistOfClass<T> was not patched: " + ex.Message +
                " (SKIP-DOCUMENTADO generics, BP-21; the non-generic queries stay installed.)");
            return false;
        }

        try
        {
            harmony.Patch(ofType,
                prefix: new HarmonyMethod(typeof(FishListerBuildingsOptimization), nameof(AllColonistBuildingsOfTypePrefix)));
        }
        catch (Exception ex)
        {
            try { harmony.Unpatch(ofClass, HarmonyPatchType.Prefix, HarmonyId); } catch { }
            Log.Warning("[Portable Performance] AllColonistBuildingsOfType<T> was not patched: " + ex.Message +
                " (SKIP-DOCUMENTADO generics, BP-21; the non-generic queries stay installed.)");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Proves the patched generic definitions actually route closed
    /// instantiations (BP-13 pattern, probed with Building on an empty
    /// probe lister). Any failure removes both generic patches; the
    /// non-generic queries stay installed.
    /// </summary>
    private static bool ProbeRouting(Harmony harmony, MethodInfo ofClass, MethodInfo ofType)
    {
        bool routed;
        try
        {
            Volatile.Write(ref probeActive, true);
            routed = ProbeGeneric(ofClass) && ProbeGeneric(ofType);
        }
        catch (Exception ex)
        {
            Log.Warning("[Portable Performance] buildingsindex routing probe threw: " + ex.Message);
            routed = false;
        }
        finally
        {
            Volatile.Write(ref probeActive, false);
        }

        if (routed)
            return true;

        try { harmony.Unpatch(ofClass, HarmonyPatchType.Prefix, HarmonyId); } catch { }
        try { harmony.Unpatch(ofType, HarmonyPatchType.Prefix, HarmonyId); } catch { }
        Log.Warning("[Portable Performance] ListerBuildings generic queries: the generic definition patch did " +
            "not route closed instantiations through the probe (Building); both generic patches were removed " +
            "and vanilla runs untouched for OfClass/OfType (SKIP-DOCUMENTADO generics, BP-21).");
        return false;
    }

    private static bool ProbeGeneric(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(Building));
        var probe = new ListerBuildings();
        var before = Volatile.Read(ref probeHits);
        var result = closed.Invoke(probe, null) as IEnumerable<Building>;
        if (result == null || Volatile.Read(ref probeHits) <= before)
            return false;

        var count = 0;
        foreach (var _ in result)
            count++;
        return count == 0;
    }

    private static bool CanServe(ListerBuildings lister, ThingDef def)
        => lister != null
            && def != null
            && lister.allBuildingsColonist != null
            && EnabledOnMainThread();

    private static bool CanServeGroup(ListerBuildings lister)
        => lister != null
            && lister.allBuildingsColonist != null
            && EnabledOnMainThread();

    private static List<T> CopyTyped<T>(List<Building> buildings)
    {
        var copy = new List<T>(buildings.Count);
        for (var i = 0; i < buildings.Count; i++)
            copy.Add((T)(object)buildings[i]);
        return copy;
    }

    public static bool AllBuildingsColonistOfDefPrefix(
        ListerBuildings __instance, ThingDef __0, ref List<Building> __result)
    {
        if (!CanServe(__instance, __0))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        // A new list per call: callers may hold onto the result across other
        // queries, so it must not be a shared buffer or the index itself.
        Telemetry.Hit(telemetrySlot);
        __result = new List<Building>(FishListerBuildingsIndex.GetColonistByDef(__instance, __0));
        return false;
    }

    public static bool ColonistsHaveBuildingPrefix(
        ListerBuildings __instance, ThingDef __0, ref bool __result)
    {
        if (!CanServe(__instance, __0))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = FishListerBuildingsIndex.GetColonistByDef(__instance, __0).Count > 0;
        return false;
    }

    public static bool ColonistsHaveBuildingWithPowerOnPrefix(
        ListerBuildings __instance, ThingDef __0, ref bool __result)
    {
        if (!CanServe(__instance, __0))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var buildings = FishListerBuildingsIndex.GetColonistByDef(__instance, __0);
        for (var i = 0; i < buildings.Count; i++)
        {
            var compPowerTrader = buildings[i].TryGetComp<CompPowerTrader>();
            if (compPowerTrader != null && !compPowerTrader.PowerOn)
                continue;

            Telemetry.Hit(telemetrySlot);
            __result = true;
            return false;
        }

        Telemetry.Hit(telemetrySlot);
        __result = false;
        return false;
    }

    public static bool AllBuildingsColonistOfGroupPrefix(
        ListerBuildings __instance, ThingRequestGroup __0, ref List<Building> __result)
    {
        if (!CanServeGroup(__instance))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = new List<Building>(FishListerBuildingsIndex.GetColonistByGroup(__instance, __0));
        return false;
    }

    public static bool AllBuildingsNonColonistOfDefPrefix(
        ListerBuildings __instance, ThingDef __0, ref IEnumerable<Building> __result)
    {
        if (__instance == null || __0 == null || __instance.allBuildingsNonColonist == null
            || !EnabledOnMainThread())
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = new List<Building>(FishListerBuildingsIndex.GetNonColonistByDef(__instance, __0));
        return false;
    }

    public static bool ColonistsHaveResearchBenchPrefix(
        ListerBuildings __instance, ref bool __result)
    {
        if (!CanServeGroup(__instance))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = FishListerBuildingsIndex.HasResearchBench(__instance);
        return false;
    }

    // Verified 1.7.5028 iterator bodies: both generic forms filter
    // allBuildingsColonist with isinst T - exactly the type index, except
    // for interface T, which falls back to vanilla above.
    public static bool AllBuildingsColonistOfClassPrefix<T>(
        ListerBuildings __instance, ref IEnumerable<T> __result)
    {
        var probing = Volatile.Read(ref probeActive);
        if (probing)
            Interlocked.Increment(ref probeHits);

        if (__instance == null || __instance.allBuildingsColonist == null
            || !(probing || EnabledOnMainThread()))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var buildings = FishListerBuildingsIndex.GetColonistByType(__instance, typeof(T));
        if (buildings == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = CopyTyped<T>(buildings);
        return false;
    }

    public static bool AllColonistBuildingsOfTypePrefix<T>(
        ListerBuildings __instance, ref IEnumerable<T> __result)
        => AllBuildingsColonistOfClassPrefix<T>(__instance, ref __result);

    public static void AddPostfix(ListerBuildings __instance, Building __0)
    {
        if (__instance == null || __0 == null || __0.def == null || !EnabledOnMainThread())
            return;

        FishListerBuildingsIndex.OnAdded(__instance, __0);
    }

    public static void RemovePrefix(ListerBuildings __instance, Building __0)
    {
        if (__instance == null || __0 == null || __0.def == null || !EnabledOnMainThread())
            return;

        FishListerBuildingsIndex.OnRemoved(__instance, __0);
    }

    // Exact identity only: instance, non-static, declared on
    // ListerBuildings itself, exact return type and parameter types.
    private static MethodInfo StrictMethod(
        string name, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(ListerBuildings).GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != typeof(ListerBuildings)
                || method.IsStatic
                || method.IsGenericMethodDefinition
                || method.ReturnType != returnType)
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length != parameterTypes.Length)
                continue;

            var exact = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType != parameterTypes[i])
                {
                    exact = false;
                    break;
                }
            }

            if (exact)
                return method;
        }

        return null;
    }

    // Exact identity: generic enumerable query declared on
    // ListerBuildings itself - instance, no parameters, one generic
    // parameter, returning IEnumerable<T>. Verified constraints differ
    // per method (tmp dump l3c): OfClass<T> is T : Building, while
    // OfType<T> is unconstrained (base Object) in 1.7.5028.
    private static MethodInfo StrictGenericEnumerable(string name, bool requireBuilding)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(ListerBuildings).GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != typeof(ListerBuildings)
                || method.IsStatic
                || !method.IsGenericMethodDefinition)
            {
                continue;
            }

            var arguments = method.GetGenericArguments();
            var expectedBase = requireBuilding ? typeof(Building) : typeof(object);
            if (arguments.Length != 1 || !arguments[0].IsGenericParameter
                || arguments[0].BaseType != expectedBase
                || method.GetParameters().Length != 0
                || method.ReturnType != typeof(IEnumerable<>).MakeGenericType(arguments[0]))
            {
                continue;
            }

            return method;
        }

        return null;
    }
}

/// <summary>
/// A*13 (plan section 1.3, BP-22, depends on BP-21): serves
/// <c>IdeoBuildingPresenceDemand.BuildingPresent</c> from the unified
/// ListerBuildings index (colonist buildings by def, then the precept
/// style-source check - the verified vanilla lambda) instead of
/// materializing ThingsOfDef and scanning it. The dependency is checked
/// at runtime (<see cref="FishListerBuildingsIndex.Active"/>): while the
/// BP-21 feature is not installed, every call falls through to vanilla
/// untouched, whatever the install order was.
/// </summary>
internal sealed class IdeoBuildingPresenceOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "ideopresence",
        Label = "IdeoBuildingPresenceDemand.BuildingPresent via building index  (exact)",
        Description = "Checking whether an ideology building of a given kind is present used to collect every " +
                      "thing of that def and scan it. Now the maintained colonist-building index by def answers " +
                      "it, checking only the style-source precept. Exact; requires the buildings index feature " +
                      "(BP-21) - while that is off, this runs vanilla.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishIdeoPresence";

    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; BuildingPresent served from the buildings index (already installed).");
            return;
        }

        var buildingPresent = StrictMethod();
        if (buildingPresent == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: IdeoBuildingPresenceDemand.BuildingPresent(Map) did not match the exact expected 1.7 signature.");
            Log.Warning("[Portable Performance] IdeoBuildingPresenceDemand.BuildingPresent did not resolve to " +
                "the exact 1.7 signature; BuildingPresent stays vanilla (SKIP-DOCUMENTADO, BP-22).");
            return;
        }

        if (Compat.HasForeignOwners(buildingPresent, out var reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: IdeoBuildingPresenceDemand.BuildingPresent is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(buildingPresent, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: IdeoBuildingPresenceDemand.BuildingPresent is already owned by another local patch.");
            return;
        }

        telemetrySlot = Telemetry.Register("fish.ideopresence");
        harmony.Patch(buildingPresent,
            prefix: new HarmonyMethod(typeof(IdeoBuildingPresenceOptimization), nameof(BuildingPresentPrefix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; served from the unified buildings index while BP-21 is active, vanilla otherwise.");
    }

    private static void Reset()
    {
        installed = false;
    }

    public static bool BuildingPresentPrefix(
        IdeoBuildingPresenceDemand __instance, Map __0, ref bool __result)
    {
        if (!installed || __instance == null || __0 == null || !UnityData.IsInMainThread
            || !FishListerBuildingsIndex.Active)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var present = FishListerBuildingsIndex.TryBuildingPresent(__instance, __0);
        if (present == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = present.Value;
        return false;
    }

    // Exact identity only: BuildingPresent declared on
    // IdeoBuildingPresenceDemand itself, instance bool (Map).
    private static MethodInfo StrictMethod()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(IdeoBuildingPresenceDemand).GetMethods(flags))
        {
            if (method.Name == nameof(IdeoBuildingPresenceDemand.BuildingPresent)
                && method.DeclaringType == typeof(IdeoBuildingPresenceDemand)
                && !method.IsStatic
                && !method.IsGenericMethodDefinition
                && method.ReturnType == typeof(bool))
            {
                var parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(Map))
                    return method;
            }
        }

        return null;
    }
}

