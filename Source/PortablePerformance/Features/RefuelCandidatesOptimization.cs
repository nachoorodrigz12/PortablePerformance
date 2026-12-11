// Copyright (c) 2021 bradson, (c) 2026 Vortex (Kingfisher)
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Adapted from Kingfisher (https://github.com/realloon/Kingfisher, commit
// 7271525e464b018723abe2bc62db95906abdb176) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// WorkGiver_Refuel normally enumerates every refuelable thing on the map
/// (WorkGiver_Scanner.PotentialWorkThingsGlobal via PotentialWorkThingRequest) and lets
/// HasJobOnThing reject almost all of them. Kingfisher keeps a per-map list of things that
/// can actually be considered for auto-refuel: non-turret, spawned, unfogged,
/// allowAutoRefuel, refuelable from their current fuel level, and comp.ShouldAutoRefuelNow.
/// The list is rebuilt at most every 250 ticks and patched incrementally on spawn, despawn,
/// destroy, ConsumeFuel and Refuel events, so the candidate set follows Kingfisher exactly.
///
/// Without Prepatcher the per-map state lives in a ConditionalWeakTable keyed by Map.
/// The prefix is installed on WorkGiver_Scanner.PotentialWorkThingsGlobal (WorkGiver_Refuel
/// does not override it in 1.7) and applies only when the scanner's exact type is
/// WorkGiver_Refuel: the turret giver and any subclass run vanilla, because Kingfisher's
/// candidate filter excludes Building_Turrets and would starve WorkGiver_Refuel_Turret.
/// </summary>
internal sealed class RefuelCandidatesOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "refuelcand",
        Label = "Cache refuel work candidates per map  (exact)",
        Description = "The refuel work checker used to scan every refuelable thing on the map for every pawn and " +
                      "reject almost all of them. Now a per-map candidate list is maintained, rebuilt at most " +
                      "every 250 ticks and updated when things spawn, despawn, are destroyed or consume/refuel fuel.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(RefuelCandidatesOptimization);
    private const int RebuildIntervalTicks = 250;

    private sealed class State
    {
        internal readonly HashSet<Thing> CandidateSet = new HashSet<Thing>();
        internal readonly List<Thing> Candidates = new List<Thing>();
        internal int LastRebuildTick = -99999;
        internal bool Building;
    }

    private static ConditionalWeakTable<Map, State> caches = new ConditionalWeakTable<Map, State>();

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

    private static bool IsExact(
        MethodInfo method, Type returnType, bool isStatic, params Type[] parameterTypes)
    {
        if (method == null || method.IsStatic != isStatic || method.ReturnType != returnType)
            return false;

        var parameters = method.GetParameters();
        if (parameters.Length != parameterTypes.Length)
            return false;

        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType != parameterTypes[i])
                return false;
        }

        return true;
    }

    private static void Install(Harmony harmony)
    {
        if (!Enabled())
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var potential = AccessTools.Method(
            typeof(WorkGiver_Scanner),
            nameof(WorkGiver_Scanner.PotentialWorkThingsGlobal),
            new[] { typeof(Pawn) });
        var potentialRefuel = AccessTools.Method(
            typeof(WorkGiver_Refuel),
            nameof(WorkGiver_Scanner.PotentialWorkThingsGlobal),
            new[] { typeof(Pawn) });
        var postSpawn = AccessTools.Method(
            typeof(CompRefuelable),
            nameof(CompRefuelable.PostSpawnSetup),
            new[] { typeof(bool) });
        var postDestroy = AccessTools.Method(
            typeof(CompRefuelable),
            nameof(CompRefuelable.PostDestroy),
            new[] { typeof(DestroyMode), typeof(Map) });
        var consumeFuelCandidates = AccessTools.GetDeclaredMethods(typeof(CompRefuelable))
            .Where(method => method.Name == nameof(CompRefuelable.ConsumeFuel)
                && !method.IsStatic
                && method.ReturnType == typeof(void))
            .ToArray();
        var consumeFuel = consumeFuelCandidates.Length == 1 ? consumeFuelCandidates[0] : null;
        var refuelFloat = AccessTools.Method(
            typeof(CompRefuelable),
            nameof(CompRefuelable.Refuel),
            new[] { typeof(float) });
        var refuelThings = AccessTools.Method(
            typeof(CompRefuelable),
            nameof(CompRefuelable.Refuel),
            new[] { typeof(List<Thing>) });

        if (potential == null
            || potential.DeclaringType != typeof(WorkGiver_Scanner)
            || !IsExact(potential, typeof(IEnumerable<Thing>), false, typeof(Pawn))
            // WorkGiver_Refuel must use the scanner implementation; patching the scanner
            // base would never run for an override declared on the refuel giver.
            || potentialRefuel == null
            || potentialRefuel.DeclaringType != typeof(WorkGiver_Scanner)
            || postSpawn == null
            || postSpawn.DeclaringType != typeof(CompRefuelable)
            || !IsExact(postSpawn, typeof(void), false, typeof(bool))
            || postDestroy == null
            || postDestroy.DeclaringType != typeof(CompRefuelable)
            || !IsExact(postDestroy, typeof(void), false, typeof(DestroyMode), typeof(Map))
            || consumeFuel == null
            || refuelFloat == null
            || refuelFloat.DeclaringType != typeof(CompRefuelable)
            || !IsExact(refuelFloat, typeof(void), false, typeof(float))
            || refuelThings == null
            || refuelThings.DeclaringType != typeof(CompRefuelable)
            || !IsExact(refuelThings, typeof(void), false, typeof(List<Thing>)))
        {
            Off("WorkGiver_Scanner.PotentialWorkThingsGlobal or a CompRefuelable "
                + "lifecycle hook did not resolve to the exact 1.7 signature.");
            return;
        }

        var methods = new MethodBase[]
        {
            potential, postSpawn, postDestroy, consumeFuel, refuelFloat, refuelThings,
        };
        foreach (var method in methods)
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Off($"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}");
                return;
            }
        }

        foreach (var method in methods)
        {
            if (!PatchRegistry.TryClaim(method, Owner))
            {
                Off($"{method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch.");
                return;
            }
        }

        caches = new ConditionalWeakTable<Map, State>();

        harmony.Patch(potential,
            prefix: new HarmonyMethod(typeof(RefuelCandidatesOptimization), nameof(Prefix)));
        harmony.Patch(postSpawn,
            postfix: new HarmonyMethod(typeof(RefuelCandidatesOptimization), nameof(PostSpawnPostfix)));
        // L7.5a/A3: no wide patch on the ThingComp.PostDeSpawn base (it ran for every comp
        // and auto-offed when another mod patched the hook). Despawn/destroy removal comes
        // from the thing-event bus instead; the specific CompRefuelable.PostDestroy prefix
        // below is kept. Subscriptions are idempotent in the bus and dropped in Reset.
        FishThingEvents.DeSpawned += OnThingRemovedFromBus;
        FishThingEvents.Destroyed += OnThingRemovedFromBus;
        harmony.Patch(postDestroy,
            prefix: new HarmonyMethod(typeof(RefuelCandidatesOptimization), nameof(PostDestroyPrefix)));
        harmony.Patch(consumeFuel,
            postfix: new HarmonyMethod(typeof(RefuelCandidatesOptimization), nameof(ConsumeFuelPostfix)));
        harmony.Patch(refuelFloat,
            postfix: new HarmonyMethod(typeof(RefuelCandidatesOptimization), nameof(RefuelFloatPostfix)));
        harmony.Patch(refuelThings,
            postfix: new HarmonyMethod(typeof(RefuelCandidatesOptimization), nameof(RefuelThingsPostfix)));

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-map refuel candidates rebuilt every 250 ticks and on spawn/despawn/destroy/fuel events.");
    }

    private static void Reset()
    {
        FishThingEvents.DeSpawned -= OnThingRemovedFromBus;
        FishThingEvents.Destroyed -= OnThingRemovedFromBus;
        caches = new ConditionalWeakTable<Map, State>();

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    private static State GetState(Map map)
        => caches.GetValue(map, static _ => new State());

    private static List<Thing> CandidatesFor(Map map, State state)
    {
        var currentTick = Find.TickManager.TicksGame;
        if (currentTick < state.LastRebuildTick
            || currentTick - state.LastRebuildTick >= RebuildIntervalTicks)
        {
            Rebuild(map, state, currentTick);
        }

        return state.Candidates;
    }

    private static void Rebuild(Map map, State state, int currentTick)
    {
        state.Building = true;
        try
        {
            state.CandidateSet.Clear();
            state.Candidates.Clear();

            var refuelables = map.listerThings.ThingsInGroup(ThingRequestGroup.Refuelable);
            for (var i = 0; i < refuelables.Count; i++)
            {
                var thing = refuelables[i];
                var comp = thing.TryGetComp<CompRefuelable>();
                if (comp == null)
                    continue;

                if (!PotentiallyNeedsAutoRefuel(thing, comp))
                    continue;

                state.CandidateSet.Add(thing);
                state.Candidates.Add(thing);
            }

            state.LastRebuildTick = currentTick;
        }
        finally
        {
            state.Building = false;
        }
    }

    private static void NotifyPotentialStateChanged(CompRefuelable comp)
    {
        var parent = comp.parent;
        if (parent == null || !parent.Spawned)
            return;

        var map = parent.Map;
        if (map == null)
            return;

        var state = GetState(map);
        // A rebuild in flight is authoritative for this tick; the periodic rebuild
        // (at most 250 ticks) picks up anything skipped here.
        if (state.Building)
            return;

        UpdateCandidate(parent, comp, state);
    }

    private static void NotifyFuelConsumed(CompRefuelable comp)
    {
        var parent = comp.parent;
        if (parent == null || !parent.Spawned || comp.FuelPercentOfTarget > comp.Props.autoRefuelPercent)
            return;

        var map = parent.Map;
        if (map == null)
            return;

        var state = GetState(map);
        if (state.Building)
            return;

        UpdateCandidate(parent, comp, state);
    }

    private static void NotifyRemoved(CompRefuelable comp, Map map)
    {
        if (map == null)
            return;

        var parent = comp.parent;
        if (parent == null)
            return;

        var state = GetState(map);
        if (state.Building)
            return;

        if (state.CandidateSet.Remove(parent))
            state.Candidates.Remove(parent);
    }

    private static void UpdateCandidate(Thing thing, CompRefuelable comp, State state)
    {
        if (PotentiallyNeedsAutoRefuel(thing, comp))
        {
            if (state.CandidateSet.Add(thing))
                state.Candidates.Add(thing);

            return;
        }

        if (state.CandidateSet.Remove(thing))
            state.Candidates.Remove(thing);
    }

    private static bool PotentiallyNeedsAutoRefuel(Thing thing, CompRefuelable comp)
    {
        if (thing is Building_Turret || !thing.Spawned || thing.Fogged())
            return false;

        if (!comp.allowAutoRefuel)
            return false;

        if (comp.FuelPercentOfMax > 0f && !comp.Props.allowRefuelIfNotEmpty)
            return false;

        return comp.ShouldAutoRefuelNow;
    }

    public static bool Prefix(WorkGiver_Scanner __instance, Pawn __0, ref IEnumerable<Thing> __result)
    {
        // Exact-type gate: Kingfisher's filter excludes turrets, so the turret giver and
        // WorkGiver_Refuel subclasses keep the vanilla enumeration.
        if (__instance == null
            || __0 == null
            || __instance.GetType() != typeof(WorkGiver_Refuel)
            || !EnabledOnMainThread())
            return true;

        var map = __0.Map;
        if (map == null)
            return true;

        var state = GetState(map);
        if (state.Building)
            return true;

        __result = CandidatesFor(map, state);
        return false;
    }

    public static void PostSpawnPostfix(CompRefuelable __instance)
    {
        if (__instance == null || !EnabledOnMainThread())
            return;

        NotifyPotentialStateChanged(__instance);
    }

    // L7.5a/A3: bus handler for DeSpawned/Destroyed. Only things carrying a
    // CompRefuelable can be candidates, and removal is single-shot: the
    // CandidateSet.Remove result gates the list removal, so a thing seen by
    // both DeSpawned and Destroyed (or by the CompRefuelable.PostDestroy
    // prefix kept above) is never removed twice. By the time the bus fires
    // the thing's Map is already gone, so every map state is probed; states
    // are keyed by Map in a ConditionalWeakTable and a missing state is a
    // no-op, while a rebuild in flight stays authoritative for this tick.
    private static void OnThingRemovedFromBus(Thing thing)
    {
        if (thing == null || !EnabledOnMainThread())
            return;
        if (thing.TryGetComp<CompRefuelable>() == null)
            return;

        var maps = Current.Game?.Maps;
        if (maps == null)
            return;

        for (var i = 0; i < maps.Count; i++)
        {
            if (caches.TryGetValue(maps[i], out var state) && !state.Building
                && state.CandidateSet.Remove(thing))
            {
                state.Candidates.Remove(thing);
            }
        }
    }

    public static void PostDestroyPrefix(CompRefuelable __instance, Map __1)
    {
        if (__instance == null || !EnabledOnMainThread())
            return;

        NotifyRemoved(__instance, __1);
    }

    public static void ConsumeFuelPostfix(CompRefuelable __instance)
    {
        if (__instance == null || !EnabledOnMainThread())
            return;

        NotifyFuelConsumed(__instance);
    }

    public static void RefuelFloatPostfix(CompRefuelable __instance)
    {
        if (__instance == null || !EnabledOnMainThread())
            return;

        NotifyPotentialStateChanged(__instance);
    }

    public static void RefuelThingsPostfix(CompRefuelable __instance)
    {
        if (__instance == null || !EnabledOnMainThread())
            return;

        NotifyPotentialStateChanged(__instance);
    }
}
