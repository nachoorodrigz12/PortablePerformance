// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Two exact savings in the "what needs hauling" bookkeeping (ListerHaulables), which re-checks stored items every
/// tick and asks, for each, whether better storage exists.
///
/// 1. StoreUtility.TryFindBestBetterNonSlotGroupStorageFor walks every haul destination in priority order and, as
///    its first test, skips every one that is a stockpile or shelf (ISlotGroupParent) without touching any state.
///    In a big base that is nearly all of them, for every stored item checked. The list is replaced with a cached
///    copy that holds only the non-slot-group destinations, in the same order, rebuilt whenever the source list
///    changes (reference or List._version). Everything else is still read live.
///
/// 2. ListerHaulables.CellsCheckTick recalculates 4 cells of one storage group per tick, cycling through its cells,
///    so a 1-cell shelf is recalculated 4 times and a 2-cell shelf twice each, in the same tick. Recalculating a
///    cell only adds or removes its things from the haulables set according to ShouldBeHaulable, which does not
///    change between two calls in the same tick, so repeats are skipped. The cycle counters advance exactly as
///    vanilla (the transpiler only swaps the RecalcAllInCell call for the deduplicating helper).
///
/// If any guarded method has a foreign Harmony owner, or a target does not resolve, the optimization stays Off.
/// At runtime the helpers fall back to vanilla when disabled, off the main thread, re-entered, or blocked by the
/// compatibility guard. If a transpiler site does not match exactly, TranspilerUtil leaves the method as is.
/// </summary>
internal sealed class HaulablesFastPathOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "haulables",
        Label = "Faster hauling bookkeeping  (exact)",
        Description = "When checking whether stored items should be moved to better storage, stockpiles and shelves " +
                      "are no longer scanned in a list where they are always skipped, and a storage cell is only " +
                      "re-checked once per tick instead of up to 4 times. Same result.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(HaulablesFastPathOptimization);

    private sealed class Filtered
    {
        public int Version = -1;
        public readonly List<IHaulDestination> List = new List<IHaulDestination>();
    }

    // L7.5a/A7: weak keys — a strong Dictionary keyed by the source list retained
    // haul-destination lists (and their maps) from dead games forever.
    private static ConditionalWeakTable<List<IHaulDestination>, Filtered> filtered =
        new ConditionalWeakTable<List<IHaulDestination>, Filtered>();

    private static readonly IntVec3[] recalculated = new IntVec3[4];
    private static int recalculatedCount;
    private static long cellRuns;
    private static long cellSkips;
    private static long rebuilds;
    private static long filteredCalls;

    private static CompatibilityGuard compatibility;
    private static bool inHelper;

    private static bool Active => PortablePerformanceMod.Settings != null
        && PortablePerformanceMod.Settings.GetAdvanced(Def.Key, Def.DefaultOn);

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;
        var status = "Off: " + (reason ?? "Haulables compatibility check could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    private static void Install(Harmony harmony)
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null)
            return;
        if (!settings.GetAdvanced(Def.Key, Def.DefaultOn))
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var storeTarget = AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterNonSlotGroupStorageFor));
        var cellsTarget = AccessTools.Method(typeof(ListerHaulables), "CellsCheckTick");
        var recalcTarget = AccessTools.Method(typeof(ListerHaulables), nameof(ListerHaulables.RecalcAllInCell), new[] { typeof(IntVec3) });
        var haulGetter = AccessTools.PropertyGetter(typeof(HaulDestinationManager), nameof(HaulDestinationManager.AllHaulDestinationsListInPriorityOrder));
        if (!(storeTarget is MethodInfo) || storeTarget.DeclaringType != typeof(StoreUtility)
            || !(cellsTarget is MethodInfo) || cellsTarget.DeclaringType != typeof(ListerHaulables)
            || !(recalcTarget is MethodInfo recalcMethod) || recalcMethod.DeclaringType != typeof(ListerHaulables)
            || recalcMethod.IsStatic || recalcMethod.ReturnType != typeof(void)
            || !recalcMethod.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(IntVec3) })
            || !(haulGetter is MethodInfo haulMethod) || haulMethod.DeclaringType != typeof(HaulDestinationManager)
            || haulMethod.IsStatic || haulMethod.ReturnType != typeof(List<IHaulDestination>)
            || haulMethod.GetParameters().Length != 0)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StoreUtility.TryFindBestBetterNonSlotGroupStorageFor, ListerHaulables.CellsCheckTick/RecalcAllInCell(IntVec3) "
                + "or HaulDestinationManager.AllHaulDestinationsListInPriorityOrder did not match the exact expected signature.");
            return;
        }

        // L7.5b/4.1: el stamp se lee via Core/Stamps; si la sonda marca el
        // tipo Unsafe, la feature no parchea y cae a vanilla (sin reconstruir).
        if (Stamps.IsUnsafe<IHaulDestination>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: List<IHaulDestination>._version did not change on Add/RemoveAt in the Stamps probe; vanilla fallback.");
            return;
        }

        // Guarded: both patched targets plus the two helpers they call at runtime (RecalcAllInCell is invoked
        // by RecalcOnce, the haul-destination getter by NonSlotGroupDestinations).
        var guarded = new MethodBase[] { storeTarget, cellsTarget, recalcTarget, haulGetter };
        foreach (var method in guarded)
        {
            if (Compat.HasForeignOwners(method, out var reason))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is patched by {reason}.");
                return;
            }
        }

        if (!PatchRegistry.TryClaim(storeTarget, Owner) || !PatchRegistry.TryClaim(cellsTarget, Owner))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a haulables target method is already owned by another local patch.");
            return;
        }

        compatibility = Compat.GetGuard(Owner, guarded);

        harmony.Patch(storeTarget,
            transpiler: new HarmonyMethod(typeof(HaulablesFastPathOptimization), nameof(DestinationsTranspiler)));
        harmony.Patch(cellsTarget,
            prefix: new HarmonyMethod(typeof(HaulablesFastPathOptimization), nameof(CellsCheckStart)),
            transpiler: new HarmonyMethod(typeof(HaulablesFastPathOptimization), nameof(CellsTranspiler)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; non-slot-group destinations pre-filtered per list version, each cell recalculated once per CellsCheckTick.");
    }

    private static void Reset()
    {
        filtered = new ConditionalWeakTable<List<IHaulDestination>, Filtered>();
        recalculatedCount = 0;
        cellRuns = 0;
        cellSkips = 0;
        rebuilds = 0;
        filteredCalls = 0;
        compatibility = null;
        inHelper = false;

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    // ---- Part 1: filtered non-slot-group destination list ----

    private static IEnumerable<CodeInstruction> DestinationsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(typeof(HaulDestinationManager), nameof(HaulDestinationManager.AllHaulDestinationsListInPriorityOrder));
        var helper = AccessTools.Method(typeof(HaulablesFastPathOptimization), nameof(NonSlotGroupDestinations));
        if (getter == null || helper == null)
        {
            Log.Warning("[Portable Performance] haulables: haul-destination getter or filtered-list helper did not resolve; left as is.");
            return instructions;
        }
        // Stack: [manager] -> NonSlotGroupDestinations(manager).
        return TranspilerUtil.Replace(instructions, 1, "Haul destination filter (AllHaulDestinationsListInPriorityOrder)",
            ins => ins.Calls(getter),
            ins => new[]
            {
                new CodeInstruction(OpCodes.Call, helper)
                    .MoveLabelsFrom(ins).MoveBlocksFrom(ins),
            });
    }

    private static List<IHaulDestination> NonSlotGroupDestinations(HaulDestinationManager manager)
    {
        if (manager == null)
            return null;
        var source = manager.AllHaulDestinationsListInPriorityOrder;
        if (source == null || !Active || !UnityData.IsInMainThread || inHelper || !GuardAllows())
            return source;

        var version = Stamps.Version(source);
        var f = filtered.GetValue(source, static _ => new Filtered());
        if (f.Version != version)
        {
            inHelper = true;
            try
            {
                f.List.Clear();
                foreach (var d in source)
                    if (!(d is ISlotGroupParent))
                        f.List.Add(d);
            }
            finally
            {
                inHelper = false;
            }
            f.Version = version;
            rebuilds++;
        }
        filteredCalls++;
        return f.List;
    }

    // ---- Part 2: one recalculation per cell per CellsCheckTick ----

    private static void CellsCheckStart()
    {
        if (UnityData.IsInMainThread && !inHelper)
            recalculatedCount = 0;
    }

    private static IEnumerable<CodeInstruction> CellsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var recalc = AccessTools.Method(typeof(ListerHaulables), nameof(ListerHaulables.RecalcAllInCell), new[] { typeof(IntVec3) });
        var helper = AccessTools.Method(typeof(HaulablesFastPathOptimization), nameof(RecalcOnce));
        if (recalc == null || helper == null)
        {
            Log.Warning("[Portable Performance] haulables: RecalcAllInCell or the once-per-tick helper did not resolve; left as is.");
            return instructions;
        }
        // Stack: [this, cell] -> RecalcOnce(this, cell).
        return TranspilerUtil.Replace(instructions, 1, "Storage cell recheck (RecalcAllInCell in CellsCheckTick)",
            ins => ins.Calls(recalc),
            ins => new[]
            {
                new CodeInstruction(OpCodes.Call, helper)
                    .MoveLabelsFrom(ins).MoveBlocksFrom(ins),
            });
    }

    private static void RecalcOnce(ListerHaulables lister, IntVec3 cell)
    {
        if (lister == null || !Active || !UnityData.IsInMainThread || inHelper || !GuardAllows())
        {
            lister?.RecalcAllInCell(cell);
            return;
        }

        var repeat = false;
        for (var i = 0; i < recalculatedCount; i++)
            if (recalculated[i] == cell)
                repeat = true;
        if (repeat)
        {
            cellSkips++;
            return;
        }

        if (recalculatedCount < recalculated.Length)
            recalculated[recalculatedCount++] = cell;
        cellRuns++;
        inHelper = true;
        try
        {
            lister.RecalcAllInCell(cell);
        }
        finally
        {
            inHelper = false;
        }
    }
}
