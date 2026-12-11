// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// WorkGiver_Merge.JobOnThing is evaluated for every partial stack in storage during a work search, and for each one
/// it walks every thing held by that stack's storage group looking for a stack it CanStackWith. That is
/// partial stacks x stored items per search.
///
/// Every CanStackWith implementation in the game requires the same def, so only same-def things can ever match. This
/// transpiles the single ISlotGroup.HeldThings call in JobOnThing into a lookup that returns just the same-def
/// things, in the original order, from an index built once per storage group per work search (JobGiver_Work
/// .TryIssueJobPackage brackets the search). Storage cannot change during a search (it only evaluates), so the
/// first valid partner, and the job, are the same as vanilla. Outside JobGiver_Work searches the vanilla
/// enumeration is used.
///
/// Exactness is guarded: a CanStackWith override in a non-game assembly (other than the known same-def ones below)
/// switches the optimization Off, as does any foreign Harmony owner on a guarded method. At runtime the helper
/// falls back to the vanilla enumeration when disabled, off the main thread, re-entered, or guard-blocked. If the
/// HeldThings site does not match exactly, TranspilerUtil leaves the method as is.
/// </summary>
internal sealed class MergeIndexOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "mergeindex",
        Label = "Faster 'merge stacks' search  (exact)",
        Description = "When looking for stacks to merge, only items of the same type in the stockpile are checked, " +
                      "instead of every stored item for every partial stack. Same result.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(MergeIndexOptimization);

    /// <summary>
    /// Other mods' CanStackWith overrides that also require the same def (so only same-def things can merge):
    /// VEF's gourmet meals first compare defs and otherwise fall back to ThingWithComps.CanStackWith.
    /// </summary>
    private static readonly HashSet<string> SameDefCanStackWith = new HashSet<string> { "VEF.Cooking.GourmetMeal" };

    private static int searchDepth;
    private static bool buildingIndex;
    private static long indexHits;
    private static long indexMisses;
    private static readonly Dictionary<ISlotGroup, Dictionary<ThingDef, List<Thing>>> index =
        new Dictionary<ISlotGroup, Dictionary<ThingDef, List<Thing>>>();
    private static readonly List<Thing> Empty = new List<Thing>();

    private static CompatibilityGuard compatibility;

    private static bool Active => PortablePerformanceMod.Settings != null
        && PortablePerformanceMod.Settings.GetAdvanced(Def.Key, Def.DefaultOn);

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;
        var status = "Off: " + (reason ?? "Merge index compatibility check could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    /// <summary>
    /// First non-game CanStackWith override that is not known to require the same def, or null. Only same-def
    /// things are looked at because every other CanStackWith in the game requires the same def.
    /// </summary>
    private static string ForeignCanStackWith()
    {
        foreach (var t in typeof(Thing).AllSubclasses())
        {
            if (t.Assembly != typeof(Thing).Assembly
                && AccessTools.DeclaredMethod(t, nameof(Thing.CanStackWith)) != null
                && !SameDefCanStackWith.Contains(t.FullName))
            {
                return $"{t.FullName} ({t.Assembly.GetName().Name}) has its own CanStackWith";
            }
        }
        return null;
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

        var jobTarget = AccessTools.Method(
            typeof(WorkGiver_Merge),
            nameof(WorkGiver_Merge.JobOnThing),
            new[] { typeof(Pawn), typeof(Thing), typeof(bool) });
        var searchTarget = AccessTools.Method(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage));
        var heldGetter = AccessTools.PropertyGetter(typeof(ISlotGroup), nameof(ISlotGroup.HeldThings));
        if (!(jobTarget is MethodInfo jobMethod) || jobMethod.DeclaringType != typeof(WorkGiver_Merge)
            || jobMethod.IsStatic
            || !jobMethod.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(Pawn), typeof(Thing), typeof(bool) })
            || !(searchTarget is MethodInfo) || searchTarget.DeclaringType != typeof(JobGiver_Work)
            || searchTarget.IsStatic
            || !(heldGetter is MethodInfo heldMethod) || heldMethod.DeclaringType != typeof(ISlotGroup)
            || heldMethod.IsStatic || heldMethod.GetParameters().Length != 0
            || heldMethod.ReturnType != typeof(IEnumerable<Thing>))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WorkGiver_Merge.JobOnThing(Pawn, Thing, bool), JobGiver_Work.TryIssueJobPackage or "
                + "ISlotGroup.HeldThings did not match the exact expected signature.");
            return;
        }

        var blockedBy = ForeignCanStackWith();
        if (blockedBy != null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: " + blockedBy + "; the same-def assumption of the merge index does not hold.");
            return;
        }

        // Guarded: both patched targets, the HeldThings getter the helper enumerates, and every declared
        // CanStackWith the same-def assumption relies on.
        var guarded = new List<MethodBase> { jobTarget, searchTarget, heldGetter };
        foreach (var t in new[] { typeof(Thing) }.Concat(typeof(Thing).AllSubclasses()))
        {
            var canStackWith = AccessTools.DeclaredMethod(t, nameof(Thing.CanStackWith));
            if (canStackWith != null)
                guarded.Add(canStackWith);
        }

        foreach (var method in guarded)
        {
            if (Compat.HasForeignOwners(method, out var reason))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is patched by {reason}.");
                return;
            }
        }

        if (!PatchRegistry.TryClaim(jobTarget, Owner) || !PatchRegistry.TryClaim(searchTarget, Owner))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a merge-index target method is already owned by another local patch.");
            return;
        }

        compatibility = Compat.GetGuard(Owner, guarded.ToArray());

        harmony.Patch(jobTarget,
            transpiler: new HarmonyMethod(typeof(MergeIndexOptimization), nameof(Transpiler)));
        harmony.Patch(searchTarget,
            prefix: new HarmonyMethod(typeof(MergeIndexOptimization), nameof(SearchStart)),
            finalizer: new HarmonyMethod(typeof(MergeIndexOptimization), nameof(SearchEnd)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-search same-def index over ISlotGroup.HeldThings, original order preserved.");
    }

    private static void Reset()
    {
        index.Clear();
        searchDepth = 0;
        buildingIndex = false;
        indexHits = 0;
        indexMisses = 0;
        compatibility = null;

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getHeld = AccessTools.PropertyGetter(typeof(ISlotGroup), nameof(ISlotGroup.HeldThings));
        var helper = AccessTools.Method(typeof(MergeIndexOptimization), nameof(HeldThingsFor));
        if (getHeld == null || helper == null)
        {
            Log.Warning("[Portable Performance] mergeindex: ISlotGroup.HeldThings getter or the index helper did not resolve; left as is.");
            return instructions;
        }
        // Stack: [slotGroup] -> push t (arg 2 of the instance method JobOnThing(pawn, t, forced)) -> helper.
        return TranspilerUtil.Replace(instructions, 1, "Merge search index (HeldThings in WorkGiver_Merge.JobOnThing)",
            ins => ins.Calls(getHeld),
            ins => new[]
            {
                new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(ins).MoveBlocksFrom(ins),
                new CodeInstruction(OpCodes.Call, helper),
            });
    }

    private static void SearchStart()
    {
        if (!UnityData.IsInMainThread)
            return;
        // Outermost search only: a nested TryIssueJobPackage must not clear the outer search's index.
        if (searchDepth == 0)
            index.Clear();
        searchDepth++;
    }

    private static void SearchEnd()
    {
        if (UnityData.IsInMainThread && searchDepth > 0)
            searchDepth--;
    }

    private static IEnumerable<Thing> HeldThingsFor(ISlotGroup group, Thing t)
    {
        if (group == null)
            return Empty;
        if (t == null || t.def == null || searchDepth <= 0 || buildingIndex
            || !Active || !UnityData.IsInMainThread || !GuardAllows())
        {
            return group.HeldThings;
        }

        if (index.TryGetValue(group, out var byDef))
        {
            indexHits++;
        }
        else
        {
            indexMisses++;
            byDef = new Dictionary<ThingDef, List<Thing>>();
            buildingIndex = true;
            try
            {
                foreach (var h in group.HeldThings)
                {
                    if (!byDef.TryGetValue(h.def, out var list))
                        byDef[h.def] = list = new List<Thing>();
                    list.Add(h);
                }
            }
            finally
            {
                buildingIndex = false;
            }
            index[group] = byDef;
        }
        return byDef.TryGetValue(t.def, out var same) ? same : Empty;
    }
}
