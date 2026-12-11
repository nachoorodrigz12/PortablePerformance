// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

internal static class FishCellGridOptimizations
{
    private const string Owner = "FishCellGridOptimizations";

    private sealed class SpatialCellCache
    {
        internal readonly FishCacheEngine.CellGrid<int> ItemCounts;
        internal readonly FishCacheEngine.BitCellGrid ItemCountInitialized;
        internal readonly FishCacheEngine.CellGrid<int> StorageBlockerCounts;
        internal readonly FishCacheEngine.BitCellGrid StorageBlockerInitialized;
        internal readonly HashSet<int> InitializingItemCells = new();
        internal readonly HashSet<int> InitializingBlockerCells = new();

        internal SpatialCellCache(Map map, bool cacheItemCounts, bool cacheStorageBlockers)
        {
            if (cacheItemCounts)
            {
                ItemCounts = new FishCacheEngine.CellGrid<int>(map);
                ItemCountInitialized = new FishCacheEngine.BitCellGrid(map);
            }

            if (cacheStorageBlockers)
            {
                StorageBlockerCounts = new FishCacheEngine.CellGrid<int>(map);
                StorageBlockerInitialized = new FishCacheEngine.BitCellGrid(map);
            }
        }
    }

    private struct GridMutationState
    {
        internal SpatialCellCache Cache;
        internal int CellIndex;
        internal bool HasCache;
        internal bool ItemRelevant;
        internal bool BlockerRelevant;
        internal bool ItemInitialized;
        internal bool BlockerInitialized;
        internal bool ItemWasPresent;
        internal bool BlockerWasPresent;
        // BP-32 (FishStorageDistrict): presence snapshot for the district
        // index, captured independently of the cell caches above. Only set
        // while the district feature is active and the thing is storable.
        internal bool DistrictCaptured;
        internal bool DistrictWasPresent;
    }

    private static MethodBase itemCountTarget;
    private static MethodBase noStorageBlockersTarget;
    private static MethodBase registerTarget;
    private static MethodBase deregisterTarget;
    private static readonly FieldInfo gridMapField = AccessTools.Field(typeof(ThingGrid), "map");
    private static CompatibilityGuard itemCountCompatibility;
    private static CompatibilityGuard storageBlockerCompatibility;
    private static bool itemCountsActive;
    private static bool storageBlockersActive;
    private static int structuralInvalidations;
    private static int itemCountsSlot = -1;
    private static int storageBlockersSlot = -1;

