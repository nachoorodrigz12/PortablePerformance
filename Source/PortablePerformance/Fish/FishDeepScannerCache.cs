// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

internal static class FishDeepScannerCache
{
    private const string Owner = "FishDeepScannerCache";
    private sealed class ListerOwner
    {
        internal readonly Map Map;
        internal ListerOwner(Map map) => Map = map;
    }

    private static readonly object mapGate = new();
    private static ConditionalWeakTable<ListerBuildings, ListerOwner> mapByLister = new();
    private static MethodBase target;
    private static MethodBase addBuilding;
    private static MethodBase removeBuilding;
    private static CompatibilityGuard compatibility;
    private static AccessTools.FieldRef<DeepResourceGrid, Map> mapField;

    internal static void InvalidateAll()
    {
        FishCacheEngine.ByMap<List<Building>>.Clear();
        lock (mapGate)
            mapByLister = new ConditionalWeakTable<ListerBuildings, ListerOwner>();
    }

    internal static void Install(Harmony harmony)
    {
        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishDeepScannerCache)
        {
            Diagnostics.MarkFishDeepDisabled();
            return;
        }

        target = AccessTools.Method(
            typeof(DeepResourceGrid),
            nameof(DeepResourceGrid.AnyActiveDeepScannersOnMap),
            Type.EmptyTypes);
        addBuilding = AccessTools.Method(typeof(ListerBuildings), nameof(ListerBuildings.Add), new[] { typeof(Building) });
        removeBuilding = AccessTools.Method(typeof(ListerBuildings), nameof(ListerBuildings.Remove), new[] { typeof(Building) });
        var mapFields = typeof(DeepResourceGrid)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.FieldType == typeof(Map))
            .ToArray();
        if (mapFields.Length == 1)
            mapField = AccessTools.FieldRefAccess<DeepResourceGrid, Map>(mapFields[0].Name);

        if (!(target is MethodInfo resultMethod)
            || resultMethod.ReturnType != typeof(bool)
            || !(addBuilding is MethodInfo addMethod)
            || addMethod.ReturnType != typeof(void)
            || !(removeBuilding is MethodInfo removeMethod)
            || removeMethod.ReturnType != typeof(void)
            || mapFields.Length != 1)
        {
            Diagnostics.MarkFishDeepSkipped("DeepResourceGrid or the exact ListerBuildings add/remove hooks were not found.");
            return;
        }

        if (Compat.HasForeignOwners(target, out var reason)
            || Compat.HasForeignOwners(addBuilding, out reason)
            || Compat.HasForeignOwners(removeBuilding, out reason))
        {
            Diagnostics.MarkFishDeepSkipped("A deep-scanner method has another Harmony owner: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner)
            || !PatchRegistry.TryClaim(addBuilding, Owner)
            || !PatchRegistry.TryClaim(removeBuilding, Owner))
            return;

        compatibility = Compat.GetGuard(Owner, target, addBuilding, removeBuilding);
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(FishDeepScannerCache), nameof(Prefix)));
        var invalidator = new HarmonyMethod(typeof(FishDeepScannerCache), nameof(InvalidateLister));
        harmony.Patch(addBuilding, postfix: invalidator);
        harmony.Patch(removeBuilding, postfix: invalidator);
        Diagnostics.MarkFishDeepAvailable();
    }

    private static bool Prefix(DeepResourceGrid __instance, ref bool __result)
    {
        if (PortablePerformanceMod.Settings == null
            || !PortablePerformanceMod.Settings.EnableFishDeepScannerCache
            || !UnityData.IsInMainThread)
            return true;

        if (!compatibility.Allows(out var reason))
        {
            Diagnostics.MarkFishDeepSkipped(reason ?? "The deep-scanner compatibility guard could not complete.");
            return true;
        }

        var map = mapField(__instance);
        lock (mapGate)
            mapByLister.GetValue(map.listerBuildings, _ => new ListerOwner(map));
        if (!FishCacheEngine.ByMap<List<Building>>.TryGetOrCreate(map, BuildScannerIndex, out var scanners))
            return true;

        foreach (var building in scanners)
        {
            var scanner = building.TryGetComp<CompDeepScanner>();
            if (scanner != null && scanner.ShouldShowDeepResourceOverlay())
            {
                __result = true;
                return false;
            }
        }

        __result = false;
        return false;
    }

    private static List<Building> BuildScannerIndex(Map map)
    {
        var scanners = new List<Building>();
        foreach (var building in map.listerBuildings.allBuildingsColonist)
        {
            if (building.TryGetComp<CompDeepScanner>() != null)
                scanners.Add(building);
        }
        return scanners;
    }

    private static void InvalidateLister(ListerBuildings __instance)
    {
        Map knownMap = null;
        lock (mapGate)
        {
            if (mapByLister.TryGetValue(__instance, out var owner))
                knownMap = owner.Map;
        }
        if (knownMap != null)
        {
            FishCacheEngine.ByMap<List<Building>>.Invalidate(knownMap);
            return;
        }

        var maps = Current.Game?.Maps;
        if (maps == null)
            return;

        foreach (var map in maps)
        {
            if (map.listerBuildings == __instance)
                FishCacheEngine.ByMap<List<Building>>.Invalidate(map);
        }
    }
}
