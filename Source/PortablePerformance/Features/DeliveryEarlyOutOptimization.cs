// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// WorkGiver_ConstructDeliverResourcesTo{Frames,Blueprints}.HasJobOnThing is the validator of the closest-thing
/// search over every frame/blueprint on the map. For each candidate vanilla runs GenConstruct.CanConstruct
/// (reachability, reservations, skills, ideology) before GenConstruct.CanGetResources_NewTemp (are the materials
/// available anywhere, cached per tick). In a base with many blueprints waiting for materials, most candidates pass
/// the expensive check and then fail the cheap one.
///
/// For automatic (non-forced) searches this answers "no job" up front when vanilla is certain to answer "no job":
/// no blocking thing (which would produce a clearing job), no floor-removal step and no install blueprint (which
/// don't need resources), a non-empty material cost, and CanGetResources_NewTemp false. Exact.
/// </summary>
internal sealed class DeliveryEarlyOutOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "deliveryearly",
        Label = "Skip blueprints whose materials don't exist (exact)",
        Description = "When haulers look for construction work, blueprints and frames whose materials aren't available "
            + "anywhere on the map are ruled out with a cheap check first, instead of after the expensive "
            + "reachability and reservation checks. Same result, much shorter work searches in big bases.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "DeliveryEarlyOutOptimization";

    private static Func<Pawn, Blueprint, bool> shouldRemoveExistingFloorFirst;
    private static CompatibilityGuard compatibility;

    [ThreadStatic]
    private static bool inPrefix;

    private static bool EnabledOnMainThread()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null
            && settings.GetAdvanced(Def.Key, Def.DefaultOn)
            && UnityData.IsInMainThread;
    }

    private static void MarkOff(string reason)
    {
        var status = "Off: " + reason;
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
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

    private static MethodInfo ExactMethod(
        Type type, string name, Type returnType, bool isStatic, params Type[] parameterTypes)
    {
        var method = AccessTools.Method(type, name, parameterTypes);
        if (method == null || method.DeclaringType != type
            || !IsExact(method, returnType, isStatic, parameterTypes))
            return null;

        return method;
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

        var framesTarget = ExactMethod(
            typeof(WorkGiver_ConstructDeliverResourcesToFrames),
            nameof(WorkGiver_Scanner.HasJobOnThing),
            typeof(bool),
            false,
            typeof(Pawn),
            typeof(Thing),
            typeof(bool));
        var blueprintsTarget = ExactMethod(
            typeof(WorkGiver_ConstructDeliverResourcesToBlueprints),
            nameof(WorkGiver_Scanner.HasJobOnThing),
            typeof(bool),
            false,
            typeof(Pawn),
            typeof(Thing),
            typeof(bool));
        var shouldRemove = ExactMethod(
            typeof(WorkGiver_ConstructDeliverResources),
            "ShouldRemoveExistingFloorFirst",
            typeof(bool),
            true,
            typeof(Pawn),
            typeof(Blueprint));
        var firstBlocking = ExactMethod(
            typeof(GenConstruct),
            nameof(GenConstruct.FirstBlockingThing),
            typeof(Thing),
            true,
            typeof(Thing),
            typeof(Pawn));
        var canGetExact = ExactMethod(
            typeof(GenConstruct),
            nameof(GenConstruct.CanGetResources_NewTemp),
            typeof(bool),
            true,
            typeof(Thing),
            typeof(Pawn),
            typeof(bool));
        var canGetAll = AccessTools.GetDeclaredMethods(typeof(GenConstruct))
            .Where(method => method.Name == nameof(GenConstruct.CanGetResources_NewTemp))
            .ToArray();

        if (framesTarget == null || blueprintsTarget == null)
        {
            MarkOff("WorkGiver_ConstructDeliverResourcesTo{Frames,Blueprints}.HasJobOnThing(Pawn, Thing, bool) "
                + "did not resolve to the exact declared override.");
            return;
        }

        if (shouldRemove == null || firstBlocking == null || canGetExact == null || canGetAll.Length == 0)
        {
            MarkOff("GenConstruct.CanGetResources_NewTemp/FirstBlockingThing or "
                + "ShouldRemoveExistingFloorFirst did not match the exact signature.");
            return;
        }

        // GenConstruct.CanConstruct is deliberately not guarded: in the state where the early "no job" applies,
        // vanilla returns false whatever it answers, so patches to it cannot change the result.
        string foreignReason = null;
        var hasForeignOwners =
            Compat.HasForeignOwners(framesTarget, out foreignReason)
            || Compat.HasForeignOwners(blueprintsTarget, out foreignReason)
            || Compat.HasForeignOwners(shouldRemove, out foreignReason)
            || Compat.HasForeignOwners(firstBlocking, out foreignReason);
        if (!hasForeignOwners)
        {
            foreach (var method in canGetAll)
            {
                if (Compat.HasForeignOwners(method, out foreignReason))
                {
                    hasForeignOwners = true;
                    break;
                }
            }
        }

        if (hasForeignOwners)
        {
            MarkOff("A guarded method is patched by another Harmony mod: " + foreignReason);
            return;
        }

        if (!PatchRegistry.TryClaim(framesTarget, Owner)
            || !PatchRegistry.TryClaim(blueprintsTarget, Owner))
        {
            MarkOff("A HasJobOnThing target is already owned by another local patch.");
            return;
        }

        shouldRemoveExistingFloorFirst =
            AccessTools.MethodDelegate<Func<Pawn, Blueprint, bool>>(shouldRemove);
        compatibility = Compat.GetGuard(
            Owner,
            new MethodBase[] { framesTarget, blueprintsTarget, shouldRemove, firstBlocking, canGetExact }
                .Concat(canGetAll)
                .ToArray());

        var prefix = new HarmonyMethod(typeof(DeliveryEarlyOutOptimization), nameof(Prefix));
        var postfix = new HarmonyMethod(typeof(DeliveryEarlyOutOptimization), nameof(Postfix));
        harmony.Patch(framesTarget, prefix: prefix, postfix: postfix);
        harmony.Patch(blueprintsTarget, prefix: prefix, postfix: postfix);
        Diagnostics.SetAdvancedStatus(Def.Key, "Installed; exact early-out on both HasJobOnThing targets.");
    }

    private static void Reset()
    {
        shouldRemoveExistingFloorFirst = null;
        compatibility = null;
        inPrefix = false;

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    /// <summary>True when vanilla HasJobOnThing is certain to return false for this candidate.</summary>
    private static bool CertainlyNoJob(Pawn pawn, Thing t)
    {
        if (t.Faction != pawn.Faction)
            return false; // vanilla also says no, but leave the uncommon paths to vanilla
        if (t is Frame)
        {
            // Cheap (cached per tick) check first; only then the blocker check.
            return !GenConstruct.CanGetResources_NewTemp(t, pawn, false)
                && GenConstruct.FirstBlockingThing(t, pawn) == null;
        }
        if (t is Blueprint blueprint && !(blueprint is Blueprint_Install))
        {
            var cost = blueprint.TotalMaterialCost();
            if (cost == null || cost.Count == 0)
                return false;
            return !GenConstruct.CanGetResources_NewTemp(t, pawn, false)
                   && GenConstruct.FirstBlockingThing(t, pawn) == null
                   && !shouldRemoveExistingFloorFirst(pawn, blueprint);
        }
        return false;
    }

    private static bool Prefix(Pawn __0, Thing __1, bool __2, ref bool __result, out bool __state)
    {
        __state = false;
        if (__2 || __0 == null || __1 == null || shouldRemoveExistingFloorFirst == null)
            return true;
        if (!EnabledOnMainThread() || inPrefix)
            return true;

        var guard = compatibility;
        string reason = null;
        if (guard == null || !guard.Allows(out reason))
        {
            MarkOff(reason ?? "The compatibility guard could not complete.");
            return true;
        }

        bool certainlyNoJob;
        inPrefix = true;
        try
        {
            certainlyNoJob = CertainlyNoJob(__0, __1);
        }
        finally
        {
            inPrefix = false;
        }

        if (!certainlyNoJob)
            return true;

        __result = false;
        __state = true;
        return false;
    }

    private static void Postfix(Pawn __0, Thing __1, bool __result, bool __state)
    {
        if (!__state || !__result)
            return;
        Log.Warning(
            $"[Portable Performance] deliveryearly mismatch: early-out predicted no job for "
            + $"{__0?.LabelShort} -> {__1?.LabelShort}, vanilla found one.");
    }
}