    internal static void Install(Harmony harmony)
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null)
            return;

        itemCountsActive = settings.EnableFishCellItemCounts;
        storageBlockersActive = settings.EnableFishStorageBlockerGrid;

        if (!itemCountsActive)
            Diagnostics.MarkFishCellItemCountsDisabled();
        if (!storageBlockersActive)
            Diagnostics.MarkFishStorageBlockersDisabled();
        if (!itemCountsActive && !storageBlockersActive)
            return;

        itemCountTarget = FindExactMethod(
            typeof(GridsUtility),
            nameof(GridsUtility.GetItemCount),
            typeof(int),
            true,
            typeof(IntVec3),
            typeof(Map));
        noStorageBlockersTarget = FindExactMethod(
            AccessTools.TypeByName("RimWorld.StoreUtility"),
            "NoStorageBlockersIn",
            typeof(bool),
            true,
            typeof(IntVec3),
            typeof(Map),
            typeof(Thing));
        registerTarget = FindExactMethod(
            typeof(ThingGrid),
            "RegisterInCell",
            typeof(void),
            false,
            typeof(Thing),
            typeof(IntVec3));
        deregisterTarget = FindExactMethod(
            typeof(ThingGrid),
            "DeregisterInCell",
            typeof(void),
            false,
            typeof(Thing),
            typeof(IntVec3));

        if (itemCountsActive)
        {
            if (itemCountTarget == null)
            {
                itemCountsActive = false;
                Diagnostics.MarkFishCellItemCountsSkipped(
                    "GridsUtility.GetItemCount(IntVec3, Map) did not match the exact 1.7 signature.");
            }
            else if (Compat.HasForeignOwners(itemCountTarget, out var reason)
                || !PatchRegistry.TryClaim(itemCountTarget, Owner, PatchCategory.Cache))
            {
                itemCountsActive = false;
                Diagnostics.MarkFishCellItemCountsSkipped(
                    "GetItemCount is already patched or owned by another Harmony mod: " + reason);
            }
        }

        if (storageBlockersActive)
        {
            if (noStorageBlockersTarget == null)
            {
                storageBlockersActive = false;
                Diagnostics.MarkFishStorageBlockersSkipped(
                    "StoreUtility.NoStorageBlockersIn(IntVec3, Map, Thing) did not match the exact 1.7 signature.");
            }
            else if (Compat.HasForeignOwners(noStorageBlockersTarget, out var reason)
                || !PatchRegistry.TryClaim(noStorageBlockersTarget, Owner, PatchCategory.Cache))
            {
                storageBlockersActive = false;
                Diagnostics.MarkFishStorageBlockersSkipped(
                    "NoStorageBlockersIn is already patched or owned by another Harmony mod: " + reason);
            }
        }

        if (!itemCountsActive && !storageBlockersActive)
            return;

        if (registerTarget == null || deregisterTarget == null)
        {
            DisableForMutationHookFailure(
                "ThingGrid.RegisterInCell/DeregisterInCell did not match their exact 1.7 signatures.");
            return;
        }

        if (Compat.HasForeignOwners(registerTarget, out var mutationOwner)
            || Compat.HasForeignOwners(deregisterTarget, out mutationOwner))
        {
            DisableForMutationHookFailure("A ThingGrid mutation hook has another Harmony owner: " + mutationOwner);
            return;
        }

        if (!PatchRegistry.TryClaim(registerTarget, Owner, PatchCategory.Cache)
            || !PatchRegistry.TryClaim(deregisterTarget, Owner, PatchCategory.Cache))
        {
            DisableForMutationHookFailure("A ThingGrid mutation hook is already claimed by another local patch.");
            return;
        }

        var mutationMethods = new[] { registerTarget, deregisterTarget };
        if (itemCountsActive)
            itemCountCompatibility = Compat.GetGuard(Owner + ".ItemCounts", itemCountTarget, mutationMethods[0], mutationMethods[1]);
        if (storageBlockersActive)
            storageBlockerCompatibility = Compat.GetGuard(
                Owner + ".StorageBlockers",
                noStorageBlockersTarget,
                mutationMethods[0],
                mutationMethods[1]);

        if (itemCountsActive)
        {
            itemCountsSlot = Telemetry.Register("fish.cellitemcounts");
            harmony.Patch(
                itemCountTarget,
                prefix: new HarmonyMethod(typeof(FishCellGridOptimizations), nameof(GetItemCountPrefix)));
            Diagnostics.MarkFishCellItemCountsAvailable();
        }

        if (storageBlockersActive)
        {
            storageBlockersSlot = Telemetry.Register("fish.storageblockers");
            harmony.Patch(
                noStorageBlockersTarget,
                prefix: new HarmonyMethod(typeof(FishCellGridOptimizations), nameof(NoStorageBlockersPrefix)));
            Diagnostics.MarkFishStorageBlockersAvailable();
        }

        var registerPrefix = new HarmonyMethod(typeof(FishCellGridOptimizations), nameof(RegisterPrefix));
        var registerPostfix = new HarmonyMethod(typeof(FishCellGridOptimizations), nameof(RegisterPostfix));
        var deregisterPrefix = new HarmonyMethod(typeof(FishCellGridOptimizations), nameof(DeregisterPrefix));
        var deregisterPostfix = new HarmonyMethod(typeof(FishCellGridOptimizations), nameof(DeregisterPostfix));
        harmony.Patch(registerTarget, prefix: registerPrefix, postfix: registerPostfix);
        harmony.Patch(deregisterTarget, prefix: deregisterPrefix, postfix: deregisterPostfix);
    }

    internal static void Invalidate()
    {
        FishCacheEngine.ByMap<SpatialCellCache>.Clear();
    }

    private static MethodBase FindExactMethod(
        Type type,
        string name,
        Type returnType,
        bool isStatic,
        params Type[] parameterTypes)
    {
        if (type == null)
            return null;

        var candidates = type
            .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.DeclaredOnly)
            .Where(method => method.Name == name
                && method.ReturnType == returnType
                && method.IsStatic == isStatic
                && method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameterTypes))
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static void DisableForMutationHookFailure(string reason)
    {
        if (itemCountsActive)
        {
            itemCountsActive = false;
            Diagnostics.MarkFishCellItemCountsSkipped(reason);
        }

        if (storageBlockersActive)
        {
            storageBlockersActive = false;
            Diagnostics.MarkFishStorageBlockersSkipped(reason);
        }
    }

    private static SpatialCellCache CreateCache(Map map)
    {
        var settings = PortablePerformanceMod.Settings;
        return new SpatialCellCache(
            map,
            settings != null && settings.EnableFishCellItemCounts,
            settings != null && settings.EnableFishStorageBlockerGrid);
    }

    private static bool GetItemCountPrefix(IntVec3 __0, Map __1, ref int __result)
    {
        if (!itemCountsActive || !CanUseCache(__1, __0, false))
        {
            if (itemCountsActive)
                Telemetry.Miss(itemCountsSlot);
            return true;
        }

        if (!TryGetCellCount(__1, __0, false, out var count))
        {
            Telemetry.Miss(itemCountsSlot);
            return true;
        }

        Telemetry.Hit(itemCountsSlot);
        __result = count;
        return false;
    }

    private static bool NoStorageBlockersPrefix(IntVec3 __0, Map __1, Thing __2, ref bool __result)
    {
        if (!storageBlockersActive || !CanUseCache(__1, __0, true))
        {
            if (storageBlockersActive)
                Telemetry.Miss(storageBlockersSlot);
            return true;
        }

        if (!TryGetCellCount(__1, __0, true, out var blockerCount))
        {
            Telemetry.Miss(storageBlockersSlot);
            return true;
        }

        if (blockerCount > 0)
        {
            Telemetry.Hit(storageBlockersSlot);
            __result = false;
            return false;
        }

        if (itemCountsActive && !CanUseCache(__1, __0, false))
        {
            Telemetry.Miss(storageBlockersSlot);
            return true;
        }

        int itemCount;
        if (itemCountsActive)
        {
            if (!TryGetCellCount(__1, __0, false, out itemCount))
            {
                Telemetry.Miss(storageBlockersSlot);
                return true;
            }
        }
        else
        {
            itemCount = GridsUtility.GetItemCount(__0, __1);
        }

        if (itemCount < __0.GetMaxItemsAllowedInCell(__1))
        {
            Telemetry.Hit(storageBlockersSlot);
            __result = true;
            return false;
        }

        var thingsAtCell = __1.thingGrid.ThingsListAt(__0);
        for (var index = 0; index < thingsAtCell.Count; index++)
        {
            var thingAtCell = thingsAtCell[index];
            if (thingAtCell.stackCount < thingAtCell.def.stackLimit
                && thingAtCell.CanStackWith(__2)
                && thingAtCell.def.EverStorable(false))
            {
                Telemetry.Hit(storageBlockersSlot);
                __result = true;
                return false;
            }
        }

        Telemetry.Hit(storageBlockersSlot);
        __result = false;
        return false;
    }

    private static bool CanUseCache(Map map, IntVec3 cell, bool blockers)
    {
        if (!UnityData.IsInMainThread)
        {
            // A worker touched a cell query: that cell's counts are now
            // unreliable, but the rest of the map cache is fine. Mark only the
            // cell (targeted), instead of dropping the whole map cache.
            if (IsInBounds(map, cell))
                MarkCellUninitializedIfCached(map, cell);
            return false;
        }

        var guard = blockers ? storageBlockerCompatibility : itemCountCompatibility;
        if (guard == null)
            return false;
        if (guard.Allows(out var reason))
            return true;

        if (blockers)
            Diagnostics.MarkFishStorageBlockersSkipped(reason ?? "The storage-blocker compatibility guard could not complete.");
        else
            Diagnostics.MarkFishCellItemCountsSkipped(reason ?? "The item-count compatibility guard could not complete.");
        return false;
    }

    private static bool TryGetCellCount(Map map, IntVec3 cell, bool blockers, out int count)
    {
        if (!IsInBounds(map, cell))
        {
            count = 0;
            return false;
        }

        if (!FishCacheEngine.ByMap<SpatialCellCache>.TryGetOrCreate(map, CreateCache, out var cache))
        {
            count = 0;
            return false;
        }

        var grid = blockers ? cache.StorageBlockerCounts : cache.ItemCounts;
        var initialized = blockers ? cache.StorageBlockerInitialized : cache.ItemCountInitialized;
        var initializing = blockers ? cache.InitializingBlockerCells : cache.InitializingItemCells;
        if (grid == null || initialized == null)
        {
            count = 0;
            return false;
        }

        var index = map.cellIndices.CellToIndex(cell);
        if (initialized[index])
        {
            count = grid[index];
            return true;
        }

        if (!initializing.Add(index))
        {
            count = 0;
            return false;
        }

        try
        {
            count = CountThingsAtCell(map, cell, blockers);
            grid[index] = count;
            initialized[index] = true;
            return true;
        }
        finally
        {
            initializing.Remove(index);
        }
    }

    private static int CountThingsAtCell(Map map, IntVec3 cell, bool blockers)
    {
        var thingsAtCell = map.thingGrid.ThingsListAt(cell);
        var count = 0;
        for (var index = 0; index < thingsAtCell.Count; index++)
        {
            var thing = thingsAtCell[index];
            if (blockers ? IsStorageBlocker(thing.def) : thing.def.category == ThingCategory.Item)
                count++;
        }

        return count;
    }

    private static bool IsStorageBlocker(ThingDef def)
        => (def.entityDefToBuild != null && def.entityDefToBuild.passability != 0)
            || (def.passability != 0
                && def.surfaceType == SurfaceType.None
                && def.category != ThingCategory.Item);

    private static void RegisterPrefix(ThingGrid __instance, Thing __0, IntVec3 __1, out GridMutationState __state)
        => __state = CaptureMutationState(__instance, __0, __1);

    private static void RegisterPostfix(ThingGrid __instance, Thing __0, IntVec3 __1, GridMutationState __state)
        => UpdateAfterMutation(__instance, __0, __1, __state, true);

    private static void DeregisterPrefix(ThingGrid __instance, Thing __0, IntVec3 __1, out GridMutationState __state)
        => __state = CaptureMutationState(__instance, __0, __1);

    private static void DeregisterPostfix(ThingGrid __instance, Thing __0, IntVec3 __1, GridMutationState __state)
        => UpdateAfterMutation(__instance, __0, __1, __state, false);

    private static GridMutationState CaptureMutationState(ThingGrid grid, Thing thing, IntVec3 cell)
    {
        var map = (Map)gridMapField.GetValue(grid);
        var state = default(GridMutationState);
        if (!UnityData.IsInMainThread || !IsInBounds(map, cell))
        {
            // Worker-thread mutation: only that cell's counts are affected.
            if (!UnityData.IsInMainThread && IsInBounds(map, cell))
            {
                MarkCellUninitializedIfCached(map, cell);
                FishStorageDistrict.MarkDirtyForCell(map, cell);
            }
            return state;
        }

        // BP-32: district presence capture, independent of whether a spatial
        // cell cache exists yet (the district entry may be built lazily).
        if (FishStorageDistrict.ShouldCapture(thing))
        {
            state.DistrictCaptured = true;
            state.DistrictWasPresent = grid.ThingsListAt(cell).Contains(thing);
        }

        state.ItemRelevant = itemCountsActive && thing.def.category == ThingCategory.Item;
        state.BlockerRelevant = storageBlockersActive && IsStorageBlocker(thing.def);
        if (!state.ItemRelevant && !state.BlockerRelevant)
            return state;

        if (!FishCacheEngine.ByMap<SpatialCellCache>.TryGetExisting(map, out var cache))
            return state;

        state.HasCache = true;
        state.Cache = cache;
        state.CellIndex = map.cellIndices.CellToIndex(cell);
        if (state.ItemRelevant && cache.ItemCountInitialized != null)
        {
            state.ItemInitialized = cache.ItemCountInitialized[state.CellIndex];
            if (state.ItemInitialized)
                state.ItemWasPresent = grid.ThingsListAt(cell).Contains(thing);
        }

        if (state.BlockerRelevant && cache.StorageBlockerInitialized != null)
        {
            state.BlockerInitialized = cache.StorageBlockerInitialized[state.CellIndex];
            if (state.BlockerInitialized && !state.ItemWasPresent)
                state.BlockerWasPresent = grid.ThingsListAt(cell).Contains(thing);
            else
                state.BlockerWasPresent = state.ItemWasPresent;
        }

        return state;
    }

    private static void UpdateAfterMutation(
        ThingGrid grid,
        Thing thing,
        IntVec3 cell,
        GridMutationState state,
        bool registered)
    {
        var map = (Map)gridMapField.GetValue(grid);
        if (!UnityData.IsInMainThread)
        {
            // Worker-thread mutation: only that cell's counts are affected.
            if (IsInBounds(map, cell))
            {
                MarkCellUninitializedIfCached(map, cell);
                FishStorageDistrict.MarkDirtyForCell(map, cell);
            }
            return;
        }

        if (!IsInBounds(map, cell))
            return;

        // BP-32: notify the district index before the cell-cache branches
        // below; its entry may exist even when no spatial cache does.
        if (state.DistrictCaptured)
        {
            var districtIsPresent = grid.ThingsListAt(cell).Contains(thing);
            FishStorageDistrict.OnThingCellMembershipChanged(
                map, thing, cell, state.DistrictWasPresent, districtIsPresent);
        }

        if (!state.HasCache)
        {
            if ((itemCountsActive && thing.def.category == ThingCategory.Item)
                || (storageBlockersActive && IsStorageBlocker(thing.def)))
                MarkCellUninitializedIfCached(map, cell);
            return;
        }

        if ((!state.ItemRelevant || !state.ItemInitialized)
            && (!state.BlockerRelevant || !state.BlockerInitialized))
        {
            if (state.ItemRelevant || state.BlockerRelevant)
                MarkCellUninitializedIfCached(map, cell);
            return;
        }

        var isPresent = grid.ThingsListAt(cell).Contains(thing);
        if (state.ItemRelevant && state.Cache.ItemCounts != null)
        {
            if (!state.ItemInitialized)
                state.Cache.ItemCountInitialized[state.CellIndex] = false;
            else if (state.ItemWasPresent != isPresent)
                AdjustCount(state.Cache.ItemCounts, state.CellIndex, registered ? 1 : -1, map);
        }

        if (state.BlockerRelevant && state.Cache.StorageBlockerCounts != null)
        {
            if (!state.BlockerInitialized)
                state.Cache.StorageBlockerInitialized[state.CellIndex] = false;
            else if (state.BlockerWasPresent != isPresent)
                AdjustCount(state.Cache.StorageBlockerCounts, state.CellIndex, registered ? 1 : -1, map);
        }
    }

    private static void MarkCellUninitializedIfCached(Map map, IntVec3 cell)
    {
        if (!FishCacheEngine.ByMap<SpatialCellCache>.TryGetExisting(map, out var cache))
        {
            FishCacheEngine.ByMap<SpatialCellCache>.Invalidate(map);
            return;
        }

        var index = map.cellIndices.CellToIndex(cell);
        if (cache.ItemCountInitialized != null)
            cache.ItemCountInitialized[index] = false;
        if (cache.StorageBlockerInitialized != null)
            cache.StorageBlockerInitialized[index] = false;
    }

    private static void AdjustCount(
        FishCacheEngine.CellGrid<int> grid,
        int index,
        int delta,
        Map map)
    {
        var updatedCount = grid[index] + delta;
        if (updatedCount < 0)
        {
            // Structural corruption: counts went negative, so the cache can no
            // longer be trusted cell-by-cell. This is the only path that still
            // drops a whole map cache, and it is counted and warned about.
            var total = Interlocked.Increment(ref structuralInvalidations);
            FishCacheEngine.ByMap<SpatialCellCache>.Invalidate(map);
            Log.Warning("[Portable Performance] Invalidated a spatial cell cache after an inconsistent ThingGrid removal (structural invalidations so far: " + total + ").");
            return;
        }

        grid[index] = updatedCount;
    }

    private static bool IsInBounds(Map map, IntVec3 cell)
        => cell.x >= 0 && cell.z >= 0 && cell.x < map.Size.x && cell.z < map.Size.z;
}
