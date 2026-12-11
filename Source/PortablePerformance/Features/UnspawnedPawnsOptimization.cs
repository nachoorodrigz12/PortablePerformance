// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// MapPawns.AllPawnsUnspawned (behind AllPawns, FreeColonists, PawnsInFaction and friends) walks every container on
/// the map — every pawn's apparel, inventory and carried thing, every corpse, frame and minified thing — to find
/// pawns held inside things: ~3 ms in a big colony. The colonist bar walks it twice each time it rebuilds its list
/// (FreeColonists, then ColonySubhumansControllable), and several alerts walk it twice per recalculation, which shows
/// as frame spikes.
///
/// Inside those two UI updates (ColonistBar.CheckRecacheEntries, AlertsReadout.AlertsReadoutUpdate) nothing changes
/// what is held where, so the first walk's result is reused for later calls in the same update, as long as the
/// shared result list still holds exactly that result. Visual/UI only; exact.
/// </summary>
internal sealed class UnspawnedPawnsOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "unspawnedmemo",
        Label = "Reuse the held-pawn search within one UI update  (exact)",
        Description = "Finding pawns carried inside things walks every container on the map. The colonist bar and some " +
                      "alerts did that twice in the same update; now the second time reuses the first answer.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(UnspawnedPawnsOptimization);

    private sealed class RefEq<T> : IEqualityComparer<T> where T : class
    {
        public static readonly RefEq<T> Instance = new RefEq<T>();
        public bool Equals(T a, T b) => ReferenceEquals(a, b);
        public int GetHashCode(T o) => RuntimeHelpers.GetHashCode(o);
    }

    private static int depth;
    private static readonly Dictionary<MapPawns, Pawn[]> memo = new Dictionary<MapPawns, Pawn[]>(RefEq<MapPawns>.Instance);

    // Resolved and type-checked in Install; null until a valid 1.7 shape is confirmed.
    private static AccessTools.FieldRef<MapPawns, List<Pawn>> result;

    private static bool Enabled()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
    }

    private static void Off(string reason)
    {
        Diagnostics.SetAdvancedStatus(Def.Key, "Off: " + reason);
    }

    private static void Install(Harmony harmony)
    {
        if (!Enabled())
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var checkRecacheEntries = AccessTools.Method(typeof(ColonistBar), "CheckRecacheEntries");
        var alertsReadoutUpdate = AccessTools.Method(typeof(AlertsReadout), nameof(AlertsReadout.AlertsReadoutUpdate));
        var allPawnsUnspawned = AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.AllPawnsUnspawned));

        if (checkRecacheEntries == null
            || checkRecacheEntries.ReturnType != typeof(void) || checkRecacheEntries.GetParameters().Length != 0
            || alertsReadoutUpdate == null
            || alertsReadoutUpdate.ReturnType != typeof(void) || alertsReadoutUpdate.GetParameters().Length != 0
            || allPawnsUnspawned == null
            || allPawnsUnspawned.ReturnType != typeof(List<Pawn>))
        {
            Off("ColonistBar.CheckRecacheEntries, AlertsReadout.AlertsReadoutUpdate or MapPawns.AllPawnsUnspawned did not resolve to the exact 1.7 signature.");
            return;
        }

        var resultField = AccessTools.Field(typeof(MapPawns), "allPawnsUnspawnedResult");
        if (resultField == null || resultField.FieldType != typeof(List<Pawn>))
        {
            Off("MapPawns.allPawnsUnspawnedResult did not match the exact List<Pawn> 1.7 field.");
            return;
        }

        var targets = new MethodBase[] { checkRecacheEntries, alertsReadoutUpdate, allPawnsUnspawned };
        foreach (var method in targets)
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Off($"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}");
                return;
            }
        }

        foreach (var method in targets)
        {
            if (!PatchRegistry.TryClaim(method, Owner))
            {
                Off($"{method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch.");
                return;
            }
        }

        result = AccessTools.FieldRefAccess<MapPawns, List<Pawn>>("allPawnsUnspawnedResult");
        depth = 0;
        memo.Clear();

        var enter = new HarmonyMethod(typeof(UnspawnedPawnsOptimization), nameof(Enter));
        var exit = new HarmonyMethod(typeof(UnspawnedPawnsOptimization), nameof(Exit));
        harmony.Patch(checkRecacheEntries, prefix: enter, finalizer: exit);
        harmony.Patch(alertsReadoutUpdate, prefix: enter, finalizer: exit);
        harmony.Patch(allPawnsUnspawned,
            prefix: new HarmonyMethod(typeof(UnspawnedPawnsOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(UnspawnedPawnsOptimization), nameof(Postfix)));

        Diagnostics.SetAdvancedStatus(Def.Key, "Installed; held-pawn search reused within one UI update.");
    }

    private static void Reset()
    {
        depth = 0;
        memo.Clear();
    }

    public static void Enter()
    {
        if (UnityData.IsInMainThread)
            depth++;
    }

    public static void Exit()
    {
        if (!UnityData.IsInMainThread)
            return;
        if (--depth <= 0)
        {
            depth = 0;
            memo.Clear();
        }
    }

    private static bool Matches(List<Pawn> list, Pawn[] saved)
    {
        if (list.Count != saved.Length)
            return false;
        for (var i = 0; i < saved.Length; i++)
            if (list[i] != saved[i])
                return false;
        return true;
    }

    public static bool Prefix(MapPawns __instance, ref List<Pawn> __result, out bool __state)
    {
        __state = false;
        if (depth <= 0 || !Enabled() || result == null || !UnityData.IsInMainThread)
            return true;
        __state = true;
        var current = result(__instance);
        if (current != null && memo.TryGetValue(__instance, out var saved) && Matches(current, saved))
        {
            __result = current;
            __state = false;
            return false;
        }
        return true;
    }

    public static void Postfix(MapPawns __instance, List<Pawn> __result, bool __state)
    {
        if (!__state || __result == null)
            return;
        memo[__instance] = __result.ToArray();
    }
}
