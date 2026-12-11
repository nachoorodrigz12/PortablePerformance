// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-24,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*15). Concept and target selection
// come from Performance-Fish GetCompCaching/ThingCompCaching; the
// reimplementation below is written from the verified vanilla 1.7 IL (no
// Performance-Fish source line is copied), and the stamp validation,
// generic-routing probe and skip diagnostics are original code.
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l3c.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   Verse.ThingWithComps.HasComp(Type) NO existe en 1.7: el barrido IL de
//     ThingWithComps solo encuentra GetComp<T> (con su cache perezosa
//     vanilla compsByType/RebuildCompsByType para >=3 comps) e
//     InitializeComps. Sin metodo no hay parche posible: SKIP-DOCUMENTADO
//     para esa firma (el plan A*15 la proyectaba; GetComp<T> generico
//     queda vanilla=C por fragil, como ya decidia el plan).
//   Verse.ThingDef.HasComp(System.Type): bool; escaneo lineal de
//     ThingDef.comps (List<CompProperties>) comparando compClass == type.
//   Verse.ThingDef.GetCompProperties<T>() con T : Verse.CompProperties:
//     escaneo lineal isinst T sobre la misma lista.
// Ambas consultas son funcion pura de la lista comps del def (sin
// memo-en-Thing): el memo por def validado por el _version de esa lista
// (Stamps) es exacto y acotado por (defs x tipos consultados), a
// diferencia del memo por Thing que el plan marcaba condicional por
// memoria. Default ON desde L13 por decision del usuario (BP-24
// condicional segun documentacion/04_plan/PLAN_MAESTRO.md 2.1-5): el guard
// Harmony sobre escaneos cortos podria costar mas que la ruta vanilla
// (riesgo residual documentado, sin stale: la sonda de ruteo desinstala
// la mitad generica si Harmony no enruta las instancias cerradas).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*15 (plan section 1.3, BP-24): memoizes the two def-level comp queries
/// that exist in 1.7 - <c>ThingDef.HasComp(Type)</c> and the generic
/// <c>ThingDef.GetCompProperties&lt;T&gt;</c> - per ThingDef in a
/// ConditionalWeakTable, validated by the <c>comps</c> list stamp (via
/// <see cref="Stamps"/>). A hit serves only while the list reference and
/// its version are unchanged; a miss runs vanilla and the postfix stores
/// the result only if the stamp did not move meanwhile, so a changed list
/// can never serve a half-computed or stale entry.
///
/// <c>ThingWithComps.HasComp(Type)</c> does not exist in 1.7.5028
/// (verified by a full IL scan of ThingWithComps: only GetComp&lt;T&gt;
/// and InitializeComps carry comp queries, and GetComp already maintains
/// its own compsByType lazy cache). That signature is therefore
/// SKIP-DOCUMENTADO here and GetComp stays vanilla, as the plan decided
/// for the fragile generic.
///
/// Off by default since the recommended-config pass (advanced group),
/// with the generic-routing probe kept (plan section 2.1-5 residual risk):
/// the per-def memo is exact, but
/// a Harmony guard over very short scans can cost more than the vanilla
/// loop. If the probe fails, the generic half is removed with the reason
/// recorded - nothing stale is ever served.
/// </summary>
internal sealed class FishGetCompCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "fishgetcomp",
        Label = "ThingDef.HasComp/GetCompProperties memo, comps-list version validated  (exact)",
        Description = "Asking a def whether it has a comp of a given type, or for its comp properties of a given " +
                      "kind, rescanned the def's comp list on every call. Now both answers are memoized per def " +
                      "and revalidated by the comp list version (no tick throttle). Off by default (advanced): " +
                      "the per-def memo carries a memory cost; exactness is by construction and the " +
                      "generic-routing probe auto-removes the generic half with a recorded reason if Harmony " +
                      "does not route it (never stale); residual risk is only the Harmony guard cost over " +
                      "short scans (BP-24 conditional, 2.1-5). Note: " +
                      "ThingWithComps.HasComp(Type) does not exist in 1.7 and GetComp<T> stays vanilla " +
                      "(SKIP-DOCUMENTADO).",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishGetCompCache";
    private const string HarmonyId = "PortablePerformance.Main";

    internal sealed class Entry
    {
        internal List<CompProperties> Source;
        internal int Version = -1;
        internal readonly Dictionary<Type, bool> HasResults = new();
        internal readonly Dictionary<Type, CompProperties> PropsResults = new();
    }

    internal sealed class Pending
    {
        internal Entry Entry;
        internal List<CompProperties> Source;
        internal int Version;
    }

    private static readonly ConditionalWeakTable<ThingDef, Entry> caches = new();
    private static int telemetrySlot = -1;
    private static bool installed;

    // Probe-only counters for the generic-routing probe (BP-21 pattern).
    private static bool probeActive;
    private static int probeHits;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; per-def HasComp/GetCompProperties memo (already installed).");
            return;
        }

        var hasComp = StrictMethod(
            typeof(ThingDef), nameof(ThingDef.HasComp), typeof(bool), typeof(Type));
        var getCompProperties = StrictGenericMethod();
        if (hasComp == null || getCompProperties == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThingDef.HasComp(Type) or the generic ThingDef.GetCompProperties<T> did not match the " +
                "exact 1.7 signature (SKIP-DOCUMENTADO, BP-24).");
            Log.Warning("[Portable Performance] a ThingDef comp target did not resolve to the exact 1.7 " +
                "signature; the comp memo was not installed (SKIP-DOCUMENTADO, BP-24).");
            return;
        }

        if (Stamps.IsUnsafe<CompProperties>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the List<CompProperties> stamp did not change on mutation in the Stamps probe; " +
                "vanilla fallback (SKIP-DOCUMENTADO, BP-24).");
            Log.Warning("[Portable Performance] List<CompProperties> stamp unsafe in the Stamps probe; " +
                "ThingDef comp queries stay vanilla (SKIP-DOCUMENTADO, BP-24).");
            return;
        }

        foreach (var method in new MethodBase[] { hasComp, getCompProperties })
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is patched by {owners} (BP-24).");
                return;
            }
        }

        foreach (var method in new MethodBase[] { hasComp, getCompProperties })
        {
            if (!PatchRegistry.TryClaim(method, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch (BP-24).");
                return;
            }
        }

        telemetrySlot = Telemetry.Register("fish.getcomp");
        harmony.Patch(hasComp,
            prefix: new HarmonyMethod(typeof(FishGetCompCacheOptimization), nameof(HasCompPrefix)),
            postfix: new HarmonyMethod(typeof(FishGetCompCacheOptimization), nameof(HasCompPostfix)));

        var genericsPatched = TryPatchGenerics(harmony, getCompProperties)
            && ProbeRouting(harmony, getCompProperties);
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key, genericsPatched
            ? "Installed; per-def memo validated by the comps list version. " +
              "ThingWithComps.HasComp(Type) does not exist in 1.7 (SKIP-DOCUMENTADO); GetComp<T> stays vanilla."
            : "Installed (HasComp only); the generic GetCompProperties<T> patch did not patch/route and was " +
              "removed - it stays vanilla (see WARN in the log).");
    }

    private static void Reset()
    {
        installed = false;
        Volatile.Write(ref probeActive, false);
        Volatile.Write(ref probeHits, 0);
    }

    private static bool TryPatchGenerics(Harmony harmony, MethodInfo getCompProperties)
    {
        try
        {
            harmony.Patch(getCompProperties,
                prefix: new HarmonyMethod(typeof(FishGetCompCacheOptimization), nameof(GetCompPropertiesPrefix)),
                postfix: new HarmonyMethod(typeof(FishGetCompCacheOptimization), nameof(GetCompPropertiesPostfix)));
        }
        catch (Exception ex)
        {
            Log.Warning("[Portable Performance] ThingDef.GetCompProperties<T> was not patched: " + ex.Message +
                " (SKIP-DOCUMENTADO generics, BP-24; HasComp(Type) stays installed.)");
            return false;
        }

        return true;
    }

    private static bool ProbeRouting(Harmony harmony, MethodInfo getCompProperties)
    {
        bool routed;
        try
        {
            Volatile.Write(ref probeActive, true);
            routed = ProbeGeneric(getCompProperties);
        }
        catch (Exception ex)
        {
            Log.Warning("[Portable Performance] fishgetcomp routing probe threw: " + ex.Message);
            routed = false;
        }
        finally
        {
            Volatile.Write(ref probeActive, false);
        }

        if (routed)
            return true;

        try { harmony.Unpatch(getCompProperties, HarmonyPatchType.Prefix, HarmonyId); } catch { }
        try { harmony.Unpatch(getCompProperties, HarmonyPatchType.Postfix, HarmonyId); } catch { }
        Log.Warning("[Portable Performance] ThingDef.GetCompProperties<T>: the generic definition patch did " +
            "not route closed instantiations through the probe (CompProperties); the generic patch was removed " +
            "and vanilla runs untouched for GetCompProperties (SKIP-DOCUMENTADO generics, BP-24).");
        return false;
    }

    private static bool ProbeGeneric(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(CompProperties));
        var probe = new ThingDef { comps = new List<CompProperties>() };
        var before = Volatile.Read(ref probeHits);
        var result = closed.Invoke(probe, null) as CompProperties;
        return result == null && Volatile.Read(ref probeHits) > before;
    }

    public static bool HasCompPrefix(
        ThingDef __instance, Type __0, ref bool __result, out Pending __state)
    {
        __state = null;
        if (!installed || __instance == null || __0 == null || !UnityData.IsInMainThread)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var comps = __instance.comps;
        if (comps == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var entry = caches.GetValue(__instance, static _ => new Entry());
        var version = Stamps.Version(comps);
        if (ReferenceEquals(entry.Source, comps) && entry.Version == version
            && entry.HasResults.TryGetValue(__0, out var hit))
        {
            Telemetry.Hit(telemetrySlot);
            __result = hit;
            return false;
        }

        __state = new Pending { Entry = entry, Source = comps, Version = version };
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    public static void HasCompPostfix(ThingDef __instance, Type __0, bool __result, Pending __state)
    {
        if (__state == null || __0 == null)
            return;

        if (!ReferenceEquals(__state.Source, __instance.comps)
            || Stamps.Version(__state.Source) != __state.Version)
        {
            return;
        }

        __state.Entry.Source = __state.Source;
        __state.Entry.Version = __state.Version;
        __state.Entry.HasResults[__0] = __result;
    }

    public static bool GetCompPropertiesPrefix<T>(
        ThingDef __instance, ref T __result, out Pending __state) where T : CompProperties
    {
        __state = null;
        if (Volatile.Read(ref probeActive))
        {
            Interlocked.Increment(ref probeHits);
            return true;
        }

        if (!installed || __instance == null || !UnityData.IsInMainThread)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var comps = __instance.comps;
        if (comps == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var entry = caches.GetValue(__instance, static _ => new Entry());
        var version = Stamps.Version(comps);
        if (ReferenceEquals(entry.Source, comps) && entry.Version == version
            && entry.PropsResults.TryGetValue(typeof(T), out var hit))
        {
            Telemetry.Hit(telemetrySlot);
            __result = hit as T;
            return false;
        }

        __state = new Pending { Entry = entry, Source = comps, Version = version };
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    public static void GetCompPropertiesPostfix<T>(
        ThingDef __instance, T __result, Pending __state) where T : CompProperties
    {
        if (__state == null)
            return;

        if (!ReferenceEquals(__state.Source, __instance.comps)
            || Stamps.Version(__state.Source) != __state.Version)
        {
            return;
        }

        __state.Entry.Source = __state.Source;
        __state.Entry.Version = __state.Version;
        __state.Entry.PropsResults[typeof(T)] = __result;
    }

    // Exact identity only: non-generic instance method declared on the
    // given type itself, exact return type and parameter types.
    private static MethodInfo StrictMethod(
        Type declaringType, string name, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in declaringType.GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic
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

    // Exact identity: generic GetCompProperties<T> declared on ThingDef
    // itself - instance, no parameters, one generic parameter constrained
    // to CompProperties, returning T (verified in the 1.7 dump).
    private static MethodInfo StrictGenericMethod()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(ThingDef).GetMethods(flags))
        {
            if (method.Name != nameof(ThingDef.GetCompProperties)
                || method.DeclaringType != typeof(ThingDef)
                || method.IsStatic
                || !method.IsGenericMethodDefinition)
            {
                continue;
            }

            var arguments = method.GetGenericArguments();
            if (arguments.Length != 1 || !arguments[0].IsGenericParameter
                || arguments[0].BaseType != typeof(CompProperties)
                || method.GetParameters().Length != 0
                || method.ReturnType != arguments[0])
            {
                continue;
            }

            return method;
        }

        return null;
    }
}
