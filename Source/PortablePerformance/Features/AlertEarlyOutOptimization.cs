// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Five alerts build their list of culprits from pawn lists that walk every container on every map (~2.5 ms each,
/// one alert per frame, so a spike every few frames): low baby food, abandoned baby, cube withdrawal, ghoul
/// hypothermia, starving animals. Each can only list a pawn with a specific property (a baby, in cube withdrawal,
/// a ghoul, starving). This keeps a registry of every Pawn object created (a postfix on the Pawn constructor, weak
/// references), and when no live pawn anywhere has that property the vanilla list would come out empty: the alert's
/// result is set exactly as vanilla leaves it for "none found", without the walk. Any doubt (a pawn whose life
/// stage is not yet computed, an exception, an incomplete registry) runs vanilla. UI only; exact.
/// </summary>
internal sealed class AlertEarlyOutOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "alertskip",
        Label = "Skip alert searches that can't find anything (exact)",
        Description = "A few alerts search every pawn on the map, including ones carried or in containers, for "
            + "babies, ghouls, starving animals or cube withdrawal. When no such pawn exists anywhere the "
            + "search is skipped.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "AlertEarlyOutOptimization";

    private static readonly List<System.WeakReference<Pawn>> registry = new List<System.WeakReference<Pawn>>();
    private static readonly object registryLock = new object();
    private static bool registryComplete;
    // Latch (L7.5a/A1): true only after an install that patched the Pawn ctor before any
    // game existed, i.e. capture has run since startup and the (never cleared) registry
    // can be trusted. A first enable mid-game never sets it, so it stays incomplete.
    private static bool registryCapturedSinceStartup;

    [ThreadStatic]
    private static bool evaluating;

    private static CompatibilityGuard compatibility;
    private static AccessTools.FieldRef<Pawn_AgeTracker, int> cachedLifeStageIndex;
    private static Func<ThingWithComps, bool> inCubeWithdrawal;
    private static AccessTools.FieldRef<Alert_GhoulHypothermia, List<Pawn>> ghoulResult;
    private static AccessTools.FieldRef<Alert_StarvationAnimals, List<Pawn>> starvingResult;
    private static AccessTools.FieldRef<Alert_CubeWithdrawal, List<Pawn>> withdrawalResult;
    private static AccessTools.FieldRef<List<Pawn>> tmpAllBabies;
    private static AccessTools.FieldRef<List<Pawn>> tmpAbandonedBabies;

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

    private static MethodInfo ExactGetter(Type type, string propertyName)
    {
        var getter = AccessTools.PropertyGetter(type, propertyName);
        if (getter == null || getter.DeclaringType != type || getter.IsStatic
            || getter.ReturnType != typeof(List<Pawn>) || getter.GetParameters().Length != 0)
            return null;

        return getter;
    }

    private static bool IsExactField(FieldInfo field, Type fieldType, bool isStatic)
        => field != null && field.FieldType == fieldType && field.IsStatic == isStatic;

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

        var pawnCtor = AccessTools.Constructor(typeof(Pawn), Type.EmptyTypes);
        // Resolved by exact candidate match instead of AccessTools.Method parameter lookup,
        // whose handling of the ref float? parameter type is not relied upon here.
        var lowBabyFoodCandidates = AccessTools.GetDeclaredMethods(typeof(Alert_LowBabyFood))
            .Where(method => method.Name == "LowBabyFoodNutrition"
                && method.DeclaringType == typeof(Alert_LowBabyFood)
                && IsExact(
                    method,
                    typeof(bool),
                    false,
                    typeof(List<Pawn>),
                    typeof(float?).MakeByRefType()))
            .ToArray();
        var lowBabyFood = lowBabyFoodCandidates.Length == 1 ? lowBabyFoodCandidates[0] : null;
        var abandonedBabies = ExactMethod(
            typeof(Alert_AbandonedBaby),
            "AbandonedBabies",
            typeof(List<Pawn>),
            false);
        var withdrawal = ExactGetter(typeof(Alert_CubeWithdrawal), "Withdrawal");
        var ghouls = ExactGetter(typeof(Alert_GhoulHypothermia), "HypothermiaDangerGhouls");
        var starving = ExactGetter(typeof(Alert_StarvationAnimals), "StarvingAnimals");
        var inWithdrawal = ExactMethod(
            typeof(Alert_CubeWithdrawal),
            "InWithdrawal",
            typeof(bool),
            true,
            typeof(ThingWithComps));

        var cachedLifeStageField = AccessTools.Field(typeof(Pawn_AgeTracker), "cachedLifeStageIndex");
        var ghoulResultField = AccessTools.Field(typeof(Alert_GhoulHypothermia), "hypothermiaDangerGhoulsResult");
        var starvingResultField = AccessTools.Field(typeof(Alert_StarvationAnimals), "starvingAnimalsResult");
        var withdrawalResultField = AccessTools.Field(typeof(Alert_CubeWithdrawal), "inWithdrawal");
        var tmpAllBabiesField = AccessTools.Field(typeof(Alert_AbandonedBaby), "tmpAllBabiesList");
        var tmpAbandonedBabiesField = AccessTools.Field(typeof(Alert_AbandonedBaby), "tmpAbandonedBabiesList");

        if (pawnCtor == null
            || lowBabyFood == null
            || abandonedBabies == null
            || withdrawal == null
            || ghouls == null
            || starving == null
            || inWithdrawal == null
            || !IsExactField(cachedLifeStageField, typeof(int), false)
            || !IsExactField(ghoulResultField, typeof(List<Pawn>), false)
            || !IsExactField(starvingResultField, typeof(List<Pawn>), false)
            || !IsExactField(withdrawalResultField, typeof(List<Pawn>), false)
            || !IsExactField(tmpAllBabiesField, typeof(List<Pawn>), true)
            || !IsExactField(tmpAbandonedBabiesField, typeof(List<Pawn>), true))
        {
            MarkOff("A 1.7 alert target, the Pawn constructor, or an auxiliary member did not match "
                + "the exact signature.");
            return;
        }

        if (Compat.HasForeignOwners(pawnCtor, out var reason)
            || Compat.HasForeignOwners(lowBabyFood, out reason)
            || Compat.HasForeignOwners(abandonedBabies, out reason)
            || Compat.HasForeignOwners(withdrawal, out reason)
            || Compat.HasForeignOwners(ghouls, out reason)
            || Compat.HasForeignOwners(starving, out reason)
            || Compat.HasForeignOwners(inWithdrawal, out reason))
        {
            MarkOff("A guarded method is patched by another Harmony mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(pawnCtor, Owner)
            || !PatchRegistry.TryClaim(lowBabyFood, Owner)
            || !PatchRegistry.TryClaim(abandonedBabies, Owner)
            || !PatchRegistry.TryClaim(withdrawal, Owner)
            || !PatchRegistry.TryClaim(ghouls, Owner)
            || !PatchRegistry.TryClaim(starving, Owner))
        {
            MarkOff("An alert target or the Pawn constructor is already owned by another local patch.");
            return;
        }

        cachedLifeStageIndex = AccessTools.FieldRefAccess<Pawn_AgeTracker, int>("cachedLifeStageIndex");
        inCubeWithdrawal =
            AccessTools.MethodDelegate<Func<ThingWithComps, bool>>(inWithdrawal);
        ghoulResult = AccessTools.FieldRefAccess<Alert_GhoulHypothermia, List<Pawn>>(
            "hypothermiaDangerGhoulsResult");
        starvingResult = AccessTools.FieldRefAccess<Alert_StarvationAnimals, List<Pawn>>(
            "starvingAnimalsResult");
        withdrawalResult = AccessTools.FieldRefAccess<Alert_CubeWithdrawal, List<Pawn>>("inWithdrawal");
        tmpAllBabies = AccessTools.StaticFieldRefAccess<List<Pawn>>(
            AccessTools.Field(typeof(Alert_AbandonedBaby), "tmpAllBabiesList"));
        tmpAbandonedBabies = AccessTools.StaticFieldRefAccess<List<Pawn>>(
            AccessTools.Field(typeof(Alert_AbandonedBaby), "tmpAbandonedBabiesList"));
        compatibility = Compat.GetGuard(
            Owner,
            pawnCtor,
            lowBabyFood,
            abandonedBabies,
            withdrawal,
            ghouls,
            starving,
            inWithdrawal);

        // The registry is never cleared (L7.5a/A1): Reset/RefreshPatches keep every weak
        // pawn captured since startup, so a mid-game reinstall stays complete instead of
        // losing the pre-refresh pawns and wrongly believing itself complete. Completeness
        // is marked only when a game is loaded AND capture has run since startup (the latch
        // is set by an install before any game existed); a first enable mid-game, or a
        // refresh from the menu, leaves it false and prefixes run vanilla until a mid-game
        // reinstall — never a wrong "none found".
        if (Current.Game == null)
            registryCapturedSinceStartup = true;
        registryComplete = Current.Game != null && registryCapturedSinceStartup;
        evaluating = false;

        harmony.Patch(
            pawnCtor,
            postfix: new HarmonyMethod(typeof(AlertEarlyOutOptimization), nameof(PawnCreated)));
        harmony.Patch(
            lowBabyFood,
            prefix: new HarmonyMethod(typeof(AlertEarlyOutOptimization), nameof(LowBabyFoodPrefix)));
        harmony.Patch(
            abandonedBabies,
            prefix: new HarmonyMethod(typeof(AlertEarlyOutOptimization), nameof(AbandonedBabiesPrefix)));
        harmony.Patch(
            withdrawal,
            prefix: new HarmonyMethod(typeof(AlertEarlyOutOptimization), nameof(WithdrawalPrefix)));
        harmony.Patch(
            ghouls,
            prefix: new HarmonyMethod(typeof(AlertEarlyOutOptimization), nameof(GhoulPrefix)));
        harmony.Patch(
            starving,
            prefix: new HarmonyMethod(typeof(AlertEarlyOutOptimization), nameof(StarvingPrefix)));

        Diagnostics.SetAdvancedStatus(
            Def.Key,
            registryComplete
                ? "Installed; exact early-out on 5 alerts; weak pawn registry complete."
                : "Installed; exact early-out on 5 alerts; pawn registry incomplete until restart, "
                    + "prefixes run vanilla.");
    }

    private static void Reset()
    {
        // L7.5a/A1: do not clear the registry — weak entries to pawns captured since
        // startup must survive RefreshPatches. Completeness drops to false until the
        // next Install re-marks it (see Install).
        registryComplete = false;
        evaluating = false;
        compatibility = null;
        cachedLifeStageIndex = null;
        inCubeWithdrawal = null;
        ghoulResult = null;
        starvingResult = null;
        withdrawalResult = null;
        tmpAllBabies = null;
        tmpAbandonedBabies = null;

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    private static void PawnCreated(Pawn __instance)
    {
        if (__instance == null)
            return;
        lock (registryLock)
            registry.Add(new System.WeakReference<Pawn>(__instance));
    }

    private enum Answer { None, Some, Unsure }

    /// <summary>None: no live pawn anywhere matches. Prunes collected pawns as it goes.</summary>
    private static Answer AnyPawn(Func<Pawn, Answer> test)
    {
        if (!registryComplete || evaluating)
            return Answer.Unsure;

        evaluating = true;
        try
        {
            var result = Answer.None;
            lock (registryLock)
            {
                for (var i = registry.Count - 1; i >= 0; i--)
                {
                    if (!registry[i].TryGetTarget(out var p))
                    {
                        registry[i] = registry[registry.Count - 1];
                        registry.RemoveAt(registry.Count - 1);
                        continue;
                    }
                    Answer a;
                    try
                    {
                        a = test(p);
                    }
                    catch
                    {
                        a = Answer.Unsure;
                    }
                    if (a == Answer.Some)
                        return Answer.Some;
                    if (a == Answer.Unsure)
                        result = Answer.Unsure;
                }
            }
            return result;
        }
        finally
        {
            evaluating = false;
        }
    }

    /// <summary>ChildcareUtility.CanSuckle needs a live humanlike in a baby life stage.</summary>
    private static Answer MaybeBaby(Pawn p)
    {
        if (p.health == null || p.Dead || p.RaceProps == null || !p.RaceProps.Humanlike)
            return Answer.None;
        var age = p.ageTracker;
        if (age == null)
            return Answer.None; // DevelopmentalStage is Adult without an age tracker
        if (cachedLifeStageIndex == null || cachedLifeStageIndex(age) < 0)
            return Answer.Unsure; // reading it would compute it
        return p.DevelopmentalStage.Baby() ? Answer.Some : Answer.None;
    }

    private static bool Skip(Func<Pawn, Answer> test)
    {
        if (!EnabledOnMainThread())
            return false;

        var guard = compatibility;
        string reason = null;
        if (guard == null || !guard.Allows(out reason))
        {
            MarkOff(reason ?? "The compatibility guard could not complete.");
            return false;
        }

        return AnyPawn(test) == Answer.None;
    }

    private static bool LowBabyFoodPrefix(List<Pawn> __0, ref float? __1, ref bool __result)
    {
        if (!ModsConfig.BiotechActive || !Skip(MaybeBaby))
            return true;
        // Vanilla with no babies: every map clears the list and finds none; then null and false.
        if (Find.Maps.Count > 0 && __0 != null)
            __0.Clear();
        __1 = null;
        __result = false;
        return false;
    }

    private static bool AbandonedBabiesPrefix(ref List<Pawn> __result)
    {
        if (!ModsConfig.BiotechActive || !Skip(MaybeBaby))
            return true;
        if (tmpAllBabies == null || tmpAbandonedBabies == null)
            return true;
        var allBabies = tmpAllBabies();
        var abandonedBabiesList = tmpAbandonedBabies();
        if (allBabies == null || abandonedBabiesList == null)
            return true;
        allBabies.Clear();
        abandonedBabiesList.Clear();
        __result = abandonedBabiesList;
        return false;
    }

    private static bool WithdrawalPrefix(Alert_CubeWithdrawal __instance, ref List<Pawn> __result)
    {
        if (__instance == null || withdrawalResult == null || inCubeWithdrawal == null)
            return true;
        if (!Skip(p => p.health != null && !p.Dead && inCubeWithdrawal(p) ? Answer.Some : Answer.None))
            return true;
        var result = withdrawalResult(__instance);
        if (result == null)
            return true;
        result.Clear();
        __result = result;
        return false;
    }

    private static bool GhoulPrefix(Alert_GhoulHypothermia __instance, ref List<Pawn> __result)
    {
        if (__instance == null || ghoulResult == null)
            return true;
        if (!Skip(p => p.health != null && !p.Dead && p.IsGhoul ? Answer.Some : Answer.None))
            return true;
        var result = ghoulResult(__instance);
        if (result == null)
            return true;
        result.Clear();
        __result = result;
        return false;
    }

    private static bool StarvingPrefix(Alert_StarvationAnimals __instance, ref List<Pawn> __result)
    {
        if (__instance == null || starvingResult == null)
            return true;
        // Vanilla lists a pawn only if it starved for over 30000 ticks, or over 5000 while pregnant.
        if (!Skip(p => p.health != null && !p.Dead && p.needs?.food != null
                && p.needs.food.TicksStarving > 5000 ? Answer.Some : Answer.None))
            return true;
        var result = starvingResult(__instance);
        if (result == null)
            return true;
        result.Clear();
        __result = result;
        return false;
    }
}
