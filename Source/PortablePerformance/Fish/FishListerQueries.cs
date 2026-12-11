// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-20,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*11). Concept and target selection
// come from Performance-Fish Listers/Things; the reimplementation below is
// written from the verified vanilla 1.7 IL (no Performance-Fish source line
// is copied), and the stamp validation, generic-routing probe and skip
// diagnostics are original code.
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l3c.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   ListerThings.Contains(Thing): bool; 5 instrucciones:
//     return AllThings.Contains(t);   // AllThings = listsByGroup[2]
//   ListerThings.GetThingsOfType<T>(List<T>): void; 37 instrucciones:
//     if (typeof(T) == typeof(Thing)) { Log.Error(...); return; }
//     foreach (thing in AllThings) if (thing is T typed) list.Add(typed);
//   ListerThings.GetThingsOfType<T>(): IEnumerable<T>; iterador
//     <GetThingsOfType>d__18`1::MoveNext (72 instrucciones): mismo chequeo
//     de Thing (Error al enumerar) y filtro isinst T sobre AllThings.
//   NO existe sobrecarga GetThingsOfType(ThingRequestGroup) en 1.7: esa
//   firma literal queda SKIP-DOCUMENTADO (no se inventa); las dos formas
//   genericas reales de arriba son las que implementa esta feature, como
//   en el A*11 del plan.
//   ListerThings.Add/Remove mutan listsByGroup[AllThings] via List.Add /
//   RemoveSwap+RemoveAt, y Clear() limpia esa lista: toda mutacion vanilla
//   mueve el stamp List<Thing>._version de AllThings (via Stamps, BP-07),
//   asi que un snapshot validado por (referencia, version, count) es exacto
//   para las rutas vanilla. Esta feature NO parchea Add/Remove/Clear: en
//   particular ListerThings.Remove es la feature listerthings (ON desde
//   L13, con semantica exacta de primera ocurrencia), intacta aqui.
//
// Sin exponer listas mutables (plan 1.3 A*11): la forma enumerable sirve
// una copia nueva por llamada (precedente BuildingsIndex) en vez del
// buffer compartido de Fish; la forma por lista agrega sobre la lista del
// llamante, igual que vanilla.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*11 (plan section 1.3, BP-20): serves <c>ListerThings.Contains</c> and
/// the two real generic <c>GetThingsOfType&lt;T&gt;</c> forms from a
/// per-ListerThings snapshot held in a ConditionalWeakTable. The snapshot
/// (a hash set for Contains plus per-type lists built lazily from
/// AllThings) is revalidated against the AllThings list stamp
/// (<see cref="Stamps"/> version + count + reference) on every call; any
/// vanilla mutation of the lister moves that stamp and forces a rebuild,
/// so a stale answer is never served. The snapshot is rebuilt only through
/// the game's own AllThings list - Add/Remove/Clear are not patched here.
/// If the List&lt;Thing&gt; stamp probe is unsafe on this runtime, the
/// whole feature stays off and vanilla runs untouched.
///
/// The literal <c>GetThingsOfType(ThingRequestGroup)</c> signature named
/// for this batch does not exist in 1.7.5028 (verified dump + IL scan):
/// that literal form is documented SKIP below; the generic forms that do
/// exist are patched instead, with the same routing probe as BP-13
/// (generic-definition patches that do not route closed instantiations
/// are removed again and only Contains stays).
/// </summary>
internal sealed class ListerThingsQueriesOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "listerqueries",
        Label = "ListerThings.Contains + GetThingsOfType<T> snapshot  (exact)",
        Description = "ListerThings.Contains scans every thing on the map and GetThingsOfType<T> filters all of " +
                      "them on every call. Now both are served from a per-lister snapshot revalidated against " +
                      "the AllThings list version stamp, so any add/remove/clear forces a rebuild. Exact; " +
                      "ListerThings.Remove is not touched here (the listerthings feature, ON since L13 with " +
                      "exact first-occurrence semantics, owns it). " +
                      "Note: there is no GetThingsOfType(ThingRequestGroup) overload in 1.7 - the generic " +
                      "GetThingsOfType<T> forms are the real targets (the literal form is a documented skip).",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishListerQueries";
    private const string HarmonyId = "PortablePerformance.Main";
    private const string ThingTypeError =
        "Do not call this method with type 'Thing' directly, as it will return all things currently registered.";

    private sealed class Entry
    {
        internal HashSet<Thing> Things;
        internal readonly Dictionary<Type, List<Thing>> ByType = new();
        internal List<Thing> Source;
        internal int SourceVersion;
        internal int SourceCount;
        internal bool Valid;
        internal bool Building;
    }

    private static readonly ConditionalWeakTable<ListerThings, Entry> caches = new();
    private static int telemetrySlot = -1;
    private static bool installed;

    // Probe-only counters for the generic-routing probe (BP-13 pattern):
    // the hot paths read probeActive once and count nothing outside it.
    private static bool probeActive;
    private static int probeHits;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; stamp-validated ListerThings snapshot (already installed).");
            return;
        }

        var contains = StrictMethod(
            typeof(ListerThings), nameof(ListerThings.Contains), typeof(bool), false, typeof(Thing));
        var intoList = StrictGenericIntoList();
        var enumerable = StrictGenericEnumerable();
        if (contains == null || intoList == null || enumerable == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ListerThings.Contains(Thing) or a generic GetThingsOfType<T> form did not match the " +
                "exact expected 1.7 signature. (No GetThingsOfType(ThingRequestGroup) overload exists in 1.7; " +
                "that literal form is SKIP-DOCUMENTADO, BP-20.)");
            Log.Warning("[Portable Performance] ListerThings.Contains/GetThingsOfType<T> did not resolve to the " +
                "exact 1.7 signature; snapshot not installed (SKIP-DOCUMENTADO, BP-20).");
            return;
        }

        // BP-07: the AllThings stamp is List<Thing>._version; an unsafe
        // probe on this runtime means vanilla fallback, never a stale serve.
        if (Stamps.IsUnsafe<Thing>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: List<Thing>._version did not change on Add/RemoveAt in the Stamps probe; vanilla fallback.");
            Log.Warning("[Portable Performance] List<Thing> stamp unsafe in the Stamps probe; " +
                "ListerThings.Contains/GetThingsOfType<T> stay vanilla (SKIP-DOCUMENTADO, BP-20).");
            return;
        }

        if (Compat.HasForeignOwners(contains, out var reason)
            || Compat.HasForeignOwners(intoList, out reason)
            || Compat.HasForeignOwners(enumerable, out reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a ListerThings query is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(contains, Owner, PatchCategory.Cache)
            || !PatchRegistry.TryClaim(intoList, Owner, PatchCategory.Cache)
            || !PatchRegistry.TryClaim(enumerable, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a ListerThings query is already owned by another local patch.");
            return;
        }

        telemetrySlot = Telemetry.Register("fish.listerqueries");
        harmony.Patch(contains,
            prefix: new HarmonyMethod(typeof(ListerThingsQueriesOptimization), nameof(ContainsPrefix)));

        var genericsPatched = TryPatchGenerics(harmony, intoList, enumerable)
            && ProbeRouting(harmony, intoList, enumerable);
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key, genericsPatched
            ? "Installed; stamp-validated snapshot over AllThings (Contains + generic GetThingsOfType<T> probed OK)."
            : "Installed (Contains only); the generic GetThingsOfType<T> patches did not patch/route and were " +
              "removed - those two forms stay vanilla (see WARN in the log).");
    }

    private static void Reset()
    {
        // Entries self-invalidate against the AllThings stamp; only the
        // install latch and probe counters reset so the next InstallAll
        // re-patches after UnpatchAll.
        installed = false;
        Volatile.Write(ref probeActive, false);
        Volatile.Write(ref probeHits, 0);
    }

    private static bool TryPatchGenerics(Harmony harmony, MethodInfo intoList, MethodInfo enumerable)
    {
        try
        {
            harmony.Patch(intoList,
                prefix: new HarmonyMethod(typeof(ListerThingsQueriesOptimization), nameof(GetThingsOfTypeIntoListPrefix)));
        }
        catch (Exception ex)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony 3 refused to patch the GetThingsOfType<T>(List<T>) definition: " + ex.Message);
            Log.Warning("[Portable Performance] GetThingsOfType<T>(List<T>) was not patched: " + ex.Message +
                " (SKIP-DOCUMENTADO generics, BP-20; Contains stays installed.)");
            return false;
        }

        try
        {
            harmony.Patch(enumerable,
                prefix: new HarmonyMethod(typeof(ListerThingsQueriesOptimization), nameof(GetThingsOfTypePrefix)));
        }
        catch (Exception ex)
        {
            try { harmony.Unpatch(intoList, HarmonyPatchType.Prefix, HarmonyId); } catch { }
            Log.Warning("[Portable Performance] GetThingsOfType<T>() was not patched: " + ex.Message +
                " (SKIP-DOCUMENTADO generics, BP-20; Contains stays installed.)");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Proves the patched generic definitions actually route closed
    /// instantiations (BP-13 pattern, probed here with Pawn on an empty
    /// probe lister). Any failure removes both generic patches; Contains
    /// stays installed and the two generic forms run vanilla untouched.
    /// </summary>
    private static bool ProbeRouting(Harmony harmony, MethodInfo intoList, MethodInfo enumerable)
    {
        bool routed;
        try
        {
            Volatile.Write(ref probeActive, true);
            routed = ProbeIntoList(intoList) && ProbeEnumerable(enumerable);
        }
        catch (Exception ex)
        {
            Log.Warning("[Portable Performance] listerqueries routing probe threw: " + ex.Message);
            routed = false;
        }
        finally
        {
            Volatile.Write(ref probeActive, false);
        }

        if (routed)
            return true;

        try { harmony.Unpatch(intoList, HarmonyPatchType.Prefix, HarmonyId); } catch { }
        try { harmony.Unpatch(enumerable, HarmonyPatchType.Prefix, HarmonyId); } catch { }
        Log.Warning("[Portable Performance] ListerThings.GetThingsOfType<T>: the generic definition patch did " +
            "not route closed instantiations through the probe (Pawn); both generic patches were removed and " +
            "vanilla runs untouched for those forms (SKIP-DOCUMENTADO generics, BP-20).");
        return false;
    }

    private static bool ProbeIntoList(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(Pawn));
        var probe = new ListerThings(default(ListerThingsUse));
        var list = new List<Pawn>();
        var before = Volatile.Read(ref probeHits);
        closed.Invoke(probe, new object[] { list });
        return Volatile.Read(ref probeHits) > before && list.Count == 0;
    }

    private static bool ProbeEnumerable(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(Pawn));
        var probe = new ListerThings(default(ListerThingsUse));
        var before = Volatile.Read(ref probeHits);
        var result = closed.Invoke(probe, null) as IEnumerable<Pawn>;
        if (result == null || Volatile.Read(ref probeHits) <= before)
            return false;

        var count = 0;
        foreach (var _ in result)
            count++;
        return count == 0;
    }

    public static bool ContainsPrefix(ListerThings __instance, Thing __0, ref bool __result)
    {
        if (!installed || __instance == null || !UnityData.IsInMainThread)
            return true;

        var entry = caches.GetValue(__instance, static _ => new Entry());
        if (entry.Building || !EnsureValid(__instance, entry))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = entry.Things.Contains(__0);
        return false;
    }

    // Verified 1.7.5028 body (37 instructions): T == Thing logs Error and
    // returns without touching the destination; otherwise every AllThings
    // element that isinst T is Added. A null destination therefore throws
    // only when a match exists - replicated below by falling through to
    // vanilla in exactly that case.
    public static bool GetThingsOfTypeIntoListPrefix<T>(ListerThings __instance, List<T> __0)
    {
        var probing = Volatile.Read(ref probeActive);
        if (probing)
            Interlocked.Increment(ref probeHits);

        if (!installed || __instance == null || !(probing || UnityData.IsInMainThread))
            return true;

        if (typeof(T) == typeof(Thing))
        {
            Log.Error(ThingTypeError);
            return false;
        }

        var entry = caches.GetValue(__instance, static _ => new Entry());
        if (entry.Building || !EnsureValid(__instance, entry))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var matches = GetByType(__instance, entry, typeof(T));
        if (__0 == null)
        {
            if (matches.Count > 0)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            Telemetry.Hit(telemetrySlot);
            return false;
        }

        for (var i = 0; i < matches.Count; i++)
            __0.Add((T)(object)matches[i]);

        Telemetry.Hit(telemetrySlot);
        return false;
    }

    // Verified 1.7.5028 iterator MoveNext (72 instructions): T == Thing
    // logs the same Error when enumeration starts and yields nothing, so
    // that form falls through to vanilla untouched (exact log timing);
    // otherwise the snapshot copy is served.
    public static bool GetThingsOfTypePrefix<T>(ListerThings __instance, ref IEnumerable<T> __result)
    {
        var probing = Volatile.Read(ref probeActive);
        if (probing)
            Interlocked.Increment(ref probeHits);

        if (!installed || __instance == null || !(probing || UnityData.IsInMainThread))
            return true;

        if (typeof(T) == typeof(Thing))
            return true;

        var entry = caches.GetValue(__instance, static _ => new Entry());
        if (entry.Building || !EnsureValid(__instance, entry))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var matches = GetByType(__instance, entry, typeof(T));
        var copy = new List<T>(matches.Count);
        for (var i = 0; i < matches.Count; i++)
            copy.Add((T)(object)matches[i]);

        Telemetry.Hit(telemetrySlot);
        __result = copy;
        return false;
    }

    private static bool EnsureValid(ListerThings lister, Entry entry)
    {
        List<Thing> all;
        try
        {
            all = lister.AllThings;
        }
        catch
        {
            return false;
        }

        if (all == null)
            return false;

        var version = Stamps.Version(all);
        if (entry.Valid
            && entry.Things != null
            && ReferenceEquals(entry.Source, all)
            && entry.SourceVersion == version
            && entry.SourceCount == all.Count)
        {
            return true;
        }

        var countBefore = all.Count;
        entry.Building = true;
        try
        {
            var set = new HashSet<Thing>();
            for (var i = 0; i < all.Count; i++)
                set.Add(all[i]);

            // If a hash/equals callback mutated AllThings mid-build, the
            // stamp moved: drop the entry and let vanilla answer this call.
            if (!ReferenceEquals(lister.AllThings, all)
                || Stamps.Version(all) != version
                || all.Count != countBefore)
            {
                entry.Valid = false;
                return false;
            }

            entry.Things = set;
            entry.ByType.Clear();
            entry.Source = all;
            entry.SourceVersion = version;
            entry.SourceCount = all.Count;
            entry.Valid = true;
            return true;
        }
        finally
        {
            entry.Building = false;
        }
    }

    private static List<Thing> GetByType(ListerThings lister, Entry entry, Type type)
    {
        if (entry.ByType.TryGetValue(type, out var matches))
            return matches;

        matches = new List<Thing>();
        var all = lister.AllThings;
        if (all != null)
        {
            for (var i = 0; i < all.Count; i++)
            {
                var thing = all[i];
                if (thing != null && type.IsAssignableFrom(thing.GetType()))
                    matches.Add(thing);
            }
        }

        entry.ByType[type] = matches;
        return matches;
    }

    // Exact identity only: Contains declared on ListerThings itself,
    // instance, bool (Thing), no generic parameters.
    private static MethodInfo StrictMethod(
        Type declaringType, string name, Type returnType, bool isStatic, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in declaringType.GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic != isStatic
                || method.IsGenericMethodDefinition
                || method.ReturnType != returnType)
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length != parameterTypes.Length)
                continue;

            var exact = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType != parameterTypes[i])
                {
                    exact = false;
                    break;
                }
            }

            if (exact)
                return method;
        }

        return null;
    }

    // Exact identity: GetThingsOfType<T>(List<T>) - instance void method
    // declared on ListerThings, one generic parameter constrained to Thing.
    private static MethodInfo StrictGenericIntoList()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(ListerThings).GetMethods(flags))
        {
            if (method.Name != nameof(ListerThings.GetThingsOfType)
                || method.DeclaringType != typeof(ListerThings)
                || method.IsStatic
                || !method.IsGenericMethodDefinition
                || method.ReturnType != typeof(void))
            {
                continue;
            }

            var arguments = method.GetGenericArguments();
            if (arguments.Length != 1 || !arguments[0].IsGenericParameter
                || arguments[0].BaseType != typeof(Thing))
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length == 1
                && parameters[0].ParameterType == typeof(List<>).MakeGenericType(arguments[0]))
            {
                return method;
            }
        }

        return null;
    }

    // Exact identity: GetThingsOfType<T>() - instance IEnumerable<T>
    // method declared on ListerThings, no parameters, T constrained to Thing.
    private static MethodInfo StrictGenericEnumerable()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(ListerThings).GetMethods(flags))
        {
            if (method.Name != nameof(ListerThings.GetThingsOfType)
                || method.DeclaringType != typeof(ListerThings)
                || method.IsStatic
                || !method.IsGenericMethodDefinition)
            {
                continue;
            }

            var arguments = method.GetGenericArguments();
            if (arguments.Length != 1 || !arguments[0].IsGenericParameter
                || arguments[0].BaseType != typeof(Thing)
                || method.GetParameters().Length != 0
                || method.ReturnType != typeof(IEnumerable<>).MakeGenericType(arguments[0]))
            {
                continue;
            }

            return method;
        }

        return null;
    }
}
