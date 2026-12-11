// Copyright (c) 2021 bradson, (c) 2026 Vortex (Kingfisher)
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Adapted from Kingfisher (https://github.com/realloon/Kingfisher, commit
// 7271525e464b018723abe2bc62db95906abdb176) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// ListerThings.Remove looks a thing up from the head of its by-def list and of every group list it belongs
/// to (IndexOf plus swap-remove). This prefix runs the replacement body: same lists, same haul-source list,
/// same per-group state hashes and the same removal callback, and - to stay exact - each list is searched
/// with IndexOf (first occurrence, the vanilla semantics) plus swap-with-last removal, never LastIndexOf.
/// If the 1.7 method, fields or group helper do not match the exact expected shape, nothing is patched and
/// vanilla runs untouched.
/// </summary>
internal sealed class ListerThingsOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "listerthings",
        Label = "Faster thing removal from map lists  (exact)",
        Description = "Removing a thing from the map's thing lists runs the replacement body with the exact " +
                      "vanilla semantics (first occurrence via IndexOf plus swap-with-last, same lists and " +
                      "callbacks). Apagada por defecto (avanzada): es un reemplazo del cuerpo de remoción; " +
                      "si vanilla cambia su forma, el riesgo de divergencia queda bajo tu toggle.",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(ListerThingsOptimization);

    private static CompatibilityGuard compatibility;
    private static Func<ThingRequestGroup, ThingDef, bool> includes;
    private static Func<ThingRequestGroup, bool> storeInRegion;

    // Resolved and type-checked in Install; null until a valid 1.7 shape is confirmed.
    private static AccessTools.FieldRef<ListerThings, Dictionary<ThingDef, List<Thing>>> listsByDef;
    private static AccessTools.FieldRef<ListerThings, List<IHaulSource>> haulSources;
    private static AccessTools.FieldRef<ListerThings, List<Thing>[]> listsByGroup;
    private static AccessTools.FieldRef<ListerThings, int[]> stateHashByGroup;
    private static AccessTools.FieldRef<ThingRequestGroup[]> allGroups;

    private static bool Enabled()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
    }

    private static void Off(string reason)
    {
        Diagnostics.SetAdvancedStatus(Def.Key, "Off: " + reason);
    }

    private static bool IsExact(
        MethodBase method, Type declaringType, bool isStatic, Type returnType, params Type[] parameterTypes)
    {
        if (method == null || method.DeclaringType != declaringType || method.IsStatic != isStatic
            || !(method is MethodInfo info) || info.ReturnType != returnType)
            return false;

        var parameters = method.GetParameters();
        if (parameters.Length != parameterTypes.Length)
            return false;

        for (var i = 0; i < parameters.Length; i++)
            if (parameters[i].ParameterType != parameterTypes[i])
                return false;

        return true;
    }

    private static bool IsExactField(FieldInfo field, Type fieldType, bool isStatic)
        => field != null && field.FieldType == fieldType && field.IsStatic == isStatic;

    private static void Install(Harmony harmony)
    {
        if (!Enabled())
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var remove = AccessTools.Method(typeof(ListerThings), nameof(ListerThings.Remove), new[] { typeof(Thing) });
        var everListable = AccessTools.Method(
            typeof(ListerThings), nameof(ListerThings.EverListable), new[] { typeof(ThingDef), typeof(ListerThingsUse) });
        // RemoveSwap is the helper the 1.6/1.7 Kingfisher body replaces; its presence with the exact
        // signature is part of the expected 1.7 body shape.
        var removeSwap = AccessTools.Method(
            typeof(ListerThings), "RemoveSwap", new[] { typeof(List<Thing>), typeof(Thing) });

        // ThingListGroupHelper is not part of the public API surface relied on here; resolve it by name
        // and accept it only with the exact static members the replacement body uses.
        var helperType = AccessTools.TypeByName("Verse.ThingListGroupHelper");
        var allGroupsField = helperType != null ? AccessTools.Field(helperType, "AllGroups") : null;
        var includesMethod = helperType != null
            ? AccessTools.Method(helperType, "Includes", new[] { typeof(ThingRequestGroup), typeof(ThingDef) })
            : null;
        var storeInRegionMethod = helperType != null
            ? AccessTools.Method(helperType, "StoreInRegion", new[] { typeof(ThingRequestGroup) })
            : null;

        var listsByDefField = AccessTools.Field(typeof(ListerThings), "listsByDef");
        var haulSourcesField = AccessTools.Field(typeof(ListerThings), "haulSources");
        var listsByGroupField = AccessTools.Field(typeof(ListerThings), "listsByGroup");
        var stateHashByGroupField = AccessTools.Field(typeof(ListerThings), "stateHashByGroup");
        var useField = AccessTools.Field(typeof(ListerThings), "use");
        var callbacksField = AccessTools.Field(typeof(ListerThings), "thingListChangedCallbacks");
        var onThingRemovedField = callbacksField != null
            ? AccessTools.Field(callbacksField.FieldType, "onThingRemoved")
            : null;

        if (!IsExact(remove, typeof(ListerThings), false, typeof(void), typeof(Thing))
            || !IsExact(everListable, typeof(ListerThings), true, typeof(bool), typeof(ThingDef), typeof(ListerThingsUse))
            || !IsExact(removeSwap, typeof(ListerThings), true, typeof(void), typeof(List<Thing>), typeof(Thing))
            || helperType == null
            || !IsExactField(allGroupsField, typeof(ThingRequestGroup[]), true)
            || !IsExact(includesMethod, helperType, true, typeof(bool), typeof(ThingRequestGroup), typeof(ThingDef))
            || !IsExact(storeInRegionMethod, helperType, true, typeof(bool), typeof(ThingRequestGroup))
            || !IsExactField(listsByDefField, typeof(Dictionary<ThingDef, List<Thing>>), false)
            || !IsExactField(haulSourcesField, typeof(List<IHaulSource>), false)
            || !IsExactField(listsByGroupField, typeof(List<Thing>[]), false)
            || !IsExactField(stateHashByGroupField, typeof(int[]), false)
            || !IsExactField(useField, typeof(ListerThingsUse), false)
            || callbacksField == null || callbacksField.IsStatic
            || !IsExactField(onThingRemovedField, typeof(Action<Thing>), false))
        {
            Off("ListerThings.Remove 1.7 body shape did not match the Kingfisher replacement "
                + "(method, lists/state-hash fields, RemoveSwap, or ThingListGroupHelper members).");
            return;
        }

        if (Compat.HasForeignOwners(remove, out var reason))
        {
            Off($"ListerThings.Remove is patched by {reason}; the replacement body was not installed.");
            return;
        }

        try
        {
            includes = AccessTools.MethodDelegate<Func<ThingRequestGroup, ThingDef, bool>>(
                (MethodInfo)includesMethod);
            storeInRegion = AccessTools.MethodDelegate<Func<ThingRequestGroup, bool>>(
                (MethodInfo)storeInRegionMethod);
        }
        catch (Exception ex)
        {
            Off("ThingListGroupHelper delegates could not be created: " + ex.Message);
            return;
        }

        if (!PatchRegistry.TryClaim(remove, Owner))
        {
            Off("ListerThings.Remove is owned by another Portable Performance patch.");
            return;
        }

        listsByDef = AccessTools.FieldRefAccess<ListerThings, Dictionary<ThingDef, List<Thing>>>("listsByDef");
        haulSources = AccessTools.FieldRefAccess<ListerThings, List<IHaulSource>>("haulSources");
        listsByGroup = AccessTools.FieldRefAccess<ListerThings, List<Thing>[]>("listsByGroup");
        stateHashByGroup = AccessTools.FieldRefAccess<ListerThings, int[]>("stateHashByGroup");
        allGroups = AccessTools.StaticFieldRefAccess<ThingRequestGroup[]>(allGroupsField);
        compatibility = Compat.GetGuard(Owner, remove, everListable, removeSwap, includesMethod, storeInRegionMethod);

        harmony.Patch(remove,
            prefix: new HarmonyMethod(typeof(ListerThingsOptimization), nameof(Prefix)));

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; exact first-occurrence (IndexOf + swap-with-last) replacement body for ListerThings.Remove.");
    }

    private static void Reset()
    {
        compatibility = null;
        includes = null;
        storeInRegion = null;
        listsByDef = null;
        haulSources = null;
        listsByGroup = null;
        stateHashByGroup = null;
        allGroups = null;
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            var status = "Off: " + (reason ?? "ListerThings compatibility check could not complete.");
            if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
                Diagnostics.SetAdvancedStatus(Def.Key, status);
            return false;
        }
        return true;
    }

    public static bool Prefix(ListerThings __instance, Thing t)
    {
        if (__instance == null || t == null || t.def == null || !Enabled() || !UnityData.IsInMainThread)
            return true;

        if (listsByDef == null || haulSources == null || listsByGroup == null
            || stateHashByGroup == null || allGroups == null || includes == null || storeInRegion == null
            || !GuardAllows())
            return true;

        if (!ListerThings.EverListable(t.def, __instance.use))
            return false;

        var byDef = listsByDef(__instance);
        var haul = haulSources(__instance);
        var byGroup = listsByGroup(__instance);
        var stateHash = stateHashByGroup(__instance);
        var groups = allGroups();
        if (byDef == null || haul == null || byGroup == null || stateHash == null || groups == null
            || byGroup.Length < groups.Length)
            return true;
        foreach (var group in groups)
            if ((uint)(int)group >= (uint)stateHash.Length)
                return true;

        if (byDef.TryGetValue(t.def, out var byDefList))
            RemoveFirstOccurrenceSwap(byDefList, t);

        if (t is IHaulSource haulSource)
            RemoveFirstOccurrenceSwap(haul, haulSource);

        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            if (__instance.use == ListerThingsUse.Region && !storeInRegion(group))
                continue;

            if (!includes(group, t.def))
                continue;

            RemoveFirstOccurrenceSwap(byGroup[i], t);
            stateHash[(int)group] += 1;
        }

        __instance.thingListChangedCallbacks?.onThingRemoved?.Invoke(t);
        return false;
    }

    private static void RemoveFirstOccurrenceSwap<T>(List<T> list, T item)
    {
        if (list == null)
            return;
        // L13: exact vanilla semantics - first occurrence (IndexOf), then
        // swap-with-last removal, exactly like vanilla RemoveSwap. A tail
        // search (LastIndexOf) could remove a different occurrence when the
        // same reference appears more than once, so it is not used.
        var index = list.IndexOf(item);
        if (index < 0)
            return;

        var last = list.Count - 1;
        if (index != last)
            list[index] = list[last];
        list.RemoveAt(last);
    }
}
