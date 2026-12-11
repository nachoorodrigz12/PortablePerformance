// Inspired by RimTurbo (MIT) 1.7; independently reimplemented for portable Harmony 3.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace PortablePerformance;

/// <summary>
/// ReservationManager.IsReserved, FirstRespectedReserver and ReservedBy, and
/// PhysicalInteractionReservationManager.IsReservedBy, answer by scanning the manager's reservation list.
/// When that list is empty the vanilla scan runs zero iterations and returns its default: false for the
/// boolean queries and null for FirstRespectedReserver. So when the live list count is 0 the prefix returns
/// that exact negative and skips vanilla; when anything is reserved the prefix returns true and vanilla
/// runs unchanged. Nothing is cached and no index is built: the count is read from the live list on every
/// call, main thread only, and only while the advanced toggle is on. Exact.
/// </summary>
internal sealed class ReservationNegativeOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "resneg",
        Label = "Skip reservation scans when none exist",
        Description = "When no pawn has reserved anything on a map, reservation lookups that would scan an "
            + "empty list return not-reserved right away. Once anything is reserved, vanilla runs unchanged.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "ReservationNegativeOptimization";

    private static CompatibilityGuard compatibility;
    private static AccessTools.FieldRef<ReservationManager, List<ReservationManager.Reservation>> reservationList;
    private static AccessTools.FieldRef<PhysicalInteractionReservationManager, List<PhysicalInteractionReservationManager.PhysicalInteractionReservation>> physicalReservationList;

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

    // Unique declared instance method with this name and return type whose leading parameter is exactly
    // LocalTargetInfo. Trailing parameters (if any) are not assumed: the empty-list negative is the
    // vanilla default whatever they are, and the prefixes below use only __instance and __result.
    private static MethodInfo ResolveUniqueMethod(Type type, string name, Type returnType)
    {
        var candidates = AccessTools.GetDeclaredMethods(type)
            .Where(method => method.Name == name
                && method.DeclaringType == type
                && !method.IsStatic
                && method.ReturnType == returnType
                && method.GetParameters().Length >= 1
                && method.GetParameters()[0].ParameterType == typeof(LocalTargetInfo))
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static FieldInfo ExactInstanceListField(Type type, string name, Type fieldType)
    {
        var field = AccessTools.Field(type, name);
        return field != null
            && field.DeclaringType == type
            && !field.IsStatic
            && field.FieldType == fieldType
            ? field
            : null;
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

        var isReserved = ResolveUniqueMethod(typeof(ReservationManager), "IsReserved", typeof(bool));
        var firstRespectedReserver = ResolveUniqueMethod(typeof(ReservationManager), "FirstRespectedReserver", typeof(Pawn));
        var reservedBy = ResolveUniqueMethod(typeof(ReservationManager), "ReservedBy", typeof(bool));
        var isReservedBy = ResolveUniqueMethod(typeof(PhysicalInteractionReservationManager), "IsReservedBy", typeof(bool));

        var reservationsField = ExactInstanceListField(
            typeof(ReservationManager),
            "reservations",
            typeof(List<ReservationManager.Reservation>));
        // The physical list field is named "physicalReservations" in the task mapping, while RimTurbo's
        // 1.7 UnsafeAccessor uses "reservations" (FastReservationCache.cs:52-53). Accept either name, but
        // only the exact declared instance field of the exact list type; Off if neither matches.
        var physicalReservationsField = ExactInstanceListField(
                typeof(PhysicalInteractionReservationManager),
                "physicalReservations",
                typeof(List<PhysicalInteractionReservationManager.PhysicalInteractionReservation>))
            ?? ExactInstanceListField(
                typeof(PhysicalInteractionReservationManager),
                "reservations",
                typeof(List<PhysicalInteractionReservationManager.PhysicalInteractionReservation>));

        if (isReserved == null
            || firstRespectedReserver == null
            || reservedBy == null
            || isReservedBy == null
            || reservationsField == null
            || physicalReservationsField == null)
        {
            MarkOff("A 1.7 reservation query (unique declared instance method returning bool/Pawn with a "
                + "leading LocalTargetInfo) or reservation list field did not match the exact signature.");
            return;
        }

        var targets = new MethodInfo[] { isReserved, firstRespectedReserver, reservedBy, isReservedBy };
        foreach (var method in targets)
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                MarkOff($"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}");
                return;
            }
        }

        foreach (var method in targets)
        {
            if (!PatchRegistry.TryClaim(method, Owner))
            {
                MarkOff($"{method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch.");
                return;
            }
        }

        reservationList = AccessTools.FieldRefAccess<ReservationManager, List<ReservationManager.Reservation>>("reservations");
        physicalReservationList = AccessTools.FieldRefAccess<PhysicalInteractionReservationManager, List<PhysicalInteractionReservationManager.PhysicalInteractionReservation>>(
            physicalReservationsField.Name);
        compatibility = Compat.GetGuard(Owner, targets);
        inPrefix = false;

        harmony.Patch(
            isReserved,
            prefix: new HarmonyMethod(typeof(ReservationNegativeOptimization), nameof(IsReservedPrefix)));
        harmony.Patch(
            firstRespectedReserver,
            prefix: new HarmonyMethod(typeof(ReservationNegativeOptimization), nameof(FirstRespectedReserverPrefix)));
        harmony.Patch(
            reservedBy,
            prefix: new HarmonyMethod(typeof(ReservationNegativeOptimization), nameof(ReservedByPrefix)));
        harmony.Patch(
            isReservedBy,
            prefix: new HarmonyMethod(typeof(ReservationNegativeOptimization), nameof(IsReservedByPrefix)));

        Diagnostics.SetAdvancedStatus(
            Def.Key,
            $"Installed; exact empty-list early-out on IsReserved, FirstRespectedReserver, ReservedBy and "
            + $"IsReservedBy (physical list field '{physicalReservationsField.Name}').");
    }

    private static void Reset()
    {
        // No-op: nothing is cached; prefixes read the live reservation list counts on every call.
    }

    private static bool GuardAllows()
    {
        var guard = compatibility;
        string reason = null;
        if (guard != null && guard.Allows(out reason))
            return true;

        MarkOff(reason ?? "The compatibility guard could not complete.");
        return false;
    }

    private static bool ReservationListEmpty(ReservationManager manager)
    {
        if (manager == null || reservationList == null || inPrefix || !EnabledOnMainThread())
            return false;
        if (!GuardAllows())
            return false;

        inPrefix = true;
        try
        {
            var list = reservationList(manager);
            return list != null && list.Count == 0;
        }
        finally
        {
            inPrefix = false;
        }
    }

    private static bool PhysicalReservationListEmpty(PhysicalInteractionReservationManager manager)
    {
        if (manager == null || physicalReservationList == null || inPrefix || !EnabledOnMainThread())
            return false;
        if (!GuardAllows())
            return false;

        inPrefix = true;
        try
        {
            var list = physicalReservationList(manager);
            return list != null && list.Count == 0;
        }
        finally
        {
            inPrefix = false;
        }
    }

    private static bool IsReservedPrefix(ReservationManager __instance, ref bool __result)
    {
        if (!ReservationListEmpty(__instance))
            return true;
        __result = false;
        return false;
    }

    private static bool FirstRespectedReserverPrefix(ReservationManager __instance, ref Pawn __result)
    {
        if (!ReservationListEmpty(__instance))
            return true;
        __result = null;
        return false;
    }

    private static bool ReservedByPrefix(ReservationManager __instance, ref bool __result)
    {
        if (!ReservationListEmpty(__instance))
            return true;
        __result = false;
        return false;
    }

    private static bool IsReservedByPrefix(PhysicalInteractionReservationManager __instance, ref bool __result)
    {
        if (!PhysicalReservationListEmpty(__instance))
            return true;
        __result = false;
        return false;
    }
}
