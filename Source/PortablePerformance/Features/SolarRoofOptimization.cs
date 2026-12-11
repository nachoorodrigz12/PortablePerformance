// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// CompPowerPlantSolar recomputes RoofedPowerOutputFactor every tick by checking the roof over every cell it
/// occupies (16 for a vanilla solar panel). Roofs only change through RoofGrid.SetRoof and RoofGrid.RemoveRoofUnsafe
/// (the only writers of RoofGrid.roofGrid besides its constructor), so a per-grid change counter makes the cached
/// factor exact: it is reused only while the panel's map, position, rotation and the grid's counter are unchanged.
/// </summary>
internal sealed class SolarRoofOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "solar",
        Label = "Cache solar panel roof coverage  (exact)",
        Description = "Solar panels check the roof over each of their tiles every tick. This remembers the result until " +
                      "a roof on that map actually changes or the panel moves. Gives exactly the same power output.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private struct Entry
    {
        public RoofGrid Grid;
        public int Version;
        public IntVec3 Position;
        public Rot4 Rotation;
        public float Factor;
    }

    private static readonly Dictionary<CompPowerPlantSolar, Entry> cache = new Dictionary<CompPowerPlantSolar, Entry>();

    private sealed class VersionBox
    {
        internal int Value;
    }

    // L7.5a/A8: weak keys — a strong Dictionary<RoofGrid, int> retained every
    // RoofGrid (and its Map) ever seen.
    private static ConditionalWeakTable<RoofGrid, VersionBox> roofVersions = new ConditionalWeakTable<RoofGrid, VersionBox>();

    // Strong root: the FishCacheGc bag only holds weak references, and the
    // instances AdvancedFeatures.RegisterAll creates are not kept alive.
    private sealed class CachePurger : IPurgeable
    {
        public void Purge(Thing thing) => SolarRoofOptimization.Purge(thing);
    }

    private static readonly CachePurger purger = new();

    /// <summary>
    /// FishCacheGc calls this when a thing despawns or is destroyed. The cache
    /// keys comps, so the entries whose parent thing is gone are the stale
    /// ones (the dictionary holds them strongly; without the purge they leak).
    /// </summary>
    internal static void Purge(Thing thing)
    {
        if (thing == null)
            return;

        List<CompPowerPlantSolar> stale = null;
        foreach (var pair in cache)
        {
            if (ReferenceEquals(pair.Key.parent, thing))
                (stale ??= new List<CompPowerPlantSolar>()).Add(pair.Key);
        }

        if (stale != null)
            foreach (var comp in stale)
                cache.Remove(comp);
    }

    private static bool Active => PortablePerformanceMod.Settings != null
        && PortablePerformanceMod.Settings.GetAdvanced("solar", true);

    private static void Install(Harmony harmony)
    {
        var factor = AccessTools.PropertyGetter(typeof(CompPowerPlantSolar), "RoofedPowerOutputFactor");
        var setRoof = AccessTools.Method(typeof(RoofGrid), nameof(RoofGrid.SetRoof));
        var removeRoof = AccessTools.Method(typeof(RoofGrid), nameof(RoofGrid.RemoveRoofUnsafe));
        if (factor == null || setRoof == null || removeRoof == null)
        {
            Diagnostics.SetAdvancedStatus("solar", "Off: a required 1.7 target method did not resolve.");
            return;
        }

        if (Compat.HasForeignOwners(factor, out var reason)
            || Compat.HasForeignOwners(setRoof, out reason)
            || Compat.HasForeignOwners(removeRoof, out reason))
        {
            Diagnostics.SetAdvancedStatus("solar", "Off: a target method has another Harmony owner: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(factor, nameof(SolarRoofOptimization))
            || !PatchRegistry.TryClaim(setRoof, nameof(SolarRoofOptimization))
            || !PatchRegistry.TryClaim(removeRoof, nameof(SolarRoofOptimization)))
        {
            Diagnostics.SetAdvancedStatus("solar", "Off: a target method is already owned by another local patch.");
            return;
        }

        harmony.Patch(factor,
            prefix: new HarmonyMethod(typeof(SolarRoofOptimization), nameof(FactorPrefix)),
            postfix: new HarmonyMethod(typeof(SolarRoofOptimization), nameof(FactorPostfix)));
        var roofChanged = new HarmonyMethod(typeof(SolarRoofOptimization), nameof(RoofChanged));
        harmony.Patch(setRoof, postfix: roofChanged);
        harmony.Patch(removeRoof, postfix: roofChanged);
        Diagnostics.SetAdvancedStatus("solar", "Installed; exact roof-versioned cache.");

        FishCacheGc.Register(purger);
    }

    private static void Reset()
    {
        cache.Clear();
        roofVersions = new ConditionalWeakTable<RoofGrid, VersionBox>();
    }

    private static int RoofVersion(RoofGrid grid)
        => grid == null ? 0 : roofVersions.GetValue(grid, static _ => new VersionBox()).Value;

    private static void RoofChanged(RoofGrid __instance)
    {
        if (__instance == null)
            return;
        roofVersions.GetValue(__instance, static _ => new VersionBox()).Value++;
    }

    private static bool FactorPrefix(CompPowerPlantSolar __instance, ref float __result, out bool __state)
    {
        __state = false;
        if (!Active || !UnityData.IsInMainThread || __instance?.parent?.Spawned != true)
            return true;
        if (TryGetFresh(__instance, out var entry))
        {
            __result = entry.Factor;
            return false;
        }
        __state = true;
        return true;
    }

    private static void FactorPostfix(CompPowerPlantSolar __instance, float __result, bool __state)
    {
        if (!__state || !Active || !UnityData.IsInMainThread || __instance == null)
            return;
        var parent = __instance.parent;
        var grid = parent?.Map?.roofGrid;
        if (grid == null || parent == null)
            return;
        cache[__instance] = new Entry { Grid = grid, Version = RoofVersion(grid), Position = parent.Position, Rotation = parent.Rotation, Factor = __result };
    }

    private static bool TryGetFresh(CompPowerPlantSolar comp, out Entry entry)
    {
        entry = default;
        if (comp == null || !cache.TryGetValue(comp, out entry))
            return false;
        var parent = comp.parent;
        var grid = parent?.Map?.roofGrid;
        if (grid == null || parent == null)
            return false;
        return entry.Grid == grid && entry.Version == RoofVersion(grid) && entry.Position == parent.Position && entry.Rotation == parent.Rotation;
    }
}
