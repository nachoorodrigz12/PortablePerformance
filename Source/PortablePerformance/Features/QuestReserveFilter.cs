// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

[HarmonyPatch]
internal static class QuestReserveFilter
{
    private const string Owner = "QuestReserveFilter";

    private sealed class CachedParts
    {
        internal List<QuestPart> Source;
        internal int Version = -1;
        internal QuestPart[] Reservers = Array.Empty<QuestPart>();
        internal bool Valid;
        internal bool Building;
        internal bool Evaluating;
    }

    private static readonly ConditionalWeakTable<Quest, CachedParts> cachedParts = new();
    private static readonly Dictionary<Type, bool> overrideCache = new();
    private static readonly HashSet<Type> inspectingOverrides = new();

    private static AccessTools.FieldRef<Quest, List<QuestPart>> questParts;
    private static CompatibilityGuard compatibility;
    private static MethodBase targetMethod;
    private static MethodInfo questPartReserves;
    private static MethodInfo historicalGetter;

    private static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Quest), nameof(Quest.QuestReserves), new[] { typeof(Pawn) });
    }

    private static bool Prepare()
    {
        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableQuestReserveFilter)
        {
            Diagnostics.MarkQuestDisabled();
            return false;
        }

        targetMethod = TargetMethod();
        questPartReserves = AccessTools.Method(
            typeof(QuestPart),
            nameof(QuestPart.QuestPartReserves),
            new[] { typeof(Pawn) });
        historicalGetter = AccessTools.PropertyGetter(typeof(Quest), nameof(Quest.Historical));
        var partsField = AccessTools.Field(typeof(Quest), "parts");
        if (!(targetMethod is MethodInfo questReservesMethod)
            || questReservesMethod.ReturnType != typeof(bool)
            || questPartReserves == null
            || questPartReserves.ReturnType != typeof(bool)
            || historicalGetter == null
            || partsField == null
            || partsField.FieldType != typeof(List<QuestPart>))
        {
            Diagnostics.MarkQuestSkipped("A required 1.7 Quest member was not found with the expected type.");
            return false;
        }

        // BP-07: el indice depende de List<QuestPart>._version como epoch; la
        // sonda central decide si este runtime lo garantiza. Tipo inseguro ->
        // no parchear y caer a vanilla con motivo visible.
        if (Stamps.IsUnsafe<List<QuestPart>>())
        {
            Diagnostics.MarkQuestSkipped(
                "List<QuestPart>._version did not change on Add/RemoveAt in the Stamps probe; vanilla fallback.");
            return false;
        }

        if (Compat.HasForeignOwners(targetMethod, out var reason)
            || Compat.HasForeignOwners(questPartReserves, out reason)
            || Compat.HasForeignOwners(historicalGetter, out reason))
        {
            Diagnostics.MarkQuestSkipped("A required quest method has another Harmony owner: " + reason);
            return false;
        }

        questParts = AccessTools.FieldRefAccess<Quest, List<QuestPart>>("parts");
        compatibility = Compat.GetGuard(Owner, targetMethod, questPartReserves, historicalGetter);
        return PatchRegistry.TryClaim(targetMethod, Owner, PatchCategory.Filter);
    }

    private static bool Prefix(Quest __instance, Pawn __0, ref bool __result)
    {
        if (!PortablePerformanceMod.Settings.EnableQuestReserveFilter || !UnityData.IsInMainThread)
            return true;

        if (!compatibility.Allows(out var reason))
        {
            Diagnostics.MarkQuestSkipped(reason ?? "A Harmony compatibility check could not complete.");
            return true;
        }

        if (__instance.Historical)
            return true;

        var parts = questParts(__instance);
        if (parts == null)
            return true;

        var version = Stamps.Version(parts);
        var cached = cachedParts.GetValue(__instance, static _ => new CachedParts());
        if (cached.Building || cached.Evaluating)
            return true;

        if ((!cached.Valid || cached.Source != parts || cached.Version != version)
            && !BuildIndex(__instance, parts, version, cached))
            return true;

        cached.Evaluating = true;
        try
        {
            foreach (var part in cached.Reservers)
            {
                if (part.QuestPartReserves(__0))
                {
                    __result = true;
                    return false;
                }
            }

            __result = false;
            return false;
        }
        finally
        {
            cached.Evaluating = false;
        }
    }

    private static bool BuildIndex(Quest quest, List<QuestPart> parts, int version, CachedParts cached)
    {
        if (cached.Building)
            return false;

        cached.Building = true;
        try
        {
            var reservers = new List<QuestPart>(parts.Count);
            foreach (var part in parts)
            {
                if (part == null || HasReservationOverride(part.GetType()))
                    reservers.Add(part);
            }

            if (questParts(quest) != parts || Stamps.Version(parts) != version)
                return false;

            cached.Reservers = reservers.ToArray();
            cached.Source = parts;
            cached.Version = version;
            cached.Valid = true;
            Diagnostics.MarkQuestAvailable();
            return true;
        }
        finally
        {
            cached.Building = false;
        }
    }

    private static bool HasReservationOverride(Type type)
    {
        if (overrideCache.TryGetValue(type, out var hasOverride))
            return hasOverride;
        if (!inspectingOverrides.Add(type))
            return true;

        try
        {
            var method = AccessTools.Method(type, nameof(QuestPart.QuestPartReserves), new[] { typeof(Pawn) });
            hasOverride = method == null || method.DeclaringType != typeof(QuestPart);
            overrideCache[type] = hasOverride;
            return hasOverride;
        }
        finally
        {
            inspectingOverrides.Remove(type);
        }
    }
}
