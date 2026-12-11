// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.

using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Every 5000 ticks the colony's wealth is recounted (WealthWatcher.ForceRecount): the market value of every player
/// building, item and floor. In a big base that is thousands of walls, conduits and floors, and for each one
/// StatWorker_MarketValue.CalculatedBaseMarketValue(def, stuff) works out the value from the cost list, the work to
/// build and the stuff's value — the same answer for every granite wall.
///
/// CalculatedBaseMarketValue is static and reads only its two arguments and game data; nothing else runs while the
/// recount does, so within one recount each (def, stuff) pair is computed once and reused. The memo is thrown away
/// when the recount ends. Exact.
/// </summary>
internal sealed class WealthRecountOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "wealthmemo",
        Label = "Faster colony wealth recount  (exact)",
        Description = "Every ~80 seconds of game time the colony's wealth is recounted, working out the value of every wall, " +
                      "conduit and floor one by one. Now each kind (e.g. granite wall) is worked out once per recount. Same result.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private static int depth;
    private static readonly Dictionary<(BuildableDef, ThingDef), float> memo = new Dictionary<(BuildableDef, ThingDef), float>();

    private static bool Active => PortablePerformanceMod.Settings != null
        && PortablePerformanceMod.Settings.GetAdvanced("wealthmemo", true);

    private static void Install(Harmony harmony)
    {
        var recount = AccessTools.Method(typeof(WealthWatcher), nameof(WealthWatcher.ForceRecount));
        var baseValue = AccessTools.Method(typeof(StatWorker_MarketValue), nameof(StatWorker_MarketValue.CalculatedBaseMarketValue));
        var getValueUnfinalized = AccessTools.Method(typeof(StatWorker_MarketValue), nameof(StatWorker_MarketValue.GetValueUnfinalized));
        if (recount == null || baseValue == null || getValueUnfinalized == null)
        {
            Diagnostics.SetAdvancedStatus("wealthmemo", "Off: a required 1.7 target method did not resolve.");
            return;
        }

        // GetValueUnfinalized is not patched here; a foreign patch on it could make the base value
        // depend on the thing being valued, which would break reuse across things (source Blocked()).
        if (Compat.HasForeignOwners(recount, out var reason)
            || Compat.HasForeignOwners(baseValue, out reason)
            || Compat.HasForeignOwners(getValueUnfinalized, out reason))
        {
            Diagnostics.SetAdvancedStatus("wealthmemo", "Off: a target method has another Harmony owner: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(recount, nameof(WealthRecountOptimization))
            || !PatchRegistry.TryClaim(baseValue, nameof(WealthRecountOptimization)))
        {
            Diagnostics.SetAdvancedStatus("wealthmemo", "Off: a target method is already owned by another local patch.");
            return;
        }

        harmony.Patch(recount,
            prefix: new HarmonyMethod(typeof(WealthRecountOptimization), nameof(Enter)),
            finalizer: new HarmonyMethod(typeof(WealthRecountOptimization), nameof(Exit)));
        harmony.Patch(baseValue,
            prefix: new HarmonyMethod(typeof(WealthRecountOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(WealthRecountOptimization), nameof(Postfix)));
        Diagnostics.SetAdvancedStatus("wealthmemo", "Installed; exact per-recount (def, stuff) memo.");
    }

    private static void Reset()
    {
        depth = 0;
        memo.Clear();
    }

    private static void Enter()
    {
        if (!UnityData.IsInMainThread)
            return;
        depth++;
    }

    private static void Exit()
    {
        if (!UnityData.IsInMainThread)
            return;
        if (--depth <= 0)
        {
            depth = 0;
            memo.Clear();
        }
    }

    private static bool Prefix(BuildableDef def, ThingDef stuffDef, ref float __result, out bool __state)
    {
        __state = false;
        if (depth <= 0 || def == null || !Active || !UnityData.IsInMainThread)
            return true;
        __state = true;
        if (memo.TryGetValue((def, stuffDef), out var value))
        {
            __result = value;
            __state = false;
            return false;
        }
        return true;
    }

    private static void Postfix(BuildableDef def, ThingDef stuffDef, float __result, bool __state)
    {
        if (!__state || depth <= 0 || !Active || !UnityData.IsInMainThread)
            return;
        memo[(def, stuffDef)] = __result;
    }
}
